<div align="center">

<img src="assets/icon.png" width="160" alt="Awake icon">

# Awake

**Keep your PC awake. One click, right from the tray.**

A tiny system tray app that stops Windows from going to sleep<br>
for as long as you want: one click on the pill and that's it.

[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)](#requirements)
[![C#](https://img.shields.io/badge/C%23-WinForms-512BD4?logo=dotnet&logoColor=white)](Awake.cs)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/AndreaPolazzo/Awake?label=download)](https://github.com/AndreaPolazzo/Awake/releases/latest)

[Website](https://andreapolazzo.github.io/Awake/) · [Features](#-features) · [Install](#-install) · [Triggers](#-triggers) · [How it works](#%EF%B8%8F-how-it-works) · [FAQ](#-faq) · [Roadmap](#%EF%B8%8F-roadmap)

</div>

---

## ✨ Why

Sometimes you just need the PC to stay on: a long download, a render, a presentation, a remote session.
On Windows you have to dig into *Settings → System → Power*, change the sleep timeout, and then remember to change it back.

**Awake** puts that switch in the system tray. Your power settings are never touched: when the session ends, Windows goes back to behaving exactly as before.

<div align="center">
<img src="assets/states.png" width="820" alt="Tray icon states">
</div>

## 🚀 Features

- **One click** on the tray icon: awake ↔ normal (half amber pill = awake)
- **Sessions**: indefinitely, 15 / 30 minutes, 1 / 2 / 4 / 8 hours
- **While an app is running**: stays awake until that program closes (a render, a download, a game)
- **Keep display on** toggle: keep only the system awake, or the screen too
- **[Triggers](#-triggers)**: activates by itself when the charger, an external display or a specific audio device is connected
- **Launch at login** and **activate when Awake starts**
- **Follows** light and dark taskbars automatically
- **5 languages**: follows your Windows language (English, Italiano, Español, Français, Deutsch)
- **Updates itself**: checks GitHub Releases and offers to install the new version
- **Doesn't change your power plan**, needs no admin rights
- **Tiny**: a ~80 KB app, with a no-admin installer or as a single portable `.exe` (uses the .NET Framework already in Windows)

## 📦 Install

### Installer (recommended)

1. Download **[`AwakeSetup.exe`](https://github.com/AndreaPolazzo/Awake/releases/latest/download/AwakeSetup.exe)** from the latest [Release](https://github.com/AndreaPolazzo/Awake/releases/latest)
2. Run it: no admin rights needed, it installs to `%LOCALAPPDATA%\Programs\Awake` and adds Awake to the Start menu
3. The first time, SmartScreen may warn you because the app isn't code-signed:
   click **More info → Run anyway**

> [!TIP]
> Windows may hide new tray icons under the **^** arrow: drag the pill onto the taskbar to keep it visible.

### Portable

Prefer no installer? Download **[`Awake.exe`](https://github.com/AndreaPolazzo/Awake/releases/latest/download/Awake.exe)**, put it in a folder of your choice and run it.
Turn on **Launch at login** from its menu. A `Awake.zip` with the same `.exe` is also attached to every Release.

### Build from source

All you need is the **.NET SDK** (no Visual Studio):

```powershell
winget install Microsoft.DotNet.SDK.8
git clone https://github.com/AndreaPolazzo/Awake.git
cd Awake
.\build.ps1
```

The script compiles, copies the app to `%LOCALAPPDATA%\Programs\Awake` and launches it.
After that, the cloned folder is no longer needed.

### Updating

Awake tells you itself when a new version is out and replaces its own `.exe` in a click. Or grab the latest Release manually, or from source: `git pull; .\build.ps1`

### Uninstalling

- **Installer**: *Settings → Apps → Installed apps → Awake → Uninstall*. Settings and the login entry are removed too.
- **Portable**: right-click the pill → turn off **Launch at login** → **Quit**, then delete `Awake.exe` (and optionally the registry key `HKEY_CURRENT_USER\Software\Awake`).

### Requirements

- Windows 10 or Windows 11
- .NET Framework 4.8 (already included in Windows 10 1903+ and Windows 11)

## 🎯 Triggers

Triggers turn Awake on by themselves, and off again, when your setup changes.
Open **Triggers** in the menu, turn on **Activate automatically** and pick the conditions. **All** the selected ones must be true:

| Condition | True when |
|---|---|
| 🔌 Charger is connected | the laptop is on AC power |
| 🖥️ External display is connected | a monitor is plugged in via HDMI, DisplayPort, USB-C… |
| 🎧 Audio device is connected | the audio device you picked (e.g. your USB audio interface) is present |

Example: *charger + external display + audio interface* → the laptop stays awake only when it's docked at the desk, and sleeps normally when you take it away.

Triggers never override a session you started yourself, and they stop only the sessions they started.

## ⚙️ How it works

Awake doesn't edit your power plan or simulate keystrokes. It asks Windows not to sleep, the same way video players do:

```
             click / session / trigger
                        │
                        ▼
SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED [| ES_DISPLAY_REQUIRED])
                        │
          ┌─────────────┴──────────────┐
          │                            │
   session running              session ended / quit
   PC stays awake       SetThreadExecutionState(ES_CONTINUOUS)
                          normal power settings again
```

- The request lives as long as the app: if Awake is closed or crashes, Windows goes back to normal by itself
- You can see it with `powercfg /requests` (as administrator)
- The tray icon is drawn at runtime at the right size for your DPI, white or black depending on the taskbar theme
- External displays are detected with `WmiMonitorConnectionParams` (built-in panels are ignored), audio devices with `Win32_SoundDevice`
- Settings live in `HKCU\Software\Awake`, launch at login in `HKCU\…\CurrentVersion\Run`

### Project structure

```
Awake/
├── Awake.cs          # the whole app: power, sessions, triggers, icon, menu, updates
├── Awake.csproj      # .NET Framework 4.8 WinForms, version number
├── app.manifest      # per-monitor DPI, no admin
├── Awake.ico         # app icon
├── build.ps1         # build, install, launch (-CI: create dist\Awake.exe and zip)
├── installer.iss     # Inno Setup script for AwakeSetup.exe
├── .github/workflows # automated builds and Releases
├── docs/             # website (GitHub Pages)
└── assets/           # README images
```

### Releases

Every push to `main` builds the app on a GitHub-hosted Windows runner and publishes the Release `v<version>` with the installer, the portable `.exe` and the zip.
To ship a new version, bump `<Version>` in `Awake.csproj`.

## ❓ FAQ

<details>
<summary><b>The PC goes to sleep anyway when I close the lid</b></summary>
<br>
That's the lid action, a separate setting that Windows always applies. Set <i>Control Panel → Power Options → Choose what closing the lid does → Do nothing</i> (at least "Plugged in") if you want to keep working with the lid closed and an external display.
</details>

<details>
<summary><b>Does it work when I lock the PC (Win + L)?</b></summary>
<br>
Yes, the system stays awake. On laptops with <i>Modern Standby</i>, turning the screen off can still send the PC into standby: if that happens, leave <b>Keep display on</b> enabled.
</details>

<details>
<summary><b>Does it change my power plan?</b></summary>
<br>
No. Nothing is written to your power settings, so there's nothing to restore. When the session ends, the normal timeouts apply again.
</details>

<details>
<summary><b>Does it need administrator rights?</b></summary>
<br>
No. Everything happens for your user only.
</details>

<details>
<summary><b>Windows says "Windows protected your PC"</b></summary>
<br>
That's SmartScreen: the <code>.exe</code> isn't signed with a code-signing certificate (they cost hundreds of euros a year). Click <b>More info → Run anyway</b>. Building it yourself with <code>build.ps1</code> avoids it.
</details>

<details>
<summary><b>The trigger doesn't see my external display</b></summary>
<br>
Some docks and DisplayLink adapters don't report the connection type. In that case Awake falls back to counting screens: it works as long as the laptop panel is on too.
</details>

## 🗺️ Roadmap

- [x] Prebuilt Releases (installer + portable `.exe`)
- [x] Triggers: charger, external display, audio device
- [ ] More triggers: Wi-Fi network, CPU/network activity, time of day
- [ ] Custom session length
- [ ] Global hotkey
- [ ] winget package
- [ ] Code signing
- [x] [Website](https://andreapolazzo.github.io/Awake/)

## 🤝 Contributing

Issues and pull requests are welcome. For bigger changes, please open an issue first to discuss it.

1. Fork the project
2. Create a branch: `git checkout -b feature/my-feature`
3. Commit: `git commit -m "Add my-feature"`
4. Push: `git push origin feature/my-feature`
5. Open a Pull Request

## 📄 License

Distributed under the MIT License. See [`LICENSE`](LICENSE).

---

<div align="center">

Made with ☕ by [**Andrea Polazzo**](https://andreapolazzo.com)

If you find it useful, leave a ⭐

</div>
