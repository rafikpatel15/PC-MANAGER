# PC-MANAGER

PC Manager: one Windows app combining PC Monitor (widget + built-in player), Media Manager (download manager) and a new Speaker Cast (cast all PC audio to Google speakers). Forked from PC-MONITOR 6.2.2 (own identity: `PCManager.exe`, `%APPDATA%\PCManager`, own mutex, Run key and installer AppId).

## Stack rules
- .NET Framework 4.8 exe, **no NuGet, no extra runtime** for end users. All interop is hand-written P/Invoke/COM.
- Built with Roslyn from the .NET SDK (`build.ps1`, needs the net48 reference assemblies in the NuGet cache; it restores them if missing). Modern C# is fine. Output is still a plain net48 exe.
- Widget + main window are one process. `PCManagerHost.exe` is the tiny browser relay (native messaging <-> named pipe).

## Layout
- `src\*.cs`: WinForms app. Widget/FullWidget/Drawers (faces), App (MonitorApp), Media/PlayerUI (player), SpeakerAudio/SpeakerCast/Caster (casting), DownloadsWindow (IDM-style Downloads window, Refresh link, Library window), ManagerForm (routes the old tabs; Ui helpers, Library page, New download, Browser setup), DownloadsLink (Bridge pipe, browser registration, extension message handler), ClipboardWatch (offer to download copied file links), PowerAction (sleep/shut down after downloads), MiniPlayer (playlists, album art, mini player), SettingsBackup (export/import all settings as one zip), Timers (timers, Pomodoro, power at time), NetTools (ping graph, devices, Wi-Fi passwords, speed test), AutoActions (when/do rules in rules.json), WeeklyReport (weekly HTML report), ContextMenus (Context menu: right-click items for desktop/background, files, folders, drives, This PC/Recycle Bin, Send to, Windows items, one file type; off/on via LegacyDisable, shellex moved to `-ContextMenuHandlers`, HKCU Shell Extensions\Blocked, Send to files moved to %APPDATA%\PCManager\Send to (off); Extras = HKCU `shell\PCManager.*` keys, removed by --unregister; Menu style = Win11 classic menu CLSID {86ca1aa0-...}), RegistryCleaner (finds entries pointing at surely-missing files; .reg backup in %APPDATA%\PCManager\Registry backups before removing; Undo imports it), RegTools (shared: .reg changes via reg.exe, HKLM parts in one elevated run; SurelyMissing treats unsure as present; RestartExplorer; --toggle-hidden/--toggle-extensions/--restart-explorer CLI used by the extras). DiskSpace (Disk space finder: biggest folders/files of a drive or folder, Biggest files list, delete to Recycle Bin), AppUpdates (App updates via winget: parses `winget upgrade`, updates selected/all with a log). ToolsDrawer (the PC tools widget: pop-out from the Tools card: Auto actions, Weekly report, Context menu, Registry cleaner, Disk space, App updates). Network tools are a row of buttons in the Network pop-out (NetworkDrawer); quick timers, Pomodoro and All timers are a row in the Calendar pop-out (CalendarDrawer). Top apps, Startup apps, Quick toggles and Cleanup were removed (code deleted; widget beads: player, face, Today, Tools on Full, Power). Mini row cards (Settings > Mini) are CardKind: Cpu, Date, Weather, Net, Tools, Memory, Disk, Battery, Uptime, Ping, Timer; the simple ones are drawn by MainWidget.DrawInfo. The tray menu is kept short: Downloads, PC tools, Settings, Exit (no Music library / Mini player / Speakers entries; the Mini player and Speakers pop-out stay reachable from the widget).
- `src\Engine\`: download engine from Media Manager (namespace `PCManager.Downloads`).
- `host\Program.cs`: PCManagerHost.exe. `extension\`: browser extension (ID `enmohcogeadpakeaccbjkeamjcckobkg`, host `com.innovationhub.pcmanager`).
- `docs\`: PLAN.md (build order and status).

## Commands
- `build.cmd [outdir]` (or `.\build.ps1 <outdir>`): build. Use a temp outdir while an installed copy runs.
- `PCManager.exe --snapshot=<dir>`: render widget, pop-outs and manager tabs to PNG (read-only, made-up data).
- `PCManager.exe --casttest[=speaker]`: speaker engine check; log in %TEMP%\PCManager-cast.log.
- `PCManager.exe --profile=<dir>`: separate downloads data folder, mutex and pipe (tests). `--register` / `--unregister`: browser link.
- `build-installer.cmd`: Inno Setup installer in dist\.
- Updates (Settings > About) read the public repo's GitHub Releases, no sign-in. A setup installs only if its SHA-256 matches the asset's digest or the `.sha256` file beside it. Release: `.\publish-release.ps1` (builds, makes the installer and its `.sha256`, `gh release create vX.Y.Z`; `-DryRun` builds only). The app also checks quietly every 6 hours (Settings > About switch).
- Browser extension: Chrome can't install an unpacked extension silently, so `BrowserSetupForm` (ManagerForm.cs) is a guided walkthrough that turns green when the extension connects. It opens from the installer's last page (`--browser-setup`), once on first start if no browser is linked (flag file `browser-setup-offered` in the data folder), and from Settings > Downloads. Silent install needs a Chrome Web Store / Edge Add-ons listing.
- Security rules: cookies are never stored in plain text (`DownloadItem.CookiesSealed`, DPAPI); redirects go through `Http.Send` (drops Cookie on a host change, refuses https to http); tool downloads (yt-dlp, ffmpeg) are checked against the release checksums; importing a backup asks before bringing in "Run a program" rules; the relay only talks to the PCManager.exe beside it.

## Rules
- Ask the user before starting any subagent.
- Ask rather than assume; show a preview after steps (the user waived waiting for approval for steps 2-5).
- No hover tooltips on the widget. No compact one-line mode.
- Edit files as UTF-8 without BOM. PowerShell 5.1 reads BOM-less .ps1 as ANSI: use \u escapes for non-ASCII in scripts.
- Never bring back old identities (PCMonitor, SysMon, SystemMonitor) except to read old settings for first-run migration.
- Pop-outs never repeat what their face already shows. Full monitor: CPU and Up time tiles, Battery section (laptops), blue Download / yellow Upload tiles with the local IP; the System pop-out then has only memory and drives, the Network pop-out only the public IP, ping, data used and tools, the Weather pop-out only feels-like/humidity/wind/air/sun, and the Speakers pop-out drops the cast volume. Pop-outs check `app.Face.Tall` (`OnFull` / `Slim`) to decide. `--snapshot` writes `*-full.png` for the Full versions.
