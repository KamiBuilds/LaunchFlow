using System.IO;
using LaunchFlow.Models;
using Microsoft.Playwright;

namespace LaunchFlow.Services;

public sealed partial class AutomationEngine
{
    private async Task<IPage> GetOrCreatePageAsync(WebsiteWorkflow workflow, CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_gate) CheckSessionAdmission();
            await EnsurePlaywrightAsync().ConfigureAwait(false);
            return await GetOrCreatePageCoreAsync(workflow, ct).ConfigureAwait(false);
        }
        finally { _sessionGate.Release(); }
    }

    private async Task<IPage> GetOrCreatePageCoreAsync(WebsiteWorkflow workflow, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireAutomationUrl(workflow.StartUrl);
#if !PORTABLE_DESKTOP
        // The encrypted snapshot is keyed by workflow ID. Keep the existing
        // on-disk profile; Chromium and Firefox cannot safely share its format.
        var profileDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LaunchFlow", "profiles-v2", workflow.Id.ToString("N"));
        EnsureBrowserProfileCompatibility(profileDir, workflow.Browser);
#endif
        if (_sessions.TryGetValue(workflow.Id, out var existing))
        {
            // A workflow ID identifies its profile, not its requested browser.
            // Reusing Edge after choosing Firefox silently ignores the edit.
            var sameBrowser = existing.Browser is null ||
                string.Equals(existing.Browser.Trim(), workflow.Browser.Trim(),
                    StringComparison.OrdinalIgnoreCase);
            if (!existing.Page.IsClosed && sameBrowser) return existing.Page;
            try
            {
                await existing.Context.CloseAsync().ConfigureAwait(false);
                _sessions.Remove(workflow.Id);
                lock (_gate)
                {
                    _confirmedLogins.Remove(workflow.Id);
                    if (_confirmationNavigationHooks.Remove(workflow.Id, out var hook))
                        hook.Page.FrameNavigated -= hook.Handler;
                }
            }
            catch
            {
                lock (_gate) _cleanupRequired = true;
                throw new InvalidOperationException("The previous browser session could not be closed. Retry closing sessions before continuing.");
            }
            ct.ThrowIfCancellationRequested();
        }

#if PORTABLE_DESKTOP
        // Playwright owns the temporary profile. Windows DPAPI profile archives
        // must never be treated as portable browser data.
        if (workflow.Browser is not ("Chromium" or "Firefox" or "Chrome"))
            throw new InvalidOperationException("Choose a supported browser for this device.");
        var browserType = ResolveBrowserType(workflow.Browser);
        IBrowserContext context;
        try
        {
            context = await LaunchContextWithRecoveryAsync(browserType, workflow, "",
                new BrowserTypeLaunchPersistentContextOptions
                {
                    Headless = false,
                    ViewportSize = ViewportSize.NoViewport,
                    Channel = workflow.Browser == "Chrome" ? "chrome" : null,
                    ChromiumSandbox = workflow.Browser != "Firefox" ? true : null
                }, ct).ConfigureAwait(false);
        }
        catch (PlaywrightException ex) when (workflow.Browser == "Chromium" &&
            ex.Message.Contains("sandbox", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(RunIssueNotice.SandboxUnavailable, ex);
        }
#else
        // A saved browser may have been uninstalled since the website was added.
        // Never silently launch a different browser with a different profile.
        var wantsFirefox = workflow.Browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows() && !BrowserInstallations.IsInstalled(workflow.Browser))
        {
            if (wantsFirefox)
                throw new InvalidOperationException(
                    "Firefox automatic sign-in needs LaunchFlow’s special Firefox (included with Setup, or Browser readiness → Install Firefox). " +
                    "Regular Firefox from Mozilla cannot do automatic sign-in. Or choose Edge, Chrome, Brave, Opera, or Vivaldi.");
            throw new InvalidOperationException(
                $"The selected browser ({workflow.Browser}) is not installed. Install it or pick another browser for this website.");
        }
        var browserType = ResolveBrowserType(workflow.Browser);
        // Do not replace a failed restore of a valuable sealed profile with an
        // empty browser directory. Authenticated empty placeholders are not
        // valuable restore data and must not permanently block first-launch retry.
        if (ProfileVaultService.HasValuableSealedProfile(workflow.Id) &&
            (!Directory.Exists(profileDir) ||
             !Directory.EnumerateFileSystemEntries(profileDir).Any()))
            throw new InvalidOperationException("This browser profile could not be restored. Its encrypted files were retained; do not replace them.");
        Directory.CreateDirectory(profileDir);

        var options = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            ViewportSize = ViewportSize.NoViewport
        };
        // Prefer the exact installed browser found on this PC (Edge, Chrome, Brave,
        // Opera, Opera GX, Vivaldi). Channel is only a fallback for Edge/Chrome.
        if (!wantsFirefox)
        {
            options.Args = ["--start-maximized"];
            var installed = BrowserInstallations.FindExecutable(workflow.Browser);
            if (installed is not null)
                options.ExecutablePath = installed;
            else
            {
                var channel = ResolveChannel(workflow.Browser);
                if (channel is not null) options.Channel = channel;
            }
        }
        // Firefox: never point ExecutablePath at mozilla.org firefox.exe — that
        // opens a blank window and never navigates. Use shipped automation Firefox.
        PlaywrightFirefoxSupport.ConfigureProcessBrowsersPath();
        if (wantsFirefox && !PlaywrightFirefoxSupport.IsAutomationFirefoxInstalled())
        {
            throw new InvalidOperationException(
                "Firefox automatic sign-in needs LaunchFlow’s special Firefox (included with Setup, or Browser readiness → Install Firefox). " +
                "Or choose Edge, Chrome, Brave, Opera, or Vivaldi.");
        }
        IBrowserContext context;
        try
        {
            context = await LaunchContextWithRecoveryAsync(browserType, workflow, profileDir, options, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (workflow.Browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase) &&
                                   ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                "Could not start Firefox for automatic sign-in. Open Browser readiness → Install Firefox, " +
                "or use Edge, Chrome, Brave, Opera, or Vivaldi. Details: " + ex.GetType().Name, ex);
        }
