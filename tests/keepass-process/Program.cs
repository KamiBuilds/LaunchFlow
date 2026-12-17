using System.Diagnostics;
using System.Security.Cryptography;
using LaunchFlow.Models;
using LaunchFlow.Services;

// Only supervised case children receive the private fixture PATH.
if (args.FirstOrDefault() == "--case")
{
    var mode = args[1];
    var operation = args[2];
    var root = Environment.GetEnvironmentVariable("LF_PIPE_ROOT")!;
    File.WriteAllText(Path.Combine(root, "case.ready"), "awaiting-parent-identity");
    await FixtureIdentity.WaitForFile(Path.Combine(root, "case.release"));
    var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    if (mode == "blocked") secret = string.Concat(Enumerable.Repeat(secret, 65536));
    var watch = Stopwatch.StartNew();
    IReadOnlyList<string>? entries = null;
    SiteCredential? credential = null;
    Exception? failure = null;
    // This catch encloses ONLY the service operation, never assertions or verdicts.
    try
    {
        if (operation == "list")
            entries = await KeePassXcService.ListEntriesAsync(Path.Combine(root, "public fixture.kdbx"),
                mode == "key-file" ? Path.Combine(root, "public key.keyx") : null,
                mode == "no-password" ? "" : secret);
        else
            credential = KeePassXcService.ReadEntry(Path.Combine(root, "public fixture.kdbx"),
                mode == "missing" ? "Missing" : "Group/MiXeD  Entry ",
                mode == "key-file" ? Path.Combine(root, "public key.keyx") : null,
                mode == "no-password" ? null : secret);
    }
    catch (Exception ex) { failure = ex; }
    // Explicit oracle fault controls, separate from the 16 product-process cases.
    var injection = Environment.GetEnvironmentVariable("LF_PIPE_ORACLE");
    if (injection == "success") failure = null;
    if (injection == "unrelated") failure = new InvalidOperationException("unrelated synthetic parser failure");
    try
    {
        if (mode == "blocked")
        {
            Require(failure is TimeoutException, "expected timeout");
            Require(watch.Elapsed >= TimeSpan.FromSeconds(29) && watch.Elapsed < TimeSpan.FromSeconds(36), "default thirty-second deadline");
            Console.WriteLine("PASS blocked/" + operation + " default deadline");
        }
        else if (mode is "wrong-master" or "missing" or "multiline")
        {
            Require(failure is InvalidOperationException, "expected refusal");
            var expectedMessage = mode == "multiline" ? "KeePass returned an unsupported multiline credential."
                : operation == "list" ? "KeePassXC couldn't unlock the database. Check your master password and key file."
                : "KeePassXC could not read the entry. Check the database, entry name, master password and key file.";
            Require(failure!.Message == expectedMessage, "exact refusal message");
            Require(!failure.ToString().Contains(secret, StringComparison.Ordinal), "redacted failure");
            if (mode != "multiline")
                Require(File.ReadAllText(Path.Combine(root, "refusal.branch")) == mode + "/" + operation + "/exit-7", "intended fixture refusal branch");
            Console.WriteLine("PASS " + mode + "/" + operation + " refusal");
        }
        else
        {
            Require(failure is null, "unexpected operation failure");
            if (mode == "large") Require(entries?.Count == 1200 && entries.Last() == "Group/1200", "large listing");
            else if (operation == "list")
                Require(entries is not null && entries.SequenceEqual(new[] { "Group/MiXeD  Entry ", "Group/mixed  entry " }, StringComparer.Ordinal), "exact listing identity");
            else
                Require(credential is not null && credential.Username == (mode == "empty-user" ? "" : "  User  Name ") &&
                    credential.Password == " " + (mode == "no-password" ? "" : secret) + "  ", "exact credentials");
            Console.WriteLine("PASS " + mode + "/" + operation);
        }
        return 0;
    }
    catch
    {
        // Never expose arbitrary operation errors from the secret-bearing child.
        Console.WriteLine("FAIL " + mode + "/" + operation + " fixed assertion or operation failure");
        return 1;
    }
}

