using LaunchFlow.Models;
using LaunchFlow.Controllers;
using LaunchFlow.Services;

var tests = new List<(string Name, Func<Task> Body)>
{
    ("retry dispatches only failed dashboards without actions or login", async () =>
    {
        var ui = new UiFixture();
        var failed = ui._configuration.Workflows[0];
        failed.AutoLogin = false;
        failed.Steps.Clear();
        var other = new WebsiteWorkflow { AutoLogin = false };
        var interactive = new WebsiteWorkflow { AutoLogin = true };
        ui._configuration.Workflows.AddRange(new[] { other, interactive });
        var result = new AutomationEngine.RunResult { FailedCount = 2 };
        result.Failures.Add(new(failed.Id, failed.Name, "offline"));
        result.Failures.Add(new(interactive.Id, interactive.Name, "offline"));
        ui._runner.RunRelease.SetResult(result);
        await ui.Run();
        ui._runner.RunRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ui._runner.RunRelease.SetResult(new());
        await ui.Retry();
        Check(ui.LastRunDetails.Text.Contains("finished in"), "visible run summary");
        Check(ui._runner.RunCalls == 2 && ui._runner.LastRun.SequenceEqual(new[] { failed }), "retry scope");
        await ui.Retry();
        Check(ui._runner.RunCalls == 2, "stale retry after success");
    }),
    ("vault key and editor lock immediately while slow browser cleanup yields to the UI", async () =>
    {
        var ui = new UiFixture();
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = Task.Run(async () => { var pending = ui.Lock(); returned.SetResult(); await pending; });
        await ui._runner.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            Check(!VaultDatabase.Current.IsUnlocked && ui.Cleared, "key/editor remained unlocked during browser cleanup");
            Check(await Task.WhenAny(returned.Task, Task.Delay(300)) == returned.Task, "lock blocked the caller during browser cleanup");
            Check(!ui.Unlock(), "unlock allowed during pending profile cleanup");
        }
        finally { ui._runner.CloseRelease.TrySetResult(); await task.WaitAsync(TimeSpan.FromSeconds(3)); }
        Check(ProfileVaultService.Seals == 1, "profiles not sealed after browser cleanup");
    }),
    ("failed remembered login write remains dirty for fast safe-exit gate", () =>
    {
        var ui = new UiFixture();
        ui._store.FailNextSave = true;
        var result = new AutomationEngine.RunResult();
        result.LoginRecipesUpdated.Add(ui._configuration.Workflows[0].Id);
        ui.PersistRecipes(result);
        Check(ui._editorSession.IsDirty && ui._store.DurableSaves == 0,
            "failed learned-login save was not made pending for exit protection");
        var retry = 0;
        Check(ExitSafety.TryPersistForExit(() => true, () => ui._editorSession.IsDirty,
                () => { retry++; ui._editorSession.TryAcknowledge(ui._editorSession.Revision); return true; }) && retry == 1,
            "dirty remembered login could not be retried on exit");
        return Task.CompletedTask;
    }),
    ("an unfinished final disposal never re-admits browser automation", async () =>
    {
        var ui = new UiFixture();
        ui._finalRunnerDisposeTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        ui.RefreshControls();
        Check(!ui.RunAllButton.IsEnabled && !ui.RunSelectedButton.IsEnabled && !ui.TeachButton.IsEnabled,
            "browser controls were enabled while the prior engine is disposing");
        await ui.Run();
        Check(ui._runner.RunCalls == 0, "hotkey or direct invocation bypassed disposal gate");
    }),
    ("run buttons disable throughout a run and recover after cancellation", async () =>
    {
        var ui = new UiFixture();
        var run = ui.Run();
        await ui._runner.RunEntered.Task;
        try
        {
            Check(!ui.RunAllButton.IsEnabled && !ui.RunSelectedButton.IsEnabled && !ui.RunWorkspaceButton.IsEnabled && ui.StopButton.IsEnabled, "run controls allow duplicate actions");
            ui._runUi.RequestStop();
        }
        finally { ui._runner.RunRelease.TrySetResult(new()); await run; }
        Check(ui.RunAllButton.IsEnabled && ui.RunSelectedButton.IsEnabled && !ui.StopButton.IsEnabled, "controls not restored");
        Check(ui.Notifications.All(n => !n.Contains("Finished")), "cancelled run announced completion");
    }),
    ("workspace Run and Preview require the currently selected saved name", () =>
    {
        var ui = new UiFixture();
        var profile = new WorkspaceProfile { Name = "Morning" };
        ui._configuration.Workspaces.Add(profile);

        ui.RefreshControls();
        Check(!ui.RunWorkspaceButton.IsEnabled && !ui.PreviewWorkspaceButton.IsEnabled,
            "workspace actions enabled with no selected saved profile");

        ui.WorkspaceCombo.SelectedItem = profile;
        ui.WorkspaceNameBox.Text = "  morning ";
        ui.RefreshControls();
        Check(ui.RunWorkspaceButton.IsEnabled && ui.PreviewWorkspaceButton.IsEnabled,
            "valid selected workspace actions unavailable");

        ui.WorkspaceNameBox.Text = "Unsaved name";
        ui.RefreshControls();
        Check(!ui.RunWorkspaceButton.IsEnabled && !ui.PreviewWorkspaceButton.IsEnabled,
            "typing another profile name left a stale workspace action enabled");

        ui.WorkspaceNameBox.Text = "Morning";
        Check(ui._runUi.TryBeginRun(out var heldLease), "failed to admit synthetic UI run");
        ui.RefreshControls();
        Check(!ui.RunWorkspaceButton.IsEnabled && !ui.PreviewWorkspaceButton.IsEnabled,
            "active run allowed another workspace action");
        return Task.CompletedTask;
    }),
    ("modal vault prompt cannot reenter a run before engine IsRunning is set", async () =>
    {
        var ui = new UiFixture();
        VaultDatabase.Current.IsUnlocked = false;
        Task? duplicate = null;
        ui.PromptHook = () => { ui.PromptHook = null; duplicate = ui.Run(); };
        var first = ui.Run();
        await ui._runner.RunEntered.Task;
        try { Check(ui.Prompts == 1, "duplicate trigger opened a second vault prompt"); }
        finally { ui._runner.RunRelease.TrySetResult(new()); await first; if (duplicate is not null) await duplicate; }
    }),
    ("Test this site with no selection never falls through to Run all", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(null);
        ui._runner.RunRelease.SetResult(new());
        await ui.Run(selected: true);
        Check(ui._runner.RunCalls == 0, "missing selection ran unrelated workflows");
    }),
    ("workspace run uses enabled resolved IDs only and failure count is not announced as success", async () =>
    {
        var ui = new UiFixture();
        var disabled = new WebsiteWorkflow { Enabled = false };
        ui._configuration.Workflows.Add(disabled);
        var workspace = new WorkspaceProfile { Name = "NOC", WorkflowIds = new() { Guid.NewGuid(), disabled.Id, ui._configuration.Workflows[0].Id } };
        ui._configuration.Workspaces.Add(workspace);
        ui.WorkspaceCombo.SelectedItem = workspace;
        ui.WorkspaceNameBox.Text = workspace.Name;
        ui._runner.RunRelease.SetResult(new() { FailedCount = 1 });
        await ui.Run(workspace: workspace);
        Check(ui._runner.LastRun.Count == 1 && !ui._runner.IncludeDisabled, "workspace bypassed enabled/missing IDs");
        Check(ui.Notifications.Any(n =>
                n.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("couldn't finish", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("didn’t finish", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("didn't finish", StringComparison.OrdinalIgnoreCase)) &&
              ui.Notifications.All(n => !n.StartsWith("Finished", StringComparison.OrdinalIgnoreCase)) &&
              ui.WorkflowStatusLabel.Text.Contains("Couldn't finish", StringComparison.OrdinalIgnoreCase),
            "failed workflows announced as success or lacked a clear failure status");
    }),
    ("encrypted import while KeePass is open cancels a detached workspace run", async () =>
    {
        var ui = new UiFixture();
        using var database = new SyntheticKeePassDatabase(ui);
        var old = ui._configuration.Workflows[0];
        var workspace = new WorkspaceProfile { Name = "Office", WorkflowIds = new() { old.Id } };
        ui._configuration.Workspaces.Add(workspace);
        ui.WorkspaceCombo.SelectedItem = workspace;
        ui.WorkspaceNameBox.Text = workspace.Name;
        ui.KeePassHook = () =>
        {
            ui._configuration.Workflows.Clear();
            ui._configuration.Workspaces.Clear();
            var imported = new WebsiteWorkflow { Name = "Imported", Enabled = false };
            ui._configuration.Workflows.Add(imported);
            ui._configuration.Workspaces.Add(new WorkspaceProfile
            {
                Name = "Office", WorkflowIds = new() { imported.Id }
            });
            ui._workspaceRevision++;
            ui.WorkspaceCombo.SelectedItem = null;
            ui.WorkspaceNameBox.Clear();
        };
        ui._runner.RunRelease.SetResult(new());
        await ui.Run(workspace: workspace);
        Check(ui._runner.RunCalls == 0 && ui._keepassMasterPassword is null,
            "stale pre-import workflow reached the execution engine or retained KeePass secret");
        Check(ui._configuration.Workflows.Single().Name == "Imported" &&
            ui._configuration.Workspaces.Single().WorkflowIds
                .SequenceEqual(new[] { ui._configuration.Workflows.Single().Id }),
            "canceled old run mutated imported workflow membership");
    }),
    ("import during KeePass cancels an old run-all request", async () =>
    {
        var ui = new UiFixture();
        using var database = new SyntheticKeePassDatabase(ui);
        ui.KeePassHook = () =>
        {
            ui._configuration.Workflows.Clear();
            ui._configuration.Workflows.Add(new WebsiteWorkflow { Name = "Replacement" });
            ui._workspaceRevision++;
        };
        ui._runner.RunRelease.SetResult(new());
        await ui.Run();
        Check(ui._runner.RunCalls == 0 && ui._keepassMasterPassword is null,
            "run-all dispatched a detached previous workflow after import");
    }),
    ("an unlock dialog open across Windows lock must not reauthorize the vault", () =>
    {
        var ui = new UiFixture();
        VaultDatabase.Current.IsUnlocked = false;
        ui.UnlockHook = () => { ui._windowsLocked = true; VaultDatabase.Current.Lock(); };
        Check(!ui.Unlock() && !VaultDatabase.Current.IsUnlocked && ui._master.Verifications == 0, "dialog authorized after Windows locked");
        return Task.CompletedTask;
    }),
    ("modeless Teach saves to its original workflow after selection changes", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var other = new WebsiteWorkflow();
        ui._configuration.Workflows.Add(other);
        var teaching = ui.Teach(original);
        ui._editorSession.Select(other);
        ui.RecorderResult.SetResult(true);
        await teaching;
        Check(original.Steps.Count == 1 && other.Steps.Count == 0 && ui._store.Saves == 1, "Teach retargeted the selection");
    }),
    ("LIFE-R03 lock closes modeless recorder and waits for whole Teach task", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        ui._runner.CloseRelease.SetResult();
        var teaching = AsyncVoidTracker.Run(ui.Record);
        Check(ui.Recorder is not null && ui._teachUi.ActiveTask is { IsCompleted: false },
            "LIFE-R03 fixture failed to hold full recording operation");
        var active = ui._teachUi.ActiveTask;
        await ui.Lock().WaitAsync(TimeSpan.FromSeconds(3));
        await teaching.WaitAsync(TimeSpan.FromSeconds(3));
        Check(ui.Recorder!.ClosedByLock && active!.IsCompleted && !ui._teachUi.IsBusy &&
              ui._store.DurableSaves == 0 && ProfileVaultService.Seals == 1,
            "LIFE-R03 lock left live recorder or sealed before its completion");
    }),
    ("LIFE-R03 browser cleanup cannot seal profiles until recorder callbacks drain", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        ui.RecorderDrainRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ui._runner.CloseRelease.SetResult();
        var recording = AsyncVoidTracker.Run(ui.Record);
        Check(ui.Recorder is not null, "fixture did not open recorder");
        var locking = ui.Lock();
        await ui._runner.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(!locking.IsCompleted && ProfileVaultService.Seals == 0 &&
              ui._teachUi.ActiveTask is { IsCompleted: false },
              "LIFE-R03 browser close bypassed pending recorder callback drain");
        ui.RecorderDrainRelease.TrySetResult();
        await Task.WhenAll(recording, locking).WaitAsync(TimeSpan.FromSeconds(3));
        Check(ProfileVaultService.Seals == 1 && !ui._vaultLockInProgress,
            "LIFE-R03 profiles were not sealed after owned callback drain");
    }),
    ("LIFE-R03 active Teach represents the entire modeless recorder lifetime", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        var pending = AsyncVoidTracker.Run(ui.Record);
        Check(ui.Recorder is not null && !pending.IsCompleted,
            "LIFE-R03 fixture must reach a modeless recorder before completing");
        var task = ui._teachUi.ActiveTask;
        try
        {
            Check(task is { IsCompleted: false },
                "LIFE-R03 active task ended at page acquisition while recorder was still open");
        }
        finally
        {
            ui.RecorderResult.TrySetResult(false);
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Check(ui._teachUi.ActiveTask is null && !ui._teachUi.IsBusy,
            "LIFE-R03 completion did not release ownership");
    }),
    ("LIFE-R01 modeless Teach refuses same-ID imported replacement", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var teaching = ui.Teach(original);
        var replacement = new WebsiteWorkflow { Id = original.Id, Name = "Imported same-ID replacement" };
        ui._configuration.Workflows[0] = replacement;
        ui._workspaceRevision++;
        ui._editorSession.Select(replacement);
        ui.RecorderResult.SetResult(true);
        await teaching;
        Check(original.Steps.Count == 0 && replacement.Steps.Count == 0 &&
              ui._store.DurableSaves == 0,
            "LIFE-R01 a stale recorder wrote to an imported same-ID workflow");
    }),
    ("LIFE-R01 changing configuration revision during Teach discards pending actions", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var teaching = ui.Teach(original);
        ui._workspaceRevision++;
        ui.RecorderResult.SetResult(true);
        await teaching;
        Check(original.Steps.Count == 0 && ui._store.DurableSaves == 0,
            "LIFE-R01 recorder saved under a superseded configuration revision");
    }),
    ("LIFE-R01 vault relock/unlock cannot authorize a recorder from previous session", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var teaching = ui.Teach(original);
        VaultDatabase.Current.Lock();
        VaultDatabase.Current.IsUnlocked = true; // synthetic new successful unlock
        ui.RecorderResult.SetResult(true);
        await teaching;
        Check(original.Steps.Count == 0 && ui._store.DurableSaves == 0,
            "LIFE-R01 recorder borrowed a new vault session");
    }),
    ("modeless Teach discards pending clicks when vault authorization disappears", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var teaching = ui.Teach(original);
        VaultDatabase.Current.Lock();
        ui.RecorderResult.SetResult(true);
        await teaching;
        Check(original.Steps.Count == 0 && ui._store.Saves == 0, "Teach attempted persistence after lock");
    }),
    ("vault revoked during a KeePass prompt prevents engine launch and clears the pending password", async () =>
    {
        var ui = new UiFixture();
        using var database = new SyntheticKeePassDatabase(ui);
        ui.KeePassHook = () => { ui._keepassMasterPassword = "fixture-only"; VaultDatabase.Current.Lock(); };
        ui._runner.RunRelease.SetResult(new());
        await ui.Run();
        Check(ui._runner.RunCalls == 0 && ui._keepassMasterPassword is null, "run launched or retained pending password after vault lock");
    }),
    ("policy denied credential status is unavailable, not an empty vault or KeePass fallback", () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        workflow.KeepassEntryPath = "synthetic";
        VaultDatabase.Current.Credentials[workflow.Id] = new("old-user", "old-password");
        using var policy = EnterprisePolicy.UseProviderForTesting(() => new Dictionary<string, object?> { ["DisableCredentialStorage"] = 1 });
        Check(ui.Status(workflow).Contains("organization"), "status did not report organization denial");
        Check(!ui.NeedsKeePass(workflow), "denied local credential fell back to KeePass");
        ui.Load(workflow);
        Check(ui._loadedCredentialWorkflowId is null, "denied editor authorized a new credential");
        return Task.CompletedTask;
    }),
    ("credential save uses durable encrypted configuration storage", () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        ui._loadedCredentialWorkflowId = workflow.Id;
        ui.PasswordWebsiteCombo.SelectedItem = workflow;
        ui.UsernameBox.Text = "synthetic-user";
        ui.PasswordInput.Password = "synthetic-password";
        ui.SaveCredential();
        Check(ui._store.DurableSaves == 1 &&
            VaultDatabase.Current.Credentials[workflow.Id].Password == "synthetic-password",
            "credential success did not require a durable config write");
        return Task.CompletedTask;
    }),
    ("website credentials are isolated by workflow ID", () =>
    {
        var ui = new UiFixture();
        var first = ui._configuration.Workflows[0];
        first.Name = "Nextcloud";
        var second = new WebsiteWorkflow { Name = "ThousandEyes" };
        ui._configuration.Workflows.Add(second);
        VaultDatabase.Current.Credentials[first.Id] = new("first@example.invalid", "first-only-secret");
        VaultDatabase.Current.Credentials[second.Id] = new("second@example.invalid", "second-only-secret");

        ui._editorSession.Select(second);
        ui.PasswordWebsiteCombo.SelectedItem = second;
        ui._loadedCredentialWorkflowId = second.Id;
        ui.UsernameBox.Text = "changed@example.invalid";
        ui.PasswordInput.Password = "new-second-secret";
        ui.SaveCredential();
        Check(VaultDatabase.Current.Credentials[first.Id] ==
              new SiteCredential("first@example.invalid", "first-only-secret") &&
              VaultDatabase.Current.Credentials[second.Id] ==
              new SiteCredential("changed@example.invalid", "new-second-secret"),
              "saving one website changed an unrelated website login");
        return Task.CompletedTask;
    }),
    ("website credentials cannot save to a different selected account", () =>
    {
        var ui = new UiFixture();
        var first = ui._configuration.Workflows[0];
        var second = new WebsiteWorkflow { Name = "Another account" };
        ui._configuration.Workflows.Add(second);
        VaultDatabase.Current.Credentials[first.Id] = new("first@example.invalid", "original-secret");
        ui._editorSession.Select(first);
        ui.PasswordWebsiteCombo.SelectedItem = second;
        ui._loadedCredentialWorkflowId = first.Id;
        ui.UsernameBox.Text = "incorrect-account@example.invalid";
        ui.SaveCredential();
        Check(VaultDatabase.Current.Credentials[first.Id] ==
              new SiteCredential("first@example.invalid", "original-secret") &&
              !VaultDatabase.Current.Credentials.ContainsKey(second.Id),
              "mismatched selection changed one website credential");
        return Task.CompletedTask;
    }),
    ("SSO workflows never request a KeePass password", () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        workflow.AutoLogin = true; workflow.LoginMode = "SSO"; workflow.KeepassEntryPath = "synthetic";
        Check(!ui.NeedsKeePass(workflow), "SSO requested KeePass credentials");
        return Task.CompletedTask;
    }),
    ("disabled fill preserves an existing credential when saving blank replacement fields", () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        var selected = ui._editorSession.Selection ??
            throw new InvalidOperationException("Fixture expected a selected workflow");
        var id = selected.Id;
        VaultDatabase.Current.Credentials[id] = new("old-user", "old-password");
        ui._loadedCredentialWorkflowId = id;
        using var policy = EnterprisePolicy.UseProviderForTesting(() => new Dictionary<string, object?> { ["DisableCredentialFill"] = 1 });
        ui.PasswordWebsiteCombo.SelectedItem = ui._editorSession.Selection;
        ui.UsernameBox.Text = "replacement";
        ui.SaveCredential();
        Check(VaultDatabase.Current.Credentials[id].Username == "old-user" && ui._store.Saves == 0, "denied read overwrote saved credential");
        Check(MessageBox.Messages.Any(n => n.Contains("organization")), "policy save denial was not explained");
        return Task.CompletedTask;
    }),
    ("fresh automation policy after the KeePass modal prevents dispatch", async () =>
    {
        var ui = new UiFixture();
        var values = new Dictionary<string, object?>();
        using var policy = EnterprisePolicy.UseProviderForTesting(() => values);
        using var database = new SyntheticKeePassDatabase(ui);
        ui.KeePassHook = () => values["DisableAutomation"] = 1;
        ui._runner.RunRelease.SetResult(new());
        await ui.Run();
        Check(ui._runner.RunCalls == 0, "stale policy allowed run dispatch");
    }),
    ("fresh Teach policy discards pending modeless clicks and prevents repair launch", async () =>
    {
        var ui = new UiFixture();
        var values = new Dictionary<string, object?>();
        using var policy = EnterprisePolicy.UseProviderForTesting(() => values);
        var original = ui._configuration.Workflows[0];
        var pending = ui.Teach(original);
        values["DisableTeach"] = 1;
        ui.RecorderResult.SetResult(true);
        await pending;
        Check(original.Steps.Count == 0 && ui._store.Saves == 0, "Teach saved after policy revocation");
        await ui.Repair();
        Check(ui._runner.TeachCalls == 0, "repair launched under denied Teach policy");
    }),
    ("SSO modal rechecks cancellation, vault authorization and fresh host policy before approval", async () =>
    {
        foreach (var denial in new[] { "cancel", "lock", "policy" })
        {
            var ui = new UiFixture();
            var workflow = ui._configuration.Workflows[0];
            workflow.StartUrl = "https://site.example";
            Check(ui._runUi.TryBeginRun(out var syntheticLease), "synthetic operation already active");
        Check(ui._runUi.AttachCancellation(syntheticLease, new CancellationTokenSource()), "synthetic token not owned");
            var values = new Dictionary<string, object?>();
            using var policy = EnterprisePolicy.UseProviderForTesting(() => values);
            // Explicit Allow is simulated, then authorization is revoked
            // while the modal pumps the dispatcher. Production must deny.
            PasswordOriginApprovalWindow.Result = true;
            PasswordOriginApprovalWindow.Hook = () => { if (denial == "cancel") ui._runUi.RequestStop(); else if (denial == "lock") VaultDatabase.Current.Lock(); else values["AllowedHosts"] = "site.example"; };
            Check(!await ui.Approve(workflow, "https://idp.example"), "SSO approved after " + denial);
            Check(workflow.ApprovedLoginOrigins.Count == 0 && ui._store.Saves == 0, "SSO persisted after " + denial);
        }
    }),
    ("cross-origin dialog defaults to denial and commits only after explicit Allow", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        workflow.StartUrl = "https://site.example";
        Check(ui._runUi.TryBeginRun(out var lease), "synthetic run lease missing");
        Check(ui._runUi.AttachCancellation(lease, new CancellationTokenSource()), "synthetic token missing");
        PasswordOriginApprovalWindow.Result = false;
        Check(!await ui.Approve(workflow, "https://idp.example") &&
              workflow.ApprovedLoginOrigins.Count == 0 && ui._store.Saves == 0,
              "dismissed cross-origin modal persisted a password-site authorization");
        PasswordOriginApprovalWindow.Result = true;
        Check(await ui.Approve(workflow, "https://idp.example") &&
              workflow.ApprovedLoginOrigins.Contains("https://idp.example") &&
              ui._store.Saves == 1 && workflow.PasswordCredentialOrigin == "https://idp.example",
              "explicitly approved origin was not saved or linked to this workflow");
    }),
    ("diagnostics redact secrets, preserve mixed outcomes and distinguish cancellation", async () =>
    {
        const string sentinel = "SENTINEL-secret-user-987";
        var dangerous = "Firefox automation error https://site.invalid/?token=" + sentinel +
            "\nAuthorization: Bearer " + sentinel;
        var tray = RunOutcomeSummary.TrayDetail(1, 0, 0, null, dangerous);
        Check(!tray.Contains(sentinel, StringComparison.Ordinal) &&
            !tray.Contains("token=", StringComparison.Ordinal) &&
            tray.Contains("browser", StringComparison.OrdinalIgnoreCase),
            "single failure remains useful without leaking driver text");
        var unknown = RunIssueNotice.FromLoginCodeMessage("unknown:" + sentinel);
        Check(!unknown.Contains(sentinel, StringComparison.Ordinal) &&
            unknown.Contains("check the browser", StringComparison.OrdinalIgnoreCase),
            "unknown-code fallback cannot expose source text");
        var mixed = RunOutcomeSummary.TrayDetail(1, 1, 1, dangerous, dangerous);
        Check(!mixed.Contains(sentinel, StringComparison.Ordinal) &&
            !mixed.Contains("saved sites and passwords are fine", StringComparison.OrdinalIgnoreCase),
            "mixed failure outcomes cannot assert storage integrity");
        Check(RunIssueNotice.SafeProgress(dangerous) == "Working…" &&
            RunIssueNotice.Message(RunIssueCode.Cancelled).Contains("Stopped"),
            "non-engine phases and cancel statuses are distinct");
        await Task.CompletedTask;
    }),
    ("SSO consent denies selection ABA, same-ID import, revised editor and storage rejection", async () =>
    {
        foreach (var mode in new[] { "selection-aba", "replacement", "editor-change", "storage-rejection" })
        {
            var ui = new UiFixture();
            var workflow = ui._configuration.Workflows[0];
            workflow.StartUrl = "https://site.example";
            ui._editorSession.Select(workflow);
            Check(ui._runUi.TryBeginRun(out var lease), "test run admission");
            Check(ui._runUi.AttachCancellation(lease, new CancellationTokenSource()), "test token attached");
            PasswordOriginApprovalWindow.Result = true;
            if (mode == "storage-rejection") ui._store.FailNextSave = true;
            PasswordOriginApprovalWindow.Hook = () =>
            {
                if (mode == "selection-aba")
                {
                    ui._editorSession.Select(new WebsiteWorkflow());
                    ui._editorSession.Select(workflow);
                }
                if (mode == "replacement")
                    ui._configuration.Workflows[0] = new WebsiteWorkflow { Id = workflow.Id };
                if (mode == "editor-change") ui._editorSession.MarkEdited();
            };
            Check(!await ui.Approve(workflow, "https://idp.example"),
                "stale consent or storage failure cannot approve");
            Check(workflow.PasswordCredentialOrigin == "" &&
                !workflow.ApprovedLoginOrigins.Contains("https://idp.example") &&
                ui._store.Saves == 0,
                "stale consent or rejected store cannot publish a grant");
        }
    }),
    ("SSO consent preserves unrelated dirty edits and revokes lock/unlock authority", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        workflow.StartUrl = "https://site.example";
        ui._editorSession.Select(workflow);
        ui._editorSession.MarkEdited();
        Check(ui._runUi.TryBeginRun(out var lease), "test run admission");
        Check(ui._runUi.AttachCancellation(lease, new CancellationTokenSource()), "test token attached");
        PasswordOriginApprovalWindow.Result = true;
        PasswordOriginApprovalWindow.Hook = null;
        Check(await ui.Approve(workflow, "https://idp.example") &&
            ui._editorSession.IsDirty && ui._store.DurableSaves == 1,
            "durable approval cannot acknowledge pending edits");
        var ui2 = new UiFixture();
        var flow2 = ui2._configuration.Workflows[0];
        flow2.StartUrl = "https://site.example";
        Check(ui2._runUi.TryBeginRun(out var lease2), "second test run admission");
        Check(ui2._runUi.AttachCancellation(lease2, new CancellationTokenSource()), "second token attached");
        PasswordOriginApprovalWindow.Result = true;
        PasswordOriginApprovalWindow.Hook = () =>
        {
            VaultDatabase.Current.Lock();
            VaultDatabase.Current.IsUnlocked = true;
        };
        Check(!await ui2.Approve(flow2, "https://idp.example") &&
            ui2._store.Saves == 0 && flow2.PasswordCredentialOrigin == "",
            "lock/unlock invalidates old vault generation");
    }),
    ("77-P1 username approval never grants a password destination", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        workflow.StartUrl = "https://initial.test";
        ui._editorSession.Select(workflow);
        Check(ui._runUi.TryBeginRun(out var lease), "approval test admits a run");
        Check(ui._runUi.AttachCancellation(lease, new CancellationTokenSource()), "approval test attaches cancellation");
        PasswordOriginApprovalWindow.Result = true;
        Check(await ui.ApproveUsername(workflow, "https://idp.test"),
            "username origin approval must be durable");
        Check(ui._store.DurableSaves == 1 &&
            workflow.ApprovedLoginOrigins.Contains("https://idp.test") &&
            string.IsNullOrEmpty(workflow.PasswordCredentialOrigin),
            "username approval must not change PasswordCredentialOrigin");
        PasswordOriginApprovalWindow.Result = false;
        Check(!await ui.Approve(workflow, "https://password.test") &&
            string.IsNullOrEmpty(workflow.PasswordCredentialOrigin),
            "denied password destination cannot use prior username authorization");
    }),
    ("77-P1 stale UI approval cannot borrow a subsequent run's lease", async () =>
    {
        var ui = new UiFixture();
        var flow = ui._configuration.Workflows[0];
        flow.StartUrl = "https://initial.test";
        ui._editorSession.Select(flow);
        Check(ui._runUi.TryBeginRun(out var lease1), "first run admitted");
        using var ct1 = new CancellationTokenSource();
        Check(ui._runUi.AttachCancellation(lease1, ct1), "first token attached");
        PasswordOriginApprovalWindow.Result = true;
        ui.Dispatcher.DelayInvocations = true;
        var old = ui.ApproveWithToken(flow, "https://other.test", ct1.Token);
        Check(ui.Dispatcher.Pending.Count == 1, "real adapter was queued");
        Check(ui._runUi.Complete(lease1), "old run lease released");
        Check(ui._runUi.TryBeginRun(out var lease2),
            "newer run takes a distinct lease");
        using var ct2 = new CancellationTokenSource();
        Check(ui._runUi.AttachCancellation(lease2, ct2), "second token attached");
        ui.Dispatcher.Pending.Dequeue()();
        Check(!await old && ui._store.Saves == 0 &&
            string.IsNullOrEmpty(flow.PasswordCredentialOrigin),
            "queued old-run approval must refuse without a modal or write");
    }),
    ("78-P1 linked engine token authorizes legitimate consent, not the UI parent token", async () =>
    {
        var ui = new UiFixture();
        var flow = ui._configuration.Workflows[0];
        flow.StartUrl = "https://initial.test";
        ui._editorSession.Select(flow);
        Check(ui._runUi.TryBeginRun(out var lease), "linked token run admitted");
        using var parent = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
        Check(ui._runUi.AttachCancellation(lease, parent), "parent token attached");
        ui._runner.ActiveRunToken = linked.Token;
        PasswordOriginApprovalWindow.Result = true;
        Check(!await ui.ApproveWithToken(flow, "https://idp.test", parent.Token) &&
            ui._store.Saves == 0, "a UI parent token cannot impersonate the engine-linked run token");
        Check(await ui.ApproveWithToken(flow, "https://idp.test", linked.Token) &&
            ui._store.Saves == 1 &&
            flow.PasswordCredentialOrigin == "https://idp.test",
            "the genuine engine-linked token can commit consent while its UI source is active");
        parent.Cancel();
        Check(!await ui.ApproveWithToken(flow, "https://another.test", linked.Token) &&
            ui._store.Saves == 1,
            "cancelled source invalidates the authorized linked run");
    }),
    ("77-P1 approval requires the originating cancellation token", async () =>
    {
        var ui = new UiFixture();
        var flow = ui._configuration.Workflows[0];
        flow.StartUrl = "https://initial.test";
        ui._editorSession.Select(flow);
        Check(ui._runUi.TryBeginRun(out var lease), "approval run admitted");
        using var real = new CancellationTokenSource();
        using var wrong = new CancellationTokenSource();
        Check(ui._runUi.AttachCancellation(lease, real), "real token attached");
        PasswordOriginApprovalWindow.Result = true;
        Check(!await ui.ApproveWithToken(flow, "https://other.test", wrong.Token) &&
            ui._store.Saves == 0, "another operation's token cannot authorize this run");
    }),
    ("mixed login attention and failed steps retain failure counts and select duplicate names by ID without rerun", async () =>
    {
        var ui = new UiFixture();
        var first = ui._configuration.Workflows[0];
        var second = new WebsiteWorkflow { Name = first.Name };
        ui._configuration.Workflows.Add(second);
        MessageBox.Result = MessageBoxResult.No;
        var result = new AutomationEngine.RunResult { FailedCount = 1 };
        result.LoginNeedsAttention.Add(new(first.Id, first.Name, "Synthetic sign-in attention"));
        result.StepsNeedAttention.Add(new(second.Id, second.Name, "Click"));
        ui._runner.RunRelease.SetResult(result);
        await ui.Run();
        Check(ui.Notifications.Any(n =>
                n.Contains("didn't finish", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("didn’t finish", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("try again", StringComparison.OrdinalIgnoreCase)),
            "login attention hid failures");
        Check(ui.WorkflowStatusLabel.Text.Contains("Couldn't finish", StringComparison.OrdinalIgnoreCase) ||
              ui.WorkflowStatusLabel.Text.Contains("quick look", StringComparison.OrdinalIgnoreCase) ||
              ui.WorkflowStatusLabel.Text.Contains("Almost there", StringComparison.OrdinalIgnoreCase),
            "final status hid failure count");
        Check(ReferenceEquals(ui.WorkflowList.SelectedItem, second), "failed step selected duplicate workflow by name");
        Check(ui._runner.RunCalls == 1 && ui._runner.TeachCalls == 0, "repair auto-ran automation");
    }),
    ("workflow status is queued without blocking and stale callbacks cannot overwrite final status", () =>
    {
        var ui = new UiFixture();
        Check(ui._runUi.TryBeginRun(out var statusLease), "status fixture lease not granted");
        Check(ui._runUi.AttachCancellation(statusLease, new CancellationTokenSource()) &&
              ui._runUi.BeginStatus(statusLease), "status fixture not active");
        var method = typeof(UiFixture).GetMethod("QueueWorkflowStatus", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Check(method is not null, "engine workflow status is not wired through a dispatcher method");
        method!.Invoke(ui, new object[] { "duplicate display name", AutomationEngine.WorkflowRunState.WaitingForSignIn });
        Check(ui.Dispatcher.Pending.Count == 1 && ui.WorkflowStatusLabel.Text == "", "status update blocked or bypassed dispatcher");
        ui.Dispatcher.Pending.Dequeue()();
        Check(ui.WorkflowStatusLabel.Text.Contains("browser", StringComparison.OrdinalIgnoreCase) ||
              ui.WorkflowStatusLabel.Text.Contains("Check", StringComparison.OrdinalIgnoreCase),
            "workflow attention status missing");
        method.Invoke(ui, new object[] { "duplicate display name", AutomationEngine.WorkflowRunState.Completed });
        ui._runUi.Complete(statusLease);
        ui.WorkflowStatusLabel.Text = "Final failed summary";
        ui.Dispatcher.Pending.Dequeue()();
        Check(ui.WorkflowStatusLabel.Text == "Final failed summary", "queued status overwrote final summary");
        return Task.CompletedTask;
    }),
    ("Auto None and SSO UI choices round-trip exact persisted login modes", () =>
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var index = typeof(UiFixture).GetMethod("LoginModeIndex", flags);
        var selected = typeof(UiFixture).GetMethod("SelectedLoginMode", flags);
        Check(index is not null && selected is not null, "exact login mode UI mapping is missing");
        foreach (var mode in new[] { "Auto", "None", "SSO" })
            Check((string)selected!.Invoke(null, new[] { index!.Invoke(null, new object[] { mode }) })! == mode, "login mode changed on save: " + mode);
        var xaml = System.Xml.Linq.XDocument.Load("LaunchFlow/UI/Shell/MainWindow.xaml");
        var combo = xaml.Descendants().Single(e => (string?)e.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "LoginModeCombo");
        Check((string?)combo.Attribute("Visibility") != "Collapsed" && combo.Elements().Count() == 3, "SSO choice is hidden or missing");
        return Task.CompletedTask;
    }),
    ("fatal and dispatcher callbacks revoke keys but never seal potentially live profiles", () =>
    {
        foreach (var fatal in new[] { false, true })
        {
            _ = new UiFixture();
            var crash = new CrashFixture();
            var args = new FailureArgs();
            if (fatal) crash.FatalFailure(args); else crash.DispatcherFailure(args);
            Check(!VaultDatabase.Current.IsUnlocked, "crash retained vault authorization");
            Check(ProfileVaultService.Seals == 0, "crash callback sealed live profiles without an engine barrier");
            Check(MessageBox.Messages.All(n => !n.Contains("synthetic-private-error")), "crash exposed exception payload");
        }
        return Task.CompletedTask;
    }),
    ("KeePass entry selection rechecks policy after listing entries and cannot persist a denied fallback", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui._keepassMasterPassword = "synthetic-list-only";
            var values = new Dictionary<string, object?>();
            using var policy = EnterprisePolicy.UseProviderForTesting(() => values);
            var pending = AsyncVoidTracker.Run(() => ui.ChooseEntry());
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            values["DisableCredentialStorage"] = 1;
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            var selected = ui._editorSession.Selection ??
                throw new InvalidOperationException("Fixture lost its selected workflow");
            Check(ui._store.Saves == 0 && string.IsNullOrEmpty(selected.KeepassEntryPath), "KeePass selection persisted after policy denial");
            Check(ui._keepassMasterPassword is null, "KeePass retained password after policy denial");
        }
        finally { File.Delete(database); }
    }),
    ("KeePass selection commits for the original owner and ignores superseded configuration", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        ui._editorSession.Select(original);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui.KeePassKeyBox.Text = "key-a";
            ui._keepassMasterPassword = "synthetic-list-only";
            var pending = AsyncVoidTracker.Run(() => ui.ChooseEntry());
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var replacement = new Configuration { Workflows = new() { new WebsiteWorkflow { Id = original.Id, Name = "replaced" } } };
            typeof(UiFixture).GetField("_configuration")!.SetValue(ui, replacement);
            ui._editorSession.Select(replacement.Workflows[0]);
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 0 && string.IsNullOrEmpty(original.KeepassEntryPath),
                "stale KeePass completion does not publish into a replaced configuration");
            Check(string.IsNullOrEmpty(replacement.Workflows[0].KeepassEntryPath),
                "replaced workflow GUID alone cannot inherit a stale KeePass selection");
        }
        finally { File.Delete(database); }
    }),
    ("KeePass selection refuses when vault session generation changes during listing", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui._keepassMasterPassword = "synthetic-list-only";
            var pending = AsyncVoidTracker.Run(() => ui.ChooseEntry());
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            VaultDatabase.Current.Lock();
            VaultDatabase.Current.IsUnlocked = true; // new SessionGeneration
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 0 &&
                string.IsNullOrEmpty(ui._configuration.Workflows[0].KeepassEntryPath),
                "KeePass selection after session change does not commit");
        }
        finally { File.Delete(database); }
    }),
    ("75-R2 healthy KeePass selection with real change notifications keeps cache, status and revision", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            var revision = ui._editorSession.Revision;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 1 && workflow.KeepassEntryPath == "synthetic-entry",
                "native-equivalent TextChanged still permits exactly one durable selection");
            Check(ui._keepassMasterPassword is not null &&
                ui.CredentialStatus.Text.Contains("KeePassXC", StringComparison.Ordinal) &&
                ui.KeepassEntryBox.Text == "synthetic-entry",
                "approved selection presents its own cache and current credential status");
            Check(ui._editorSession.Revision == revision && !ui._loadingEditor,
                "owned entry presentation did not create a competing dirty revision");
        }
        finally { File.Delete(database); }
    }),
    ("75-R2 automatic KeePass database discovery continues to picker and autosaves on cancel", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        var database = Path.GetTempFileName();
        try
        {
            KeePassXcService.Databases.Add(new(database));
            KeePassEntryPickerWindow.Result = false;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui.KeePassDbBox.Text == database && ui._editorSession.IsDirty &&
                ui._autoSaveTimer.Running && ui._autoSaveSchedule.Changes >= 1,
                "discovering a database is an owned, normally autosaved setting change");
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 0 &&
                string.IsNullOrEmpty(ui._configuration.Workflows[0].KeepassEntryPath),
                "cancel after discovery does not silently commit a picker choice");
        }
        finally { File.Delete(database); }
    }),
    ("75-R2 selected local credential retains precedence warning after owned entry presentation", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        VaultDatabase.Current.Credentials[workflow.Id] = new SiteCredential("synthetic-user", "synthetic-password");
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 1 &&
                ui.CredentialStatus.Text.Contains("used first", StringComparison.Ordinal) &&
                MessageBox.Messages.Any(x => x.Contains("takes priority", StringComparison.Ordinal)),
                "local password precedence remains visible after published entry");
        }
        finally { File.Delete(database); }
    }),
    ("credential removal during KeePass listing cannot resurrect the removed login mapping", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        ui.PasswordWebsiteCombo.SelectedItem = workflow;
        workflow.KeepassEntryPath = "previous-entry";
        ui.KeepassEntryBox.Text = workflow.KeepassEntryPath;
        VaultDatabase.Current.Credentials[workflow.Id] = new("synthetic-user", "synthetic-password");
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            ui.ClearCredential();
            Check(!ui._vault.Has(workflow.Id) && !workflow.AutoLogin && workflow.LoginMode == "None" &&
                string.IsNullOrEmpty(workflow.KeepassEntryPath), "removal control did not clear the login");
            KeePassXcService.ListRelease.SetResult(new() { "pending-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 1 && string.IsNullOrEmpty(workflow.KeepassEntryPath) &&
                string.IsNullOrEmpty(ui.KeepassEntryBox.Text) && ui._keepassMasterPassword is null &&
                ui.CredentialStatus.Text == "No password saved" && !ui.NeedsKeePass(workflow),
                "pending chooser resurrected a removed mapping/cache/status after successful deletion");
        }
        finally { File.Delete(database); }
    }),
    ("KeePass precedence guidance explains the complete explicit switch after removal", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        ui.PasswordWebsiteCombo.SelectedItem = workflow;
        VaultDatabase.Current.Credentials[workflow.Id] = new("synthetic-user", "synthetic-password");
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "selected-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._vault.Has(workflow.Id) && !ui.NeedsKeePass(workflow),
                "choosing KeePass silently removed the higher-priority local login");
            var guidance = MessageBox.Messages.Single(x => x.Contains("takes priority", StringComparison.Ordinal));
            ui.ClearCredential();
            Check(!ui._vault.Has(workflow.Id) && string.IsNullOrEmpty(workflow.KeepassEntryPath) &&
                !workflow.AutoLogin && workflow.LoginMode == "None" && !ui.NeedsKeePass(workflow),
                "following removal did not retain the clear-all deletion contract");
            Check(guidance.Contains("choose the KeePassXC login again", StringComparison.Ordinal) &&
                guidance.Contains("select Saved password", StringComparison.Ordinal),
                "switch guidance ends at destructive removal without reselect and explicit Auto activation");
            KeePassXcService.ListEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            KeePassXcService.ListRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var reselect = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "selected-entry" });
            await reselect.WaitAsync(TimeSpan.FromSeconds(3));
            Check(workflow.KeepassEntryPath == "selected-entry" && !workflow.AutoLogin &&
                workflow.LoginMode == "None" && !ui.NeedsKeePass(workflow),
                "reselection implicitly reenabled login after removal");
            // Explicit Saved password mode is a separate user choice, not a
            // side effect of selecting or removing credentials.
            workflow.LoginMode = "Auto";
            workflow.AutoLogin = true;
            Check(ui.NeedsKeePass(workflow) && ui.EnsureKeePass() && ui._store.DurableSaves == 3,
                "explicit reselect and Saved password mode did not restore KeePass run admission");
        }
        finally { File.Delete(database); }
    }),
    ("declined credential removal preserves a pending authorized KeePass selection", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        ui.PasswordWebsiteCombo.SelectedItem = workflow;
        VaultDatabase.Current.Credentials[workflow.Id] = new("synthetic-user", "synthetic-password");
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            MessageBox.Result = MessageBoxResult.No;
            ui.ClearCredential();
            KeePassXcService.ListRelease.SetResult(new() { "selected-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._vault.Has(workflow.Id) && workflow.AutoLogin && workflow.LoginMode == "Auto" &&
                workflow.KeepassEntryPath == "selected-entry" && ui._store.DurableSaves == 1 &&
                ui._keepassMasterPassword is not null && !ui.NeedsKeePass(workflow),
                "declined removal invalidated a valid chooser or changed local credential precedence");
        }
        finally { File.Delete(database); }
    }),
    ("key-only empty authorization survives picker to actual credential consumer with local precedence", async () =>
    {
        var ui = new UiFixture { KeePassPromptSecret = "" };
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui.KeePassKeyBox.Text = "public-fixture-key-path";
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "selected-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(KeePassXcService.ListUsedEmptyAuthorization && ui._keepassMasterPassword == "" &&
                ui.NeedsKeePass(workflow) && ui.EnsureKeePass() && ui.KeePassPrompts == 1,
                "empty key-only authorization was treated as absent and reprompted");
            var expected = new SiteCredential("synthetic-key-user", "synthetic-key-password");
            KeePassXcService.ReadResult = expected;
            Check(ui._vault.Read(workflow, ui._configuration, ui._keepassMasterPassword) == expected &&
                KeePassXcService.ReadCalls == 1 && KeePassXcService.ReadUsedEmptyAuthorization,
                "actual CredentialVault consumer lost the key-only authorization");
            var local = new SiteCredential("synthetic-local-user", "synthetic-local-password");
            VaultDatabase.Current.Credentials[workflow.Id] = local;
            Check(!ui.NeedsKeePass(workflow) &&
                ui._vault.Read(workflow, ui._configuration, ui._keepassMasterPassword) == local &&
                KeePassXcService.ReadCalls == 1, "local credential no longer takes priority over KeePass");
        }
        finally { File.Delete(database); }
    }),
    ("canceled KeePass prompt and picker preserve previous mapping and never publish authorization", async () =>
    {
        foreach (var cancelAtPrompt in new[] { true, false })
        {
            var ui = new UiFixture { KeePassPromptResult = !cancelAtPrompt };
            var workflow = ui._configuration.Workflows[0];
            ui._editorSession.Select(workflow);
            workflow.KeepassEntryPath = "previous-entry";
            ui.KeepassEntryBox.Text = workflow.KeepassEntryPath;
            var database = Path.GetTempFileName();
            try
            {
                ui.KeePassDbBox.Text = database;
                ui.CredentialStatus.Text = "previous-status";
                KeePassEntryPickerWindow.Result = false;
                var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
                if (!cancelAtPrompt)
                {
                    await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    KeePassXcService.ListRelease.SetResult(new() { "unselected-entry" });
                }
                await pending.WaitAsync(TimeSpan.FromSeconds(3));
                Check(ui._store.DurableSaves == 0 && workflow.KeepassEntryPath == "previous-entry" &&
                    ui.KeepassEntryBox.Text == "previous-entry" && ui._keepassMasterPassword is null &&
                    ui.CredentialStatus.Text == "previous-status" &&
                    KeePassXcService.ListEntered.Task.IsCompleted != cancelAtPrompt,
                    "cancel changed the mapping/status/cache or entered listing before authorization");
            }
            finally { File.Delete(database); }
        }
    }),
    ("75-R3 old KeePass listing cannot erase newer selection cache or status", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        ui._editorSession.Select(original);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui.PublishCache("synthetic-old-cache");
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            ui._editorSession.Select(new WebsiteWorkflow());
            ui.PublishCache("synthetic-new-owner-cache");
            ui.CredentialStatus.Text = "newer-owner-status";
            KeePassXcService.ListRelease.SetResult(new() { "synthetic-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 0 &&
                ui._keepassMasterPassword == "synthetic-new-owner-cache" &&
                ui.CredentialStatus.Text == "newer-owner-status",
                "rejected stale continuation makes zero writes to newer cache/status");
        }
        finally { File.Delete(database); }
    }),
    ("75-R3 overlapping same-workflow KeePass picker cannot overwrite newer completed picker", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui.PublishCache("synthetic-reused-value");
            var oldRelease = KeePassXcService.ListRelease;
            var old = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            KeePassXcService.ListEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var newer = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "newer-entry" });
            await newer.WaitAsync(TimeSpan.FromSeconds(3));
            var current = ui._keepassMasterPassword;
            var currentStatus = ui.CredentialStatus.Text;
            oldRelease.SetResult(new() { "older-entry" });
            await old.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 1 && workflow.KeepassEntryPath == "newer-entry" &&
                ui._keepassMasterPassword == current && ui.CredentialStatus.Text == currentStatus,
                "older same-selection completion cannot overwrite newer entry/cache/status");
        }
        finally { File.Delete(database); }
    }),
    ("75-R2 changed KeePass database or key while listing cancels the old selection", async () =>
    {
        foreach (var control in new[] { "database", "key" })
        {
            var ui = new UiFixture();
            ui._editorSession.Select(ui._configuration.Workflows[0]);
            var database = Path.GetTempFileName();
            try
            {
                ui.KeePassDbBox.Text = database;
                var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
                await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (control == "database") ui.KeePassDbBox.Text = database + "-new";
                else ui.KeePassKeyBox.Text = "changed-key";
                ui.PublishCache("synthetic-new-owner-value");
                ui.CredentialStatus.Text = "changed-settings-status";
                KeePassXcService.ListRelease.SetResult(new() { "older-entry" });
                await pending.WaitAsync(TimeSpan.FromSeconds(3));
                Check(ui._store.DurableSaves == 0 &&
                    string.IsNullOrEmpty(ui._configuration.Workflows[0].KeepassEntryPath) &&
                    ui._keepassMasterPassword == "synthetic-new-owner-value" &&
                    ui.CredentialStatus.Text == "changed-settings-status",
                    "real " + control + " TextChanged blocks stale chooser, keeps newer state");
            }
            finally { File.Delete(database); }
        }
    }),
    ("75-R2 storage rejection never publishes KeePass entry to the live workflow", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        ui._editorSession.Select(workflow);
        var database = Path.GetTempFileName();
        try
        {
            ui.KeePassDbBox.Text = database;
            ui._store.FailNextSave = true;
            var pending = AsyncVoidTracker.Run(ui.ChooseEntry);
            await KeePassXcService.ListEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            KeePassXcService.ListRelease.SetResult(new() { "would-have-been-entry" });
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Check(ui._store.DurableSaves == 0 && string.IsNullOrEmpty(workflow.KeepassEntryPath) &&
                string.IsNullOrEmpty(ui.KeepassEntryBox.Text),
                "storage rejection leaves both live model and editor unchanged");
        }
        finally { File.Delete(database); }
    }),
    ("typed master unlock refreshes Hello freshness; Hello-derived unlock does not", () =>
    {
        var typed = new UiFixture();
        typed._passwordsUnlocked = false;
        typed._passwordSessionExpiresUtc = DateTimeOffset.MinValue;
        typed.NextUnlockUsesHello = false;
        Check(typed.Unlock(forcePrompt: true) && WindowsHelloService.Marks == 1,
            "successful typed RequireMasterPassword publishes Hello freshness");
        var hello = new UiFixture();
        hello._passwordsUnlocked = false;
        hello._passwordSessionExpiresUtc = DateTimeOffset.MinValue;
        hello.NextUnlockUsesHello = true;
        Check(hello.Unlock(forcePrompt: true) && WindowsHelloService.Marks == 0,
            "Hello-derived RequireMasterPassword does not refresh typed-password freshness");
        var wrong = new UiFixture();
        wrong._passwordsUnlocked = false;
        wrong._passwordSessionExpiresUtc = DateTimeOffset.MinValue;
        wrong._master.AcceptNext = false;
        Check(!wrong.Unlock(forcePrompt: true) && WindowsHelloService.Marks == 0,
            "failed typed verification never publishes Hello freshness");
        return Task.CompletedTask;
    }),
    ("A2: retained modeless Repair choice cannot acquire recorder while a newer workflow run owns the UI", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var attention = new AutomationEngine.RunResult();
        attention.LoginNeedsAttention.Add(new(original.Id, original.Name, "Synthetic authentication required"));
        ui._runner.RunRelease.SetResult(attention);
        await ui.Run();
        Check(ui._openSignInDecisions.TryGetValue(original.Id, out var dialog) &&
              !ui._runUi.IsRunning && !ui._runner.IsRunning,
              "fixture A did not produce an idle modeless sign-in decision");

        ui._runner.RunRelease = new TaskCompletionSource<AutomationEngine.RunResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var runB = ui.Run();
        try
        {
            Check(ui._runUi.IsRunning && ui._runner.IsRunning,
                "fixture B must be a genuinely active production-linked run");
            var beforeSaves = ui.SaveAllCalls;
            dialog!.Choose(SignInDecisionWindow.Decision.Repair);
            Check(ui._runner.TeachCalls == 0 && !ui._teachUi.IsBusy &&
                  ui._teachUi.ActiveTask is null && ui.SaveAllCalls == beforeSaves,
                "stale modeless Repair acquired a recorder or saved while run B was active");
        }
        finally
        {
            ui.RecorderResult.TrySetResult(false);
            ui._runner.RunRelease.TrySetResult(new AutomationEngine.RunResult());
            await runB;
        }
    }),
    ("positive login repair remains bound to the attention workflow ID across a modal selection change", async () =>
    {
        var ui = new UiFixture();
        var original = ui._configuration.Workflows[0];
        var other = new WebsiteWorkflow { Name = original.Name };
        ui._configuration.Workflows.Add(other);
        ui._editorSession.Select(original);
        MessageBox.Hook = () => ui._editorSession.Select(other);
        var result = new AutomationEngine.RunResult();
        result.LoginNeedsAttention.Add(new(original.Id, original.Name, "Synthetic attention"));
        ui._runner.RunRelease.SetResult(result);
        ui.RecorderResult.SetResult(true);
        await ui.Run();
        Check(ui._openSignInDecisions.TryGetValue(original.Id, out var dialog) &&
            !ui._runUi.IsRunning && ReferenceEquals(ui._editorSession.Selection, other),
            "sign-in assistance blocked the main window or lost the original workflow");
        dialog!.Choose(SignInDecisionWindow.Decision.Repair);
        Check(ui._runner.LastTeachId == original.Id && other.Steps.Count == 0 && original.Steps.Count == 1,
            "modeless Repair login retargeted the workflow after a selection change");
        Check(ui._runner.RunCalls == 1, "repair reran the workflow");
    }),
    ("sign-in choice window is modeless and deduplicated without authorizing a run", async () =>
    {
        var ui = new UiFixture();
        var workflow = ui._configuration.Workflows[0];
        var result = new AutomationEngine.RunResult();
        result.LoginNeedsAttention.Add(new(workflow.Id, workflow.Name, "Unverified"));
        ui._runner.RunRelease.SetResult(result);
        await ui.Run();
        Check(ui._openSignInDecisions.Count == 1 && !ui._runUi.IsRunning &&
            ui.RunAllButton.IsEnabled && ui._runner.RunCalls == 1,
            "modeless assistance kept the launch UI blocked");
        var active = ui._openSignInDecisions[workflow.Id];
        await ui.ShowSignInAttention(result.LoginNeedsAttention);
        Check(ui._openSignInDecisions.Count == 1 &&
            ReferenceEquals(active, ui._openSignInDecisions[workflow.Id]),
            "repeated notification stacked duplicate windows");
        active.Choose(SignInDecisionWindow.Decision.Later);
        Check(ui._openSignInDecisions.Count == 0 && ui._runner.TeachCalls == 0,
            "closing without action incorrectly launched repair");
    }),
    ("close barrier releases stalled run and Teach dispatch before UI observes them", async () =>
    {
        var ui = new UiFixture();
        ui._runner.CloseCancelsDispatch = true;
        var run = ui.Run();
        await ui._runner.RunEntered.Task;
        if (!ui._teachUi.TryBegin(out var stalledTeachLease) ||
            !ui._teachUi.TrackTask(stalledTeachLease, ui._runner.PendingTeach.Task))
            throw new Exception("could not stage stalled Teach task");
        var pending = ui.Lock();
        await ui._runner.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(!pending.IsCompleted && !VaultDatabase.Current.IsUnlocked && ProfileVaultService.Seals == 0, "lock bypassed a stalled dispatch barrier");
        ui._runner.CloseRelease.SetResult();
        await Task.WhenAll(run, pending).WaitAsync(TimeSpan.FromSeconds(3));
        Check(ui._runner.PendingTeach.Task.IsCanceled && ProfileVaultService.Seals == 1, "Teach dispatch was not observed after barrier cancellation");
    }),
    ("Teach start and post-acquisition continuation use fresh policy", async () =>
    {
        var ui = new UiFixture();
        ui._editorSession.Select(ui._configuration.Workflows[0]);
        var values = new Dictionary<string, object?> { ["DisableTeach"] = 1 };
        using var policy = EnterprisePolicy.UseProviderForTesting(() => values);
        await AsyncVoidTracker.Run(ui.Record).WaitAsync(TimeSpan.FromSeconds(3));
        Check(ui._runner.TeachCalls == 0 && ui.Recorder is null, "Teach started while denied");
        values.Clear();
        ui._runner.StallTeach = true;
        var pending = AsyncVoidTracker.Run(ui.Record);
        Check(ui._runner.TeachCalls == 1, "Teach fixture did not enter acquisition");
        values["DisableTeach"] = 1;
        ui._runner.PendingTeach.SetResult(new Microsoft.Playwright.FakePage());
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Check(ui.Recorder is null && ui._store.Saves == 0, "Teach continued under a stale policy snapshot");
    }),
    ("dispatcher recovery requests the coordinated barrier while fatal recovery leaves it untouched", async () =>
    {
        foreach (var fatal in new[] { true, false })
        {
            var ui = new UiFixture();
            var crash = new CrashFixture { MainWindow = new LaunchFlow.MainWindow(ui) };
            if (fatal) crash.FatalFailure(new()); else crash.DispatcherFailure(new());
            Check(!VaultDatabase.Current.IsUnlocked && ProfileVaultService.Seals == 0, "callback sealed without barrier");
            Check(ui._runner.CloseEntered.Task.IsCompleted == !fatal, "fatal callback started asynchronous cleanup or dispatcher skipped it");
            if (!fatal)
            {
                ui._runner.CloseRelease.SetResult();
                await ui._vaultLockTask.WaitAsync(TimeSpan.FromSeconds(3));
                Check(ProfileVaultService.Seals == 1, "dispatcher cleanup failed after barrier completed");
            }
        }
    }),
    ("synchronous cancellation reentrancy sees a revoked key and shares the owned lock task", async () =>
    {
        var ui = new UiFixture();
        Check(ui._runUi.TryBeginRun(out var syntheticLease), "synthetic operation already active");
        Check(ui._runUi.AttachCancellation(syntheticLease, new CancellationTokenSource()), "synthetic token not owned");
        Task? reentered = null;
        bool revokedAtCallback = false;
        var ownedCancellation = ui._runUi.Cancellation ??
            throw new InvalidOperationException("Fixture operation did not own a cancellation token");
        using var registration = ownedCancellation.Token.Register(() =>
        {
            revokedAtCallback = !VaultDatabase.Current.IsUnlocked;
            reentered = ui.Lock();
        });
        var first = ui.Lock();
        ui._runner.CloseRelease.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(3));
        if (reentered is not null) await reentered.WaitAsync(TimeSpan.FromSeconds(3));
        Check(revokedAtCallback, "cancellation callback observed an authorized vault key");
        Check(ReferenceEquals(first, reentered) && ProfileVaultService.Seals == 1, "reentrant cancellation duplicated lock cleanup");
    }),
    ("denied credential reads clear cached KeePass secrets instead of making a fallback ready", () =>
    {
        var ui = new UiFixture();
        ui._keepassMasterPassword = "synthetic-cached-secret";
        using var policy = EnterprisePolicy.UseProviderForTesting(() => new Dictionary<string, object?> { ["DisableCredentialStorage"] = 1 });
        Check(ui.EnsureKeePass() && ui._keepassMasterPassword is null, "denied read retained a cached fallback secret");
        return Task.CompletedTask;
    }),
    ("close failure retains profiles and blocks admission until a repeated lock succeeds", async () =>
    {
        var ui = new UiFixture();
        ui._runner.CloseFailure = true;
        ui._runner.CloseRelease.SetResult();
        await ui.Lock();
        Check(ProfileVaultService.Seals == 0, "sealed profiles despite failed close barrier");
        Check(!VaultDatabase.Current.IsUnlocked && ui._vaultLockInProgress && !ui.Unlock(), "failed cleanup reopened admission");
        Check(ui.Notifications.Any(n => n.Contains("Browser cleanup did not complete")), "fixed cleanup warning missing");
        Check(ui.WorkflowStatusLabel.Text.Contains("Browser cleanup did not complete"), "cleanup warning disappears when tray notifications are disabled");
        var retry = typeof(UiFixture).GetField("RetryVaultLockButton");
        Check(retry is not null && ((Control)retry.GetValue(ui)!).Visibility == Visibility.Visible, "failed lock has no reachable retry control outside disabled editor");
        ui._runner.CloseFailure = false;
        await ui.Lock();
        Check(ProfileVaultService.Seals == 1 && !ui._vaultLockInProgress, "repeat lock failed to retry cleanup");
    }),
    ("profile seal failure holds the lock gate, reports the right cause, and permits retry", async () =>
    {
        var ui = new UiFixture();
        ui._runner.CloseRelease.SetResult();
        ProfileVaultService.FailSeal = true;
        await ui.Lock();
        Check(ProfileVaultService.Seals == 1 &&
              !VaultDatabase.Current.IsUnlocked && ui._vaultCleanupFailed &&
              ui._vaultLockInProgress && !ui.Unlock(),
            "profile seal exception was incorrectly marked as successful cleanup");
        Check(ui.WorkflowStatusLabel.Text.Contains("profile sealing", StringComparison.OrdinalIgnoreCase) &&
              ui.RetryVaultLockButton.Visibility == Visibility.Visible,
            "profile seal failure does not have a distinct actionable retry state");
        ProfileVaultService.FailSeal = false;
        await ui.Lock();
        Check(ProfileVaultService.Seals == 2 && !ui._vaultCleanupFailed &&
              !ui._vaultLockInProgress && ui.RetryVaultLockButton.Visibility == Visibility.Collapsed,
            "profile seal retry did not complete and release the lock gate");
    }),
    ("overlapping locks close sessions before observing a stalled dispatched run", async () =>
    {
        var ui = new UiFixture();
        var run = ui.Run();
        await ui._runner.RunEntered.Task;
        var first = ui.Lock();
        var second = ui.Lock();
        try
        {
            Check(ReferenceEquals(first, second), "overlapping locks duplicated cleanup");
            Check(!VaultDatabase.Current.IsUnlocked && ui._runUi.Cancellation!.IsCancellationRequested, "lock did not revoke and cancel immediately");
            Check(ui._runner.CloseEntered.Task.IsCompleted, "close barrier waited for stalled UI run");
            Check(ProfileVaultService.Seals == 0, "sealed before barrier completed");
        }
        finally
        {
            ui._runner.RunRelease.TrySetResult(new());
            await ui._runner.CloseEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            ui._runner.CloseRelease.TrySetResult();
            await Task.WhenAll(run, first, second);
        }
        Check(ProfileVaultService.Seals == 1 && !ui._vaultLockInProgress, "cleanup was not coalesced or gate remained held");
    })
};
var failed = 0;
foreach (var test in tests)
{
    try { await test.Body(); Console.WriteLine("PASS " + test.Name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + test.Name + ": " + ex.Message); }
}
Console.WriteLine($"{tests.Count - failed}/{tests.Count} UI behavioral seam tests passed (production method bodies; not WPF/native Windows)");
return failed == 0 ? 0 : 1;
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

