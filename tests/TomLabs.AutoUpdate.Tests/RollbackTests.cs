using System.Diagnostics;
using TomLabs.AutoUpdate;
using Xunit;

namespace TomLabs.AutoUpdate.Tests;

/// <summary>Rollbacks with real processes: an updated build, the previous one and the handover between them.</summary>
public class RollbackTests
{
    [Fact]
    public async Task AFailedStartBringsThePreviousVersionBackAndStartsIt()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var app = new UpdatedApp();
        app.WriteStartMarker(); // of a start that never became healthy

        using var failed = app.Start();
        await ExitAsync(failed);
        var events = await app.WaitForAsync($"{app.PreviousBuild} finished");
        var log = string.Join(Environment.NewLine, events);

        Assert.Equal(0, failed.ExitCode);
        Assert.Contains($"{app.PreviousBuild} started --updated --from-updater", events);
        Assert.True(events.Contains($"{app.PreviousBuild} running"), log);
        Assert.False(events.Contains($"{app.UpdatedBuild} running"), log); // the failed build ends inside Updater.Start
        Assert.DoesNotContain(events, e => e.EndsWith("gave way") || e.EndsWith("asked to exit") || e.Contains("failed"));

        Assert.Equal(app.PreviousBuild, app.InstalledBuild);
        Assert.False(File.Exists(app.Executable + UpdateApplier.BackupSuffix));
        Assert.False(File.Exists(app.Executable + UpdateApplier.BrokenSuffix), log);
    }

    /// <summary>Closing the app soon after an update is no failed start.</summary>
    [Fact]
    public async Task AnAppClosedBeforeItCountsAsHealthyIsNotRolledBack()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var app = new UpdatedApp();
        using (var closed = app.Start("--run=6", "--healthy-after=60"))
            await ExitAsync(closed);

        using var next = app.Start("--run=0", "--healthy-after=60");
        await ExitAsync(next);

        Assert.Equal(app.UpdatedBuild, app.InstalledBuild);
        Assert.Equal(2, app.Events().Count(e => e == $"{app.UpdatedBuild} running"));
    }

    /// <summary>The first instance is still starting as far as its marker says, but it is alive.</summary>
    [Fact]
    public async Task ASecondInstanceDoesNotRollBackTheRunningOne()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var app = new UpdatedApp();
        using var first = app.Start("--run=30", "--healthy-after=60", "--no-guard");
        try
        {
            await app.WaitForAsync($"{app.UpdatedBuild} running");
            using var second = app.Start("--run=0", "--healthy-after=60", "--no-guard");
            await ExitAsync(second);

            Assert.Equal(app.UpdatedBuild, app.InstalledBuild);
            Assert.Equal(2, app.Events().Count(e => e == $"{app.UpdatedBuild} running"));
        }
        finally
        {
            first.Kill();
            first.WaitForExit();
        }

        // The second one ended too soon to prove anything, so the killed first one still counts as a failed start.
        using var third = app.Start("--healthy-after=60", "--no-guard");
        await ExitAsync(third);
        Assert.Equal(app.PreviousBuild, app.InstalledBuild);
        await app.WaitForAsync($"{app.PreviousBuild} finished");
    }

    [Theory]
    [InlineData("--run=6", "--crash")]
    [InlineData("--run=6", "--exit-code=1")] // Main caught the exception, logged it and returned 1
    [InlineData("--run=0", "--exit-code=0")] // gone before anybody could have closed it
    public async Task ABuildThatDoesNotStartIsStillRolledBack(string run, string end)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var app = new UpdatedApp();
        using (var failed = app.Start(run, end, "--healthy-after=60"))
            await ExitAsync(failed);
        Assert.Equal(app.UpdatedBuild, app.InstalledBuild);

        using var next = app.Start("--healthy-after=60");
        await ExitAsync(next);

        Assert.Equal(app.PreviousBuild, app.InstalledBuild);
        await app.WaitForAsync($"{app.PreviousBuild} finished");
    }

    /// <summary>
    /// Two updates in a row, the second one before the first counts as healthy: the marker of the build that is being
    /// replaced must not roll back its successor, and the closing build must leave the successor's own marker alone.
    /// </summary>
    [Fact]
    public async Task TheNextUpdateStartsWithAMarkerOfItsOwn()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var app = new UpdatedApp();
        var newest = app.CreateBuild();
        var source = new OneBuildSource(newest);
        using var updater = Updater.Start(new UpdateOptions("TestApp", source)
        {
            Build = new AppBuildInfo(SemVersion.Parse("1.0.0"), null, app.Executable),
            CheckOnStartup = false, CheckInterval = TimeSpan.Zero, DownloadAutomatically = false,
            DownloadDirectory = app.UpdatesFolder,
            RelaunchArguments = "--no-guard --run=8 --healthy-after=60",
            ExitApplication = () => { }, // this test plays the build that is slow to close
        });
        Assert.Equal($"{Environment.ProcessId}", File.ReadAllLines(app.StartMarker)[1]);

        // Downloaded already, so nothing goes over the network.
        var download = Directory.CreateDirectory(Path.Combine(app.UpdatesFolder, "2.0.0")).FullName;
        File.Copy(newest, Path.Combine(download, Path.GetFileName(newest)));
        File.Copy(newest, Path.Combine(download, Path.GetFileName(app.Executable)));
        Assert.True(await updater.CheckAsync(), updater.Error);
        Assert.True(await updater.DownloadAsync(), updater.Error);
        Assert.True(updater.ApplyAndRestart(), updater.Error);

        var build = new FileInfo(newest).Length;
        await app.WaitForAsync($"{build} running");
        updater.MarkHealthy(); // the timer of the old build fires while it closes

        Assert.Equal(build, app.InstalledBuild);
        Assert.NotEqual($"{Environment.ProcessId}", File.ReadAllLines(app.StartMarker)[1]);
        Assert.True(File.Exists(app.Executable + UpdateApplier.BackupSuffix));

        using var started = Process.GetProcessById(int.Parse(File.ReadAllLines(app.StartMarker)[1]));
        await ExitAsync(started);
        Assert.False(File.Exists(app.StartMarker)); // closed normally
    }

    private sealed class OneBuildSource(string file) : IUpdateSource
    {
        public Task<UpdateFetchResult?> FetchAsync(UpdateChannel channel, HttpClient http, CancellationToken cancellationToken)
        {
            var manifest = new UpdateManifest { Name = "TestApp", Version = "2.0.0" };
            manifest.Assets.Add(new UpdateAsset
            {
                Rid = typeof(Updater).Assembly.GetType("TomLabs.AutoUpdate.RuntimeRid")!.GetProperty("Current")!.GetValue(null)!.ToString()!,
                File = Path.GetFileName(file),
                Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))),
            });
            return Task.FromResult<UpdateFetchResult?>(new UpdateFetchResult(manifest, [], null));
        }

        public Uri ResolveAssetUrl(UpdateManifest manifest, UpdateAsset asset) => new("https://example.invalid/" + asset.File);
    }

    private static Task ExitAsync(Process process) => process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));

    /// <summary>The test app in a folder of its own right after an update: the new build and the previous one as <c>.old</c>.</summary>
    private sealed class UpdatedApp : IDisposable
    {
        private const string Name = "TomLabs.AutoUpdate.TestApp";
        private readonly string _folder = Directory.CreateTempSubdirectory("AutoUpdateRollback-").FullName;

        public UpdatedApp()
        {
            Executable = Path.Combine(_folder, Name + ".exe");
            foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "TomLabs.AutoUpdate*"))
                File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));

            // Bytes after the end of an executable change nothing but its size, which tells the two builds apart.
            var backup = Executable + UpdateApplier.BackupSuffix;
            File.Copy(Executable, backup);
            using (var stream = new FileStream(backup, FileMode.Append))
                stream.Write(new byte[512]);
            UpdatedBuild = InstalledBuild;
            PreviousBuild = new FileInfo(backup).Length;
        }

        public string Executable { get; }
        public long UpdatedBuild { get; }
        public long PreviousBuild { get; }
        public long InstalledBuild => new FileInfo(Executable).Length;

        public string UpdatesFolder => Path.Combine(_folder, "updates");
        public string StartMarker => Path.Combine(UpdatesFolder, "starting.marker");

        /// <summary>As versions before 0.3.4 wrote it, without the process.</summary>
        public void WriteStartMarker()
        {
            Directory.CreateDirectory(UpdatesFolder);
            File.WriteAllText(StartMarker, "2.0.0");
        }

        /// <summary>One more build, different from the updated and the previous one.</summary>
        public string CreateBuild()
        {
            var path = Path.Combine(_folder, "newest.bin");
            File.Copy(Executable, path);
            using var stream = new FileStream(path, FileMode.Append);
            stream.Write(new byte[1024]);
            return path;
        }

        public Process Start(params string[] arguments) =>
            Process.Start(new ProcessStartInfo(Executable, arguments) { UseShellExecute = false })!;

        public string[] Events()
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return File.ReadAllLines(Path.Combine(_folder, "events.log"));
                }
                catch (IOException) when (attempt < 50)
                {
                    Thread.Sleep(20); // not there yet, or being written
                }
            }
        }

        public async Task<string[]> WaitForAsync(string expected)
        {
            for (var attempt = 0; attempt < 300 && !Events().Contains(expected); attempt++)
                await Task.Delay(100);
            var events = Events();
            Assert.Contains(expected, events);
            return events;
        }

        public void Dispose()
        {
            try { Directory.Delete(_folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still exiting; the temp folder keeps it */ }
        }
    }
}
