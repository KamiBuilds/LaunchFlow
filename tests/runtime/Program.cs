using System.Reflection;
using System.Security.Cryptography;
using LaunchFlow.Models;
using LaunchFlow.Services;
using Microsoft.Playwright;

using var playwright = await Playwright.CreateAsync();
if (args.Contains("--engine-only")) { await EngineBehaviorTests.RunAsync(playwright, args); return; }
if (args.Contains("--workspace-only")) { await StagedLoginTests.WorkspaceRegressionAsync(playwright); return; }
if (args.Contains("--review-080-only")) { await Review080RegressionTests.RunAsync(playwright); return; }
if (!args.Contains("--auto-login-only") && !args.Contains("--staged-login-only") &&
    !args.Contains("--monitor-only") && !args.Contains("--document-bound-only") &&
    !args.Contains("--policy-only") && !args.Contains("--dispatch-only") &&
    !args.Contains("--profile-only"))
    await Review080RegressionTests.RunAsync(playwright);
if (args.Contains("--independent-stage-probes-only")) { await IndependentStageProbes.RunAsync(playwright); return; }
if (args.Contains("--review-probes-only")) { await ReviewLoginProbes.RunAsync(playwright); return; }
if (args.Contains("--auto-login-only")) { await AutomaticEntryTests.RunAsync(playwright); return; }
if (args.Contains("--staged-login-only")) { await StagedLoginTests.RunAsync(playwright); return; }
if (args.Contains("--reliable-stage-only")) { await ReliableStageLoginTests.RunAsync(playwright); return; }
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only") &&
    !args.Contains("--monitor-only") && !args.Contains("--policy-only") &&
    !args.Contains("--dispatch-only")) await IndependentStageProbes.RunAsync(playwright);
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only") &&
    !args.Contains("--monitor-only") && !args.Contains("--policy-only") &&
    !args.Contains("--dispatch-only")) await ReviewLoginProbes.RunAsync(playwright);
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only") &&
    !args.Contains("--monitor-only") && !args.Contains("--policy-only") &&
    !args.Contains("--dispatch-only")) await ReliableStageLoginTests.RunAsync(playwright);
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only") &&
    !args.Contains("--monitor-only") && !args.Contains("--policy-only") &&
    !args.Contains("--dispatch-only"))
    await AutomaticEntryTests.RunAsync(playwright);
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only") &&
    !args.Contains("--monitor-only") && !args.Contains("--policy-only") &&
    !args.Contains("--dispatch-only"))
    await StagedLoginTests.RunAsync(playwright);
if (args.Contains("--manual-confirmation-only")) { await ManualConfirmationRaceTests.RunAsync(playwright); return; }
if (args.Contains("--policy-dispatch-only")) { await PolicyDispatchTests.RunAsync(playwright, args); return; }
if (!args.Contains("--monitor-only") && !args.Contains("--document-bound-only") && !args.Contains("--profile-only") && !args.Contains("--dispatch-only"))
    await PolicyDispatchTests.RunAsync(playwright, args);
if (args.Contains("--monitor-only")) { await MonitorPlacementTests.RunAsync(playwright); return; }
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only") && !args.Contains("--policy-only") && !args.Contains("--dispatch-only")) await MonitorPlacementTests.RunAsync(playwright);
await EnginePolicyTests.RunAsync(playwright, args);
if (args.Contains("--policy-only")) return;
if (args.Contains("--dispatch-only")) { await DispatchedFillTests.RunAsync(playwright); return; }
await WorkflowExecutionTests.RunAsync(playwright, args);
await EngineBehaviorTests.RunAsync(playwright, args);
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only"))
    await ManualConfirmationRaceTests.RunAsync(playwright);
