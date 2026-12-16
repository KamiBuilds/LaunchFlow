using LaunchFlow.Services;

internal static class DeletionVerificationTests
{
    public static void Run()
    {
        using (var fixture = new SchedulerFixture(deleteExit: 0, after: "unknown"))
        {
            var error = Capture(() => TaskSchedulerService.Apply(enabled: false));
            Check(fixture.Commands.SequenceEqual(new[] { "query-before", "delete", "query-after", "list-after" }),
                "successful delete reaches both unavailable verification queries");
            Check(error is InvalidOperationException &&
                  error.Message == "Could not verify removal of the Windows Scheduled Task for LaunchFlow.",
                "successful delete must refuse unverifiable scheduled-task removal");
        }

        foreach (var deleteExit in new[] { 0, 5 })
        {
            foreach (var after in new[] { "absent", "present", "unknown" })
            {
                using var fixture = new SchedulerFixture(deleteExit, after);
                var error = Capture(() => TaskSchedulerService.Apply(enabled: false));
                var expectedError = after switch
                {
                    "absent" => null,
                    "unknown" => "Could not verify removal of the Windows Scheduled Task for LaunchFlow.",
                    _ when deleteExit == 0 => "Windows Scheduled Task delete reported success but the task is still present.",
                    _ => "Could not update the Windows Scheduled Task for LaunchFlow. Exit code 5."
                };
                Check(expectedError is null ? error is null : error is InvalidOperationException && error.Message == expectedError,
                    $"delete exit {deleteExit} and {after} verification preserve the exact outcome");
                var expectedCommands = after == "present"
                    ? new[] { "query-before", "delete", "query-after" }
                    : new[] { "query-before", "delete", "query-after", "list-after" };
                Check(fixture.Commands.SequenceEqual(expectedCommands),
                    $"delete exit {deleteExit} and {after} verification use only the intended queries");
            }
        }

        foreach (var after in new[] { "absent", "unknown" })
        {
            using var fixture = new SchedulerFixture(deleteExit: 0, after);
            var error = Capture(() => TaskSchedulerService.Apply(enabled: true));
            Check(after == "absent" ? error is null : error is InvalidOperationException &&
                  error.Message == "Could not verify removal of the Windows Scheduled Task for LaunchFlow.",
                $"enable after {after} removal reports the verified outcome");
            Check(fixture.Commands.SequenceEqual(after == "absent"
                    ? new[] { "query-before", "delete", "query-after", "list-after", "create" }
                    : new[] { "query-before", "delete", "query-after", "list-after" }),
                $"enable after {after} removal creates a replacement only after confirmed absence");
        }

        using (var fixture = new SchedulerFixture(deleteExit: 0, after: "unknown"))
        {
            var runKeyCalls = new List<bool>();
            var registration = new StartupRegistrationService(TaskSchedulerService.Apply, runKeyCalls.Add);
            var error = Capture(() => registration.Apply(startWithWindows: true, preferTaskScheduler: false));
            Check(runKeyCalls.SequenceEqual(new[] { true }),
                "Run-key preference still applies its requested setting when task cleanup is unverifiable");
            Check(error is InvalidOperationException &&
                  error.Message.StartsWith("The Run-key startup setting was applied, but the LaunchFlow Scheduled Task could not be cleared. ", StringComparison.Ordinal) &&
                  error.InnerException is InvalidOperationException &&
                  error.InnerException.Message == "Could not verify removal of the Windows Scheduled Task for LaunchFlow.",
                "Run-key preference surfaces unverifiable scheduled-task cleanup rather than silent success");
            Check(fixture.Commands.SequenceEqual(new[] { "query-before", "delete", "query-after", "list-after" }),
                "Run-key preference does not create a replacement scheduled task");
        }
    }

    private static Exception? Capture(Action action)
    {
        try { action(); return null; }
        catch (Exception error) { return error; }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }

    private sealed class SchedulerFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "launchflow-scheduler-delete-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousPath = Environment.GetEnvironmentVariable("PATH") ?? "";

        public SchedulerFixture(int deleteExit, string after)
        {
            if (!OperatingSystem.IsLinux()) throw new InvalidOperationException("Synthetic scheduler fixture requires Linux.");
            if (after is not ("absent" or "present" or "unknown")) throw new ArgumentOutOfRangeException(nameof(after));
            Directory.CreateDirectory(_root);
            var script = Path.Combine(_root, "schtasks.exe");
            File.WriteAllText(script, $$"""
                #!/bin/sh
                root="${0%/*}"
                case "$1|$2" in
                  '/Query|/TN')
                    if [ ! -e "$root/deleted" ]; then
                      printf 'query-before\n' >> "$root/commands"
                      exit 0
                    fi
                    printf 'query-after\n' >> "$root/commands"
                    if [ '{{after}}' = 'present' ]; then exit 0; fi
                    exit 1 ;;
                  '/Query|/FO')
                    printf 'list-after\n' >> "$root/commands"
                    if [ '{{after}}' = 'unknown' ]; then exit 2; fi
                    exit 0 ;;
                  '/Delete|/TN')
                    printf 'delete\n' >> "$root/commands"
                    : > "$root/deleted"
                    exit {{deleteExit}} ;;
                  '/Create|/TN')
                    printf 'create\n' >> "$root/commands"
                    exit 0 ;;
                  *) exit 91 ;;
                esac
                """ + "\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", _root + Path.PathSeparator + _previousPath);
        }

        public string[] Commands => File.ReadAllLines(Path.Combine(_root, "commands"));

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("PATH", _previousPath);
            Directory.Delete(_root, recursive: true);
        }
    }
}
