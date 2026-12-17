#!/usr/bin/env python3
"""Compile unchanged MainWindow method bodies against explicit portable UI/engine seams."""
import pathlib
import re

root = pathlib.Path(__file__).resolve().parents[2]
# Compile the exact original production method bodies across cohesive partial modules.
# Do not adapt their implementation for tests: behavioral seams stay source-linked.
source = "\n".join(path.read_text(encoding="utf-8")
                   for path in sorted((root / "LaunchFlow" / "UI" / "Shell").glob("MainWindow*.cs")))
names = ["RunEnabledAsync", "RequestCrashCleanup", "RunTeachOperationAsync", "RunRepairOperationAsync", "CloseActiveRecorderForLock", "RecordSteps_Click", "SecureVaultLockAsync", "SecureVaultLockCoreAsync", "UpdateRunButtons", "RequireMasterPassword", "RecorderOwnerIsCurrent", "SaveTaughtStepsAsync", "ChooseKeePassEntry_Click", "PublishKeePassCache", "SetKeePassDatabase", "RefreshKeePassStatus", "MarkUnsavedChanges", "DescribeCredentialStatus", "NeedsKeePassForRun", "EnsureKeePassPasswordForRun", "LoadCredentialEditor", "SaveCredentials_Click", "ClearCredential_Click", "ConfirmLoginOriginAsync", "AutomationAllowed", "TeachAllowed", "CredentialReadAllowed", "LoginModeIndex", "SelectedLoginMode", "QueueWorkflowStatus", "OfferRepairForLoginAttentionAsync", "ApplyModelessSignInDecisionAsync", "OfferRepairForStepAttention", "RepairLoginCoreAsync", "PersistLearnedLoginRecipes", "EnsureFirefoxAutomationReady", "OfferFirefoxAutomationHelp"]
methods = []
for name in names:
    match = re.search(r"^    (?:private|internal) (?:async )?[^\n]+\b" + name + r"\([^)]*\)\s*\n    \{", source, re.M)
    if match:
        end = source.index("\n    }", match.end()) + len("\n    }")
        methods.append(source[match.start():end])
    else:
        raise RuntimeError("Production method missing or unsupported signature: " + name)
output = """// Generated from current production MainWindow. Do not edit.
#nullable enable
using System.IO;
using LaunchFlow.Models;
using LaunchFlow.Services;
using Microsoft.Playwright;
using Forms = System.Windows.Forms;
partial class UiFixture
{
    public Task Retry() => RunEnabledAsync(retryFailed: true);
    public Task Run(bool selected = false, WorkspaceProfile? workspace = null) => RunEnabledAsync(selected, workspace);
    public Task Lock(string message = "test") => SecureVaultLockAsync(message);
    public Task Teach(WebsiteWorkflow workflow) => SaveTaughtStepsAsync(workflow, new FakePage());
    public bool Unlock(bool forcePrompt = true) => RequireMasterPassword(forcePrompt);
    public string Status(WebsiteWorkflow w) => DescribeCredentialStatus(w);
    public bool NeedsKeePass(WebsiteWorkflow w) => NeedsKeePassForRun(w);
    public void Load(WebsiteWorkflow w) => LoadCredentialEditor(w);
    public void SaveCredential() => SaveCredentials_Click(this, new RoutedEventArgs());
    public Task<bool> Approve(WebsiteWorkflow w, string origin) => ConfirmLoginOriginAsync(w, origin);
    public Task<bool> ApproveUsername(WebsiteWorkflow w, string origin) => ConfirmLoginOriginAsync(w, origin, false);
    public Task<bool> ApproveWithToken(WebsiteWorkflow w, string origin, CancellationToken token) => ConfirmLoginOriginAsync(w, origin, true, token);
    public Task Repair() => RepairLoginCoreAsync();
METHODS
}
""".replace("METHODS", "\n".join(methods))
target = root / "tests/workspaces/obj/UiMethods.g.cs"
target.parent.mkdir(parents=True, exist_ok=True)
app = (root / "LaunchFlow/App.xaml.cs").read_text(encoding="utf-8")
callbacks = []
for event, wrapper in [("DispatcherUnhandledException", "DispatcherFailure"), ("AppDomain.CurrentDomain.UnhandledException", "FatalFailure")]:
    marker = event + " += (_, args) =>\n        {"
    start = app.index(marker) + len(marker)
    end = app.index("\n        };", start)
    callbacks.append("    public void " + wrapper + "(FailureArgs args)\n    {" + app[start:end] + "\n    }")
output += "\npartial class CrashFixture\n{\n" + "\n".join(callbacks) + "\n}\n"
target.write_text(output, encoding="utf-8")
print(f"Extracted {len(methods)} production methods and {len(callbacks)} App crash callbacks: " + ", ".join(names))