var group = args.FirstOrDefault() ?? "all";
var cases = new List<(string Mode, string Operation, string Control)>();
if (group is "all" or "healthy")
{
    cases.Add(("large", "list", ""));
    foreach (var mode in new[] { "healthy", "no-password", "key-file", "wrong-master" })
        foreach (var operation in new[] { "list", "read" }) cases.Add((mode, operation, ""));
    foreach (var mode in new[] { "empty-user", "missing", "multiline" }) cases.Add((mode, "read", ""));
}
if (group is "all" or "blocked")
    foreach (var operation in new[] { "list", "read" }) cases.Add(("blocked", operation, ""));
if (group is "all" or "pressure")
    foreach (var operation in new[] { "list", "read" }) cases.Add(("pressure", operation, ""));
if (group == "oracle-controls")
    foreach (var injection in new[] { "success", "unrelated" })
        foreach (var operation in new[] { "list", "read" }) cases.Add(("wrong-master", operation, injection));
if (group == "cleanup-controls")
    foreach (var control in new[] { "residual", "wrong-identity", "disappearance", "continue-after-refusal" })
        cases.Add(("healthy", "list", control));
Require(cases.Count > 0, "known group");
var failures = 0;
foreach (var test in cases)
{
    var root = Path.Combine(Path.GetTempPath(), "lf-kp-" + Guid.NewGuid().ToString("N")[..10]);
    var token = Guid.NewGuid().ToString("N");
    Directory.CreateDirectory(root);
    File.WriteAllText(Path.Combine(root, "public fixture.kdbx"), "synthetic placeholder, not a KDBX");
    File.WriteAllText(Path.Combine(root, "public key.keyx"), "synthetic public placeholder");
    File.SetAttributes(Path.Combine(root, "public fixture.kdbx"), FileAttributes.ReadOnly);
    File.SetAttributes(Path.Combine(root, "public key.keyx"), FileAttributes.ReadOnly);
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(Program).Assembly.Location);
    foreach (var argument in new[] { "--case", test.Mode, test.Operation }) start.ArgumentList.Add(argument);
    start.Environment["PATH"] = Path.Combine(AppContext.BaseDirectory, "fixture") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
    start.Environment["LF_PIPE_ROOT"] = root;
    start.Environment["LF_PIPE_MODE"] = test.Mode;
    start.Environment["LF_PIPE_TOKEN"] = token;
    start.Environment.Remove("LF_PIPE_RESIDUAL"); start.Environment.Remove("LF_PIPE_ORACLE");
    if (group == "oracle-controls") start.Environment["LF_PIPE_ORACLE"] = test.Control;
    if (group == "cleanup-controls") start.Environment["LF_PIPE_RESIDUAL"] = "1";
    using var child = Process.Start(start)!;
    var output = child.StandardOutput.ReadToEndAsync();
    var error = child.StandardError.ReadToEndAsync();
    // The child cannot run its service operation or exit until this handshake completes.
    await FixtureIdentity.WaitForFile(Path.Combine(root, "case.ready"));
    var owner = FixtureIdentity.Capture(child, root, token, "case", child.Id, child.StartTime.ToUniversalTime().Ticks);
    owner.Write();
    var fixturePath = Path.Combine(AppContext.BaseDirectory, "fixture", OperatingSystem.IsWindows() ? "keepassxc-cli.exe" : "keepassxc-cli");
    var retained = new Dictionary<string, (FixtureIdentity Identity, Process Process)>();
    var rejectedRoles = new HashSet<string>();
    var monitorErrors = 0;
    using var monitoring = new CancellationTokenSource();
    var monitor = Monitor();
    File.WriteAllText(Path.Combine(root, "case.release"), "identity-captured-while-alive");
    var outerExpired = false;
    var caseFailures = 0;
    var residuals = 0;
    var killed = 0;
    var cleanupErrors = 0;
    var refused = 0;
    try
    {
        using var outer = new CancellationTokenSource(TimeSpan.FromSeconds(38));
        await child.WaitForExitAsync(outer.Token);
    }
    catch (OperationCanceledException)
    {
        outerExpired = true; caseFailures++;
        Console.WriteLine("FAIL " + test.Mode + "/" + test.Operation + " exceeded owned outer deadline");
    }
    finally
    {
        // Retained Process.Start handle; cached creation identity, never lazy post-exit StartTime.
        try
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); }
        }
        catch { caseFailures++; Console.WriteLine("FAIL retained case cleanup"); }
        finally
        {
            monitoring.Cancel(); await monitor;
            foreach (var target in retained.Values)
                if (FixtureIdentity.IsRunning(target.Identity.Pid)) residuals++;
            if (residuals > 0 && !outerExpired)
            {
                caseFailures++;
                Console.WriteLine("FAIL " + test.Mode + "/" + test.Operation + " owned fixture still running after service return");
            }
            // Negative identity and disappearance controls use actual live fixture processes.
            if (group == "cleanup-controls")
            {
                try
                {
                var target = retained["descendant"];
                if (test.Control == "wrong-identity")
                {
                    var original = target.Identity;
                    foreach (var changed in new[] { original with { Pid = original.Pid + 1 }, original with { StartUtcTicks = original.StartUtcTicks + 1 },
                        original with { NativeCreationTicks = original.NativeCreationTicks + 1 }, original with { Executable = original.Executable + ".wrong" },
                        original with { Root = root + ".wrong" }, original with { Token = token + ".wrong" }, original with { CasePid = owner.Pid + 1 } })
                    {
                        try { StopTarget(changed, target.Process); caseFailures++; }
                        catch (InvalidOperationException) { refused++; }
                    }
                    Require(killed == 0 && refused == 7 && FixtureIdentity.IsRunning(original.Pid), "wrong identities zero kills");
                    Console.WriteLine("CONTROL wrong identities refused=7 kills=0 target-still-running");
                }
                if (test.Control == "disappearance")
                {
                    StopTarget(target.Identity, target.Process);
                    // A second cleanup call observes verified disappearance, not an identity waiver.
                    StopTarget(target.Identity, target.Process);
                    Console.WriteLine("CONTROL verified disappearance continued");
                }
                }
                catch { caseFailures++; Console.WriteLine("FAIL fixed cleanup control assertion"); }
            }
            // One target's refusal must not prevent cleanup of any remaining owned targets.
            foreach (var pair in retained)
            {
                try
                {
                    var current = FixtureIdentity.Read(root, pair.Key);
                    if (test.Control == "continue-after-refusal" && pair.Key == "descendant")
                        current = current with { Token = token + ".wrong" };
                    StopTarget(current, pair.Value.Process);
                }
                catch { cleanupErrors++; Console.WriteLine("FAIL fixed target cleanup refusal"); }
            }
            if (test.Control == "continue-after-refusal")
            {
                try
                {
                    Require(cleanupErrors == 1 && !FixtureIdentity.IsRunning(retained["descendant2"].Identity.Pid) &&
                        FixtureIdentity.IsRunning(retained["descendant"].Identity.Pid), "cleanup continued after identity refusal");
                    Console.WriteLine("CONTROL later target cleaned despite earlier refusal");
                }
                catch { caseFailures++; Console.WriteLine("FAIL fixed continuation assertion"); }
                finally
                {
                    // Independently valid record cleans the deliberately refused target even if the control failed.
                    try { StopTarget(FixtureIdentity.Read(root, "descendant"), retained["descendant"].Process); }
                    catch { cleanupErrors++; Console.WriteLine("FAIL fixed final control cleanup"); }
                }
            }
            foreach (var target in retained.Values)
            {
                if (FixtureIdentity.IsRunning(target.Identity.Pid)) caseFailures++;
                target.Process.Dispose();
            }
            if (!File.Exists(Path.Combine(root, "cli.pid"))) caseFailures++;
            if (test.Mode == "blocked" && (!File.Exists(Path.Combine(root, "ready")) || !File.Exists(Path.Combine(root, "descendant.pid")))) caseFailures++;
            caseFailures += monitorErrors + cleanupErrors;
        }
    }
    var safeOutput = await output;
    _ = await error;
    Console.Write(safeOutput);
    if (!outerExpired && child.ExitCode != 0) caseFailures++;
    var live = retained.Values.Count(x => FixtureIdentity.IsRunning(x.Identity.Pid));
    Console.WriteLine($"CLEANUP control={test.Control} residuals={residuals} kills={killed} live={live} errors={cleanupErrors} caseStartCached=true");
    if (group == "oracle-controls")
    {
        var accepted = child.ExitCode == 1 && safeOutput.StartsWith("FAIL ", StringComparison.Ordinal) && caseFailures == 1 && live == 0;
        Console.WriteLine("CONTROL oracle/" + test.Control + "/" + test.Operation + (accepted ? " rejected as required" : " FAILED"));
        if (!accepted) failures++;
    }
    else if (group == "cleanup-controls")
    {
        // A residual is still a case FAILURE. This group only verifies harness fallback behavior.
        var expectedFailures = test.Control == "continue-after-refusal" ? 2 : 1;
        var accepted = residuals == 2 && live == 0 && child.ExitCode == 0 && caseFailures == expectedFailures && killed == 2;
        Console.WriteLine("CONTROL cleanup/" + test.Control + (accepted ? " expected case failure retained; cleanup verified" : " FAILED"));
        if (!accepted) failures++;
    }
    else if (caseFailures != 0) failures++;
    if (live == 0)
    {
        foreach (var path in new[] { "public fixture.kdbx", "public key.keyx" }) File.SetAttributes(Path.Combine(root, path), FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }

    void StopTarget(FixtureIdentity identity, Process process)
    {
        if (!FixtureIdentity.IsRunning(process.Id)) return;
        try
        {
            if (!retained.TryGetValue(identity.Role, out var original) || identity != original.Identity)
                throw new FixtureIdentityMismatchException();
            // Mismatches throw before any kill. No process-name search and no broad PID-tree kill.
            identity.Validate(process, root, token, identity.Role, owner, fixturePath);
            process.Kill(); killed++; process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is not FixtureIdentityMismatchException &&
            ex is InvalidOperationException or ArgumentException or IOException or System.ComponentModel.Win32Exception &&
            !FixtureIdentity.IsRunning(process.Id)) { }
        Require(!FixtureIdentity.IsRunning(identity.Pid), "owned process cleanup");
    }

    async Task Monitor()
    {
        while (!monitoring.IsCancellationRequested)
        {
            foreach (var role in new[] { "cli", "descendant", "descendant2" })
            {
                if (retained.ContainsKey(role) || rejectedRoles.Contains(role) || !File.Exists(FixtureIdentity.PathFor(root, role))) continue;
                Process? process = null;
                try
                {
                    var identity = FixtureIdentity.Read(root, role);
                    process = Process.GetProcessById(identity.Pid);
                    identity.Validate(process, root, token, role, owner, fixturePath);
                    retained.Add(role, (identity, process)); process = null;
                    File.WriteAllText(Path.Combine(root, role + ".release"), "identity-validated-and-process-retained");
                }
                catch { rejectedRoles.Add(role); monitorErrors++; Console.WriteLine("FAIL fixed readiness identity inspection"); }
                finally { process?.Dispose(); }
            }
            await Task.Delay(5);
        }
    }
}
Console.WriteLine($"RESULT {(group.EndsWith("controls", StringComparison.Ordinal) ? "controls" : "cases")}={cases.Count} failures={failures}; synthetic OS-process evidence only");
return failures == 0 ? 0 : 1;

static void Require(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
}
