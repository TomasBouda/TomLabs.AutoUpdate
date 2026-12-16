using TomLabs.AutoUpdate;

// The smallest app with a single-instance guard and the updater. RollbackTests starts it as a real process, because
// a rollback is about a running executable, its successor and the moment when both are alive. What happens is
// written to events.log next to the executable, one line per event: "<size of the executable> <event>".
//
// Arguments: --no-guard (any number of instances), --run=<seconds> (then end), --exit-code=<n>, --crash (throw
// instead of ending), --healthy-after=<seconds>.

var exe = Environment.ProcessPath!;
var folder = Path.GetDirectoryName(exe)!;
var build = new FileInfo(exe).Length; // the tests make two builds of one executable by padding it

int Option(string name, int fallback) =>
    args.FirstOrDefault(a => a.StartsWith($"--{name}=")) is { } value ? int.Parse(value[(name.Length + 3)..]) : fallback;

void Note(string text)
{
    for (var attempt = 0; attempt < 100; attempt++)
    {
        try
        {
            File.AppendAllText(Path.Combine(folder, "events.log"), $"{build} {text}{Environment.NewLine}");
            return;
        }
        catch (IOException)
        {
            Thread.Sleep(20); // the other build is writing
        }
    }
}

Note("started " + string.Join(' ', args));

using var instance = new Mutex(initiallyOwned: true, $@"Local\{Path.GetFileName(folder)}", out var first);
if (!first && !args.Contains("--no-guard") && !(args.Contains(UpdateApplier.UpdatedArgument) && WaitForTheOther(instance)))
{
    Note("gave way");
    return 0;
}

using var updater = Updater.Start(new UpdateOptions("TestApp", new ManifestSource(new Uri("https://example.invalid/latest.json")))
{
    Build = new AppBuildInfo(SemVersion.Parse("1.0.0"), null, exe),
    CheckOnStartup = false,
    CheckInterval = TimeSpan.Zero,
    DownloadDirectory = Path.Combine(folder, "updates"),
    RelaunchArguments = "--from-updater",
    HealthyAfter = TimeSpan.FromSeconds(Option("healthy-after", 1)),
    // What most apps do here only asks the app to close; during startup that does not stop it.
    ExitApplication = () => Note("asked to exit"),
    Log = Note,
});

Note("running");

if (args.Any(a => a.StartsWith("--run=")))
{
    Thread.Sleep(TimeSpan.FromSeconds(Option("run", 0)));
    if (args.Contains("--crash"))
        throw new InvalidOperationException("A crash the test asked for.");
    return Option("exit-code", 0);
}

// MarkHealthy is never called, so this covers the clean-up after HealthyAfter as well.
for (var attempt = 0; attempt < 100 && File.Exists(exe + UpdateApplier.BrokenSuffix); attempt++)
    Thread.Sleep(100);
Note("finished");
return 0;

static bool WaitForTheOther(Mutex instance)
{
    try
    {
        return instance.WaitOne(TimeSpan.FromSeconds(15));
    }
    catch (AbandonedMutexException)
    {
        return true;
    }
}
