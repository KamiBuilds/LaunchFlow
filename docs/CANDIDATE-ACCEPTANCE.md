# LaunchFlow 0.8.16 acceptance record

The integration branch combines the December workspace build at 71a2bfd with November identifier work at 191f259. Historical version numbers overlap. Use the commit and artifact digest to identify a build. Do not copy test results from prior releases.

## Evidence required before distribution

Record the commit, Windows build, browser versions, installed executable version and installer SHA-256 for each run. Use disposable profiles and synthetic accounts. Retain sanitized outcomes only. Each row starts pending until evidence exists for that build.

| Area | Exercise | Expected result |
|---|---|---|
| First run | Install and open normally under two clean users | Independent empty vaults, different passwords, successful cold reopen |
| Upgrade | Upgrade a disposable previous installation, repair and reinstall | Same workflow IDs, settings and decryptable data |
| Recovery | Rotate password, interrupt a rejected save, test damaged backup and separate clean restore | Consistent old or new snapshot, original data survives rejected operations |
| Authorization | Lock during browser login, import, recording and exit | No further protected operation, no lost edits or erased profile on cleanup failure |
| Displays | Reorder six screens with mixed DPI, disconnect one and reconnect | Chromium placement follows selection and primary fallback preserves the preferred display |
| Session | Run twice, navigate away, retry a failed dashboard | No repeated login on the known authenticated route, no automatic action replay on retry |
| Credentials | Change tabs with unsaved credentials and simulate shortcut persistence failure | Explicit discard choice, restored shortcut or accurate inactive indication |
| KeePassXC | Use real synthetic KDBX, key file, Unicode entry and failed unlock | Correct entry, no raw CLI output or secret in reports |
| Windows integration | Task Scheduler, startup, tray, Hello, hotkey collision and shutdown | No duplicate process or registration, recoverable failures |
| Signing | Verify signed pair, unsigned pair, different publishers, tampered setup and offline verification | Untrusted installers never run. Record certificate and timestamp evidence |
| Accessibility | Interactive keyboard traversal at 100%, 150% and 200% | Workspace, sign-in, failure and retry controls remain reachable |

The native silent installation test uses the installer shutdown entry point. Normal interactive startup and upgrade need separate evidence. A public release also needs an approved software license, dependency notices, privacy and security contacts, a supported-version policy and an independent security review. No release authorization is implied.
