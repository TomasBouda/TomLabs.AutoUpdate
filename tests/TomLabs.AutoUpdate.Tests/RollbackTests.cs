using System.Diagnostics;
using TomLabs.AutoUpdate;
using Xunit;

namespace TomLabs.AutoUpdate.Tests;

/// <summary>A whole rollback with real processes: the failed build, the restored one and the handover between them.</summary>
public class RollbackTests
{
    private const string TestApp = "TomLabs.AutoUpdate.TestApp";

    [Fact]
    public async Task AFailedStartBringsThePreviousVersionBackAndStartsIt()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var folder = Directory.CreateTempSubdirectory("AutoUpdateRollback-").FullName;
        var exe = Path.Combine(folder, TestApp + ".exe");
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "TomLabs.AutoUpdate*"))
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));

        // Bytes after the end of an executable change nothing but its size, which tells the two builds apart.
        var backup = exe + UpdateApplier.BackupSuffix;
        File.Copy(exe, backup);
        using (var stream = new FileStream(backup, FileMode.Append))
            stream.Write(new byte[512]);
        var failedBuild = new FileInfo(exe).Length;
        var previousBuild = new FileInfo(backup).Length;

        // The marker of a start that never became healthy.
        Directory.CreateDirectory(Path.Combine(folder, "updates"));
        File.WriteAllText(Path.Combine(folder, "updates", "starting.marker"), "2.0.0");

        using var failed = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
        await failed.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var events = await WaitForEventAsync(Path.Combine(folder, "events.log"), $"{previousBuild} finished");
        var log = string.Join(Environment.NewLine, events);

        Assert.Equal(0, failed.ExitCode);
        Assert.Contains($"{previousBuild} started --updated --from-updater", events);
        Assert.True(events.Contains($"{previousBuild} running"), log);
        Assert.False(events.Contains($"{failedBuild} running"), log); // the failed build ends inside Updater.Start
        Assert.DoesNotContain(events, e => e.EndsWith("gave way") || e.EndsWith("asked to exit") || e.Contains("failed"));

        Assert.Equal(previousBuild, new FileInfo(exe).Length);
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(exe + UpdateApplier.BrokenSuffix), log);

        try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still exiting */ }
    }

    private static async Task<string[]> WaitForEventAsync(string path, string expected)
    {
        string[] events = [];
        for (var attempt = 0; attempt < 300; attempt++)
        {
            try
            {
                events = File.ReadAllLines(path);
                if (events.Contains(expected))
                    break;
            }
            catch (IOException)
            {
                // Being written.
            }
            await Task.Delay(100);
        }
        return events;
    }
}
