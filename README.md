<p align="center">
  <img src="LaunchFlow/Assets/LaunchFlow.png" width="92" height="92" alt="">
</p>

<h1 align="center">LaunchFlow</h1>

<p align="center"><strong>Open your daily workspace in one click.</strong></p>

<p align="center">
  <a href="#windows">Windows</a> &nbsp; · &nbsp;
  <a href="#linux">Linux</a> &nbsp; · &nbsp;
  <a href="#macos">macOS</a>
</p>

LaunchFlow opens your websites together, places browser windows on your chosen screens and signs in with credentials from an encrypted local vault. Use **Teach** to record clicks you repeat every day, like opening a dashboard after signing in.

## Choose your download

Sign in to GitHub and follow the link for your computer. Open the newest successful **preview build**, scroll to **Artifacts** and unzip the matching download.

| System | Processor | Download |
| --- | --- | --- |
| **Windows 10 / 11** | Intel or AMD | [Windows x64][win] |
| **Linux** | Intel or AMD | [linux-x64][desktop] |
| **Linux** | 64-bit ARM | [linux-arm64][desktop] |
| **macOS** | Apple silicon | [osx-arm64][desktop] |
| **macOS** | Intel | [osx-x64][desktop] |

[win]: https://github.com/KamiBuilds/LaunchFlow/actions/workflows/windows.yml?query=status%3Asuccess
[desktop]: https://github.com/KamiBuilds/LaunchFlow/actions/workflows/desktop.yml?query=status%3Asuccess

> [!NOTE]
> The .NET runtime is included. Install KeePassXC only if you want to use an existing KeePassXC database. Preview builds are unsigned and may be blocked by your device’s security settings.

### Windows

Choose the artifact ending in `-Windows`. Run the file starting with **`LaunchFlow-Setup-v`** and follow the setup wizard. The universal installer is for stable releases.

### Linux

Run `uname -m` if you’re unsure which package to choose. **`x86_64`** means x64 and **`aarch64`** means ARM64.

Extract the **`.tar.gz`** archive. In the extracted **LaunchFlow** folder, launch the app from a terminal.

```bash
./LaunchFlow
```

Keep the folder together. Use a graphical session with X11 or XWayland. Firefox and Chromium are included. Choose Firefox if Chromium’s sandbox is unavailable.

### macOS

Check **Apple menu → About This Mac** for your chip. Open the **`.dmg`**, drag **LaunchFlow** into **Applications** and open it there. Firefox and Chromium are included.

For Firefox window placement, use **LaunchFlow → Settings → Request Firefox placement access**, then review the request under **System Settings → Privacy & Security → Accessibility**.

<!-- Keep this installation guide on every branch. Preserve the branch-specific build marker below. -->
<!-- Current build: **v0.8.15** -->
