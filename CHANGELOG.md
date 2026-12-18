# Changelog

Versions up to 3.0.8 come from the [original project](https://github.com/IgorMundstein/WinMemoryCleaner); their issue links point there.

### 3.1.2

**2026-12-18**

- If the optimization hotkey is already taken by Windows or another app, the notification area icon says so, as the window did, instead of leaving it off silently
- If the notification area process closes with an error right when it starts, RamSweep runs as before (without it) instead of leaving nothing open, and writes the reason in the Windows event log
- The notification area process writes its warnings and errors (hotkey in use, memory areas that failed to optimize, crashes) in the Windows event log under the RamSweep source, like the app

### 3.1.1

**2026-12-18**

- RamSweep updated from 3.0 gets the notification area process too: the 3.0 updater only replaced `RamSweep.exe`, so on its first start on Windows 10 or 11 RamSweep downloads `ramsweep-tray.exe` of the same version, checks its SHA256 and uses it from the next start. On older Windows it keeps running as before
- Uninstalling also removes `ramsweep-tray.exe`

### 3.1.0

**2026-12-18**

- Windows 10 and 11 only. The notification area icon, the automatic optimizations and the memory engine now run in a small separate process written in Rust (`ramsweep-tray.exe`, installed next to `RamSweep.exe`), and the window opens only when you click the icon, so far less memory stays in use while RamSweep sits in the notification area
- Both installers (`RamSweep-Setup-NetFramework.exe` and `RamSweep-Setup-Net10.exe`) now require Windows 10 or later and install the tray with the app
- The window sends its optimizations to that process, so there is one optimization at a time and the open window shows the automatic ones too
- The updater replaces both files, and the icon tells you when a new version is out even with the window closed; click the notification to update
- On Windows 11 the notification area icon stays visible after the update instead of moving to the hidden icons (^); if you hide it yourself, it stays hidden
- Presets: the one you choose is remembered. Changing a setting by hand lasts until RamSweep starts again, which goes back to the chosen preset; to keep your changes, save them as a new preset. The built-in presets never change

### 3.0.46

**2026-12-17**

- The installers open RamSweep at the end through Windows, which asks for administrator rights, instead of failing with "CreateProcess failed; code 740"

### 3.0.45

**2026-12-17**

- The .NET 10 build (`RamSweep-SelfContained.exe` and `RamSweep-Setup-Net10.exe`) writes accents and other non-English text as is in the Windows event log, like the .NET Framework build, instead of escape codes such as `excepci\u00F3n`

### 3.0.44

**2026-12-17**

- The installers say which runtime they install: `RamSweep-Setup-NetFramework.exe` (the previous `RamSweep-Setup.exe`, .NET Framework 4.8) and the new `RamSweep-Setup-Net10.exe`, which installs the .NET 10 build with the runtime built in (Windows 10 1607 or later, x64). Both install as RamSweep, so installing one replaces the other. The portable `RamSweep.exe` and `RamSweep-SelfContained.exe` keep their names

### 3.0.43

**2026-12-17**

- `RamSweep-Setup.exe` installs .NET Framework 4.8 when it is missing (Windows 7, 8.1 and older Windows 10) instead of stopping: it downloads Microsoft's installer, checks that it is the expected file and runs it before installing RamSweep. If Windows needs a restart for .NET, the setup offers it at the end and doesn't start RamSweep before it

### 3.0.42

**2026-12-17**

- New `RamSweep-Setup.exe` installer, published with every release next to the portable files. It installs `RamSweep.exe` in Program Files, adds it to the Start menu and to the installed apps list, and its uninstaller also removes the RamSweep service and startup task. The installed app keeps updating itself. The portable `RamSweep.exe` and `RamSweep-SelfContained.exe` don't change
- Website: the screenshots were stretched (squeezed to an old image height); they keep their real proportions again

### 3.0.41

**2026-12-16**

- Uses about 29 MB less memory while it waits in the notification area after you open it (82 MB instead of 111 MB of private memory in our measurement): the window is drawn without the GPU, which kept about 30 MB of Direct3D memory for as long as the app ran, and 30 seconds after the window is hidden in the notification area it is closed and created again the next time you open it
- A question the app asks while its window is hidden (such as "Update now?") waits for the next time you open the window

### 3.0.40

**2026-12-16**

- The font size follows the Windows text size (Settings > Accessibility > Text size) by default, so it matches the rest of Windows: 12 at 100 %, larger if you made Windows text bigger. Moving the font size slider switches to your own size, and the new "Use the Windows text size" option goes back. The slider now goes down to 10
- On the first start, the language is the Windows display language (for example Spanish), then the regional format, instead of the regional format only
- The tests no longer read or write the app's real settings, which could leave an installed RamSweep in another language

### 3.0.39

**2026-12-16**

- Automatic optimization by memory usage reacts as soon as Windows reports low memory, instead of waiting for the next check. The cooldown, back-off, pause and full-screen rules still apply
- New "Away-time maintenance" option (off by default): when you have been away for a few minutes (10 by default) and memory is running low, idle background apps are trimmed and low-priority standby memory is cleared. With safe mode off it also clears the combined page list. It stops as soon as you touch the keyboard or mouse, and runs at most every 30 minutes
- New "Efficiency mode for busy background apps" option (off by default): while you use the PC, background apps that use a lot of CPU get a lower priority, Windows efficiency mode and a low memory priority until they calm down. Apps in use, excluded apps and Windows processes are never touched. Everything is restored when the app calms down, when you step away, turn the option off, sign out or close RamSweep, and at the next start if RamSweep was closed unexpectedly
- "Protect apps in use" is now on by default, also in the Balanced preset (the Aggressive preset still includes them)
- The automatic optimization options on the Automation tab are in two columns, so the window stays shorter

### 3.0.38

**2026-12-16**

- New Apps tab: running apps grouped by name (all Chrome processes in one row) with their memory, sorted by size, with a filter. Each app has a Protect switch, shared with the exclusion list on the Automation tab, and a Free memory button that trims every process of the app except the ones you are using. Windows processes show a lock and protected apps can't be freed
- The Optimize button shows how much memory it can free right now, under the memory areas and in its tooltip
- New System status card on the Settings tab: memory compression, commit charge, page file, kernel pools and the SysMain service, with a warning for high commit, no page file or compression turned off
- New Export diagnostics button that saves a text report (version, system, settings, memory, what an automatic optimization would do and the top apps) to attach to a bug report. Nothing is sent anywhere

### 3.0.37

**2026-12-16**

- Working set trimming now runs last, after the standby list and the caches are cleared. Before, the standby list was cleared right after trimming, which threw away the memory just trimmed and made apps read it back from disk
- New safe mode for automatic optimizations, on by default: they skip the modified page list, the registry cache and the combined page list, and clear only low-priority standby memory unless memory is almost full (less than 512 MB available or 95% in use). Manual optimizations still run every selected area
- "Skip the app in use" is now "Protect apps in use": automatic optimizations also leave alone apps with a visible window, apps playing sound (Store apps included), apps used in the last 2 minutes, apps started in the last 3 minutes, and their parent and helper processes. The Windows service follows the same list, and when the app is not running to tell it what is in use, it clears only the caches
- Automatic optimizations only trim apps that have been idle for a while (5 minutes by default, set on the Automation tab), skip other users' apps and apps trimmed in the last 10 minutes unless they grew, start with the largest apps and stop after 3 seconds (10 for manual runs)
- Automatic optimizations by memory usage wait longer after runs that free little memory, and skip trimming while apps are already reading memory back from disk
- New `/DryRun` and `/DryRun:Manual` command line options show what an optimization would do and why each app would be skipped, without changing anything

### 3.0.36

**2026-12-16**

- Pause automatic optimization for 1 hour from the tray menu or the Automation tab, and resume it any time. The window shows when the pause ends, and the Windows service honors it too
- New command line options `/Pause[:minutes]` (60 by default) and `/Resume`. They work whether or not RamSweep is already running
- Windows notifications stay quiet during full-screen apps and games, presentations, Focus Assist and while you are away. Warnings and errors still show, and the in-app notification is always updated
- The optimization result reports the free memory gained and the change in available memory separately, for example "freed 1.2 GB (available +300 MB)". Clearing the standby list moves memory from standby to free without changing "available", so the app no longer says "freed 0 MB" when that is all that happened

### 3.0.35

**2026-12-16**

- Fixed: the app had no icon in the taskbar after updating itself. The update kept the permissions of its download folder (only Administrators and SYSTEM), so Windows could not read the exe to show its icon. The app now gives its exe the permissions of the folder it is in when it starts, which also repairs copies updated by earlier versions. Each window also carries the icon in its window class, so the taskbar finds it without asking the elevated window
- The optimization result always shows inside the app window when it is open, with the freed memory and its share of the RAM (for example "1.4 GB (4%)"). The "Show optimization notifications" setting now only turns the Windows notification on or off

### 3.0.34

**2026-12-15**

- When a new version is found, the app asks first: "Update now" or "Later", inside the app window. Before, it closed and restarted without warning, which looked like a crash. "Later" asks again at the next daily check. If the window is closed, a Windows notification says a new version is available and opens the window when clicked
- While it updates, the window says "Updating to version X. The app will restart"
- The app icon shows in the taskbar again: the icon file now stores the small sizes (16 to 128 px) as bitmaps, which the Windows shell and taskbar expect, and adds 20 and 40 px for 125% scaling

### 3.0.33

**2026-12-15**

- Notifications also show inside the app window, for people who have Windows notifications turned off: how much memory each optimization freed, the version the app updated to, and when a new version could not be installed (click it to open the download page). A notification that arrives while the window is closed or minimized shows when you open it. When you are looking at the window, the Windows notification is skipped so it does not show twice
- The optimization notification has a "Memory optimized" title and lists the freed memory below it

### 3.0.32

**2026-12-15**

- If a newer version is found but cannot be installed automatically, a notification says so; clicking it opens the latest release on GitHub to download it by hand
- Releases only publish `RamSweep.exe`, `RamSweep-SelfContained.exe` and their `.sha256`: the zip, `checksums.txt` and the copies under the old name `WinMemoryCleaner-Reloaded.exe` are gone. Versions 3.0.28 and earlier no longer update themselves; download RamSweep from the latest release
- The release notes are this changelog entry instead of the merge commit message

### 3.0.31

**2026-12-15**

- New `RamSweep-SelfContained.exe` download: the same app on .NET 10 with the runtime built in, for computers without .NET Framework 4.8 (Windows 10 1607 or later, x64, about 67 MB). It updates itself from its own release file. `RamSweep.exe` stays the small .NET Framework 4.8 build for Windows 7 SP1 to 11
- The project now builds for `net48` and `net10.0-windows`; on .NET 10 the Windows service is registered with `sc.exe`

### 3.0.30

**2026-12-15**

- The tray icon warning and danger levels use sliders (1–99%) with the value shown next to them, instead of lists of 99 numbers; arrow keys move 1, Page Up and Page Down move 10
- No more blue Windows wait cursor while the app is busy: the Optimize button already shows the progress in the theme colors

### 3.0.29

**2026-12-15**

- The app is now called RamSweep (until 3.0.28 it was published as WinMemoryCleaner-Reloaded); the repository moved to [AdolfotULS/ram-sweep](https://github.com/AdolfotULS/ram-sweep) and the executable is `RamSweep.exe`
- Updating from 3.0.28 or earlier works as usual: the first start moves the settings, presets and process lists to `HKEY_LOCAL_MACHINE\Software\RamSweep`, and renames the startup task, the Windows service and the Start Menu shortcut
- Releases also publish `WinMemoryCleaner-Reloaded.exe` and its `.sha256`, so earlier versions can still update themselves
- The Scoop manifest is now `ramsweep` (`scoop bucket add ramsweep https://github.com/AdolfotULS/ram-sweep`)

### 3.0.28

**2026-12-15**

- Fix: releasing the app's own memory (after a tray icon click, an optimization, or a language or theme change) no longer waits for pending finalizers. That wait has no time limit, so one stuck finalizer could freeze the window or the optimization (upstream fix for long-running hangs)
- The app's own memory release also compacts the large object heap once, so its free space can be returned to Windows
- Fix: if Windows rejects the main window when it is shown again from the tray icon or by a second launch, for example in Parallels Coherence mode (upstream issue #175), the window is replaced by a new one instead of staying unusable
- A replaced or closed main window stops listening to the app's events, so it no longer stays in memory

### 3.0.27

**2026-12-15**

- Fix: the preset name box keeps a usable width in every language: the preset list with Rename and Delete sits on one row, and the name box with Save on the row below
- Fix: the warning icon of an invalid preset name is red again (it took the memory bar color, yellow since 3.0.25)
- The website uses the new colors, logo and Cascadia Mono font

### 3.0.26

**2026-12-15**

- Fix: German texts write nouns in capitals inside the text (for example "Beim Start ausführen", "Mit niedriger Priorität ausführen", "Geänderter Dateicache")

### 3.0.25

**2026-12-15**

- New Ink & Signal colors in both themes: ink-blue backgrounds and a signal-yellow accent, replacing the sky-blue palette; the memory bar shows used memory in the accent over a neutral track instead of red and green
- The whole interface uses the embedded Cascadia Mono font (Regular and SemiBold), replacing Instrument Sans, Wix Madefor Display and Red Hat Mono
- New logo: a memory grid whose cells are swept free, in the new colors; used for the app, the tray icon, the window and the website
- German: the optimization notification setting has a shorter label that wraps cleanly

### 3.0.24

**2026-12-14**

- The tray icon colors use a color picker instead of a list of named colors: a saturation and brightness square, a hue bar, the five default tray colors as swatches, a `#RRGGBB` field and a Reset button that goes back to that color's default
- Any color can be picked and is kept exactly; colors saved by earlier versions, including named colors, read the same
- The picker works with the keyboard: arrows (Shift for bigger steps) move on the square and the hue bar, Enter confirms, Escape cancels; an invalid hex code is not applied and the field says which format to use
- New texts in all 32 languages

### 3.0.23

**2026-12-14**

- Fix: a tray icon color saved as an empty value was read as transparent instead of falling back to the default color

### 3.0.22

**2026-12-14**

- The main window is organized in tabs: **Memory** (memory areas with an "N of M selected" counter, optimization hotkey), **Automation** (automatic optimization, apps that start an optimization, excluded processes), **Tray icon** (behavior, colors and thresholds) and **Settings** (language, font size, theme, behavior and startup)
- Presets stay at the top and physical and virtual memory and the Optimize button stay at the bottom on every tab; the window keeps the same size when you switch tabs and opens on the tab you used last
- The app and excluded process lists show each process as a chip with a remove button, and say so when they are empty
- Compact mode shows the memory bars with the preset selector next to Optimize
- Long translations fit: tab names drop their icons or wrap instead of being cut, and long labels wrap
- New window frame, title bar buttons and control styles (buttons, check boxes, lists, sliders, tabs) with visible keyboard focus
- Screen readers announce every control by name
- Fix: 3.0.21 closed at startup with "Cannot find resource ViewModelLocator"

### 3.0.21

**2026-12-14**

- New "Carbon & Sky" color palette for the dark and light themes, checked against WCAG AA (text 4.5:1, borders 3:1)
- The interface uses the embedded Instrument Sans font (section headings now show in sentence case); Wix Madefor Display and Red Hat Mono are included for the upcoming redesign
- Material Symbols icons and a type scale that follows the font size slider are ready for the upcoming redesign
- The executable grows by about 300 KB because of the embedded fonts

### 3.0.20

**2026-12-14**

- Overlapping optimizations (for example a scheduled one and the hotkey) no longer overwrite each other's foreground app exclusion
- The optimization progress no longer fails if its listener is removed while an optimization runs
- Moving old settings from the current user to the whole machine no longer stops when a value disappears during the copy; that value is skipped
- Nullable reference types are enabled across the core and the services (no behavior change)

### 3.0.19

**2026-12-14**

- Requires **.NET Framework 4.8** (Windows 7 SP1 or later). If it is missing, the app says so and offers the download link; on older systems keep using [3.0.18](https://github.com/AdolfotULS/ram-sweep/releases/tag/3.0.18)
- TLS 1.2 and 1.3 are used for update checks through the standard .NET 4.8 settings

### 3.0.18

**2026-12-14**

- **Presets**: pick **Light**, **Balanced** or **Aggressive** to set the memory areas and the automatic optimization in one step, or save your own settings as a preset to apply, rename or delete later
- The preset selector shows **Custom** when you change a setting by hand

### 3.0.17

**2026-12-14**

- The memory area tooltips are translated into every language; they were in English only

### 3.0.16

**2026-12-14**

- Fixed **Reset**: the hotkey you had set kept optimizing after the reset, and the default hotkey was turned on even though the reset turns the hotkey off
- Fixed **Reset**: **Run on startup**, the Start menu shortcut and low priority now change right away instead of at the next start of the app
- The process exclusion list accepts a typed name, like the list of apps that start an optimization, so you can exclude an app that is not running

### 3.0.15

**2026-12-14**

- Fixed **Always on top**: after the window was shown from the tray icon, from the hotkey or by a second instance, turning the option on or off no longer changed the window

### 3.0.14

**2026-12-14**

- Added **Optimize when these apps start**: an automatic optimization runs when one of the listed apps starts, to give it memory (upstream issue #109)
- Added **Skip the app in use**: automatic optimizations leave the working set of the app you are using untouched, so it does not stutter or lose its state (upstream issue #131)
- Both work in the app and in the Windows service

### 3.0.13

**2026-12-14**

- Added Tamil, and Serbian is now Serbian (Cyrillic) and Serbian (Latin); an existing Serbian setting opens Serbian (Cyrillic)
- Updated Korean
- Each memory area shows a tooltip with what it does and the Windows versions that support it
- The Optimize button tooltip shows the time, reason and memory released by the last optimization
- A **...** button next to the process exclusion list adds a program by picking its .exe file
- The window opens where it was last hidden or closed, or centered if that place is no longer on a monitor
- Event Log entries have stable Event IDs (1101 optimization completed, 1102 failed), are one line of JSON, and log memory areas, reasons and durations the same way in every language
- The startup task is never pointed to a leftover update file or a file in the temporary folder
- Sharper tray icon text on high-DPI screens

### 3.0.12

**2026-12-13**

- Security: updates are now downloaded to a folder only administrators can change, so another program cannot swap the file before it is installed
- Security: system tools (`schtasks`, `cmd`) are started from the Windows folder, never from the app folder
- Security: the settings migration only copies known settings from the user registry
- Security: `/Install` refuses to install the service when the executable is in a folder that non-administrators can change, because the service runs it as SYSTEM
- Fixed the notification area menu being rebuilt by a second, never released notification service after an update
- Fixed the Working Set optimization stopping for every remaining process when one process exited during it
- Fixed debug messages appearing in the console with `/Optimize`
- Fixed the modified file cache flush stopping at the first volume that failed
- Fixed the process exclusion list being lost if saving was interrupted
- Fixed the startup task temporary file not being deleted after an error
- The app no longer rewrites every setting at startup
- The first unexpected error in the window now shows a notification instead of failing silently
- Building from the command line no longer needs administrator rights
- Tests moved to NUnit 3 and the code analyzers to the supported .NET analyzers
- More automated tests; tests no longer change the real app settings

### 3.0.11

**2026-12-13**

- Fixed the theme setting showing empty after changing the language
- Clearer, more consistent English and Spanish texts
- Translated the remaining Indonesian texts

### 3.0.10

**2026-12-13**

- Added a light theme that meets WCAG AA contrast; the theme setting (system, dark, light) switches instantly without restarting
- Themes are now XAML resource dictionaries (Themes/Dark.xaml and Themes/Light.xaml) instead of embedded JSON
- The tray icon text with a transparent background follows the taskbar theme and stays readable on light taskbars
- Fixed the button focus animation and menu icons that used hardcoded dark theme colors
- Color swatches in the tray icon settings now have a border, so white stays visible

### 3.0.9

**2026-12-06**

First release of the WinMemoryCleaner-Reloaded fork.

- Added Windows 11 support: build detection, EcoQoS efficiency mode when running on low priority, compressed memory, standby and modified list stats
- Added /Optimize[:areas] and /Silent command line options for headless runs
- Added theme setting (system, dark, light), standby list threshold and skip auto optimization on full screen apps
- Fixed system file cache and modified file cache optimizations (wrong FSCTL codes)
- Fixed tray icon after Explorer restarts, handle leaks, hotkey registration after hibernation and scheduled task elevation
- Hardened the updater: unique temp folder, version, strong-name and mandatory SHA256 checks
- Renamed the executable to WinMemoryCleaner-Reloaded.exe; the in-app updater now points to this fork
- Hardened CI: pinned actions, least-privilege permissions, unit tests split into their own project

### 3.0.8

**2025-12-13**

- Added /Reset command line option for troubleshooting purposes
- Added logic to delete orphaned old update files created by the old update mechanism, which are no longer needed ([#168](https://github.com/IgorMundstein/WinMemoryCleaner/issues/168))
- Added settings to turn the start menu shortcut creation on or off ([#169](https://github.com/IgorMundstein/WinMemoryCleaner/issues/169))
- Added unit tests to enhance code testability
- Improved memory usage display on tray icon ([#170](https://github.com/IgorMundstein/WinMemoryCleaner/issues/170))
- Updated documentation with missing changes from previous versions
- UI & Code enhancements

### 3.0.7

**2025-11-20**

- Added start menu shortcut creation when the app opens ([#160](https://github.com/IgorMundstein/WinMemoryCleaner/issues/160))
- Removed the code that tried to validate the code signature, as it was causing errors with package managers
- UI & Code enhancements

### 3.0.6

**2025-11-18**

- Fixed tooltip text for the system tray icon. Windows restricts tooltip length to 64 characters, and in some languages, this limit is exceeded when the virtual memory display is enabled. ([#148](https://github.com/IgorMundstein/WinMemoryCleaner/issues/148)) ([#155](https://github.com/IgorMundstein/WinMemoryCleaner/issues/155)) ([#159](https://github.com/IgorMundstein/WinMemoryCleaner/issues/159))

### 3.0.5

**2025-11-17**

- Console mode hotfix ([#156](https://github.com/IgorMundstein/WinMemoryCleaner/issues/156))

### 3.0.4

**2025-11-17**

- Added a setting to set the color of the tray icon when optimization is running
- Added a setting to trigger optimization to the tray icon using the middle mouse click ([#141](https://github.com/IgorMundstein/WinMemoryCleaner/issues/141))
- Added a tray icon rotate effect when optimization is running
- Added support for European Portuguese (PT) language
- Enhanced the run on startup feature for desktop and laptop computers ([#137](https://github.com/IgorMundstein/WinMemoryCleaner/issues/137)) ([#139](https://github.com/IgorMundstein/WinMemoryCleaner/issues/139))
- Fixed app crash after Windows hibernation ([#145](https://github.com/IgorMundstein/WinMemoryCleaner/issues/145))
- Fixed auto update ([#148](https://github.com/IgorMundstein/WinMemoryCleaner/issues/148)) ([#151](https://github.com/IgorMundstein/WinMemoryCleaner/issues/151))
- Removed unnecessary code related to package managers (Chocolatey, Scoop, and WinGet) due to a new strategy for package publication
- UI & Code enhancements
- Updated Arabic and Korean translations

### 3.0.2

**2025-09-06**

- Enhanced code and user interface
- Enhanced functionality to run on startup and improved package manager support (Chocolatey, Scoop, and WinGet)
- Fixed a bug that prevented the "Run On Priority" setting from being saved.
- Improved auto-update feature
- Improved string capitalization for non-ASCII languages
- Revised some texts for more precise descriptions
- Updated the Hungarian language ([#129](https://github.com/IgorMundstein/WinMemoryCleaner/issues/129))

### 3.0.0

**2025-08-02**

- Added a help `?` menu
- Added a security check to verify the code certificate and warn if the user downloaded from an untrusted source. It's not bulletproof because the project is open source, but it makes it harder for people with bad intentions
- Added a setting to reduce or increase the font size. It's helpful for different screen sizes and resolutions
- Added an option to turn off the optimization hotkey ([#94](https://github.com/IgorMundstein/WinMemoryCleaner/issues/94))
- Added app to package managers: Chocolatey, Scoop, and Winget ([#89](https://github.com/IgorMundstein/WinMemoryCleaner/issues/89))
- Added code digital signature provided by SignPath.io to ensure authenticity and user safety
- Added donation options to the new help `?` menu and on GitHub
- Added GitHub workflows to enhance release delivery and trustworthiness on malicious scanner websites
- Added localization for Hebrew, Hungarian, Norwegian, and Thai languages
- Added optimization reason (Low Memory, Manual, or Schedule) on notifications and logs ([#110](https://github.com/IgorMundstein/WinMemoryCleaner/issues/110))
- Added reset to default settings feature to the new help `?` menu
- Added support to run as a Windows Service ([#96](https://github.com/IgorMundstein/WinMemoryCleaner/issues/96))
- Added two new memory areas: modified file cache and registry cache
- Enhanced run on startup feature ([#91](https://github.com/IgorMundstein/WinMemoryCleaner/issues/91)) ([#108](https://github.com/IgorMundstein/WinMemoryCleaner/issues/108))
- Enhanced text formats for better translations
- Enhanced tray icon customizations for memory usage ([#111](https://github.com/IgorMundstein/WinMemoryCleaner/issues/111)) ([#112](https://github.com/IgorMundstein/WinMemoryCleaner/issues/112))
- Improved code, documentation and user interface ([#92](https://github.com/IgorMundstein/WinMemoryCleaner/issues/92)) ([#103](https://github.com/IgorMundstein/WinMemoryCleaner/issues/103))
- Modified window event log messages to JSON format
- Moved the About this project link to the new help menu
- Moved Windows registry path from the current user to the local machine
- Renamed memory area system working set to system file cache
- Renamed memory processes working set to working set

**Notes (This project is celebrating its 6th year. So, nothing better than a major update release.)**

- It's the first release implementing the CI/CD pipelines to publish the app to Chocolatey, Scoop, and Winget. So, there may be a delay in being available on these package managers.
- If you find this app helpful, please consider donating. Your donation helps keep the project alive, optimized, and free for everyone.
- If you run the app with command-line arguments (no GUI), check the modified memory area parameter names.
- Many contributors often provide translation updates, as some texts might not be in the best format due to frequent translation revisions. After we introduce the CI/CD workflows, we expect to publish releases more often to update minor corrections quickly. We now use the 'major.minor.patch' format for the app version, which will allow us to launch patch releases for localizations.
- We prioritize transparency and user safety. Since version 3.0.0, we have been digitally signing our files through [SignPath.io](https://about.signpath.io/product/open-source) using a free certificate provided under the [SignPath Terms of Use](https://signpath.org/terms). The project received the certificate in recognition of its popularity and public value in the open-source community. This process ensures that we distribute authentic files that have not been tampered with. By doing this, we will build trust with Microsoft Defender SmartScreen over time, and maybe someday we will obliterate that "Windows protected your PC" warning.

### 2.8

**2023-12-24**

- Added optimization progress bar to the optimize button
- Improved auto-update task
- Improved code & UI
- Improved memory usage tray icon

### 2.7

**2023-12-22**

- Changed the error dialog to a warning log event when a firewall blocks the app
- Improved Chinese (Simplified/Traditional), French, Korean, and Serbian languages
- Improved code
- Improved memory usage tray icon

### 2.6

**2023-12-17**

- Added Albanian, Bulgarian, Irish, Persian, and Russian languages
- Added approximate memory released to optimization notification
- Added right-to-left (RTL) language and UI support
- Added run on low priority setting. If enabled, it limits the app's resource usage by reducing the process priority and ensuring it runs efficiently. It might increase the optimization time, but it helps if your Windows freezes during it
- Added show virtual memory setting and memory usage view
- Added support for cultures' native formats, like decimal separators
- Added tray icon customization. Users can choose between the default app image or show physical memory usage with a background color based on the value. (0% - 79%) White | (80% - 89%) Orange | (90% - 100%) Red
- Improved code, documentation, and UI
- Improved Greek language
- Improved UI rendering when the start minimized setting is enabled

### 2.5

**2023-08-20**

- Added optimization runtime stats to the log
- Added **compact mode** view. Click the arrow at the top right of the screen to collapse or expand the window
- Changed app priority to low. Optimization may run a little slower, but it will reduce the chance of Windows freezing during the optimization
- Improved code and UI
- Improved Greek and Polish languages

### 2.4

**2023-08-07**

- Added Polish and Ukrainian languages
- Improved code and documentation

### 2.3

**2023-08-04**

- Added Korean and Serbian languages
- Improved Code & UI
- Improved Slovenian language
- Signed all executable versions using a personal self-code signing certificate. It reset the downloads counter

### 2.2

**2023-08-02**

- Added optimization hotkey setting
- Added Arabic, Indonesian, and Japanese languages
- Fixed bugs
- Improved Code & UI
- Improved German language

### 2.1

**2023-07-27**

- Added close after optimization setting
- Added support for the Chinese (Simplified), Chinese (Traditional), Dutch, French, German, Greek, Italian, Macedonian, Slovenian, Spanish, and Turkish languages
- Added the ability to read language JSON files at the exact executable location. That will help contributors to test the translation before submitting it
- Added global hotkey (CTRL + ALT + M) to optimize
- Code improvements and bug fixes
- Modified notify icon title to show the memory usage
- Modified the default window focus to the Optimize button. That will allow the user to press ENTER to run the optimization after the app starts

### 2.0

**2023-03-26**

-  Always on top
-  Auto clean (Interval & Usage)
-  Auto app update
-  Code cleaning & optimizations
-  Localization (English/Portuguese)
-  Minimize the app to the system tray when closed
-  New UI (Darker)
-  Processes the exclusion list
-  Run on startup
-  Show optimization notifications
-  Start minimized
-  System tray icon (Notifications/Optimize/Exit)
-  Windows Server 2003 and Windows XP 64-bit support

### 1.1

**2021-09-06**

* Initial release deprecated. Files updated to 2.0 because it has the auto-update feature
