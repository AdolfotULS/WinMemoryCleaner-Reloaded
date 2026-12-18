# RamSweep: free RAM cleaner for Windows 11 and 10

**English** · [Español](README.es.md)

[![Release](https://img.shields.io/github/v/release/AdolfotULS/ram-sweep?style=for-the-badge&color=2ea44f)](https://github.com/AdolfotULS/ram-sweep/releases/latest) [![CI](https://img.shields.io/github/actions/workflow/status/AdolfotULS/ram-sweep/ci.yml?branch=main&style=for-the-badge&label=CI)](https://github.com/AdolfotULS/ram-sweep/actions/workflows/ci.yml) [![Windows](https://img.shields.io/badge/WINDOWS-10%20%7C%2011-blue?style=for-the-badge)](#what-it-cleans) [![License](https://img.shields.io/github/license/AdolfotULS/ram-sweep?style=for-the-badge)](/LICENSE)

**Free, portable RAM cleaner for Windows 10 and 11.** RamSweep frees memory (standby list, working set, file cache, modified pages and more) with documented Windows API calls. Two downloads: an installer or a single portable `.exe`. Open source.

[![RamSweep main window: memory areas, presets and the Optimize button](./docs/assets/images/main-window.png)](https://adolfotuls.github.io/ram-sweep/)

**[Download the installer](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep-Setup.exe)** · [Portable](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep.exe) · [Website](https://adolfotuls.github.io/ram-sweep/) · [Changelog](/CHANGELOG.md) · [Command line](#command-line) · [Build](#build-from-source)

## Highlights

Everything below is new since version 3.0.8 of the project RamSweep is based on (see [Credits](#credits)). Full detail in the [changelog](/CHANGELOG.md).

### Fixes

- **Cache flushes that actually work.** System File Cache and Modified File Cache used wrong `FSCTL` codes. The modified file cache flush no longer stops at the first volume that fails.
- **No more hangs or leaks.** Fixed the tray icon deadlock, shutdown races, a monitor busy-spin, and process and native handle leaks.
- **Survives the real world.** The tray icon comes back after Explorer restarts, the hotkey after hibernation. Working Set trimming no longer stops when a process exits mid-loop.
- **Settings you keep.** Saves can no longer lose the exclusion list. The app no longer rewrites every setting at startup. Reset and Always on top behave as expected.

### Security

- **Verified updates.** The updater checks version, strong-name signature and a mandatory SHA256. It downloads to a folder only administrators can change.
- **No path hijacking.** `schtasks` and `cmd` start from the Windows folder, never from the app folder.
- **Safe service install.** `/Install` refuses to run when the `.exe` sits in a folder that non-administrators can change, because the service runs as SYSTEM.
- **Safe migration.** Only known settings are copied from the user registry.

### Features

- **Optimize when an app starts.** Free memory for a game or heavy tool the moment it launches ([upstream #109](https://github.com/IgorMundstein/WinMemoryCleaner/issues/109)).
- **Protect apps in use.** Automatic runs leave alone the foreground app, apps with a visible window or playing sound, apps used in the last 2 minutes and their helper processes, so nothing you use stutters ([upstream #131](https://github.com/IgorMundstein/WinMemoryCleaner/issues/131)).
- **Smarter auto optimization.** Skip while a full-screen app runs. Clear the standby list only above a size you choose. Trim only apps idle for a while, back off when a run frees little, and wait while apps read memory back from disk.
- **Reacts to real pressure.** Automatic optimization by memory usage starts as soon as Windows reports low memory.
- **Away-time maintenance** (optional). While you are away and memory runs low, idle apps are trimmed; it stops the moment you touch the keyboard or mouse.
- **Efficiency mode for busy background apps** (optional). Background apps that hog the CPU while you work get a lower priority, Windows efficiency mode and low memory priority until they calm down, and are always restored.
- **Safe automatic mode.** On by default: automatic runs never flush the modified page list or registry cache, never combine pages, and clear only low-priority standby memory unless memory is almost full. Working sets are trimmed last, after the caches, so apps do not read just-trimmed memory back from disk.
- **Windows 11.** Build detection, EcoQoS efficiency mode in low priority, compressed memory and standby/modified list stats.
- **Light theme.** WCAG AA contrast. System, dark or light, switched without a restart.
- **Headless runs.** `/Optimize[:areas]`, `/Silent`, `/DryRun`, `/Pause[:minutes]` and `/Resume`.
- **Light in the tray.** While the window is closed, only a small Rust process stays in the notification area (a few MB) and runs the icon, the hotkey and the automatic optimizations. The window opens when you click the icon.
- **Pause and quiet.** Pause automatic optimization for an hour from the tray. No Windows notifications during games, presentations or Focus Assist.
- **Honest results.** Free memory gained and the change in available memory are reported separately. The Optimize button shows how much it can free right now.
- **Apps tab.** Running apps grouped by name with their memory, a filter, a Protect switch shared with the exclusion list and a Free memory button per app.
- **System status.** Memory compression, commit charge, page file, kernel pools and SysMain, with warnings, and an Export diagnostics button for bug reports.
- **Machine-readable logs.** Event Log entries are one line of JSON with stable Event IDs, identical in every language.
- **Tabbed window.** Memory, Automation, Tray icon, Settings and Apps tabs, with presets on top and the memory bars and Optimize button always at the bottom. Process lists as removable chips. Compact mode keeps the preset selector next to Optimize. Long translations wrap instead of being cut, and every control has a name for screen readers.
- **Tray color picker.** Pick any tray icon color with a saturation and brightness square, a hue bar, the five default swatches or a `#RRGGBB` code. Works with the keyboard (arrows, Enter, Escape), and Reset goes back to the default. Colors saved by earlier versions read the same.
- **Better UI.** Tooltips per memory area (translated), last result on the Optimize button, add excluded apps by `.exe`, the window reopens where you left it, sharper tray text on high-DPI.
- **Follows Windows.** The font size follows the Windows text size unless you pick your own, and the first start uses the Windows display language.
- **Languages.** Added Tamil, Serbian split into Cyrillic and Latin, Korean updated. 32 in total.

### Engineering

- Unit test project on NUnit 3, with integration tests kept opt-in. Screenshots are rendered by a test.
- Refactors: settings behind `ISettingsStore`, optimizations as an ordered step list, CLI parsing and startup task out of `App`.
- CI hardened: pinned actions, least-privilege permissions. Supported .NET analyzers. Command line build without administrator rights.
- Notification area process and memory engine in Rust (`rust/`), built into `RamSweep.exe`.
- Each release publishes two files, the installer `RamSweep-Setup.exe` and the portable `RamSweep.exe`, plus `RamSweep.exe.sha256` for the updater. Versions follow `major.minor.patch` (see the [changelog](/CHANGELOG.md)). This repo is also a Scoop bucket.
- Donation prompts removed.

## Screenshots

| Automation | Tray icon colors |
| :---: | :---: |
| ![](./docs/assets/images/main-window-automation.png) | ![](./docs/assets/images/color-picker.png) |
| **Settings** | **Compact mode** |
| ![](./docs/assets/images/main-window-settings.png) | ![](./docs/assets/images/main-window-compact.png) |
| **Apps** | **Memory** |
| ![](./docs/assets/images/main-window-apps.png) | ![](./docs/assets/images/main-window.png) |

## Install

| Method | How |
| :--- | :--- |
| **Installer** (recommended) | [RamSweep-Setup.exe](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep-Setup.exe). Installs RamSweep in Program Files with a Start menu shortcut; uninstall it from Windows Settings. If .NET Framework 4.8 is missing, it downloads it from Microsoft and installs it first. |
| **Portable** | [RamSweep.exe](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep.exe). One file, nothing to install. Run as administrator from any folder. |
| Scoop | `scoop bucket add ramsweep https://github.com/AdolfotULS/ram-sweep` then `scoop install ramsweep/ramsweep` |
| WinGet | Not published yet. Planned ID: `AdolfotULS.RamSweep`. |

Both are the same app and update themselves. Only the latest version is published; Windows 7, 8 and 8.1 are not supported. Requires **Windows 10 or 11** and **.NET Framework 4.8** (included in Windows 10 1903+ and Windows 11; on older Windows 10 the installer adds it, or [download it from Microsoft](https://dotnet.microsoft.com/download/dotnet-framework/net48)). On its first start RamSweep writes `ramsweep-tray.exe` next to itself: the small process that keeps the notification area icon and the automatic optimizations running while the window is closed.

**"Windows protected your PC"?** Builds are not code-signed yet, so SmartScreen warns about any new version until it has enough downloads. To run it safely:

1. Check that the file is the one published: its hash must match the SHA256 listed under "Which file do I download?" in the [release notes](https://github.com/AdolfotULS/ram-sweep/releases/latest).

   ```powershell
   (Get-FileHash .\RamSweep-Setup.exe -Algorithm SHA256).Hash.ToLower()
   ```

   The same text means it is the same file.
2. In the SmartScreen window, click **More info**, then **Run anyway**. Windows only asks once per file.

Don't turn off SmartScreen or add an antivirus exclusion for RamSweep: neither is needed.

If you install with Scoop, turn off **Auto Update** in the app so Scoop manages updates. The `winmemorycleaner` packages on Chocolatey, Scoop and WinGet install the original Windows Memory Cleaner, not RamSweep.

**Coming from 3.1 or a .NET 10 build (`RamSweep-SelfContained.exe`)?** Download 4.0 once by hand: those versions look for files that releases no longer publish, so they show a notice that opens the latest release. Your settings stay.

## What it cleans

| Memory area | What it does | Windows | Server |
| :--- | :--- | :---: | :---: |
| **Combined Page List** | Flushes pages merged by page combining. | 8+ | 2012+ |
| **Modified File Cache** | Writes pending file cache data to disk on all fixed drives. | XP+ | 2003+ |
| **Modified Page List** | Writes unsaved pages to disk and moves them to standby. | Vista+ | 2008+ |
| **Registry Cache** | Flushes registry hives held in memory. | 8.1+ | 2012+ |
| **Standby List** | Clears cached data from closed programs. Frees the most RAM. | Vista+ | 2008+ |
| **Standby List (low priority)** | Clears only the least important cached pages. | Vista+ | 2008+ |
| **System File Cache** | Trims the cache Windows uses for system files. | XP+ | 2003+ |
| **Working Set** | Makes running processes release unused memory. | XP+ | 2003+ |

To see it work: open `resmon.exe` > **Memory**, select only **Standby List**, click **Optimize**. Standby drops and Free grows by the same amount.

Also included: global hotkey (`CTRL+ALT+M`), tray icon with usage colors, compact mode, process exclusion list, run on startup, always on top, low priority mode. Settings live in `HKEY_LOCAL_MACHINE\Software\RamSweep`.

## Compared with version 3.0.8

What changed in automatic optimization since version 3.0.8 of the original project. Manual optimizations still run every area you select.

| | 3.0.8 | RamSweep |
| :--- | :---: | :---: |
| Order of the steps | Working set first, then the standby list (throws the trimmed pages away) | Caches first, working set last |
| Modified page list, registry cache, combined pages in automatic runs | Yes, if selected | No (safe mode, on by default) |
| Standby list in automatic runs | Full | Low priority only, unless memory is almost full or above a size you choose |
| Apps in use | Trimmed | Protected: foreground, visible windows, audio, last 2 minutes, just started, helpers |
| Which apps are trimmed | All of them, every time | Idle ones, largest first, 3 s budget, not again within 10 minutes |
| Trigger | Free memory below X%, every 5 minutes | Same, plus the Windows low memory signal, longer waits after runs that free little, and a pause while apps read memory back from disk |
| Full-screen games, presentations | Optimized and notified | Postponed and quiet |
| See what it would do | No | `/DryRun` |
| Memory per app, system status, diagnostics | No | Apps tab, System status, Export diagnostics |

## Command line

Run as administrator.

| Command | Effect |
| :--- | :--- |
| `/Optimize:StandbyList,WorkingSet /Silent` | Optimize the listed areas without the window. |
| `/StandbyList /WorkingSet ...` | Same, one switch per area: `/CombinedPageList`, `/ModifiedFileCache`, `/ModifiedPageList`, `/RegistryCache`, `/StandbyList` or `/StandbyListLowPriority`, `/SystemFileCache`, `/WorkingSet`. |
| `/Install`, `/Uninstall` | Install or remove the Windows service. Needs the `.exe` in an admin-only folder, such as `C:\Program Files\RamSweep`. |
| `/DryRun`, `/DryRun:Manual` | Show what an automatic (or manual) optimization would do and why each app would be skipped, without changing anything. Combine with `/Optimize:areas`. |
| `/Pause[:minutes]`, `/Resume` | Pause automatic optimization (60 minutes by default) or resume it. Works with or without RamSweep open. |
| `/Reset` | Close stuck windows, reset settings except language, turn off auto update. |

<details>
<summary><b>Troubleshooting and logs</b></summary>

**Antivirus or SmartScreen blocks the app.** It needs administrator rights and creates a startup task, and builds are unsigned. For SmartScreen, see the steps under [Install](#install). If an antivirus deletes or blocks the file, check its hash first, then report the false positive to [Microsoft](https://www.microsoft.com/en-us/wdsi/filesubmission) or to your antivirus vendor, or build it yourself. An exclusion is a last resort: only for the exact file whose hash you checked.

**The app crashes or will not open.** Run `RamSweep.exe /Reset` as administrator.

**Logs.** Event Viewer (`eventvwr`) > **Windows Logs > Application**, source **RamSweep**. One line of JSON per event.

| Event ID | Meaning |
| :--- | :--- |
| 1000 | Information |
| 1101 | Memory optimization completed |
| 1102 | One or more memory areas failed |
| 2000 | Warning |
| 3000 | Error |

Companion tools: [RAMMap](https://learn.microsoft.com/en-us/sysinternals/downloads/rammap), [Process Explorer](https://learn.microsoft.com/en-us/sysinternals/downloads/process-explorer).

</details>

<a name="build-from-source"></a>
<details>
<summary><b>Build from source</b></summary>

The window is WPF on .NET Framework 4.8 (SDK-style projects, C# 14 via a pinned Roslyn compiler package and PolySharp polyfills), MVVM, no third-party runtime dependencies. The notification area process and the memory engine are Rust (`rust/`, crates `engine` and `tray`). Needs the .NET SDK (`dotnet build`), or Visual Studio / Build Tools with the .NET desktop build tools workload, which includes the .NET SDK that `msbuild` needs to resolve `Microsoft.NET.Sdk`. The .NET Framework 4.8 targeting pack is optional: the reference assemblies come from NuGet.

```cmd
cargo build --release -p ramsweep-tray --manifest-path rust\Cargo.toml
dotnet build src\RamSweep.sln -c Release
```

Build the tray first: `RamSweep.exe` carries `rust\target\release\ramsweep-tray.exe` inside when it exists, and runs without the notification area process when it doesn't.

or `msbuild src\RamSweep.sln /restore /p:Configuration=Release`. No administrator rights needed.

Unit tests (the `Integration` category changes the machine, so it only runs when asked for by name):

```cmd
%USERPROFILE%\.nuget\packages\nunit.consolerunner\3.22.0\tools\nunit3-console.exe src\Test\bin\Release\RamSweep.Tests.dll --where "cat != Integration"
```

Regenerate the screenshots in `docs/assets/images` with `--where "cat == Screenshots"`.

</details>

<details>
<summary><b>Translations</b></summary>

Files live in [`src/Resources/Localization`](/src/Resources/Localization). Start from [English.json](/src/Resources/Localization/English.json) and write texts in lowercase; the app capitalizes them.

Test without rebuilding: save the file as `{locale-name}.json` (UTF-8, name from [ss64.com/locale.html](https://ss64.com/locale.html)) next to the `.exe` and start the app. To ship it, add it to `Resources\Localization` as an `Embedded Resource`.

</details>

## FAQ

**How do I free up RAM on Windows 11 or 10?** Install RamSweep (or run the portable `RamSweep.exe` as administrator) and press **Optimize**. It clears the standby list, trims the working sets of running apps and flushes the file cache, so that memory goes back to the free pool.

**How do I clear standby memory?** Turn on **Standby list** and press **Optimize**, or run `RamSweep.exe /Optimize`. RamSweep can also clear it on its own when free memory drops below a level you choose.

**Is this a "RAM booster" scam?** No. Every action is a documented Windows API call, the code is open, and Resource Monitor shows the result. It helps most on 8–16 GB machines or before launching something memory-hungry.

**Why administrator rights?** Windows only allows these memory operations from an elevated process.

**Is RamSweep related to Windows Memory Cleaner?** It started as a fork of it and is now an independent project with its own releases. See [Credits](#credits).

## Credits

RamSweep is based on [Windows Memory Cleaner](https://github.com/IgorMundstein/WinMemoryCleaner) by **Igor Mundstein** (version 3.0.8). It was published as WinMemoryCleaner-Reloaded until 3.0.28.

- **Igor Mundstein**: original author of Windows Memory Cleaner. The core design and features come from the original project.
- **Translators** of the original project:

<details>
<summary>Show translators</summary>

| Language | Contributor(s) |
|:---|:---|
| Albanian | [Omer Rustemi](https://github.com/omerrustemicode) |
| Arabic | [Abderraouf FELLAHI](https://github.com/flh-raouf), [Abdulmajeed Al-Rajhi](https://github.com/Abdulmajeed-Alrajhi) |
| Bulgarian | [Konstantin](https://github.com/constantinejc) |
| Chinese (Simplified) | [KaiHuaDou](https://github.com/KaiHuaDou), [Kun Zhao](https://github.com/kzhdev), [Rayden](https://github.com/raydenake22) |
| Chinese (Traditional) | [Rayden](https://github.com/raydenake22), [rtyrtyrtyqw](https://github.com/rtyrtyrtyqw) |
| Dutch | [Jesse](https://github.com/dragonhuntermc), [hax4dazy](https://github.com/hax4dazy) |
| French | [William VINCENT](https://github.com/wixaw) |
| German | [Calvin](https://github.com/Slluxx), [Niklas Englmeier](https://github.com/iamniklas), [Steve](https://github.com/uDEV2019) |
| Greek | [Theodoros Katsageorgis](https://github.com/tkatsageorgis) |
| Hebrew | [Eliezer Bloy](https://github.com/eliezerbloy) |
| Hungarian | [gycsisz](https://github.com/gycsisz) |
| Indonesian | [Mochammad Misbahus Surur](https://github.com/Eskeyz), [Minids](https://github.com/tdnphantom) |
| Irish | [Happygolucky254](https://github.com/Happygolucky254) |
| Italian | [Michele](https://github.com/wintrymichi) |
| Japanese | [dai](https://github.com/dai) |
| Korean | [VenusGirl](https://github.com/VenusGirl) |
| Macedonian | [Dimitrij Gjorgji](https://github.com/Cathadox) |
| Norwegian | [Dan](https://github.com/danorse) |
| Persian | [Kavian](https://github.com/KavianK) |
| Polish | [Patryk](https://github.com/Fresta56) |
| Portuguese (Portugal) | AI |
| Russian | [Ruslan](https://github.com/ruslooob) |
| Serbian (Cyrillic and Latin) | [Dragoš Milošević](https://github.com/DragorMilos), [Radoš Milićev](https://github.com/rammba) |
| Slovenian | [Jadran Rudec](https://github.com/JadranR) |
| Spanish | [Ajneb Al Revés](https://github.com/AjnebAlReves), [Fran](https://github.com/FrannDzs) |
| Tamil | [Deepak](https://github.com/lavanyadeepak) |
| Thai | [nongice](https://github.com/21icepril) |
| Turkish | [Rıza Emet](https://github.com/rizaemet), [Viollje](https://github.com/Viollje) |
| Ukrainian | [Riebi](https://github.com/RieBi), [Oleksandr](https://github.com/Mariachi1231) |

</details>

## License

[GPL-3.0](/LICENSE), same as the original project. Copyright of the original code belongs to its author.

The app embeds these fonts and icons, each under its own license:

- [Cascadia Mono](https://github.com/microsoft/cascadia-code): [SIL Open Font License 1.1](/src/Resources/Fonts/CascadiaMono/OFL.txt)
- [Material Symbols](https://github.com/google/material-design-icons): [Apache License 2.0](/src/Resources/Icons/LICENSE)