partial class UiFixture
{
    private sealed class DashboardStub { public void Close() {} }
    private DashboardStub? _studio = null;
    private long _networkTicket;
    private void RecordRun(RunReceipt receipt) { }
    // Native WPF window geometry is represented by inert numeric properties.
    public double Left { get; set; } = 100;
    public double Top { get; set; } = 100;
    public double ActualWidth { get; set; } = 1200;
    public readonly AutomationEngine _runner = new();
    public Task ShowSignInAttention(IReadOnlyList<AutomationEngine.LoginAttention> items) =>
        OfferRepairForLoginAttentionAsync(items);
    public readonly Dictionary<Guid, SignInDecisionWindow> _openSignInDecisions = new();
    public readonly Configuration _configuration = new() { Workflows = new() { new WebsiteWorkflow() } };
    public readonly WorkflowEditorSession _editorSession = new(new WebsiteWorkflow());
    public readonly RunUiOperationController _runUi = new();
    public readonly TeachUiOperationController _teachUi = new();
    public bool _vaultCleanupFailed = false, _profileSealFailed = false;
    public bool _installerShutdownInProgress = false, _installerProfileSealFailed = false;
    public long _workspaceRevision;
    public readonly Control RetryVaultLockButton = new();
    public bool _windowsLocked = false, _vaultLockInProgress = false, _exiting = false;
    public bool _loadingEditor = false;
    public long _keepassChooserGeneration;
    public long _keepassCacheRevision;
    public readonly FakeAutoSaveSchedule _autoSaveSchedule = new();
    public readonly FakeTimer _autoSaveTimer = new();
    public readonly Control SaveStatusLabel = new(), SaveChangesButton = new();
    public VisualRecorderWindow? _activeRecorder;
    public Task _vaultLockTask = Task.CompletedTask;
    public Task? _profileSealTask;
    public Task? _finalRunnerDisposeTask;
    public string? _keepassMasterPassword;
    public readonly Control RetryFailedButton = new(), SaveWorkspaceButton = new(), StopButton = new() { IsEnabled = false }, RunAllButton = new(), RunSelectedButton = new(), RunWorkspaceButton = new(), PreviewWorkspaceButton = new(), TeachButton = new(), RepairButton = new(), MainTabs = new();
    public readonly Control WorkspaceCombo = new(), WorkspaceNameBox = new();
    public readonly Control WorkflowStatusLabel = new(), LastRunDetails = new();
    public Action? PromptHook;
    public int Prompts;
    public bool Cleared;
    public readonly List<string> Notifications = new();
    public UiFixture()
    {
        VaultDatabase.Current.IsUnlocked = true;
        VaultDatabase.Current.Credentials.Clear();
        ProfileVaultService.Seals = 0;
        ProfileVaultService.FailSeal = false;
        KeePassXcService.Reset();
        WindowsHelloService.Reset();
        NextUnlockUsesHello = false;
        UnlockDialogResult = true;
        MessageBox.Hook = null;
        MessageBox.Result = MessageBoxResult.Yes;
        MessageBox.Messages.Clear();
        PasswordOriginApprovalWindow.Hook = null;
        PasswordOriginApprovalWindow.Result = false;
        KeePassEntryPickerWindow.Result = true;
        // The three real constructor subscriptions relevant to KeePass
        // ownership. These controls fire synchronously on programmatic writes.
        KeepassEntryBox.TextChanged += MarkUnsavedChanges;
        KeePassDbBox.TextChanged += MarkUnsavedChanges;
        KeePassKeyBox.TextChanged += MarkUnsavedChanges;
    }
    public readonly MasterPasswordService _master = new();
    public readonly ConfigStore _store = new();
    // The actual coordinator + transaction are linked into this portable fixture.
    // The owned store is inert; native encrypted SQLite is verified elsewhere.
    public ConfigurationSaveTransaction _saveTransaction =>
        new(_store.SaveDurable, _ => { });
    public bool _passwordsUnlocked = true;
    public DateTimeOffset _passwordSessionExpiresUtc = DateTimeOffset.MaxValue;
    public static readonly TimeSpan PasswordSessionDuration = TimeSpan.FromHours(1);
    public Action? UnlockHook;
    public bool NextUnlockUsesHello;
    public bool NextUnlockRequestsReset { get; set; }
    public bool? UnlockDialogResult = true;
    public readonly TaskCompletionSource<bool> RecorderResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource RecorderDrainRelease = CompletedDrain();
    private static TaskCompletionSource CompletedDrain()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }
    public VisualRecorderWindow? Recorder;
    public bool PasswordSessionIsValid() => _passwordsUnlocked && VaultDatabase.Current.IsUnlocked;
    public void PasswordSessionTimer_Tick(object? sender, EventArgs e) { }
    public async Task<bool> ShowRecorderAsync(VisualRecorderWindow recorder)
    {
        Recorder = recorder;
        _activeRecorder = recorder;
        recorder.CloseHook = () => RecorderResult.TrySetResult(false);
        try
        {
            var saved = await RecorderResult.Task;
            await RecorderDrainRelease.Task;
            return saved;
        }
        finally
        {
            if (ReferenceEquals(_activeRecorder, recorder)) _activeRecorder = null;
        }
    }
    public void RefreshSteps() { }
    public int SaveAllCalls;
    public bool SaveAll() { SaveAllCalls++; return true; }
    public void RefreshControls() => UpdateRunButtons();
    public Action? KeePassHook;
    public string? KeePassPromptSecret;
    public bool? KeePassPromptResult = true;
    public int KeePassPrompts;
    public bool EnsureKeePass() => EnsureKeePassPasswordForRun(_configuration.Workflows);
    public void ShowFromTray() { }
    public void MarkSaved() { }
    public void MarkSaved(long? committedRevision) { }
    public void RefreshLoginRecipeLabel(WebsiteWorkflow? workflow = null) { }
    public void PersistRecipes(AutomationEngine.RunResult result) => PersistLearnedLoginRecipes(result);
    public bool IsLoaded => true;
    public static void AppendLog(string _) { }
    public void ClearCredentialEditor() { Cleared = true; UsernameBox.Clear(); PasswordInput.Clear(); _loadedCredentialWorkflowId = null; }
    public void LockPasswordManager(string _) { Cleared = true; _passwordsUnlocked = false; }
    public void NotifyTray(string title, string message, System.Windows.Forms.ToolTipIcon icon = System.Windows.Forms.ToolTipIcon.Info) => Notifications.Add(message);
    public void Record() => RecordSteps_Click(this, new RoutedEventArgs());
    public void ChooseEntry() => ChooseKeePassEntry_Click(this, new RoutedEventArgs());
    public void ClearCredential() => ClearCredential_Click(this, new RoutedEventArgs());
    public readonly Control LoginModeCombo = new();
    public readonly CredentialVault _vault = new();
    public Guid? _loadedCredentialWorkflowId;
    public readonly Control CredentialStatus = new(), UsernameBox = new(), PasswordInput = new(), PasswordOriginBox = new(), AutoLoginCheck = new(), KeepassEntryBox = new(), WorkflowList = new(), PasswordWebsiteCombo = new();
    public readonly Control KeePassDbBox = new(), KeePassKeyBox = new(), SettingsTabs = new();
    public void PublishCache(string? secret) => PublishKeePassCache(secret);
    public readonly Control KeePassStatusLabel = new();
    public readonly FakeDispatcher Dispatcher = new();
    public bool IsVisible { get; set; } = true;
    public WindowState WindowState { get; set; } = WindowState.Normal;
    public void Hide() { }
    public Task ContinueToSetupAfterVaultResetAsync() => Task.CompletedTask;
    public static string MakeBrowserFriendlyMessage(Exception ex) => ex.GetType().Name;
}
sealed class UnlockWindow
{
    public required UiFixture Owner { get; init; }
    public string Password => "synthetic-fixture-only";
    public bool UsedWindowsHello { get; set; }
    public bool ResetRequested => Owner.NextUnlockRequestsReset;
    public bool? ShowDialog()
    {
        Owner.Prompts++;
        Owner.PromptHook?.Invoke();
        Owner.UnlockHook?.Invoke();
        UsedWindowsHello = Owner.NextUnlockUsesHello;
        return Owner.UnlockDialogResult;
    }
}
sealed class BrowserSetupWindow
{
    public object? Owner { get; set; }
    public bool? ShowDialog() => true;
}
// Portable modal seam: only the decision is simulated; native focus and
// topmost behavior are checked separately by Windows WPF compilation and UI contracts.
enum WindowState { Normal, Minimized, Maximized }
sealed class PasswordOriginApprovalWindow
{
    public static Action? Hook;
    public static bool? Result = false;
    public object? Owner { get; set; }
    public string Website { get; }
    public string Origin { get; }
    public bool PasswordDestination { get; }
    public PasswordOriginApprovalWindow(string website, string origin, bool passwordDestination = true)
    {
        Website = website;
        Origin = origin;
        PasswordDestination = passwordDestination;
    }
    public bool? ShowDialog()
    {
        Hook?.Invoke();
        return Result;
    }
}
sealed class SignInDecisionWindow
{
    public enum Decision { Later, Repair, Confirmed }
    public Decision Choice { get; private set; } = Decision.Later;
    public object? Owner { get; set; }
    public event EventHandler? Closed;
    public SignInDecisionWindow(string website, string reason) { }
    public void Show()
    {
        // Modeless: Show must return while the user can select another website.
        MessageBox.Hook?.Invoke();
    }
    public bool Activate() => true;
    public void Choose(Decision decision)
    {
        Choice = decision;
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
sealed class VisualRecorderWindow
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; } = 560;
    public object? Owner { get; init; }
    public VisualRecorderWindow(Microsoft.Playwright.IPage page) { }
    public List<WorkflowStep> RecordedSteps { get; } = new() { new WorkflowStep { Type = "Click", Target = "#synthetic" } };
    public Action? CloseHook;
    public bool IsVisible { get; private set; } = true;
    public bool ClosedByLock { get; private set; }
    public bool CloseFailure { get; set; }
    public void Close()
    {
        if (CloseFailure) throw new InvalidOperationException("Synthetic recorder Close failure");
        ClosedByLock = true;
        IsVisible = false;
        CloseHook?.Invoke();
    }
}
sealed class SyntheticKeePassDatabase : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    public SyntheticKeePassDatabase(UiFixture ui)
    {
        ui._configuration.KeePassDatabasePath = _path;
        ui._configuration.Workflows[0].AutoLogin = true;
        ui._configuration.Workflows[0].KeepassEntryPath = "synthetic-entry";
    }
    public void Dispose() => File.Delete(_path);
}
sealed class SecretPromptWindow(string title, string explanation)
{
    public UiFixture? Owner { get; init; }
    public string Secret => Owner?.KeePassPromptSecret ?? title + explanation;
    public bool? ShowDialog()
    {
        if (Owner is not { } ui) return true;
        ui.KeePassPrompts++;
        ui.KeePassHook?.Invoke();
        return ui.KeePassPromptResult;
    }
}
sealed class KeePassEntryPickerWindow(List<string> entries)
{
    public static bool? Result = true;
    public object? Owner { get; init; }
    public string SelectedPath => entries[0];
    public bool? ShowDialog() { MessageBox.Hook?.Invoke(); return Result; }
}
sealed class AsyncVoidTracker : SynchronizationContext
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override void OperationStarted() { }
    public override void OperationCompleted() => _done.TrySetResult();
    public override void Post(SendOrPostCallback callback, object? state) => ThreadPool.QueueUserWorkItem(_ => { try { callback(state); } catch (Exception ex) { _done.TrySetException(ex); } });
    public static Task Run(Action action)
    {
        var previous = Current;
        var tracker = new AsyncVoidTracker();
        SetSynchronizationContext(tracker);
        try { action(); } finally { SetSynchronizationContext(previous); }
        return tracker._done.Task;
    }
}
partial class CrashFixture { public object? MainWindow { get; set; } = null; public bool ShutdownCalled { get; private set; } public void Shutdown() => ShutdownCalled = true; }
sealed class FailureArgs
{
    public Exception Exception { get; } = new Exception("synthetic-private-error");
    public object ExceptionObject => Exception;
    public bool Handled { get; set; }
}
namespace LaunchFlow { sealed class MainWindow(UiFixture ui) { public bool IsLoaded { get; set; } = true; public void RequestCrashCleanup() => ui.RequestCrashCleanup(); } }
sealed class RoutedEventArgs : EventArgs { }
enum MessageBoxButton { OK, YesNo }
enum MessageBoxImage { Warning, Information, Error, Question }
enum MessageBoxResult { No, Yes }
static class MessageBox
{
    public static Action? Hook;
    public static MessageBoxResult Result = MessageBoxResult.Yes;
    public static readonly List<string> Messages = new();
    public static MessageBoxResult Show(string message, string title, MessageBoxButton button, MessageBoxImage icon) => Show(new object(), message, title, button, icon);
    public static MessageBoxResult Show(object owner, string message, string title, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult result = MessageBoxResult.No)
    { Messages.Add(message); Hook?.Invoke(); return Result; }
}
sealed class FakeDispatcher
{
    public readonly Queue<Action> Pending = new();
    public bool DelayInvocations;
    public void BeginInvoke(Action callback) => Pending.Enqueue(callback);
    public Task<T> InvokeAsync<T>(Func<T> callback)
    {
        if (!DelayInvocations) return Task.FromResult(callback());
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending.Enqueue(() =>
        {
            try { result.TrySetResult(callback()); }
            catch (Exception ex) { result.TrySetException(ex); }
        });
        return result.Task;
    }
}
namespace Microsoft.Playwright { public interface IPage { } public sealed class FakePage : IPage { } }
enum Visibility { Visible, Collapsed }
sealed class Control
{
    public Visibility Visibility { get; set; } = Visibility.Collapsed;
    public bool IsEnabled { get; set; } = true;
    private string _text = "";
    public event Action? TextChanged;
    public string Text
    {
        get => _text;
        set
        {
            if (string.Equals(_text, value, StringComparison.Ordinal)) return;
            _text = value;
            TextChanged?.Invoke();
        }
    }
    public string Password { get; set; } = "";
    public bool? IsChecked { get; set; }
    public int SelectedIndex { get; set; }
    public object? SelectedItem { get; set; }
    public object? Foreground { get; set; }
    public object? FontWeight { get; set; }
    public object? Content { get; set; }
    public object? ToolTip { get; set; }
    public void Clear() { Text = ""; Password = ""; }
}
sealed class FakeAutoSaveSchedule
{
    public int Changes;
    public void Changed(DateTimeOffset _) => Changes++;
    public void Saved() { }
}
sealed class FakeTimer
{
    public bool Running;
    public void Start() => Running = true;
    public void Stop() => Running = false;
}
static class FontWeights
{
    public static object Bold { get; } = "Bold";
    public static object Normal { get; } = "Normal";
}
namespace System.Windows.Media
{
    public sealed class SolidColorBrush(Color color)
    {
        public Color Color { get; } = color;
    }
    public readonly record struct Color(byte R, byte G, byte B)
    {
        public static Color FromRgb(byte r, byte g, byte b) => new(r, g, b);
    }
}

