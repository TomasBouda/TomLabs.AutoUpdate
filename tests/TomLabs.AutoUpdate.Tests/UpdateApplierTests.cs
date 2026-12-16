using TomLabs.AutoUpdate;
using Xunit;

namespace TomLabs.AutoUpdate.Tests;

public class UpdateApplierTests
{
    [Fact]
    public async Task CleanUpRemovesBackup()
    {
        var dir = Directory.CreateTempSubdirectory();
        var exe = Path.Combine(dir.FullName, "App.exe");
        File.WriteAllText(exe, "new");
        File.WriteAllText(exe + UpdateApplier.BackupSuffix, "old");

        await UpdateApplier.CleanUpAsync(exe);

        Assert.False(File.Exists(exe + UpdateApplier.BackupSuffix));
        dir.Delete(true);
    }

    [Fact]
    public void RollbackRestoresPreviousExecutable()
    {
        var dir = Directory.CreateTempSubdirectory();
        var exe = Path.Combine(dir.FullName, "App.exe");
        File.WriteAllText(exe, "broken");
        File.WriteAllText(exe + UpdateApplier.BackupSuffix, "good");

        UpdateApplier.Rollback(exe);

        Assert.Equal("good", File.ReadAllText(exe));
        Assert.False(File.Exists(exe + UpdateApplier.BackupSuffix));
        dir.Delete(true);
    }

    /// <summary>The failed build rolls itself back, and Windows does not delete the file of a running process.</summary>
    [Fact]
    public async Task RollbackWorksWhileTheFailedBuildRuns()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var failed = SecondInstance.Start(out var exe);
        var broken = exe + UpdateApplier.BrokenSuffix;
        try
        {
            File.WriteAllText(exe + UpdateApplier.BackupSuffix, "good");

            UpdateApplier.Rollback(exe);

            Assert.Equal("good", File.ReadAllText(exe));
            Assert.False(File.Exists(exe + UpdateApplier.BackupSuffix));
            Assert.True(File.Exists(broken));

            failed.Kill(entireProcessTree: true);
            failed.WaitForExit();
            await UpdateApplier.CleanUpAsync(exe);

            Assert.False(File.Exists(broken));
            Assert.Equal("good", File.ReadAllText(exe));
        }
        finally
        {
            if (!failed.HasExited) failed.Kill(entireProcessTree: true);
            foreach (var file in new[] { exe, broken, exe + UpdateApplier.BackupSuffix })
                try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the temp folder keeps it */ }
        }
    }

    [Fact]
    public void RefusesNonExecutable()
        => Assert.NotNull(UpdateApplier.CheckCanApply(Path.Combine(Path.GetTempPath(), "App.dll")));
}