#endif
        _unclaimedContexts.Add(context);
        try
        {
            // Launch has no cancellation-token API. Own its result before inspecting or publishing any page.
            ct.ThrowIfCancellationRequested();
            lock (_gate) CheckSessionAdmission();
            RequireAutomationUrl(workflow.StartUrl);
            var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync().ConfigureAwait(false);
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                CheckSessionAdmission();
                _sessions[workflow.Id] = new TrackedSession(context, page) { Browser = workflow.Browser.Trim() };
                _unclaimedContexts.Remove(context);
            }
            return page;
        }
        catch
        {
            try
            {
                await context.CloseAsync().ConfigureAwait(false);
                _unclaimedContexts.Remove(context);
            }
            catch { lock (_gate) _cleanupRequired = true; }
            throw;
        }
    }

    // Legacy profiles have no browser-family marker. Detect the browser's own
    // on-disk signatures and refuse incompatible launches without modifying any
    // profile bytes or replacing the existing encrypted snapshot.
    internal static void EnsureBrowserProfileCompatibility(string directory, string browser)
    {
        if (!Directory.Exists(directory)) return;
        var firefox = File.Exists(Path.Combine(directory, "prefs.js")) ||
                      File.Exists(Path.Combine(directory, "compatibility.ini"));
        var chromium = File.Exists(Path.Combine(directory, "Local State")) ||
                       Directory.Exists(Path.Combine(directory, "Default")) ||
                       File.Exists(Path.Combine(directory, "First Run"));
        var wantsFirefox = browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase);
        if ((firefox && chromium) || (wantsFirefox && chromium) || (!wantsFirefox && firefox))
            throw new InvalidOperationException(
                RunIssueNotice.Message(RunIssueCode.BrowserProfileMismatch));
    }

    private async Task<IBrowserContext> LaunchContextWithRecoveryAsync(
        IBrowserType browserType,
        WebsiteWorkflow workflow,
        string profileDir,
        BrowserTypeLaunchPersistentContextOptions options,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return await browserType.LaunchPersistentContextAsync(profileDir, options).ConfigureAwait(false);
        }
        catch (Exception ex) when (LooksLikeProfileInUse(ex))
        {
            // An active profile belongs to its running browser. Removing locks or copying SQLite files can corrupt it.
            throw new InvalidOperationException(
                $"The browser profile for '{workflow.Name}' is already in use. Close that workflow's browser window and try again.", ex);
        }
    }

    private static bool LooksLikeProfileInUse(Exception ex)
    {
        var message = ex.Message ?? string.Empty;
        return message.Contains("existing browser session", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("profile is already in use", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("singleton", StringComparison.OrdinalIgnoreCase);
    }

#if PORTABLE_DESKTOP
    public event Action? PlacementUnavailable;
#endif
    private async Task PositionWindowAsync(IPage page, WebsiteWorkflow workflow, CancellationToken ct)
    {
        ICDPSession? cdp = null;
        try
        {
            try { await page.BringToFrontAsync().ConfigureAwait(false); }
            catch (Exception) { /* bring-to-front is best effort */ }
            var monitors = MonitorService.GetMonitors();
            var monitor = MonitorService.Resolve(workflow, monitors);
            var bounds = monitor.Bounds;
            if (!string.IsNullOrEmpty(workflow.MonitorDeviceName) &&
                !string.Equals(workflow.MonitorDeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                Log("The saved display is disconnected. Using the primary display until it returns.");
            if (workflow.Browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase))
            {
#if WINDOWS
                if (!await FirefoxPlacement.TryPlaceAsync(workflow.Id, bounds, ct).ConfigureAwait(false))
                    Log("Could not verify or position a unique LaunchFlow Firefox window. Check its screen.");
#elif PORTABLE_DESKTOP
                if (!await SessionProbe.PlaceFirefox(page,bounds,ct).ConfigureAwait(false))
                {
                    Log("Firefox placement unavailable. Check the display server or Accessibility permission.");
                    PlacementUnavailable?.Invoke();
                }
#else
                Log("Firefox placement requires Windows.");
#endif
                return;
            }
            cdp = await page.Context.NewCDPSessionAsync(page).ConfigureAwait(false);
            var windowJson = await cdp.SendAsync("Browser.getWindowForTarget").ConfigureAwait(false);
            if (!windowJson.HasValue) return;
            var windowId = windowJson.Value.GetProperty("windowId").GetInt32();
            // Place on the chosen monitor first, then maximize so the site fills
            // the screen instead of opening a small restored window.
            await cdp.SendAsync("Browser.setWindowBounds", new Dictionary<string, object>
            {
                ["windowId"] = windowId,
                ["bounds"] = new Dictionary<string, object>
                {
                    ["left"] = bounds.Left,
                    ["top"] = bounds.Top,
                    ["width"] = Math.Max(1, bounds.Width),
                    ["height"] = Math.Max(1, bounds.Height),
                    ["windowState"] = "normal"
                }
            }).ConfigureAwait(false);
            await cdp.SendAsync("Browser.setWindowBounds", new Dictionary<string, object>
            {
                ["windowId"] = windowId,
                ["bounds"] = new Dictionary<string, object>
                {
                    ["windowState"] = "maximized"
                }
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            Log("Could not maximize the browser on the selected screen.");
        }
        finally
        {
            if (cdp is not null)
                try { await cdp.DetachAsync().ConfigureAwait(false); }
                catch (PlaywrightException) { /* Page or context already closed. */ }
        }
    }

    private async Task EnsurePlaywrightAsync()
    {
        if (_playwright is not null) return;
        _playwright = await Playwright.CreateAsync().ConfigureAwait(false);
    }

    private IBrowserType ResolveBrowserType(string browser)
    {
        if (_playwright is null) throw new InvalidOperationException("Playwright is not initialized.");
        // Firefox Auto uses the automation Firefox build. Everything else we detect
        // (Edge, Chrome, Brave, Opera, Opera GX, Vivaldi) is Chromium-family.
        return browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase)
            ? _playwright.Firefox
            : _playwright.Chromium;
    }

    private static string? ResolveChannel(string browser)
    {
        if (browser.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "msedge";
        if (browser.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
        return null;
    }

    private static bool IsDefaultBrowserOpenOnly(string browser) =>
        browser.Contains("Default", StringComparison.OrdinalIgnoreCase) ||
        browser.Contains("open only", StringComparison.OrdinalIgnoreCase);
}
