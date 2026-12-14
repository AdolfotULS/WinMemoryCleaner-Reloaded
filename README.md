# Windows Memory Cleaner (fork)

[![](https://img.shields.io/badge/WINDOWS-XP%20%E2%80%93%2011-blue?style=for-the-badge)](#windows-memory-cleaner-fork) [![](https://img.shields.io/badge/SERVER-2003%20%E2%80%93%202025-blue?style=for-the-badge)](#windows-memory-cleaner-fork) [![](https://img.shields.io/github/license/AdolfotULS/WinMemoryCleaner-Reloaded?color=2ea44f&style=for-the-badge)](/LICENSE)

A small, portable Windows app that frees RAM using documented Windows API calls. No installer. Needs administrator rights.

> **WinMemoryCleaner-Reloaded is a fork.** The original project is [IgorMundstein/WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner), created by **Igor Mundstein**. This fork adds stability and security fixes (handle leaks, shutdown hangs, tray icon deadlocks) and merges reviewed pull requests from the original repository. It is not an official release channel.

[![](./docs/assets/images/main-window.png)](#windows-memory-cleaner-fork)

## Contents

- [Get the app](#get-the-app)
- [What it cleans](#what-it-cleans)
- [Features](#features)
- [Command line](#command-line)
- [Troubleshooting](#troubleshooting)
- [FAQ](#faq)
- [Translations](#translations)
- [Credits](#credits)
- [License](#license)

## Get the app

Download `WinMemoryCleaner-Reloaded.exe` from the [latest release](https://github.com/AdolfotULS/WinMemoryCleaner-Reloaded/releases/latest). It is portable: no installer, just run it.

- **Direct download:** [WinMemoryCleaner-Reloaded.exe](https://github.com/AdolfotULS/WinMemoryCleaner-Reloaded/releases/latest/download/WinMemoryCleaner-Reloaded.exe). Each release also publishes `WinMemoryCleaner-Reloaded.exe.sha256` and `checksums.txt`.
- **Scoop:** this repository is also a Scoop bucket.

  ```powershell
  scoop bucket add reloaded https://github.com/AdolfotULS/WinMemoryCleaner-Reloaded
  scoop install reloaded/winmemorycleaner-reloaded
  ```

- **WinGet:** not published yet. The package ID will be `AdolfotULS.WinMemoryCleaner-Reloaded` once it is accepted in [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs).

Fork builds are not code-signed, so Windows SmartScreen may warn on first run. Compare the SHA256 with the release's `.sha256` file:

```powershell
(Get-FileHash .\WinMemoryCleaner-Reloaded.exe -Algorithm SHA256).Hash
```

The in-app **Auto Update** setting downloads new releases of this fork and checks version, strong-name signature and SHA256 before installing. Turn it off if you install with Scoop, so Scoop manages updates.

The original builds (signed, and published as `winmemorycleaner` on Chocolatey, Scoop and WinGet) are on the [original releases page](https://github.com/IgorMundstein/WinMemoryCleaner/releases). They install the upstream app, not this fork.

### Build from source

1. Install Visual Studio (or Build Tools) with the .NET Framework 4.x targeting packs.
2. Open `src/WinMemoryCleaner.sln`.
3. Build in `Release`. The output is a single `WinMemoryCleaner-Reloaded.exe`.

```cmd
nuget restore src\WinMemoryCleaner.sln
msbuild src\WinMemoryCleaner.sln /p:Configuration=Release
```

The command line build does not need administrator rights. Only the first build inside Visual Studio does, because it copies the .NET Framework 4.0 reference assemblies for the XAML designer.

Run the unit tests with NUnit 3. The `Integration` tests change the machine (they empty memory and touch services and the registry), so they only run when asked for by name:

```cmd
src\packages\NUnit.ConsoleRunner.3.22.0\tools\nunit3-console.exe src\Test\bin\Release\WinMemoryCleaner.Tests.dll --where "cat != Integration"
```

The screenshots in `docs/assets/images` are rendered by a test, without opening a window or reading your settings:

```cmd
src\packages\NUnit.ConsoleRunner.3.22.0\tools\nunit3-console.exe src\Test\bin\Release\WinMemoryCleaner.Tests.dll --where "cat == Screenshots"
```

## What it cleans

Each option calls a native Windows function. Availability depends on the Windows version.

| Memory area | What it does | Windows | Server |
| :--- | :--- | :---: | :---: |
| **Combined Page List** | Flushes pages merged by Windows' page-combining feature. | 8+ | 2012+ |
| **Modified File Cache** | Writes pending file cache data to disk on all fixed drives. | XP+ | 2003+ |
| **Modified Page List** | Writes unsaved pages to disk and moves them to the standby list. | Vista+ | 2008+ |
| **Registry Cache** | Flushes registry hives held in memory. | 8.1+ | 2012+ |
| **Standby List** | Clears all cached data from closed programs. Frees the most RAM. | Vista+ | 2008+ |
| **Standby List (low priority)** | Clears only the least important cached pages. Gentler. | Vista+ | 2008+ |
| **System File Cache** | Trims the cache Windows uses for system files. | XP+ | 2003+ |
| **Working Set** | Makes running processes release memory they are not using. | XP+ | 2003+ |

### Check it yourself

1. Open **Resource Monitor** (`resmon.exe`) and go to the **Memory** tab.
2. Note the blue **Standby** bar.
3. In the app, select only **Standby List** and click **Optimize**.
4. Standby drops and **Free** grows by the same amount.

## Features

- **Auto optimization**: every X hours, when free RAM drops below X %, or when one of the apps you list starts. Optionally skipped while a full-screen app or game is running, optionally leaves the app you are using untouched, and the standby list is only cleared above a size you choose.
- **Global hotkey**: optimize from anywhere (default `CTRL+ALT+M`), can be turned off.
- **Tray icon**: shows memory usage, custom colors and warning/danger levels, middle-click to optimize, notification with how much memory was freed.
- **Compact mode**: shrink the window to a small memory monitor.
- **Process exclusion list**: processes the app will never touch. Pick them from the running processes or browse for their .exe file.
- **Startup options**: run on Windows startup (scheduled task), start minimized, Start Menu shortcut.
- **Theme**: dark, light, or follow Windows.
- **Other**: always on top, close to tray, close after optimizing, low priority mode, font size, virtual memory display, the window opens where you left it, and tooltips explain each memory area and show the last optimization result.
- **32 languages**, including right-to-left.

[![](./docs/assets/images/main-window-compact.png)](#features)

Settings are stored in the registry at `HKEY_LOCAL_MACHINE\Software\WinMemoryCleaner`.

## Command line

Run as administrator.

**Optimize without the window** (any combination):

```cmd
WinMemoryCleaner-Reloaded.exe /ModifiedFileCache /StandbyList /WorkingSet
```

Options: `/CombinedPageList`, `/ModifiedFileCache`, `/ModifiedPageList`, `/RegistryCache`, `/StandbyList` or `/StandbyListLowPriority`, `/SystemFileCache`, `/WorkingSet`.

**Windows service** (runs in the background with your saved settings):

```cmd
WinMemoryCleaner-Reloaded.exe /Install
WinMemoryCleaner-Reloaded.exe /Uninstall
```

The service runs as SYSTEM, so `/Install` only works when the executable is in a folder that only administrators can change, such as `C:\Program Files\WinMemoryCleaner-Reloaded`.

**Reset to factory defaults** (closes stuck windows, resets settings except language, turns off auto update):

```cmd
WinMemoryCleaner-Reloaded.exe /Reset
```

## Troubleshooting

### Antivirus or SmartScreen blocks the app

The app needs administrator rights and creates a startup task, so some antivirus tools flag it. Builds from this fork are **not signed**, so SmartScreen warnings are expected.

- Build it yourself from this source code, or
- Add an exclusion in [Windows Security](https://support.microsoft.com/en-us/windows/add-an-exclusion-to-windows-security-811816c0-4dfd-af4a-47e4-c301afe13b26), or
- Report a false positive to [Microsoft](https://www.microsoft.com/en-us/wdsi/filesubmission).

### The app crashes or will not open

Run `WinMemoryCleaner-Reloaded.exe /Reset` as administrator (see [Command line](#command-line)).

### Logs

Everything is logged to the Windows Event Viewer:

1. Press **Win + R**, type `eventvwr`, press Enter.
2. Go to **Windows Logs > Application**.
3. Filter by source **Windows Memory Cleaner**.

Each event is one line of JSON. The memory area names, the reason (`Manual`, `Schedule`, `LowMemory`) and the durations (seconds, with a dot) are the same on every machine, whatever its language. Filter by Event ID:

| Event ID | Meaning |
| :--- | :--- |
| 1000 | Information |
| 1101 | Memory optimization completed |
| 1102 | One or more memory areas failed to optimize |
| 2000 | Warning |
| 3000 | Error |

### Useful companion tools

- [RAMMap](https://learn.microsoft.com/en-us/sysinternals/downloads/rammap): shows exactly where physical memory goes.
- [Process Explorer](https://learn.microsoft.com/en-us/sysinternals/downloads/process-explorer): per-process memory, handles and DLLs.

## FAQ

**Is this a "RAM booster" scam?**
No. Every action is a documented Windows API call, the code is open, and you can watch the result in Resource Monitor. It helps most on PCs with 8–16 GB of RAM, or before launching something that needs a lot of memory.

**Why does it need administrator rights?**
Windows only allows these memory operations from an elevated process.

**How is the project built?**
WPF on .NET Framework 4.0, MVVM, no third-party dependencies, single portable `.exe`, compatible back to Windows XP / Server 2003.

## Translations

Language files live in [`src/Resources/Localization`](/src/Resources/Localization). Use [English.json](/src/Resources/Localization/English.json) as the base. Write texts in **lowercase**; the app capitalizes them.

To test a translation without rebuilding:

1. Find your locale name at [ss64.com/locale.html](https://ss64.com/locale.html).
2. Save the file as `{locale-name}.json` (UTF-8) next to `WinMemoryCleaner-Reloaded.exe`.
3. Start the app.

To include it in the build, add it to `Resources\Localization` with **Build Action** = `Embedded Resource`.

## Credits

- **Igor Mundstein**: original author and maintainer of [WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner). All core design and features come from the original project.
- **Translators** of the original project:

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

## License

[GPL-3.0](/LICENSE), same as the original project. Copyright of the original code belongs to its author.
