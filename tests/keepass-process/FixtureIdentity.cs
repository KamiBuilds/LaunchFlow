using System.Diagnostics;
using System.Text.Json;

// Public fixture provenance only. No credential data enters these records.
// Linux StartTime is derived from wall-clock/boot-time observations; native /proc start ticks
// are the exact creation discriminator there. UTC ticks remain cached public provenance.
internal sealed class FixtureIdentityMismatchException : InvalidOperationException
{
    public FixtureIdentityMismatchException() : base("owned fixture identity mismatch") { }
}

internal sealed record FixtureIdentity(int Pid, long StartUtcTicks, long NativeCreationTicks,
    string Executable, string Root, string Token, string Role, int CasePid, long CaseStartUtcTicks)
{
    public static string PathFor(string root, string role) => Path.Combine(root, role + ".identity.json");
    public static FixtureIdentity Read(string root, string role) =>
        JsonSerializer.Deserialize<FixtureIdentity>(File.ReadAllText(PathFor(root, role)))
        ?? throw new InvalidOperationException("missing public identity");

    public static FixtureIdentity Capture(Process process, string root, string token, string role,
        int casePid, long caseStartUtcTicks) => new(process.Id, process.StartTime.ToUniversalTime().Ticks,
        NativeTicks(process), process.MainModule?.FileName ?? throw new InvalidOperationException("missing executable"),
        root, token, role, casePid, caseStartUtcTicks);

    public void Write()
    {
        var path = PathFor(Root, Role);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path);
    }

    public static long NativeTicks(Process process)
    {
        if (!OperatingSystem.IsLinux()) return process.StartTime.ToUniversalTime().Ticks;
        var stat = File.ReadAllText("/proc/" + process.Id + "/stat");
        return long.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[19], System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Validate(Process process, string root, string token, string role,
        FixtureIdentity owner, string executable)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Root != root || Token != token || Role != role || CasePid != owner.Pid ||
            CaseStartUtcTicks != owner.StartUtcTicks || Pid != process.Id ||
            (!OperatingSystem.IsLinux() && StartUtcTicks != process.StartTime.ToUniversalTime().Ticks) || NativeCreationTicks != NativeTicks(process) ||
            !string.Equals(Executable, executable, comparison) ||
            !string.Equals(process.MainModule?.FileName, executable, comparison))
            throw new FixtureIdentityMismatchException();
    }

    public static bool IsRunning(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var text = File.ReadAllText("/proc/" + pid + "/stat");
                return text[(text.LastIndexOf(')') + 2)..].Split(' ')[0] != "Z";
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public static async Task WaitForFile(string path)
    {
        var watch = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new InvalidOperationException("public readiness timeout");
            await Task.Delay(5);
        }
    }
}
