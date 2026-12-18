using System.IO;
using LaunchFlow.Models;
using Microsoft.Playwright;

namespace LaunchFlow.Services;

/// <summary>Browser login and credential-bound workflow execution; kept in the
/// AutomationEngine partial type to preserve existing session ownership and policy guards.
/// </summary>
public sealed partial class AutomationEngine
{
    private async Task<LoginAttention?> RunOneAsync(
        WebsiteWorkflow workflow,
        CancellationToken ct,
        Configuration? configuration,
        string? keepassMasterPassword)
    {
        ct.ThrowIfCancellationRequested();
        Log($"Starting '{workflow.Name}'…");
        ValidateUrl(workflow.StartUrl);
        RequireAutomationUrl(workflow.StartUrl);
        if (!string.IsNullOrWhiteSpace(workflow.DestinationUrl))
        {
            ValidateUrl(workflow.DestinationUrl);
            RequireAutomationUrl(workflow.DestinationUrl);
        }

        if (IsDefaultBrowserOpenOnly(workflow.Browser))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = workflow.StartUrl,
                UseShellExecute = true
            });
            Log($"Opened '{workflow.Name}' with the default browser (open only).");
            return null;
        }

        Progress(workflow, "Opening browser…");
        var page = await GetOrCreatePageAsync(workflow, ct).ConfigureAwait(false);
        await PositionWindowAsync(page, workflow, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var currentUrl = page.Url;
        var alreadyOnSite = !string.IsNullOrEmpty(currentUrl) &&
                            Uri.TryCreate(currentUrl, UriKind.Absolute, out var cur) &&
                            Uri.TryCreate(workflow.StartUrl, UriKind.Absolute, out var start) &&
                            string.Equals(cur.Scheme, start.Scheme, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(cur.Authority, start.Authority, StringComparison.OrdinalIgnoreCase);

        // Preserve an in-progress sign-in, but never start an ordinary dashboard
        // or a recorded sequence on an unrelated same-origin route.
        var needsLogin = workflow.AutoLogin && !string.Equals(workflow.LoginMode, "None", StringComparison.OrdinalIgnoreCase);
        var preserve = configuration?.PreserveDashboardPage == true && string.IsNullOrWhiteSpace(workflow.DestinationUrl);
        var restoreRoute = (!needsLogin && !preserve) || workflow.Steps.Count != 0;
        var atStart = alreadyOnSite && string.Equals(new Uri(currentUrl).AbsoluteUri,
            new Uri(workflow.StartUrl).AbsoluteUri, StringComparison.Ordinal);
        var acknowledged = alreadyOnSite && needsLogin && restoreRoute && !atStart &&
            await ManuallyConfirmedAsync(workflow, page, ct).ConfigureAwait(false);
        // This is a navigation hint only. The login checks below always run.
        bool previousRoute;
        lock (_gate)
            previousRoute = needsLogin && _sessions.TryGetValue(workflow.Id, out var saved) &&
                ReferenceEquals(saved.Page, page) && saved.ReplayRoute == (workflow.StartUrl, currentUrl);
        if (!alreadyOnSite || (restoreRoute && !atStart && !acknowledged && !previousRoute))
        {
            Progress(workflow, "Opening the website…");
            RequireAutomationUrl(workflow.StartUrl);
            await page.GotoAsync(workflow.StartUrl, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 60_000
            }).ConfigureAwait(false);
        }
        else
        {
            // One website entry = one browser window. Never open a second copy.
            Progress(workflow, "Using the window already open…");
            Log($"Reusing the open window for '{workflow.Name}' (same site stays in one browser).");
        }

        ct.ThrowIfCancellationRequested();
        RequireAutomationUrl(page.Url);
        if (workflow.AutoLogin &&
            !string.Equals(workflow.LoginMode, "None", StringComparison.OrdinalIgnoreCase))
        {
            var manualConfirmation = await ManuallyConfirmedAsync(workflow, page, ct).ConfigureAwait(false);
            string? autoFailure = null, credentialIssue = null;
            var loginCompleted = manualConfirmation;
            if (!loginCompleted &&
                string.Equals(workflow.LoginMode, "SSO", StringComparison.OrdinalIgnoreCase))
            {
                loginCompleted = await VerifyBrowserLedSsoAsync(workflow, page, ct).ConfigureAwait(false);
                if (!loginCompleted)
                    autoFailure = "sso-button";
            }
            else if (!loginCompleted)
            {
                var auto = await TryAutoLoginAsync(workflow, page, ct, configuration, keepassMasterPassword)
                    .ConfigureAwait(false);
                loginCompleted = auto.Succeeded;
                autoFailure = auto.Attempt.FailureCode;
                credentialIssue = auto.Attempt.CredentialIssue;
                if (loginCompleted &&
                    !string.IsNullOrEmpty(auto.Attempt.ObservedRecipe) &&
                    LoginRecipe.Normalize(workflow.LoginRecipe) != auto.Attempt.ObservedRecipe)
                {
                    workflow.LoginRecipe = auto.Attempt.ObservedRecipe;
                    Log($"Remembered login shape for '{workflow.Name}': {LoginRecipe.DisplayName(workflow.LoginRecipe)}");
                }
            }
            ct.ThrowIfCancellationRequested();
            RequireAutomationUrl(page.Url);
            if (!loginCompleted)
            {
                var status = await LoginHealth.InspectAsync(page, ct).ConfigureAwait(false);
                var reason = RunIssueNotice.PreserveLoginFailure(autoFailure)
                    ? LoginRecipe.FailureMessage(autoFailure)
                    : status.NeedsAttention ? status.Reason : LoginRecipe.FailureMessage(autoFailure);
                return new LoginAttention(workflow.Id, workflow.Name, credentialIssue ?? reason);
            }
            var health = manualConfirmation
                ? new LoginHealth.Report(false, "User explicitly confirmed sign-in for the current page.")
                : await LoginHealth.InspectAsync(page, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            RequireAutomationUrl(page.Url);
            if (health.NeedsAttention)
            {
                Log($"Login needs attention for '{workflow.Name}': {health.Reason} Pausing further steps for this site.");
                return new LoginAttention(workflow.Id, workflow.Name, health.Reason);
            }
            // A verified automatic saved-password attempt already established
            // completion when no technical success selector was configured.
            // Browser-led SSO still requires explicit evidence or confirmation.
            if (!manualConfirmation &&
                (workflow.Steps.Count > 0 || !string.IsNullOrWhiteSpace(workflow.DestinationUrl)) &&
                (!string.IsNullOrWhiteSpace(workflow.LoginSuccessSelector) ||
                 !string.IsNullOrWhiteSpace(workflow.LoginSuccessUrlContains)))
            {
                var verified = await LoginHealth.VerifySuccessAsync(
                    page, workflow.LoginSuccessSelector, workflow.LoginSuccessUrlContains, ct)
                    .ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                RequireAutomationUrl(page.Url);
                if (verified.NeedsAttention)
                {
                    Log($"Login not verified for '{workflow.Name}'. Follow-up actions were paused.");
                    return new LoginAttention(workflow.Id, workflow.Name, verified.Reason);
                }
            }
        }

        if (needsLogin && workflow.Steps.Count != 0)
        {
            lock (_gate)
                if (_sessions.TryGetValue(workflow.Id, out var session) && ReferenceEquals(session.Page, page))
                    session.ReplayRoute = (workflow.StartUrl, page.Url);
        }

        foreach (var step in workflow.Steps)
        {
            ct.ThrowIfCancellationRequested();
            // A failed action leaves browser state uncertain; do not dispatch later steps or a destination navigation.
            try { await ExecuteStepAsync(page, step, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { throw new WorkflowStepException(PublicStepType(step.Type)); }
            ct.ThrowIfCancellationRequested();
        }

        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(workflow.DestinationUrl))
        {
            RequireAutomationUrl(page.Url);
            RequireAutomationUrl(workflow.DestinationUrl);
            await page.GotoAsync(workflow.DestinationUrl, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 60_000
            }).ConfigureAwait(false);
        }

        RequireAutomationUrl(page.Url);
        Log($"Finished '{workflow.Name}'.");
        return null;
    }

    private static async Task<bool> VerifyBrowserLedSsoAsync(
        WebsiteWorkflow workflow, IPage page, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireAutomationUrl(page.Url);
        if (await LoginHealth.VerifiedApplicationSessionAsync(page, workflow.StartUrl, ct)
            .ConfigureAwait(false)) return true;
        if (string.IsNullOrWhiteSpace(workflow.LoginSuccessSelector)) return false;
        if (!OriginsMatch(GetOrigin(page.Url), GetOrigin(workflow.StartUrl))) return false;
        if ((await LoginHealth.InspectAsync(page, ct).ConfigureAwait(false)).NeedsAttention) return false;
        var result = await LoginHealth.VerifySuccessAsync(
            page, workflow.LoginSuccessSelector, workflow.LoginSuccessUrlContains, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        RequireAutomationUrl(page.Url);
        return !result.NeedsAttention;
    }

    private async Task<LoginFlowResult> TryAutoLoginAsync(
        WebsiteWorkflow workflow, IPage page, CancellationToken ct,
        Configuration? configuration, string? keepassMasterPassword)
    {
        string? issue = null;
        var result = await LoginFlowCoordinator.RunAsync(
            () => CheckExistingAuthenticatedSessionAsync(workflow, page, ct),
            () => PrepareLoginEntryAsync(workflow, page, ct),
            () =>
            {
                var credential = _vault.Read(workflow, configuration, keepassMasterPassword, message => issue = message);
                if (issue is null && credential is null)
                    Log($"No saved credential for '{workflow.Name}'. Leaving the page open so you can sign in manually.");
                return credential;
            },
            () => page.Url,
            (credential, state) => ExecuteCredentialStagesAsync(workflow, page, credential, state, ct),
            state => VerifySubmittedLoginAsync(workflow, page, state, ct),
            state => RecoverSubmittedNavigationAsync(workflow, page, state, ct),
            ct).ConfigureAwait(false);
        result.Attempt.CredentialIssue = issue;
        return result;
    }

    private async Task<IElementHandle?> ResolveCredentialElementAsync(
        WebsiteWorkflow workflow, IPage page, string selector, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        async Task<IElementHandle?> VisibleFirstAsync()
        {
            var locator = page.Locator(selector);
            var count = await locator.CountAsync().ConfigureAwait(false);
            for (var i = 0; i < count; i++)
            {
                var candidate = locator.Nth(i);
                if (await candidate.IsVisibleAsync().ConfigureAwait(false) &&
                    await candidate.IsEnabledAsync().ConfigureAwait(false))
                    return await candidate.ElementHandleAsync().ConfigureAwait(false);
            }
            // Preserve the original document-bound readiness wait for a field
            // that exists but has not become editable yet.
            return count > 0 ? await locator.First.ElementHandleAsync().ConfigureAwait(false) : null;
        }

        // Preserve the original one-time QuerySelector handle for immediately
        // available fields. It is also the policy/cancellation enforcement seam
        // tested for post-fill revocation. Never replace this handle before fill.
        var first = await page.QuerySelectorAsync(selector).ConfigureAwait(false);
        if (first is not null)
        {
            if (await first.IsVisibleAsync().ConfigureAwait(false) &&
                await first.IsEnabledAsync().ConfigureAwait(false)) return first;
            var alternate = await VisibleFirstAsync().ConfigureAwait(false);
            if (alternate is not null)
            {
                await first.DisposeAsync().ConfigureAwait(false);
                return alternate;
            }
            return first;
        }

        // Locator waits may outlive a cancellation, but never carry a password.
        // Validate the original document identity before returning any handle.
        await using var originalDocument = await page.EvaluateHandleAsync("() => document").ConfigureAwait(false);
        try
        {
            await page.Locator(selector).First.WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Attached,
                Timeout = Math.Min(10_000, Math.Max(2_000, workflow.LoginWaitSeconds * 1000))
            }).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var element = await VisibleFirstAsync().ConfigureAwait(false);
        if (element is null) return null;
        try
        {
            if (!await element.EvaluateAsync<bool>(
                "(element, original) => element.isConnected && element.ownerDocument === original",
                originalDocument).ConfigureAwait(false))
                throw new InvalidOperationException("Sign-in document changed while the form was loading.");
            return element;
        }
        catch
        {
            await element.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<bool> ClickLoginSubmitAsync(
        WebsiteWorkflow workflow, IPage page, CredentialFieldBinding passwordOwner, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireCredentialAccess();
        RequireAutomationUrl(passwordOwner.Origin);
        var ownsForm = await passwordOwner.Field.EvaluateAsync<bool>(
            "(field, form) => form !== null && field.form === form",
            passwordOwner.Form).ConfigureAwait(false);
        // Default discovery must never click a page-wide no-form candidate.
        // A deliberate advanced selector can support an owned no-form SPA.
        var standardSubmit = LoginFieldDefaults.IsBuiltInSubmitSelector(workflow.SubmitSelector);
        var allowNoForm = !ownsForm && !standardSubmit;
        if (!ownsForm && !allowNoForm) return false;

        // Prefer the current built-in submit list even when the stored workflow
        // still has the older type=submit-only default from before SPA sites.
        var submitQuery = standardSubmit ? StandardSubmitSelector : workflow.SubmitSelector;
        var locator = page.Locator(submitQuery);
        var count = Math.Min(await locator.CountAsync().ConfigureAwait(false), 32);
        var candidates = new List<IElementHandle>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = locator.Nth(i);
                if (!await item.IsVisibleAsync().ConfigureAwait(false) ||
                    !await item.IsEnabledAsync().ConfigureAwait(false)) continue;
                if (standardSubmit)
                {
                    var label = await item.EvaluateAsync<string>(
                        "el => (el.getAttribute('aria-label') || el.innerText || el.textContent || el.value || '').trim()")
                        .ConfigureAwait(false);
                    if (!IsUsernameStageSubmitLabel(label)) continue;
                }
                var element = await item.ElementHandleAsync().ConfigureAwait(false);
                if (element is null) continue;
                var admitted = false;
                try
                {
                    admitted = !ownsForm || await element.EvaluateAsync<bool>(
                        "(button, form) => { const owner = 'form' in button ? button.form : button.closest('form'); return form !== null && owner === form; }",
                        passwordOwner.Form).ConfigureAwait(false);
                    if (admitted)
                    {
                        candidates.Add(element);
                        element = null;
                    }
                }
                finally
                {
                    if (element is not null) await element.DisposeAsync().ConfigureAwait(false);
                }
            }
            if (candidates.Count > 1)
            {
                Log($"Several final sign-in actions match '{workflow.Name}'. Continue in the browser.");
                return false;
            }
            if (candidates.Count == 1)
                return await ClickApprovedLoginElementAsync(page, candidates[0],
                    passwordOwner.Origin, ct, passwordOwner, ownsForm).ConfigureAwait(false);
        }
        finally
        {
            foreach (var candidate in candidates)
                await candidate.DisposeAsync().ConfigureAwait(false);
        }

        return await ClickUnambiguousFinalSubmitAsync(
            workflow, page, passwordOwner, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A login button may be clicked only on the exact document/origin that
    /// received the approved username or password. Never relay a submitted
    /// credential across an unapproved redirect, including an SSO redirect.
    /// </summary>
    private static async Task<bool> ClickApprovedLoginElementAsync(
        IPage page, IElementHandle element, string? approvedCredentialOrigin,
        CancellationToken ct, CredentialFieldBinding? firstStageOwner = null,
        bool requireOwnedForm = false)
    {
        var origin = await element.EvaluateAsync<string>("""
            element => {
                const doc = element.ownerDocument;
                if (!element.isConnected || doc.defaultView?.document !== doc)
                throw new Error('Login button document changed');
                return doc.location.origin;
            }
            """).ConfigureAwait(false);
        RequireCredentialAccess();
        RequireAutomationUrl(origin);
        // Password approval already happened in FillCredentialAsync. Avoid
        // re-prompting for the same SSO origin, but never click a form on a
        // different site than the one that received the saved credential.
        if (string.IsNullOrWhiteSpace(approvedCredentialOrigin) ||
            !OriginsMatch(origin, approvedCredentialOrigin)) return false;
        if (!await element.EvaluateAsync<bool>(
            "(el, approved) => el.isConnected && el.ownerDocument.defaultView?.document === el.ownerDocument && el.ownerDocument.location.origin === approved",
            origin).ConfigureAwait(false)) return false;
        // For username-stage actions, validate the original field/document/frame
        // after the async DOM inspections, immediately before protected dispatch.
        if (firstStageOwner is not null)
        {
            if (firstStageOwner.Frame.IsDetached ||
                !ReferenceEquals(await element.OwnerFrameAsync().ConfigureAwait(false), firstStageOwner.Frame) ||
                !ReferenceEquals(await firstStageOwner.Field.OwnerFrameAsync().ConfigureAwait(false), firstStageOwner.Frame))
                return false;
            if (!await firstStageOwner.Field.EvaluateAsync<bool>(
                "(field, document) => field.isConnected && field.ownerDocument === document && document.defaultView?.document === document",
                firstStageOwner.Document).ConfigureAwait(false)) return false;
            if (!await element.EvaluateAsync<bool>(
                "(button, document) => button.isConnected && button.ownerDocument === document && document.defaultView?.document === document",
                firstStageOwner.Document).ConfigureAwait(false)) return false;
            if (requireOwnedForm)
            {
                if (!await firstStageOwner.Field.EvaluateAsync<bool>(
                    "(field, form) => form !== null && field.form === form",
                    firstStageOwner.Form).ConfigureAwait(false)) return false;
                if (!await element.EvaluateAsync<bool>(
                    "(button, form) => { const owner = 'form' in button ? button.form : button.closest('form'); return form !== null && owner === form; }",
                    firstStageOwner.Form).ConfigureAwait(false)) return false;
            }
        }
        // DOM evaluation is awaitable. Re-check live authorization before ClickAsync.
        RequireCredentialAccess();
        RequireAutomationUrl(origin);
        ct.ThrowIfCancellationRequested();
        await element.ClickAsync().ConfigureAwait(false);
        RequireAutomationUrl(page.Url);
        return true;
    }

    // Scoped to the exact successful FillAsync call; handles are disposed by
    // FillCredentialAsync only after a same-document continuation has completed.
    private sealed record CredentialFieldBinding(
        string Origin, IElementHandle Field, IJSHandle Document, IJSHandle Form, IFrame Frame);

    private async Task<string?> FillCredentialAsync(
        WebsiteWorkflow workflow, IPage page, string selector, string value,
        CancellationToken ct, Func<CredentialFieldBinding, Task>? afterFill = null,
        IElementHandle? selectedElement = null, IJSHandle? expectedForm = null,
        bool isPassword = false, IJSHandle? expectedDocument = null)
    {
        ct.ThrowIfCancellationRequested();
        // Bind a concrete field before inserting a secret. Wait for JS-rendered
        // forms, but never allow that wait to retarget across a new document.
        await using var element = selectedElement ??
            await ResolveCredentialElementAsync(workflow, page, selector, ct).ConfigureAwait(false);
        if (element is null) return null;
        var frame = await element.OwnerFrameAsync().ConfigureAwait(false);
        if (frame is null) throw new InvalidOperationException("Credential field has no owning frame. Retry sign-in manually.");
        var navigated = 0;
        void Invalidate(object? sender, IFrame changed)
        {
            if (ReferenceEquals(changed, frame)) Interlocked.Exchange(ref navigated, 1);
        }
        page.FrameNavigated += Invalidate;
        page.FrameDetached += Invalidate;
        try
        {
            await using var document = await element.EvaluateHandleAsync("element => element.ownerDocument").ConfigureAwait(false);
            async Task<string> VerifyAsync()
            {
                ct.ThrowIfCancellationRequested();
                if (Volatile.Read(ref navigated) != 0 || frame.IsDetached ||
                    !ReferenceEquals(await element.OwnerFrameAsync().ConfigureAwait(false), frame))
                    throw new InvalidOperationException("Credential document changed. Retry sign-in manually.");
                var origin = await element.EvaluateAsync<string>("""
                    (element, document) => {
                        if (!element.isConnected || element.ownerDocument !== document ||
                            document.defaultView?.document !== document)
                            throw new Error('Credential document changed');
                        return document.location.origin;
                    }
                    """, document).ConfigureAwait(false);
                ValidateUrl(origin);
                RequireCredentialAccess();
                RequireAutomationUrl(origin);
                if (new Uri(origin).Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException("Automatic credentials require HTTPS. Use manual sign-in for HTTP sites.");
                if (Volatile.Read(ref navigated) != 0)
                    throw new InvalidOperationException("Credential document changed. Retry sign-in manually.");
                return origin;
            }

            var origin = await VerifyAsync().ConfigureAwait(false);
            await element.WaitForElementStateAsync(ElementState.Visible).WaitAsync(ct).ConfigureAwait(false);
            await element.WaitForElementStateAsync(ElementState.Editable).WaitAsync(ct).ConfigureAwait(false);
            if (!OriginsMatch(origin, await VerifyAsync().ConfigureAwait(false)))
                throw new InvalidOperationException("Credential origin changed. Retry sign-in manually.");
            // Password on a different host (Cisco/Webex IdBroker, Okta, Entra, …)
            // must be approved and mapped before IsOriginAllowedAsync is enough.
            // Ask first — never throw before the user can confirm the IdP.
            if (isPassword)
                await EnsurePasswordDestinationAsync(workflow, origin, ct).WaitAsync(ct).ConfigureAwait(false);
            if (!await IsOriginAllowedAsync(workflow, origin, ct).WaitAsync(ct).ConfigureAwait(false))
                throw new InvalidOperationException("Credential origin was not approved. Complete sign-in manually.");
            // Approval can await a dialog while the page navigates or the bound field becomes unavailable.
            await element.WaitForElementStateAsync(ElementState.Visible).WaitAsync(ct).ConfigureAwait(false);
            await element.WaitForElementStateAsync(ElementState.Editable).WaitAsync(ct).ConfigureAwait(false);
            if (!OriginsMatch(origin, await VerifyAsync().ConfigureAwait(false)))
                throw new InvalidOperationException("Credential origin changed. Retry sign-in manually.");
            ct.ThrowIfCancellationRequested();
            // Capture the browser-computed HTML form owner before input events can
            // reparent the field. form= associations work even outside form ancestry.
            // Capture the original computed form owner for the first fill AND the
            // later compatibility sync, even when no afterFill callback exists.
            // A JavaScript-null handle represents a genuine no-form SPA.
            await using var ownerForm =
                await element.EvaluateHandleAsync("field => field.form").ConfigureAwait(false);
            // No awaited owner capture may bridge an authorization change
            // into a newly dispatched secret fill.
            if (!OriginsMatch(origin, await VerifyAsync().ConfigureAwait(false)))
                throw new InvalidOperationException("Credential origin changed. Retry sign-in manually.");
            if (expectedDocument is not null &&
                !await element.EvaluateAsync<bool>(
                    "(field, document) => field.isConnected && field.ownerDocument === document && document.defaultView?.document === document",
                    expectedDocument).ConfigureAwait(false))
                throw new InvalidOperationException("Credential document changed. Retry sign-in manually.");
            if (expectedForm is not null &&
                !await element.EvaluateAsync<bool>(
                    "(field, form) => field.isConnected && form?.isConnected && field.form === form",
                    expectedForm).ConfigureAwait(false))
                throw new InvalidOperationException("Credential form changed. Retry sign-in manually.");
            if (!OriginsMatch(origin, await VerifyAsync().ConfigureAwait(false)))
                throw new InvalidOperationException("Credential origin changed. Retry sign-in manually.");
            ct.ThrowIfCancellationRequested();
            RequireCredentialAccess();
            RequireAutomationUrl(origin);
            // A second interactive approval here would invalidate the preceding
            // document/form checks while its modal dialog processes browser events.
            // At dispatch, require the existing mapping without awaiting or remapping.
            if (isPassword)
                RequireCurrentPasswordDestination(workflow, origin);
            await element.FillAsync(value).ConfigureAwait(false);
            // Post-FillAsync model sync is a separate credential write. Re-validate
            // cancellation, policy, destination and captured DOM ownership first.
            ct.ThrowIfCancellationRequested();
            RequireCredentialAccess();
            RequireAutomationUrl(origin);
            if (isPassword)
                RequireCurrentPasswordDestination(workflow, origin);
            if (Volatile.Read(ref navigated) != 0 || frame.IsDetached)
                throw new InvalidOperationException("Credential document changed. Retry sign-in manually.");
            var syncForm = expectedForm ?? ownerForm;
            if (expectedDocument is not null &&
                !await element.EvaluateAsync<bool>(
                    "(field, document) => field.isConnected && field.ownerDocument === document && document.defaultView?.document === document",
                    expectedDocument).ConfigureAwait(false))
                throw new InvalidOperationException("Credential document changed. Retry sign-in manually.");
            // ownerForm may be a JS null handle for no-form SPAs; treat null as
            // "still has no form", not as a missing connected HTMLFormElement.
            if (syncForm is not null &&
                !await element.EvaluateAsync<bool>(
                    "(field, form) => field.isConnected && (form == null ? field.form == null : (form.isConnected && field.form === form))",
                    syncForm).ConfigureAwait(false))
                throw new InvalidOperationException("Credential form changed. Retry sign-in manually.");
            // The last form/document inspections above are asynchronous. They
            // are not the final authority for this SECOND secret-bearing write:
            // policy, cancellation and the exact password map may change while
            // an inspection result is in flight. Leave no await between this
            // checkpoint and the browser writer dispatch.
            ct.ThrowIfCancellationRequested();
            RequireCredentialAccess();
            RequireAutomationUrl(origin);
            if (Volatile.Read(ref navigated) != 0 || frame.IsDetached)
                throw new InvalidOperationException("Credential document changed. Retry sign-in manually.");
            if (isPassword)
                RequireCurrentPasswordDestination(workflow, origin);
            // Vue-like models may require an additional input notification. The
            // same browser evaluation validates captured document/form/origin
            // BEFORE setting the value and AGAIN between notifications. A
            // synchronous input handler can reparent the field during dispatch.
            // Do not include the secret in InputEvent.data.
            await element.EvaluateAsync("""
                (el, binding) => {
                  const doc = binding.document;
                  const form = binding.form;
                  const assertBound = () => {
                    if (!el.isConnected || el.ownerDocument !== doc ||
                        doc.defaultView?.document !== doc ||
                        doc.location.origin !== binding.origin ||
                        (form == null ? el.form != null :
                            (!form.isConnected || form.ownerDocument !== doc || el.form !== form)))
                      throw new Error('Credential binding changed');
                  };
                  assertBound();
                  const setter = Object.getOwnPropertyDescriptor(
                    doc.defaultView.HTMLInputElement.prototype, 'value')?.set;
                  if (setter) setter.call(el, binding.value);
                  else el.value = binding.value;
                  assertBound();
                  let inputEvent;
                  try {
                    inputEvent = new doc.defaultView.InputEvent('input', {
                      bubbles: true, cancelable: true, inputType: 'insertFromPaste'
                    });
                  } catch (_) { /* Older engines may lack InputEvent. */ }
                  if (inputEvent) el.dispatchEvent(inputEvent);
                  assertBound();
                  el.dispatchEvent(new doc.defaultView.Event('input', { bubbles: true }));
                  assertBound();
                  el.dispatchEvent(new doc.defaultView.Event('change', { bubbles: true }));
                  assertBound();
                }
                """, new { value, document, form = syncForm, origin }).ConfigureAwait(false);
            if (afterFill is not null && ownerForm is not null)
                await afterFill(new CredentialFieldBinding(
                    origin, element, document, ownerForm, frame)).ConfigureAwait(false);
            return origin;
        }
        catch (PlaywrightException)
        {
            // Playwright fill diagnostics can contain the value; only a non-secret retry reason may leave this boundary.
            throw new InvalidOperationException("Credential field changed or was not ready. Retry sign-in manually.");
        }
        finally
        {
            page.FrameNavigated -= Invalidate;
            page.FrameDetached -= Invalidate;
        }
    }

    // Final password authorization must be synchronous and side-effect-free:
    // it must never reopen a modal, save, or grant a new destination. The
    // ordinary IsOriginAllowedAsync check remains an independent requirement.
    private static void RequireCurrentPasswordDestination(WebsiteWorkflow workflow, string fieldOrigin)
    {
        if (OriginsMatch(fieldOrigin, GetOrigin(workflow.StartUrl))) return;
        if (!string.IsNullOrWhiteSpace(workflow.PasswordCredentialOrigin) &&
            OriginsMatch(fieldOrigin, GetOrigin(workflow.PasswordCredentialOrigin))) return;

        throw new InvalidOperationException(
            "The approved password destination changed during sign-in. Retry sign-in manually.");
    }

    /// <summary>
    /// Email-first sites often continue to a different HTTPS host for the
    /// password (Webex IdBroker, Okta, Entra, etc.). Map that host only after
    /// explicit approval — never by hostname hardcoding.
    /// </summary>
    private async Task EnsurePasswordDestinationAsync(
        WebsiteWorkflow workflow, string fieldOrigin, CancellationToken ct)
    {
        if (OriginsMatch(fieldOrigin, GetOrigin(workflow.StartUrl))) return;
        if (!string.IsNullOrWhiteSpace(workflow.PasswordCredentialOrigin) &&
            OriginsMatch(fieldOrigin, GetOrigin(workflow.PasswordCredentialOrigin))) return;

        // Production consent is a durable configuration transaction. It has
        // already committed the exact destination before returning true: do not
        // write a second, stale mapping after this awaited UI interaction.
        if (ApproveCredentialOriginAsync is not null)
        {
            var allowed = await ApproveCredentialOriginAsync(workflow, fieldOrigin, true, ct)
                .WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            RequireCredentialAccess();
            RequireAutomationUrl(fieldOrigin);
            if (allowed)
            {
                RequireCurrentPasswordDestination(workflow, fieldOrigin);
                return;
            }
        }
        else if (ApproveLoginOriginAsync is not null)
        {
            // Compatibility for existing isolated engine fixtures. Never used
            // by the native UI, which supplies the four-argument callback.
            var priorDestination = workflow.PasswordCredentialOrigin;
            var allowed = await ApproveLoginOriginAsync(workflow, fieldOrigin)
                .WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            RequireCredentialAccess();
            RequireAutomationUrl(fieldOrigin);
            if (!string.Equals(workflow.PasswordCredentialOrigin, priorDestination,
                    StringComparison.Ordinal))
                throw new InvalidOperationException("The password destination changed while awaiting approval.");
            if (allowed)
            {
                workflow.PasswordCredentialOrigin = NormalizeOrigin(fieldOrigin);
                workflow.ApprovedLoginOrigins.Add(fieldOrigin);
                return;
            }
        }
        throw new InvalidOperationException(
            "The password page is on another website (company sign-in / SSO). " +
            "Approve that provider when asked, or set Trusted password page under the website's advanced settings.");
    }

    private static string NormalizeOrigin(string origin)
    {
        if (Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
            uri.Scheme is "https" or "http")
            return uri.GetLeftPart(UriPartial.Authority);
        return origin.Trim().TrimEnd('/');
    }

    private async Task<bool> IsOriginAllowedAsync(
        WebsiteWorkflow workflow, string origin, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(origin)) return false;
        if (!string.IsNullOrWhiteSpace(workflow.CredentialOrigin) &&
            OriginsMatch(origin, GetOrigin(workflow.CredentialOrigin))) return true;
        if (workflow.ApprovedLoginOrigins.Contains(origin)) return true;
        if (Uri.TryCreate(workflow.StartUrl, UriKind.Absolute, out var start) &&
            OriginsMatch(origin, $"{start.Scheme}://{start.Authority}"))
        {
            workflow.ApprovedLoginOrigins.Add(origin);
            return true;
        }
        if (ApproveCredentialOriginAsync is not null)
        {
            var allowed = await ApproveCredentialOriginAsync(workflow, origin, false, ct)
                .WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            RequireCredentialAccess();
            RequireAutomationUrl(origin);
            // Only the durable owner may grant this origin in production.
            return allowed && workflow.ApprovedLoginOrigins.Contains(origin);
        }
        if (ApproveLoginOriginAsync is null) return false;
        return await ApproveLoginOriginAsync(workflow, origin).WaitAsync(ct).ConfigureAwait(false);
    }

}