namespace System.Windows.Forms { public enum ToolTipIcon { None, Info, Error, Warning } }
namespace LaunchFlow.Services
{
    sealed class VaultDatabase
    {
        public static VaultDatabase Current { get; } = new();
        private bool _isUnlocked = true;
        private long _sessionGeneration = 1;
        public bool IsUnlocked
        {
            get => _isUnlocked;
            set
            {
                if (_isUnlocked != value) _sessionGeneration++;
                _isUnlocked = value;
            }
        }
        public long SessionGeneration => _sessionGeneration;
        public void Lock() => IsUnlocked = false;
        public readonly Dictionary<Guid, SiteCredential> Credentials = new();
        public bool HasCredential(Guid id) => Credentials.ContainsKey(id);
        public SiteCredential? ReadCredential(Guid id) => Credentials.GetValueOrDefault(id);
        public void SaveCredential(Guid id, SiteCredential credential) { EnterprisePolicy.Current.RequireCredentialStorage(); Credentials[id] = credential; }
        public void SaveCredentialAndConfiguration(Guid id, SiteCredential credential, Configuration config, long session)
        {
            if (!IsUnlocked || SessionGeneration != session || !config.Workflows.Any(w => w.Id == id))
                throw new InvalidOperationException("Synthetic vault ownership changed.");
            SaveCredential(id, credential);
        }
        public void DeleteCredential(Guid id) => Credentials.Remove(id);
        public void DeleteCredentialAndConfiguration(Guid id, Configuration configuration, long expectedSession)
        {
            if (!IsUnlocked || SessionGeneration != expectedSession ||
                configuration.Workflows.Count(w => w.Id == id) != 1)
                throw new InvalidOperationException("Synthetic vault ownership changed.");
            Credentials.Remove(id);
        }
        public void DeleteWorkflowAndCredential(Guid workflowId, Configuration configurationWithoutWorkflow,
            long expectedSession)
        {
            if (!IsUnlocked || SessionGeneration != expectedSession ||
                configurationWithoutWorkflow.Workflows.Any(w => w.Id == workflowId))
                throw new InvalidOperationException("Synthetic vault ownership changed.");
            Credentials.Remove(workflowId);
        }
        public Dictionary<Guid, SiteCredential> ExportCredentials() => new(Credentials);
        public (Configuration Config, Dictionary<Guid, SiteCredential> Credentials) CaptureExportSnapshot(
            bool includePasswords, long expectedSession)
        {
            if (!IsUnlocked || expectedSession != SessionGeneration)
                throw new InvalidOperationException("Synthetic export authorization changed.");
            return (new Configuration(), includePasswords
                ? new Dictionary<Guid, SiteCredential>(Credentials)
                : new Dictionary<Guid, SiteCredential>());
        }
        public Configuration LoadConfiguration() => new();
    }
    sealed class MasterPasswordService
    {
        public bool IsConfigured => true;
        public int Verifications;
        public bool AcceptNext = true;
        public bool Verify(string password)
        {
            Verifications++;
            if (!AcceptNext) return false;
            VaultDatabase.Current.IsUnlocked = true;
            return true;
        }
    }
    static class WindowsHelloService
    {
        public static int Marks;
        public static DateTimeOffset? LastVerifiedUtc;
        public static void MarkPasswordVerified()
        {
            Marks++;
            LastVerifiedUtc = DateTimeOffset.UtcNow;
        }
        public static void Reset() { Marks = 0; LastVerifiedUtc = null; }
    }
    sealed class ConfigStore
    {
        public int Saves;
        public int DurableSaves;
        public bool FailNextSave;
        public void Save(Configuration configuration) { if (!VaultDatabase.Current.IsUnlocked) throw new Exception("fixture vault locked"); Saves++; }
        public void SaveDurable(Configuration configuration)
        {
            if (FailNextSave) { FailNextSave = false; throw new IOException("synthetic durable write refusal"); }
            Save(configuration); DurableSaves++;
        }
        public void NoteCommittedExternally() { DurableSaves++; }
        public void SaveDurable(Configuration configuration, long expectedSession)
        {
            if (!VaultDatabase.Current.IsUnlocked ||
                VaultDatabase.Current.SessionGeneration != expectedSession)
                throw new InvalidOperationException("Recorder's captured vault session was revoked");
            SaveDurable(configuration);
        }
    }
    static class ProfileVaultService
    {
        public static int Seals;
        public static bool FailSeal;
        public static void SealAll() { Interlocked.Increment(ref Seals); if (FailSeal) throw new System.IO.IOException("synthetic seal rejection"); }
        public static void UnsealAll() { }
    }
    static class KeePassXcService
    {
        public static int ReadCalls;
        public static bool ListUsedEmptyAuthorization;
        public static bool ReadUsedEmptyAuthorization;
        public static SiteCredential? ReadResult;
        public static SiteCredential? ReadEntry(string database, string entry, string? keyFile, string? password)
        {
            ReadCalls++;
            ReadUsedEmptyAuthorization = password == "";
            return ReadResult;
        }
        public sealed record DatabaseChoice(string Path);
        public static readonly List<DatabaseChoice> Databases = new();
        public static List<DatabaseChoice> FindDatabases() => new(Databases);
        public static bool IsCliAvailable() => true;
        public static TaskCompletionSource ListEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public static TaskCompletionSource<List<string>> ListRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public static void Reset()
        {
            Databases.Clear();
            ReadCalls = 0;
            ListUsedEmptyAuthorization = ReadUsedEmptyAuthorization = false;
            ReadResult = null;
            ListEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ListRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        public static Task<List<string>> ListEntriesAsync(string database, string key, string secret)
        {
            ListUsedEmptyAuthorization = secret == "";
            ListEntered.TrySetResult();
            return ListRelease.Task;
        }
    }
    static class LoginHealth { public sealed record Health(bool NeedsAttention, string Reason); public static Task<Health> InspectAsync(Microsoft.Playwright.IPage page) => Task.FromResult(new Health(false, "")); }
    static class CrashLog { public static void Write(string label, Exception ex) { } }
    static class StartupDiagnostics { public enum Stage { UiUnhandledException, FatalException } public static void Record(Stage stage, Exception? ex = null) { } public static Exception? RootCause(Exception? ex) => ex; }
    sealed class AutomationEngine
    {
        public sealed record LoginAttention(Guid WorkflowId, string WorkflowName, string Reason);
        public Task<bool> ConfirmSignedInAsync(WebsiteWorkflow workflow, CancellationToken ct = default) =>
            Task.FromResult(true);
        public sealed record StepAttention(Guid WorkflowId, string WorkflowName, string StepType);
        public sealed record WorkflowFailure(Guid WorkflowId, string WorkflowName, string Reason);
        public enum WorkflowRunState { Running, WaitingForSignIn, Completed, Failed, Cancelled }
        public Task<Microsoft.Playwright.IPage> GetPageForRecorderAsync(WebsiteWorkflow workflow) { LastTeachId = workflow.Id; TeachCalls++; return StallTeach ? PendingTeach.Task : Task.FromResult<Microsoft.Playwright.IPage>(new Microsoft.Playwright.FakePage()); }
        public int TeachCalls;
        public Guid? LastTeachId = null;
        public bool StallTeach = false, CloseCancelsDispatch = false;
        public readonly TaskCompletionSource<Microsoft.Playwright.IPage> PendingTeach = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public sealed class RunResult
        {
            public List<LoginAttention> LoginNeedsAttention { get; } = new();
            public List<StepAttention> StepsNeedAttention { get; } = new();
            public List<WorkflowFailure> Failures { get; } = new();
            public List<Guid> LoginRecipesUpdated { get; } = new();
            public int FinishedCount { get; set; }
            public int FailedCount { get; set; }
        }
        public bool IsRunning;
        public CancellationToken ActiveRunToken;
        public bool OwnsRunCancellation(CancellationToken token) =>
            token.CanBeCanceled && !token.IsCancellationRequested &&
            ActiveRunToken.CanBeCanceled && ActiveRunToken == token;
        public int RunCalls;
        public List<WebsiteWorkflow> LastRun = new();
        public bool IncludeDisabled;
        public readonly TaskCompletionSource RunEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<RunResult> RunRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource CloseEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource CloseRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<RunResult> RunAsync(IEnumerable<WebsiteWorkflow> workflows, CancellationToken ct, bool includeDisabled, Configuration configuration, string? keepassMasterPassword)
        {
            RunCalls++; IsRunning = true; LastRun = workflows.ToList(); IncludeDisabled = includeDisabled; RunEntered.TrySetResult();
            try { return await RunRelease.Task; } finally { IsRunning = false; }
        }
        public bool CloseFailure;
        public async Task CloseSessionsAsync() { CloseEntered.TrySetResult(); await CloseRelease.Task; if (CloseFailure) throw new Exception("synthetic close fault"); if (CloseCancelsDispatch) { RunRelease.TrySetCanceled(); PendingTeach.TrySetCanceled(); } }
    }
}