await EngineLifecycleTests.RunAsync(playwright, args);
if (!args.Contains("--document-bound-only") && !args.Contains("--profile-only")) await DispatchedFillTests.RunAsync(playwright);
if (args.Contains("--execution-only")) return;
await DocumentBoundCredentialTests.RunAsync(playwright, args);
if (args.Contains("--document-bound-only")) return;
await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
await using var context = await browser.NewContextAsync();
await context.RouteAsync("**/*", route => route.FulfillAsync(new()
{
    ContentType = "text/html",
    Body = route.Request.Url.StartsWith("https://login.test/", StringComparison.Ordinal)
        ? "<input id='user'><button id='next' onclick=\"location.href='https://other.test/password'\">Next</button>"
        : "<input id='password' type='password'>"
}));
var page = await context.NewPageAsync();
var workflow = new WebsiteWorkflow
{
    StartUrl = "https://login.test/",
    UsernameSelector = "#user",
    UsernameContinueSelector = "#next",
    PasswordSelector = "#password",
    SubmitSelector = "",
    LoginWaitSeconds = 5
};
var vault = new CredentialVault();
await using var engine = new AutomationEngine(vault);
if (!args.Contains("--profile-only"))
{
    var prompts = new List<string>();
    engine.ApproveLoginOriginAsync = (_, origin) => { prompts.Add(origin); return Task.FromResult(false); };
    await page.GotoAsync(workflow.StartUrl);
    var login = typeof(AutomationEngine).GetMethod("TryAutoLoginAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
    await (Task)login.Invoke(engine, new object?[] { workflow, page, CancellationToken.None, null, null })!;
    // New cross-origin IdP hosts may be offered for explicit approval, but
    // refusal must leave the password empty and the workflow unmapped.
    Assert(prompts.SequenceEqual(new[] { "https://other.test" }),
        "unmapped IdP requires explicit approval before a password can be filled");
    Assert(string.IsNullOrWhiteSpace(workflow.PasswordCredentialOrigin),
        "denied unmapped IdP cannot persist itself as a trusted password destination");
    Assert(await page.InputValueAsync("#password") == "", "unmapped redirect never receives the test password");

    prompts.Clear();
    workflow.PasswordCredentialOrigin = "https://other.test";
    await page.GotoAsync(workflow.StartUrl);
    await (Task)login.Invoke(engine, new object?[] { workflow, page, CancellationToken.None, null, null })!;
    Assert(prompts.SequenceEqual(new[] { "https://other.test" }), "mapped redirected password origin still requires explicit approval");
    Assert(await page.InputValueAsync("#password") == "", "denied mapped redirect never receives the test password");

    engine.ApproveLoginOriginAsync = (_, origin) => Task.FromResult(origin == "https://other.test");
    await page.GotoAsync(workflow.StartUrl);
    await (Task)login.Invoke(engine, new object?[] { workflow, page, CancellationToken.None, null, null })!;
    Assert(await page.InputValueAsync("#password") == vault.Credential.Password, "explicitly approved SSO origin still receives the login");
    await page.SetContentAsync("<h1>Signed in</h1><input type='password' hidden>");
    Assert(!(await LoginHealth.InspectAsync(page)).NeedsAttention, "hidden password fields do not stop an already completed login");
    await page.SetContentAsync("<input type='password'>");
    Assert((await LoginHealth.InspectAsync(page)).NeedsAttention, "visible password challenge still stops follow-up steps");
    var closed = await context.NewPageAsync();
    await closed.CloseAsync();
    Assert((await LoginHealth.InspectAsync(closed)).NeedsAttention, "failed login inspection does not report a successful sign-in");
}
var profileRoot = Path.Combine(Path.GetTempPath(), "launchflow-profile-test-" + Guid.NewGuid().ToString("N"));
try
{
    await using var owner = await playwright.Chromium.LaunchPersistentContextAsync(profileRoot, new() { Headless = true, Channel = "chromium" });
    var locks = Directory.GetFileSystemEntries(profileRoot).Where(p => Path.GetFileName(p).StartsWith("Singleton", StringComparison.Ordinal)).ToArray();
    if (OperatingSystem.IsLinux() && locks.Length == 0) throw new Exception("HARNESS: full Chromium must create Singleton coordination files");
    var recover = typeof(AutomationEngine).GetMethod("LaunchContextWithRecoveryAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
    bool rejected = false;
    try
    {
        var attempt = (Task<IBrowserContext>)recover.Invoke(engine, new object[] {
            playwright.Chromium, workflow, profileRoot, new BrowserTypeLaunchPersistentContextOptions { Headless = true, Channel = "chromium", Timeout = 3000 }, CancellationToken.None })!;
        await using var unexpectedSecondOwner = await attempt;
    }
    catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException) { rejected = true; }
    Assert(rejected, "busy browser profiles are rejected instead of removing their live coordination locks");
    Assert(locks.All(p => Directory.GetFileSystemEntries(profileRoot).Contains(p)), "original browser retains every profile lock file");
}
finally
{
    if (Directory.Exists(profileRoot)) Directory.Delete(profileRoot, true);
    if (Directory.Exists(profileRoot + "-recovery")) Directory.Delete(profileRoot + "-recovery", true);
}
var parse = typeof(KeePassXcService).GetMethod("ParseShowOutput", BindingFlags.NonPublic | BindingFlags.Static)!;
var spacedCredential = (SiteCredential)parse.Invoke(null, new object[] { " user \r\n  test-secret  \r\n" })!;
Assert(spacedCredential == new SiteCredential(" user ", "  test-secret  "), "KeePass attribute parsing preserves exact username and password whitespace");
Assert((SiteCredential)parse.Invoke(null, new object[] { "\nPassword: literal\n" })! == new SiteCredential("", "Password: literal"),
    "empty KeePass usernames and label-like password text remain literal");
if (!OperatingSystem.IsWindows())
{
    var cliRoot = Path.Combine(Path.GetTempPath(), "launchflow-cli-test-" + Guid.NewGuid().ToString("N"));
    var oldPath = Environment.GetEnvironmentVariable("PATH");
    Directory.CreateDirectory(cliRoot);
    try
    {
        var cli = Path.Combine(cliRoot, "keepassxc-cli");
        File.WriteAllText(cli, "#!/bin/sh\nfor last do :; done\nprintf '%s\\n' \"$last\" 'test-password'\n");
        File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var db = Path.Combine(cliRoot, "fixture.kdbx");
        File.WriteAllText(db, "test fixture, not a real database");
        Environment.SetEnvironmentVariable("PATH", cliRoot + Path.PathSeparator + oldPath);
        var entry = "group/entry\"with trailing\\";
        var result = KeePassXcService.ReadEntry(db, entry);
        Assert(result.Username == entry, "KeePass child process receives the exact quoted/trailing-backslash entry argument");
        File.WriteAllText(cli, "#!/bin/sh\nprintf 'test-secret-from-cli' >&2\nexit 1\n");
        try
        {
            KeePassXcService.ReadEntry(db, "entry");
            throw new Exception("FAIL unsuccessful KeePass CLI must fail");
        }
        catch (InvalidOperationException ex)
        {
            Assert(!ex.Message.Contains("test-secret-from-cli"), "KeePass failure messages never echo raw child output");
        }
        File.WriteAllText(cli, "#!/bin/sh\ni=0\nwhile [ \"$i\" -lt 8192 ]; do printf 'diagnostic-padding-for-pipe-capacity-test\\n' >&2; i=$((i+1)); done\nprintf '%s\\n' 'test-user' 'test-password'\n");
        var noisy = KeePassXcService.ReadEntry(db, "entry");
        Assert(noisy.Username == "test-user", "KeePass drains stderr while waiting instead of deadlocking on a full pipe");
    }
    finally
    {
        Environment.SetEnvironmentVariable("PATH", oldPath);
        Directory.Delete(cliRoot, true);
    }
}
if (OperatingSystem.IsLinux())
{
    var xdg = Path.Combine(Path.GetTempPath(), "launchflow-restore-guard-" + Guid.NewGuid().ToString("N"));
    var oldXdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
    var oldData = VaultDatabase.Current.DataDirectory;
    Directory.CreateDirectory(xdg);
    try
    {
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", xdg);
        if (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) != xdg)
            throw new Exception("HARNESS: application data must be inside the owned fixture");
        VaultDatabase.Current.DataDirectory = Path.Combine(xdg, "LaunchFlow");
        Directory.CreateDirectory(ProfileVaultService.SealedRoot);
        var blockedWorkflow = new WebsiteWorkflow { Browser = "Chromium" };
        File.WriteAllText(Path.Combine(ProfileVaultService.SealedRoot, blockedWorkflow.Id.ToString("N") + ".profile.aes"), "unrestored fixture");
        var playwrightField = typeof(AutomationEngine).GetField("_playwright", BindingFlags.NonPublic | BindingFlags.Instance)!;
        playwrightField.SetValue(engine, playwright);
        var getPage = typeof(AutomationEngine).GetMethod("GetOrCreatePageAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var rejected = false;
        try { await (Task<IPage>)getPage.Invoke(engine, new object[] { blockedWorkflow, CancellationToken.None })!; }
        catch (InvalidOperationException ex) { rejected = ex.Message.Contains("restor", StringComparison.OrdinalIgnoreCase); }
        catch (CryptographicException) { rejected = true; /* counterfeit ciphertext fails closed */ }
        catch (PlaywrightException) { }
        finally { playwrightField.SetValue(engine, null); }
        Assert(rejected, "an unrestored sealed profile blocks browser creation instead of starting a replacement session");
        Assert(!Directory.Exists(Path.Combine(ProfileVaultService.ProfilesRoot, blockedWorkflow.Id.ToString("N"))), "failed restore never creates a replacement plaintext profile");
        Assert(File.Exists(Path.Combine(ProfileVaultService.SealedRoot, blockedWorkflow.Id.ToString("N") + ".profile.aes")),
            "failed restore preserves the counterfeit sealed snapshot on disk");

        var placeholderWorkflow = new WebsiteWorkflow { Browser = "Chromium" };
        var placeholder = Path.Combine(ProfileVaultService.ProfilesRoot, placeholderWorkflow.Id.ToString("N"));
        Directory.CreateDirectory(placeholder);
        var placeholderArchive = Path.Combine(ProfileVaultService.SealedRoot,
            placeholderWorkflow.Id.ToString("N") + ".profile.aes");
        File.WriteAllText(placeholderArchive, "synthetic ciphertext - preserve");
        playwrightField.SetValue(engine, playwright);
        var rejectedPlaceholder = false;
        try { await (Task<IPage>)getPage.Invoke(engine,
            new object[] { placeholderWorkflow, CancellationToken.None })!; }
        catch (InvalidOperationException ex)
        {
            rejectedPlaceholder = ex.Message.Contains("restor", StringComparison.OrdinalIgnoreCase);
        }
        catch (CryptographicException)
        {
            rejectedPlaceholder = true;
        }
        finally { playwrightField.SetValue(engine, null); }
        Assert(rejectedPlaceholder && !Directory.EnumerateFileSystemEntries(placeholder).Any() &&
               File.ReadAllText(placeholderArchive) == "synthetic ciphertext - preserve",
            "empty browser profile placeholder cannot overwrite a retained encrypted snapshot");
    }
    finally
    {
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", oldXdg);
        VaultDatabase.Current.DataDirectory = oldData;
        Directory.Delete(xdg, true);
    }
}
Console.WriteLine("Runtime regression tests passed.");

static void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
}
