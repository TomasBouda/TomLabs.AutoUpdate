using System.Diagnostics;

namespace TomLabs.AutoUpdate;

/// <summary>
/// Swaps the running executable for the new one without an installer or helper process.
/// Windows allows a running executable to be renamed, so the update is: move <c>App.exe</c> to
/// <c>App.exe.old</c>, copy the new file in, start it and exit. The <c>.old</c> file is the rollback
/// until the new build reports a healthy start, after which <see cref="CleanUp"/> removes it.
/// </summary>
public static class UpdateApplier
{
    public const string BackupSuffix = ".old";

    /// <summary>
    /// What a rollback renames the failed build to. It is the running executable, which Windows refuses to delete,
    /// so the file stays until <see cref="CleanUpAsync"/> removes it after a later healthy start.
    /// </summary>
    public const string BrokenSuffix = ".broken";

    /// <summary>
    /// Passed to every executable the updater starts, after an update and after a rollback alike. It tells the app
    /// that the process it takes over from is still closing: a single-instance guard has to wait for that one instead
    /// of giving way to it.
    /// </summary>
    public const string UpdatedArgument = "--updated";

    /// <summary>
    /// The one blocking reason that routinely clears itself without the user doing anything: right after an update
    /// the replaced build is still exiting while its successor already runs. Callers retry sooner on this one.
    /// </summary>
    public const string OtherInstanceReason = "Another instance of the application is running; close it first.";

    /// <summary>Explains why an update cannot be applied in place, or null when it can.</summary>
    public static string? CheckCanApply(string executablePath)
    {
        if (string.IsNullOrEmpty(executablePath) || !executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return "The app is not running from an executable (e.g. started with dotnet run).";

        var directory = Path.GetDirectoryName(executablePath);
        if (directory is null) return "Cannot determine the application folder.";

        try
        {
            var probe = Path.Combine(directory, $".update-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return $"The application folder is not writable: {directory}";
        }

        if (IsOtherInstanceRunning(executablePath))
            return OtherInstanceReason;

        return null;
    }

    /// <summary>Replaces the executable and launches the new one. Throws when the swap fails (the original is restored).</summary>
    public static Process Apply(string executablePath, string newExecutablePath, string? relaunchArguments)
    {
        var reason = CheckCanApply(executablePath);
        if (reason != null) throw new InvalidOperationException(reason);

        var backup = executablePath + BackupSuffix;
        if (File.Exists(backup)) File.Delete(backup);

        File.Move(executablePath, backup);
        try
        {
            File.Copy(newExecutablePath, executablePath, overwrite: true);
        }
        catch
        {
            // Put the original back so the app keeps working.
            if (File.Exists(executablePath)) File.Delete(executablePath);
            File.Move(backup, executablePath);
            throw;
        }

        return Launch(executablePath, relaunchArguments);
    }

    /// <summary>Starts the executable that takes over from this process, with <see cref="UpdatedArgument"/>.</summary>
    internal static Process Launch(string executablePath, string? relaunchArguments)
    {
        var arguments = string.IsNullOrWhiteSpace(relaunchArguments) ? UpdatedArgument : $"{UpdatedArgument} {relaunchArguments}";
        var start = new ProcessStartInfo(executablePath, arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
        };
        return Process.Start(start) ?? throw new InvalidOperationException($"{executablePath} could not be started.");
    }

    /// <summary>
    /// Deletes the <c>.old</c> backup left by a previous update and the <c>.broken</c> build left by a rollback.
    /// Safe to call at every start; retries while the old process exits.
    /// </summary>
    public static async Task CleanUpAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        await DeleteWhenReleasedAsync(executablePath + BackupSuffix, cancellationToken).ConfigureAwait(false);
        await DeleteWhenReleasedAsync(executablePath + BrokenSuffix, cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeleteWhenReleasedAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 10 && File.Exists(path); attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Synchronous variant of <see cref="CleanUpAsync"/> for callers without an async context.</summary>
    public static void CleanUp(string executablePath) => CleanUpAsync(executablePath).GetAwaiter().GetResult();

    /// <summary>True when the previous update left a backup that can be restored.</summary>
    public static bool HasBackup(string executablePath) => File.Exists(executablePath + BackupSuffix);

    /// <summary>True when a rollback left the failed build behind.</summary>
    internal static bool HasBroken(string executablePath) => File.Exists(executablePath + BrokenSuffix);

    /// <summary>
    /// Puts the previous executable back (used when a new build fails to start). The failed build is usually the
    /// process that calls this, so its file may have to stay as <c>.broken</c> until <see cref="CleanUpAsync"/>.
    /// </summary>
    public static void Rollback(string executablePath)
    {
        var backup = executablePath + BackupSuffix;
        if (!File.Exists(backup)) throw new FileNotFoundException("No previous version to restore.", backup);
        var broken = executablePath + BrokenSuffix;
        if (File.Exists(broken)) File.Delete(broken);
        File.Move(executablePath, broken);
        try
        {
            File.Move(backup, executablePath);
        }
        catch
        {
            // Never leave the folder without the executable.
            File.Move(broken, executablePath);
            throw;
        }

        try
        {
            File.Delete(broken);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Still running; CleanUpAsync of a later healthy start removes it.
        }
    }

    /// <summary>True when another process runs the very same executable file (the previous build during an update handover).</summary>
    public static bool IsOtherInstanceRunning(string executablePath)
    {
        try
        {
            var name = Path.GetFileNameWithoutExtension(executablePath);
            var me = Environment.ProcessId;
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id == me) continue;
                    try
                    {
                        var path = process.MainModule?.FileName;
                        if (path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch
                    {
                        // Access denied to another user's process: assume it is a different copy.
                    }
                }
            }
        }
        catch
        {
            // Enumeration failed; do not block the update on that.
        }
        return false;
    }
}
