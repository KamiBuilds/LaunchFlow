using System.Diagnostics;

// Synthetic CLI-shaped failure-path fixture. Never opens a KDBX.
var root = Environment.GetEnvironmentVariable("LF_PIPE_ROOT") ?? throw new InvalidOperationException();
var mode = Environment.GetEnvironmentVariable("LF_PIPE_MODE") ?? throw new InvalidOperationException();
var token = Environment.GetEnvironmentVariable("LF_PIPE_TOKEN") ?? throw new InvalidOperationException();
var owner = FixtureIdentity.Read(root, "case");
var descendantRole = args.Length == 2 && args[0] == "--owned-descendant" ? args[1] : null;
var role = descendantRole ?? "cli";
if (role is not ("cli" or "descendant" or "descendant2")) return 24;
using var self = Process.GetCurrentProcess();
FixtureIdentity.Capture(self, root, token, role, owner.Pid, owner.StartUtcTicks).Write();
File.WriteAllText(Path.Combine(root, role + ".pid"), Environment.ProcessId.ToString());
// Supervisor retains the live process and validates exact public provenance before release.
await FixtureIdentity.WaitForFile(Path.Combine(root, role + ".release"));
if (descendantRole is not null)
{
    await Task.Delay(TimeSpan.FromMinutes(2));
    return 0;
}
var listing = args.FirstOrDefault() == "ls";
var noPassword = mode == "no-password";
var key = mode == "key-file";
var entry = mode == "missing" ? "Missing" : "Group/MiXeD  Entry ";
var expected = listing ? new List<string> { "ls", "-R", "-f" }
    : new List<string> { "show", "-s", "-a", "UserName", "-a", "Password" };
if (noPassword) expected.Add("--no-password");
if (key) expected.AddRange(new[] { "-k", Path.Combine(root, "public key.keyx") });
if (!listing) expected.Add("--");
expected.Add(Path.Combine(root, "public fixture.kdbx"));
if (!listing) expected.Add(entry);
if (!args.SequenceEqual(expected, StringComparer.Ordinal)) return 21;
if (mode == "blocked" || Environment.GetEnvironmentVariable("LF_PIPE_RESIDUAL") == "1")
{
    foreach (var childRole in Environment.GetEnvironmentVariable("LF_PIPE_RESIDUAL") == "1"
        ? new[] { "descendant", "descendant2" } : new[] { "descendant" })
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add("--owned-descendant"); start.ArgumentList.Add(childRole);
        if (mode != "blocked")
        {
            start.RedirectStandardInput = true; start.RedirectStandardOutput = true; start.RedirectStandardError = true;
        }
        using var descendant = Process.Start(start)!;
        await FixtureIdentity.WaitForFile(Path.Combine(root, childRole + ".release"));
    }
    File.WriteAllText(Path.Combine(root, "ready"), "blocked-stdin-or-injected-residual");
    if (mode == "blocked")
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        return 0;
    }
}
// Deliberately fill BOTH pipes before reading stdin. The service must drain first.
if (mode == "pressure")
{
    await Console.Error.WriteAsync(new string('e', 256 * 1024));
    if (listing) await Console.Out.WriteAsync(string.Concat(Enumerable.Repeat("Folder/\n", 32768)));
}
var master = await Console.In.ReadLineAsync();
if (noPassword && master is not null) return 22;
if (!noPassword && master is null) return 23;
if (mode is "wrong-master" or "missing")
{
    // This marker is after argument/input validation and binds the deliberate refusal branch.
    File.WriteAllText(Path.Combine(root, "refusal.branch"), mode + "/" + (listing ? "list" : "read") + "/exit-7");
    // Error content is intentionally sensitive; product exceptions must redact it.
    await Console.Error.WriteAsync(master);
    return 7;
}
if (mode == "large")
    await Console.Out.WriteAsync(string.Join("\n", Enumerable.Range(1, 1200).Select(i => "Group/" + i)));
else if (listing)
    await Console.Out.WriteAsync("Enter password:\r\nGroup/\r\nGroup/MiXeD  Entry \r\nGroup/mixed  entry \nGroup/MiXeD  Entry \n");
else if (mode == "multiline")
    await Console.Out.WriteAsync("user\nfirst\nsecond\n");
else
    await Console.Out.WriteAsync((mode == "empty-user" ? "" : "  User  Name ") + "\r\n " + (master ?? "") + "  \r\n");
return 0;
