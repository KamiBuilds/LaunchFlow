# LaunchFlow desktop preview

Windows uses the existing WPF application and versioned x64 Setup. Linux and macOS use Avalonia with the same workflow models, encrypted vault codec, Playwright automation, workspace logic and portable backup format. These are development builds without a commercial signature or Apple notarization. Test with synthetic accounts first. Only install builds your organization allows.

## Get the right package

Open the **Linux and macOS desktop packages** run for the commit being tested. Download the matching artifact from GitHub Actions and unzip the outer ZIP. The checksum file covers the archive or disk image inside. Check the browser test step for your operating system before relying on a build. Artifacts are uploaded before browser tests so failed runs can be diagnosed.

- **Fedora KDE on an Intel or AMD laptop** uses linux-x64. For 64-bit ARM Linux choose linux-arm64. Use a graphical session with X11 or XWayland. With the extracted files in Downloads, run the following in a terminal as your normal user.

```bash
cd ~/Downloads
sha256sum -c LaunchFlow-v0.8.19-linux-x64.sha256
mkdir -p "$HOME/.local/opt/launchflow-0.8.19"
tar -xzf LaunchFlow-v0.8.19-linux-x64.tar.gz -C "$HOME/.local/opt/launchflow-0.8.19"
"$HOME/.local/opt/launchflow-0.8.19/LaunchFlow/LaunchFlow"
```

- **Mac** uses osx-arm64 for Apple silicon or osx-x64 for Intel. Verify with shasum -a 256 -c and the matching .sha256 file. Open the DMG and drag LaunchFlow to Applications. Gatekeeper or managed device policies may prevent launch. Leave system security controls enabled.
- **Windows x64** uses the separate Windows installer workflow. Extract the artifact and run LaunchFlow-Setup-v0.8.19-x64.exe.

The runtime and two Playwright browsers are bundled. Keep the entire folder together. Linux needs glibc and desktop libraries including X11, fontconfig, GTK, NSS, ATK and ALSA. The native Linux jobs use Ubuntu. Fedora, other distributions, different display servers and managed devices require separate acceptance. Chromium needs its sandbox available. Linux defaults to Firefox. On Ubuntu 24.04 the first test runners opened Firefox but failed to start Chromium. Keep sandbox protections enabled and choose Firefox if affected. Use a regular desktop account.

## Move your sites

On Windows export an encrypted .launchflow backup and choose whether to include saved logins. On the other machine create an empty vault with a master password, open Transfer and enter the backup password. Import only trusted files. Site IDs and workspaces are retained. Windows Chromium-family choices become bundled Chromium, Firefox stays Firefox and default open-only stays open-only. Automatic runs and imported sites start disabled. Recheck all steps, domains and display choices before launching. Reconnect KeePassXC paths locally. Imported recorded actions can replay, so inspect them in Windows or remove them in Edit before running. Devices do not synchronize automatically.

## Differences to expect

- Use Layout to drag a Firefox or Chromium site to a screen. On Linux the packaged Firefox uses X11 or XWayland. Desktop placement rules can override position and size. On macOS open Settings → Request Firefox placement access and grant Accessibility only to the trusted helper if approved. Reopen after changing permissions. Spaces and full-screen mode can prevent window moves. A failed placement must leave unrelated windows alone.
- Use Teach on a saved site. Complete sign-in before recording or pause first. Click in the managed browser, review actions, reorder or remove them, then save. Discard leaves existing actions unchanged. Closing the page or locking the vault ends recording. Imported actions may run when launching a site, so use trusted backups only.
- Browser profiles on Linux and macOS are temporary and can leave files after a crash. Lock closes managed browsers. The inactivity timer tracks activity in LaunchFlow. Use Lock manually if detection is unavailable.
- Settings can start LaunchFlow at login using XDG autostart or a macOS LaunchAgent. Keep the executable at its installed path. Turn this off before moving or uninstalling it. On detected OS lock, LaunchFlow cancels work and locks the vault. If Run after OS unlock was enabled and the vault was open, authenticate again to run enabled sites after the configured delay. Linux checks the desktop screensaver and logind approximately every 1.5 seconds and can miss shorter locks. macOS uses session and screen notifications. Test with your desktop before relying on automatic triggers.
- The selected network adapter must have an IP within 90 seconds of an automatic run. This does not verify a route. Manual runs bypass the wait. The optional parallel setting opens up to three independent dashboards. Retry excludes sign-in and recorded actions.
- Use the tray or menu bar where supported. Ctrl+M works while the dashboard has focus. Windows global hotkeys, Windows Hello, Group Policy, persistent browser profile sealing and the Windows installer and updater remain platform-specific. Default browser windows remain outside LaunchFlow control.
- On a redirected sign-in, verify the HTTPS destination before approving a username or password transfer. Edit lets you revoke the site's saved approvals. Change the master password in Settings. Duplicate creates a disabled copy without a saved login.
- Optional KeePassXC uses /usr/bin/keepassxc-cli or /usr/local/bin/keepassxc-cli on Linux and /Applications/KeePassXC.app/Contents/MacOS/keepassxc-cli on macOS. Set database and optional key file in Settings, then the entry path in Edit.

## Build and verification

Run bash Desktop/package.sh on the matching OS and architecture with .NET 8 SDK plus a C compiler and X11 development headers on Linux or Swift command line tools on Mac. It publishes the native runtime, installs pinned browsers into staging, runs isolated vault and headless GUI tests and creates the package under dist. CI also runs the shared engine against a loopback test page with real browsers. A built archive alone does not establish GUI launch, Gatekeeper approval or six-screen placement. Test clean launch, wrong password, lock, reopen, backup transfer, VPN timeout, mixed DPI and display hotplug on the target machine.
