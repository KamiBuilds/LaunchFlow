# LaunchFlow 0.8.17 Windows test checklist

Use a disposable Windows account, test URLs and invented credentials. Keep a separate verified backup before trying an upgrade. Setup installs per user and retains the existing application identity. Test the versioned x64 Setup from the exact integration commit. The unsigned universal downloader cannot install this candidate.

## First pass on the six-screen PC

1. Configure Windows extended displays, including one above or left of the primary. Add six open-only websites. Use a short unique name for each. Open **Websites → Workspace dashboard → Identify screens**. Match the temporary numbers to the display map. LaunchFlow numbers can differ from Windows Settings.
2. Drag a site onto each display. Check each count and hover to see the names. Change one with the keyboard. Cancel, reopen and confirm edits were discarded. Repeat with **Save and run all**. Restart the app and check saved assignments. This edits site destinations and leaves the Windows desktop arrangement alone.
3. Try mixed scaling and portrait displays. Disconnect one screen. A missing named target should use primary on launch, then recover when reconnected. If the topology changes while editing, reopen the dashboard. Verify the default browser still picks its own display.
4. Choose LaunchFlow's bundled Firefox for two sites. Leave personal Firefox open. Run twice. Verify maximized windows land on the assigned screens and the personal window stays put. Extra windows in one automation profile or restricted WMI should cause a placement warning. Browser navigation may still succeed. Check the log as well as the run result.
5. Connect your VPN once so its adapter is visible. Choose it on **Network**. Enable startup or unlock runs in Settings. Disconnect before triggering the run. Reconnect within 90 seconds and check for exactly one launch. Repeat without reconnecting and expect a skip. Lock while waiting, then verify no launch while locked. Manual runs bypass the wait. Adapter state cannot prove tunnel authentication, DNS, routes or site reachability.
6. Review **Run history** after one success and one failed run. Restart and check counts and timings. Per-site detail stays in the current session. Clear and save, then restart. Turn recording off to stop future entries. Clearing affects the live vault, not previous backups. Lock Windows with the dashboard open and verify the dialog closes.
7. In a separate disposable KeePassXC database, create a synthetic entry in a folder. Check wrong and correct unlocks, listing, selection and sign-in on an isolated test page. Repeat with a key file. The automated test covers a password-only database. Windows looks for KeePassXC in Program Files.
8. Try a clean install, upgrade, exit during a run, relaunch, and uninstall. Retain the commit, Windows build, scaling, browser versions, expected and actual results. Remove URLs, account names and secrets from any shared evidence.

## Repeatable checks for developers

On Linux with .NET 8 and keepassxc-cli installed, run the following from the repository root.

```sh
dotnet run --project tests/studio -c Release -- --kdbx
bash tests/workspaces/run.sh
python3 tests/autosave/extract.py
dotnet run --project tests/autosave -c Release
```

The studio test creates a temporary KDBX using random values, calls the production reader and deletes the fixture. The screen test uses simulated coordinates. Neither exercises a physical desktop.

## Administrator handoff

The ADMX and en-US ADML under installer/PolicyDefinitions mirror the machine settings in EnterprisePolicy. Test them first in a lab policy store. Verify each policy with a standard user, including removal and restart. AllowedHosts accepts exact names separated by semicolons. Include approved sign-in hosts. Check the 64-bit HKLM policy view. Confirm blocked launch, credential access, transfer, Teach and update checks with disposable data. Verify per-user installation under actual application control rules.

Follow CODE-SIGNING.md on an approved signing workstation. Use BUILD-INSTALLER.ps1 -RequireSignedDistribution. Verify Setup with scripts/Verify-SignedArtifacts.ps1 against the independently approved thumbprint before installing. After lab installation, run the following with the approved paths and certificate thumbprint.

```powershell
./scripts/Confirm-EnterpriseBuild.ps1 -ExpectedThumbprint $approvedThumbprint -Setup $setupPath -InstalledApp "$env:LOCALAPPDATA\Programs\LaunchFlow\LaunchFlow.exe" > evidence.json
```

Retain the hash report, package inventory, deployment logs and rollback evidence with the exact source commit. The helper verifies signatures, timestamp presence and versions. It cannot grant deployment approval.

## Independent review scope

Give the reviewer a frozen commit and binaries, synthetic vault and policy fixtures. Request assessment of vault lock and key lifetimes, profile sealing, approval on redirects, KeePassXC process trust, display ownership, automatic launch cancellation, export privacy, updater trust, installer privilege boundaries and dependency provenance. Record severity, reproduction, remediation and independent retest. No external assessment, commercial certificate or enterprise approval is included.

The dashboard uses a view model and separate view. The existing editor, vault prompts and run orchestration still use shell code-behind. Further migration needs the same behavioral and native gates.
