# LaunchFlow desktop preview

Windows uses the existing WPF application and versioned x64 Setup. Linux and macOS use Avalonia with the same workflow models, encrypted vault codec, Playwright automation, workspace logic and portable backup format. These are development builds without a commercial signature or Apple notarization. Test with synthetic accounts first. Only install builds your organization allows.

## Get the right package

Open the **Linux and macOS desktop packages** run for the commit being tested. Download the matching artifact from GitHub Actions and unzip the outer ZIP. The checksum file covers the archive or disk image inside. Check the browser test step for your operating system before relying on a build. Artifacts are uploaded before browser tests so failed runs can be diagnosed.

- **Fedora KDE on an Intel or AMD laptop** uses linux-x64. For 64-bit ARM Linux choose linux-arm64. Use a graphical session with X11 or XWayland. With the extracted files in Downloads, run the following in a terminal as your normal user.

```bash
cd ~/Downloads
sha256sum -c LaunchFlow-v0.8.18-linux-x64.sha256
mkdir -p "$HOME/.local/opt/launchflow-0.8.18"
tar -xzf LaunchFlow-v0.8.18-linux-x64.tar.gz -C "$HOME/.local/opt/launchflow-0.8.18"
"$HOME/.local/opt/launchflow-0.8.18/LaunchFlow/LaunchFlow"
```

- **Mac** uses osx-arm64 for Apple silicon or osx-x64 for Intel. Verify with shasum -a 256 -c and the matching .sha256 file. Open the DMG and drag LaunchFlow to Applications. Gatekeeper or managed device policies may prevent launch. Leave system security controls enabled.
- **Windows x64** uses the separate Windows installer workflow. Extract the artifact and run LaunchFlow-Setup-v0.8.18-x64.exe.

The runtime and two Playwright browsers are bundled. Keep the entire folder together. Linux needs glibc and desktop libraries including X11, fontconfig, GTK, NSS, ATK and ALSA. The native Linux jobs use Ubuntu. Fedora, other distributions, different display servers and managed devices require separate acceptance. Chromium needs its sandbox available. Linux defaults to Firefox. On Ubuntu 24.04 the first test runners opened Firefox but failed to start Chromium. Keep sandbox protections enabled and choose Firefox if affected. Use a regular desktop account.

## Move your sites

On Windows export an encrypted .launchflow backup and choose whether to include saved logins. On the other machine create an empty vault with a master password, open Transfer and enter the backup password. Import only trusted files. Site IDs and workspaces are retained. Windows Chromium-family choices become bundled Chromium, Firefox stays Firefox and default open-only stays open-only. Automatic runs and imported sites start disabled. Recheck all steps, domains and display choices before launching. Reconnect KeePassXC paths locally. Imported recorded actions can replay, so inspect them in Windows or remove them in Edit before running. Devices do not synchronize automatically.

## Differences to expect

- Use Add website, Run enabled, named groups, Layout, Settings and History. Drag Chromium sites to the map or select a screen. Placement is best effort, especially on Wayland and macOS Spaces. Firefox controls its own placement outside Windows.
- LaunchFlow stores encrypted site logins. Browser profiles on Linux and macOS are temporary and can leave files after a crash. Lock closes managed browsers. Use Lock before leaving the machine. The inactivity timer counts activity in LaunchFlow, including when you are working in another application as idle time.
- Automatic runs start on the first vault unlock after opening LaunchFlow. The selected VPN or network adapter must have an IP within 90 seconds. This does not verify a route. OS login registration, OS unlock triggers, tray hotkeys, Windows Hello, Group Policy, the visual Teach recorder and cross-origin sign-in prompts remain Windows features. Sign in manually for unsupported sign-in flows. Default browser windows remain outside LaunchFlow control.
- Optional KeePassXC uses /usr/bin/keepassxc-cli or /usr/local/bin/keepassxc-cli on Linux and /Applications/KeePassXC.app/Contents/MacOS/keepassxc-cli on macOS. Set database and optional key file in Settings, then the entry path in Edit.

## Build and verification

Run bash Desktop/package.sh on the matching OS and architecture with .NET 8 SDK. It publishes the native runtime, installs pinned browsers into staging, runs isolated vault and headless GUI tests and creates the package under dist. CI also runs the shared engine against a loopback test page with real browsers. A built archive alone does not establish GUI launch, Gatekeeper approval or six-screen placement. Test clean launch, wrong password, lock, reopen, backup transfer, VPN timeout, mixed DPI and display hotplug on the target machine.
