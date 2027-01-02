# PC Manager

One Windows app for everyday PC care: a live desktop monitor, a download manager that works with your browser, a music player, casting of all PC sound to Google speakers, and a set of PC tools: junk cleaner, uninstaller, network monitor and more.

**Current version: 2.3.21** · [Download the latest setup](https://github.com/rafikpatel15/PC-MANAGER/releases/latest) · Windows 10 / 11 · MIT License

- Built on .NET Framework 4.8, which is already part of Windows 10 and 11, so there is nothing else to install.
- It stays light: no background services, and parts like the Network monitor do nothing until you start them.
- It updates itself from this page's Releases, and checks each update's SHA-256 before installing.

---

## Contents

- [Desktop monitor](#desktop-monitor)
- [Download manager](#download-manager)
- [Music player and library](#music-player-and-library)
- [Speakers (cast PC sound)](#speakers-cast-pc-sound)
- [Calendar and weather](#calendar-and-weather)
- [PC tools](#pc-tools)
- [Network tools](#network-tools)
- [Alerts](#alerts)
- [Settings](#settings)
- [Privacy and security](#privacy-and-security)
- [Install](#install)
- [Build from source](#build-from-source)
- [Version history](#version-history)

---

## Desktop monitor

The monitor has two views. Choose one in **Settings > General > Layout**, or right-click the widget.

### Full
A tall dark-glass panel on the desktop with a royal-blue edge; every card on it is a glossy deep jewel tone (royal blue, emerald, amethyst, ruby, amber) with a soft edge of the same colour, and the big readings (CPU %, the date, network speeds, battery) are heavy figures with a glow of their colour. Its top bar has glowing neon-ring buttons, from the left: a cyan minimize button (hides it into the taskbar strip; click the strip to bring it back), a pink **Downloads** button that opens the Downloads window (an orange badge counts running downloads), violet PC tools and red Power:
- **CPU tile:** load, speed in GHz, and up time.
- **Date tile:** a red dot shows how many things are on today, and a white dot means something later this week. Click it for the calendar.
- **Battery section** (laptops only).
- **Network:** a big blue Download tile, the local IP on a deep indigo tile, and an orange Upload tile.
- **Weather card:** the place, temperature, conditions, high and low, and how it feels.
- **Volume card:** dark indigo glass with a cyan speaker button (click to mute), the volume as a glowing ring round the percentage, and a liquid level: a glass capsule that fills with glowing rainbow liquid (red, orange, yellow, green, blue, violet) as loud as the sound, with a rippling edge, drifting bubbles and a faint line at the recent peak. While nothing plays, the card shrinks to half height (speaker, name and ring only) and grows back when sound starts. Drag across the liquid or scroll over the widget to change the volume. Muted turns it red.
- **Music row:** a slim dark-glass row under Volume, shown only while music plays: song, artist, a small spectrum, previous/play/next and progress.
- While a power timer runs, a red countdown pill takes the Power button's place in the top band.

### Taskbar only
- One teal glass bar drawn inside the Windows taskbar, just left of the tray, split into sections by thin lines. Each section has a small label over a big reading (CPU in orange, turning red when busy).
- Network: the download speed large, the upload small under it, and tiny KB/s / MB/s units.
- Pick the sections in **Settings > Widgets > Taskbar monitor**: CPU, Memory, Network, Weather, Disk space, Battery, Ping and Up time.
- Three bar sizes: Small (reading only), Medium (label over the reading) and Large. Four text sizes: Small, Normal, Large and Extra large.
- Left-click shows or hides the widget. Right-click opens its menu.
- Follows the screen's scaling, and comes back by itself after Explorer restarts.
- While a power timer runs, a red card counts down first in the row.

### Pop-outs
Click a card for more. Pop-outs never repeat what the card already shows.
- **System:** one card that opens on System details (the processor, its rated speed and the memory installed) and flips, when clicked, to a CPU graph of the last minute with the highest CPU since PC Manager started and when; then memory and drives, with **Daily report** (the Today pop-out) and **Task Manager** buttons.
- **Network:** two flip cards. The first shows the public IP and adapter beside the ping and its last minute, and flips to today's drops. The second shows the data used and flips to an Internet graph: the speeds now, the peak and when, with 1 min / 1 hour / 1 day buttons. Then six labelled buttons: Network monitor, DNS switcher, Speed test, Ping, Devices and Wi-Fi passwords.
- **Power** (the power button): Sleep, Restart and Shut down, each asking first, and the **power timer** (see [Power timer](#power-timer)).
- **Weather:** iPhone-style neon tiles: wind, humidity and air quality in one row, sunrise to sunset as one thin line, the next 8 hours, and the week ahead as a list with each day's chance of rain and a bar for its low and high.
- **Calendar:** the month and your agenda.
- **Volume / Speakers:** where the sound plays, as square tiles (this PC and each Google speaker; the one playing is green), casting options, and the music library.
- **Today** (from the System pop-out's Daily report button): Today / Yesterday / Week tabs with time in use, CPU, memory, data and the busiest apps. Week opens the weekly report.
- **PC tools:** a button for each tool (see [PC tools](#pc-tools)).

The tray menu is kept short: Downloads, PC tools, Settings, Exit.

---

## Download manager

### Downloads window
- Laid out like a classic download manager:
  - a toolbar: Add URL, Resume, Pause, Pause all, Delete, Refresh link, Open folder, Clear finished, Settings and Search;
  - categories and states on the left: Video, Audio, Compressed, Other, Unfinished, Finished and Failed;
  - a sortable table: name, size, progress, speed, time left, website and date added.
- **A folder for each category** (Settings > Downloads): Video, Audio, Compressed and Other each save to `Downloads\PC Manager\<Category>` by default. Pick another folder for a category and its files go straight into it (no category folder is made inside); **Default** puts it back.
- **Details card:** click a download and its details float over the list:
  - where it came from, with the page as a clickable link;
  - where it is saved;
  - when it was added and finished;
  - how many connections it uses.

  The card goes away when you click elsewhere, switch windows or press Esc.
- **History tab** (bottom left): a simple log of every finished download (file name, website and date and time).
  - It stays even after Clear finished, Delete, or moving the file.
  - Click the website to open the page the file came from.
  - Right-click for Open the page, Copy, Copy link or Remove from history.
  - The newest 500 are kept, and **Clear history** empties it.
- **Already downloaded:** clicking a link to a file you already have doesn't download it again. A window says where the file is:
  - **Open** or **Show in folder** when it's finished;
  - **Show in Downloads** when it's still downloading;
  - **Download again** saves a new copy beside it.

  This works for browser downloads, the video Download button, Add URL and copied links. It also catches files whose download was cleared from the list.
- **Refresh link:** when a download's address has expired, open its page again or paste a new address. The download carries on from where it stopped.
- Only redraws what changed, so the window doesn't flicker.

### Download engine
- Several connections per file, and resume after a pause or restart.
- A queue, with an optional **schedule**: downloads run only between set times.
- A speed limit.
- Each file type gets its own folder (the default is a PC Manager folder).
- **Video and audio** from many sites through yt-dlp:
  - streams (HLS and DASH) fetched 16 parts at a time;
  - ffmpeg joins video and audio without re-encoding;
  - only MP3 conversion re-encodes.
- yt-dlp and ffmpeg are downloaded when first needed and checked against their release checksums. yt-dlp is kept up to date.
- **Progress pop-ups:** a slim strip in the bottom-right corner for each download.
  - It fills up with the file type's colour and shows the percent and speed until the download finishes.
  - Several downloads stack on top of each other.
  - Finished ones turn green (click to open the file) and go away after 10 seconds. Failed ones turn red.
  - Close one with ×, or click it to see the download in the Downloads window.
  - Right-click a strip for **Hide all for now**, **Turn off download pop-ups** or **Show in Downloads**. Settings > Downloads turns them back on.
- A soft chime when a download finishes and a low tone if it fails. Turn this off in Settings > Downloads.
- **When all downloads finish:** sleep, hibernate or shut down after a countdown you can cancel. This applies once.
- **Copied links:** copy a link to a file (for example …/setup.zip) and PC Manager offers to download it.
- Finished audio downloads join the music library.
- **MP4 first:** when a site offers MP4 (YouTube, Facebook, Vimeo and most others), the Download menu lists only the MP4 for each quality, in H.264 so it plays everywhere. Other formats show only for qualities with no MP4, and the MP4 conversion options remain for sites without one.
- Videos with several audio tracks (such as YouTube's automatic dubs) always get the original language.
- **Subtitles only:** the Download menu has a Subtitles section. The creator's own subtitles come first, then automatic captions, then YouTube's translations (folded under one line). A pick saves just an `.srt` beside your videos, named after the video.

### Browser extension
- Chrome and Edge downloads, and pages' own Download buttons, come to PC Manager instead of the browser.
- A **Download** button on video players. It offers the video that is playing, even on sites that play every film in the same player.
- Downloads are named after the film or video the page shows.
- Settings > Downloads has:
  - filters for which downloads to take over;
  - sites PC Manager never takes over;
  - where the button sits.
- **Browser setup** walks you through adding the extension and turns green when it connects. It opens after installing, and from Settings > Downloads.

---

## Music player and library

- A built-in player and library: add files or folders, search, a queue, and playlists (saved as `.m3u8`).
- **Mini player:** a small always-on-top player that shows the album art.
- Playing, Library and Sound tabs.

## Speakers (cast PC sound)

- Casts **everything the PC plays** to Google Cast speakers and speaker groups on the same network.
- Remembers the last speaker and can resume casting when PC Manager starts.
- Reconnects by itself if the link drops.
- Volume for each speaker.
- **App volume:** each app playing sound (Chrome, Spotify, games, System sounds) with its own volume bar, like Windows' volume mixer. Drag or scroll to change it; click an app's icon to mute it.
- Can mute the PC's own speakers while casting.
- Asks once to allow itself through Windows Firewall.

---

## Calendar and weather

### Calendar
- Notes and events, with Quick add.
- Public holidays.
- Linked online calendars.
- On the month view, today is circled, weekends are tinted and holidays are violet.

### Weather
- From Open-Meteo, which is free and needs no account.
- Search for your city.
- A notice when the reading is old.

### Power timer
- Shut down, restart or sleep later: from the Power pop-out pick the action, then 15 min, 30 min, 1 h, 2 h, a custom length or a clock time.
- The countdown shows on the widget (a red pill), on the taskbar monitor (a red card) and in the tray icon's tooltip.
- Ten minutes before, a pop-up in the corner offers **Cancel**, **+15 min** or **Shut down now**. The last minute is a countdown you can still cancel.
- It survives a restart of PC Manager. If the time passed while PC Manager was closed, it's dropped (with a note), never run late.

---

## PC tools

Open **PC tools** from the Tools card or the tray. At the top, a **System health** ring scores the PC out of 100 (drives nearly full, memory nearly used up, junk to clean, old devices left behind); click it to see what took points off, each with a button to the tool that fixes it. The gear opens Settings. The tools are sorted into three coloured groups: **Clean up** (Junk cleaner, Disk space, Duplicates, Registry cleaner), **Apps** (Uninstaller, App updates, Built-in apps) and **Windows** (Privacy, Context menu, What's using this?, Old devices, Battery health). Each tool is a small neon tile in its own colour, with a glowing icon, and opens its window in one click. The Network monitor and DNS switcher are in the Network pop-out (see [Network tools](#network-tools)); the power timer is in the Power pop-out.

| Tool | What it does |
|---|---|
| **Junk cleaner** | Finds temp files, Windows Update downloads, crash dumps, thumbnail and browser caches, and the Recycle Bin. Scan first, then tick what to delete. |
| **Uninstaller** | Lists installed apps with size and install date, and runs each app's own uninstaller. Afterwards it offers the folders and registry keys left behind. Registry keys are backed up first, and shared or system folders are never touched. |
| **Built-in apps** | Removes Windows' Store-type apps for your account (Xbox, Clipchamp, News, Solitaire…). Core parts of Windows are never listed. "Get it back" opens the Store page. |
| **Duplicates** | Finds files with exactly the same content (size, then a quick hash, then a full SHA-256). **Tick extras** keeps the oldest copy. Never removes every copy of a file. Removed files go to the Recycle Bin. |
| **Privacy** | Switches for what Windows shares and shows: advertising ID, tips and ads, Copilot, Recall, Bing in Start search, activity history and more. Off puts Windows' default back. |
| **Context menu** | Switches right-click menu items off and on for the desktop, files, folders, drives, This PC, the Recycle Bin, Send to and Windows' own items. Adds extras such as *PowerShell here*, *Take ownership* and *Show/hide hidden files*. Can bring back the full Windows 10 style menu on Windows 11. |
| **Registry cleaner** | Finds leftovers of uninstalled programs that point at missing files. Saves a backup before removing anything, and **Undo** puts it back. |
| **Disk space** | Shows what fills a drive or folder, biggest first, plus a Biggest files list. Deleted files go to the Recycle Bin. |
| **App updates** | Updates installed apps through Windows' own winget, one at a time or all together, with a log. |
| **What's using this?** | Which programs have a file or folder open, when Windows says it's in use. Drop a file or folder on the window, browse for it or paste its path. **Close it nicely**, **Force close** (asks first) or **Show in folder**. Folders are checked file by file (up to 3,000). **Check as administrator** also finds other accounts' programs and services. |
| **Battery health** | The battery's charge, how worn it is (what it holds now against what it held new) and its charge cycles. **Full report** opens Windows' own battery report. A desktop PC says it has no battery. |
| **Old devices** | Devices Windows remembers that aren't connected now (like Device Manager's hidden devices): name, type, when last connected, driver. **Tick old ones (6+ months)**, then **Remove**: it's Device Manager's Uninstall device, in one administrator run; drivers stay, so plugging one in again sets it up again. Connected devices are never listed, and Windows' own entries are hidden unless you show them. |

**Weekly report:** seven days of time in use, CPU, memory, data and the busiest apps, plus what's on disk and what starts with Windows. It opens as one page. Open it from the Today pop-out's Week tab.

---

## Network tools

Open them from the buttons in the Network pop-out.
- **Ping:** a live ping graph.
- **Devices:** who is on your network, with as much as can be found out about each device.
- **Wi-Fi:** the Wi-Fi passwords this PC has saved.
- **Speed test:** Cloudflare's public speed server, 6 connections at once like the big speed tests. The start-up is left out and the result is the 90th percentile of the 1-second speeds, shown in Mbps, the unit internet plans are sold in. Uses up to 300 MB.
- **Network monitor:** Does nothing until you press Start. Then it shows a live download/upload graph, the apps that are online, and each app's connections: site, company, IP, what the port is for, count, time and state. It also has Show closed, search and a details line.
- **DNS switcher:** Shows the DNS each connected adapter uses, and switches to Automatic, Cloudflare (1.1.1.1), Google (8.8.8.8), Quad9, Cloudflare Family or your own. **Test speed** times each one and marks the fastest; **Flush DNS** empties Windows' DNS cache. Windows asks for administrator rights once per switch.

---

## Alerts

You can turn each one on or off and set its level:
- CPU or memory high for a while;
- a drive nearly full;
- internet lost;
- battery low;
- battery fully charged;
- the PC has been on for days.

---

## Settings

- **Tabs:** General, Widgets, Weather & Calendar, Downloads, Alerts, Tools and About.
- **Export / import settings:** everything in one `.zip`: settings, calendar, queue, playlists and download list.
- **Start with Windows:** PC Manager waits two minutes after Windows starts, so signing in stays quick. Opening it yourself starts it at once.
- **Updates:** **Settings > About > Check for updates**, plus a quiet check every 6 hours that you can switch off. No GitHub sign-in is needed.

## Privacy and security

- Download cookies are never stored as plain text; they are encrypted with Windows DPAPI.
- Redirects never send cookies to another site, and never step down from https to http.
- Updates, yt-dlp and ffmpeg are checked against published SHA-256 checksums before they are used.
- The browser relay only talks to the PC Manager installed beside it.
- Importing a settings backup never brings in rules that could start programs (old backups' Auto actions are left out).
- Registry changes are backed up before they are made.
- Weather requests send only your city or its coordinates.
- Errors are written to a small local log (`%APPDATA%\PCManager\logs`). Nothing is sent anywhere.

---

## Install

1. Download `PCManager-Setup-x.y.z.exe` from [Releases](https://github.com/rafikpatel15/PC-MANAGER/releases/latest) and run it.
2. On its last page, open **Browser setup** to add the extension to Chrome or Edge. This is optional; it's only needed for browser downloads.
3. PC Manager starts in the tray. Double-click the tray icon, or use the widget.

To uninstall, use Windows' **Installed apps**. Your settings stay in `%APPDATA%\PCManager`.

## Build from source

- Needs the .NET SDK (for its C# compiler).
- `build.cmd`, or `.\build.ps1 <outdir>`, builds `PCManager.exe` and `PCManagerHost.exe`.
- `.\snapcheck.ps1` draws every screen of this code and of the installed version and opens a before / after page, with the changes marked in red.
- `build-installer.cmd` builds the setup. It needs Inno Setup 6.
- No NuGet packages; all Windows interop is written by hand.

---

## Version history

Newest first. Every release adds its changes here, and features that are removed come out of the list above.

### 2.3.21 · 2027-01-02
- **Network pop-out, flip cards like System:** the public IP and the ping are one card (the ping coloured by speed, with its last minute) that flips to today's drops. Data used flips to an Internet graph like the CPU card: the download glowing, the upload beside it, a Peak pill with when it happened, and the 1 min / 1 hour / 1 day buttons along the bottom, so nothing overlaps any more.

### 2.3.20 · 2027-01-02
- **System pop-out, one flip card:** System details and the CPU graph are one card. It opens on the processor and RAM; click it to flip over to the CPU use of the last minute (and back). The pop-out is shorter.

### 2.3.19 · 2027-01-02
- **Narrower, not shorter:** the pop-outs keep 2.3.18's narrower width but are back to their full height and text size. Your pop-out size from before 2.3.18 is back.
- **Fits the narrower width:** Speakers' Library button is a ♫ icon, the weather shows 6 hours across and the air's word under its number, long PC tools names shrink a little to fit, and the drive tiles read "of 238 GB · 43%".

### 2.3.18 · 2027-01-02
- **Smaller pop-outs:** every pop-out is 25% smaller (narrower and shorter, text included), closer to the widget's size. Your chosen pop-out size is carried over, 25% smaller. Change it any time: right-click the widget › Pop-out size.

### 2.3.17 · 2027-01-02
- **Real transfer speed:** the widget, taskbar strip, tray, Network pop-out and Network monitor show how much data really moves each second, in KB/s and MB/s (like a file download), instead of network bits (Mbps). The Speed test stays in Mbps.
- **Download speed follows the moment:** it's the last second's speed, like Task Manager, instead of a 3-second average that lagged behind and kept showing a download for 2 seconds after it ended.
- **Darker tiles:** every tile is a shade darker, so the text stands out more.

### 2.3.16 · 2026-12-30
- **Download menu:** when a site refuses to list qualities, the message now ends with what the site actually said, and a bot check ("confirm you're not a bot") gets its own advice instead of "sign in". The full error is saved in PC Manager's log.
- **Log:** the PC tools health check no longer writes a line for every folder it can't read.

### 2.3.15 · 2026-12-29
- **Speakers pop-out:** the big "Playing on" card is gone (the green tile shows where the sound plays), so the pop-out is shorter. How far behind the speaker is, PC muted, or a casting problem shows as one small line under the tiles.

### 2.3.14 · 2026-12-29
- **Speakers pop-out:** a long speaker name (like "Living Room speaker") shrinks a little to fit on its tile instead of being cut off.

### 2.3.13 · 2026-12-29
- **Calmer colours:** every tile is now a deep, glossy jewel tone (emerald instead of lime green, ocean blue instead of bright cyan, amber instead of gold, royal blue and amethyst) with a softer edge and less glow, so white text is easier to read. The widget's edge and the Volume card are royal blue.
- **Weather card:** shows how it feels under the temperature.
- **Weather pop-out:** tidier: wind, humidity and air quality in one row of smaller tiles, and sunrise to sunset back as one thin line. The feels-like card moved to the widget.
- **System pop-out:** the CPU graph is slimmer and always shows the last minute, with the highest CPU since PC Manager started and when.
- **Speakers pop-out:** this PC and each speaker are square tiles; the one playing is green with moving bars. App volume is gone; the Volume card is the one volume control.
- **PC tools:** a System health score at the top (click it for what to fix), a settings gear, a bit more room, and a new **Battery health** tool.

### 2.3.12 · 2026-12-29
- **Bolder look:** the neon cards are stronger and more colourful, and the big readings on the Full monitor (CPU %, the date, download and upload, battery) are heavier and glow in their colour. The local IP shrinks to fit instead of being cut off.
- **Volume card:** the liquid level is now rainbow coloured.
- **System pop-out:** a new System details card with the processor's name, its rated speed and the memory installed, and a CPU graph (last minute, hour or day).
- **Weather pop-out:** redesigned iPhone-style: a sky card that starts at how it feels, separate neon tiles for wind, humidity, air quality and sunrise/sunset, an hourly strip, and the week ahead as a list with range bars.

### 2.3.11 · 2026-12-29
- **Neon look:** every tile and card (the Full monitor, PC tools, the pop-outs, the taskbar strip) now has a glowing neon edge in its own colour, with a deep shade of the same colour inside. The Full monitor is dark glass with a cyan neon edge; the light section panels and the lines between sections are gone.
- **PC tools:** each tile has a small glowing icon, and the pop-out is a little wider so the names fit.
- **Weather card:** the "Choose your city" note now fits inside the card.

### 2.3.10 · 2026-12-28
- **Download pop-ups:** the progress fill is a solid, deeper shade of the category colour instead of a faint tint, so it's easier to see.

### 2.3.9 · 2026-12-28
- **Download folders by category:** Video, Audio, Compressed and Other each have their own folder in Settings > Downloads. A folder you pick is used as it is: files go straight into it, with no category folder made inside. Documents, pictures and programs now count as Other.
- **Volume card:** half height while nothing plays; it grows to show the liquid level when sound starts.

### 2.3.8 · 2026-12-28
- **Volume card:** the equaliser bars are replaced by a liquid level: a glass capsule that fills with glowing liquid as loud as the sound, with a rippling edge and bubbles.
- **App volume** in the Speakers pop-out: every app playing sound with its own volume and mute, like Windows' volume mixer.
- **Tidier Volume card:** while nothing plays, the empty capsule is gone; a faint line shows where it fills.
- **Downloads badge** on the Full monitor now counts every running download (it stopped at 3).
- **Clean-up:** the old Mini monitor's code, Auto actions and the timers (none had a way to open them any more) are gone, about 2,800 lines in all, so PC Manager starts lighter and does less in the background.
- **Fixes:** fonts made for an old size are now freed when the widget is resized; the Devices scan no longer fills the log with errors for closed ports; a few windows let go of their links to the app when closed; programs and folders PC Manager opens no longer keep a handle open.

### 2.3.7 · 2026-12-27
- **Volume card:** the slider is gone. The volume is now a glowing ring round the percentage, and the level bars are a bouncing equaliser (rounded bars, green to amber to red, with falling peak caps). Drag across the bars or scroll to change the volume.
- **MY IP tile** is deep indigo instead of pink.
- **Taskbar strip:** the Timer section is gone (timers were removed in 2.3.6).

### 2.3.6 · 2026-12-27
- **Neon top bar buttons:** minimize, Downloads, PC tools and Power on the Full monitor are now dark glass with a glowing neon ring in their own colour (cyan, pink, violet, red), brighter under the mouse.
- **New Volume card:** dark indigo glass, a cyan speaker button, a thick cyan-to-violet slider with a glowing knob, and slim rounded level bars (green, amber, red) instead of the old LED blocks. The music row matches it.
- **Calendar timers removed:** the Timers row (5m, 10m, 25m, 45m, Pomodoro, All) at the bottom of the Calendar pop-out is gone. The power timer stays in the Power pop-out.
- **PC tools pop-out is tighter:** narrower, with small coloured group headings and each tool in its own colour.
- **Taskbar strip is tighter:** less padding and smaller corners, and the CPU reading is orange (red when busy) so it stands apart from the white network speeds.

### 2.3.5 · 2026-12-27
- **Downloads button on the Full monitor:** a rainbow button in the top bar opens the Downloads window, with an orange badge counting running downloads. The “Downloads: None yet” card at the bottom is gone (the download pop-ups already show running downloads).
- **Minimize button:** the hide-to-taskbar button is now a plain line, so it can't be mixed up with the Downloads arrow.
- **Daily report moved:** the Today / Yesterday / Week report opens from a Daily report button in the System pop-out, beside Task Manager.
- **Network pop-out:** a short Data used tile and six labelled buttons: Network monitor, DNS switcher, Speed test, Ping, Devices and Wi-Fi passwords.
- **PC tools:** three groups (Clean up, Apps, Windows). The Network monitor and DNS switcher moved to the Network pop-out; Power timer and Auto actions left PC tools (the Power pop-out still sets a power timer).
- **Taskbar strip:** teal instead of deep navy, and a bigger CPU reading in white.

### 2.3.4 · 2026-12-27
- **Hide to taskbar button:** the Full monitor's top-left button now shows an arrow into a bar and hides the widget into the taskbar strip (it used to switch to the removed Mini monitor).
- **Taskbar strip is one bar:** a single deep-blue glass bar split into sections. The download speed is large, the upload small under it, and the units tiny. Other sections have a tiny label over a bigger reading.
- **Taskbar text size:** Settings > Widgets > Taskbar monitor has a new Text row (Small, Normal, Large, Extra large).
- **PC tools grouped:** the 15 tools are sorted into five coloured groups (Clean up, Apps, Windows, Network, Automate) with smaller tiles. Still one click each.

### 2.3.3 · 2026-12-26
- **Network speeds in Mbps, like Task Manager:** the Full monitor, the taskbar strip, the tray, the Network pop-out and the Network monitor now show bits per second (Kbps / Mbps / Gbps). Before, they showed megabytes per second, which looked 8 times lower than Task Manager. File download speeds stay in MB/s.
- **Mini monitor removed:** the views are now Full and Taskbar only. If you used Mini, PC Manager opens as Full. The Full monitor's top-left button (which used to switch to Mini) now sends it to the taskbar. Settings > Widgets keeps the Full monitor and Taskbar monitor sections.
- **Taskbar Network card is deep blue** instead of pink, so the speeds are easy to read.

### 2.3.2 · 2026-12-26
- **Speed test is accurate now:** 6 connections, the start-up left out, 90th percentile of 1-second speeds (it read 99 Mbps on a ~550 Mbps line before). Live readings, MB/s beside Mbps, and a plain message when Cloudflare limits tests.

### 2.3.1 · 2026-12-26
- **What's using this?** is in PC tools only; the right-click menu item is gone.

### 2.3.0 · 2026-12-26
- **Power timer:** shut down, restart or sleep after 15 min to 2 h, a custom time or at a clock time. A red countdown on the widget, the taskbar monitor and the tray tooltip; a warning pop-up 10 minutes before (Cancel / +15 min / now); survives a restart of PC Manager.
- **Subtitles only:** a Subtitles section in the browser Download menu saves just an `.srt` (creator's, automatic, or YouTube's translations).
- **DNS switcher:** Automatic, Cloudflare, Google, Quad9, Cloudflare Family or your own, with a speed test and Flush DNS. In the Network pop-out and PC tools.
- **What's using this?** (PC tools): see which programs hold a file or folder open, and close them.
- **Old devices:** list and remove devices Windows remembers but that aren't connected any more.

### 2.2.23 · 2026-12-25
- **MP4 first:** the Download menu lists the MP4 (H.264) for each quality whenever the site offers one, and shows other formats only where there's no MP4.
- Fixes YouTube offering only WebM in 2.2.22.

### 2.2.22 · 2026-12-25
- **Download progress pop-ups:** a slim strip per download in the bottom-right corner fills up with the percent and speed until it finishes.
  - Downloads stack on top of each other.
  - Finished ones turn green and go after 10 seconds.
  - Right-click for Hide all for now or Turn off download pop-ups.
  - They replace the old Windows notices.
- **Already downloaded:** clicking a link to a file you already have shows where it is, with Open, Show in folder or Download again, instead of downloading it twice.
- **YouTube audio fix:** videos with automatic dubs now download with their original language instead of a dubbed track.

### 2.2.21 · 2026-12-23
- Downloads window: the fixed details pane is gone, so the window is shorter. Click a download and its details show in a card over the list. The card goes away when you click elsewhere, switch windows or press Esc.

### 2.2.20 · 2026-12-23
- Downloads: the website in History is a clickable link to the page each file came from. Right-click also has Open the page and Copy link.
- The Page: address in the details is clickable.

### 2.2.19 · 2026-12-23
- Downloads: new **History** tab. It keeps a log of finished downloads (file name, website, date and time) that survives Clear finished, Delete and moved files.
  - The newest 500 are kept.
  - Clear history empties it.

### 2.2.18 · 2026-12-23
- Download button fix:
  - On sites that play every film in the same player, downloading a second film no longer saves the first again.
  - Downloads are named after the film the player shows.
  - CDN speed-check files are no longer offered.

### 2.2.17 · 2026-12-22
- Taskbar monitor:
  - The taskbar view shows Mini-style coloured cards.
  - Settings > Widgets (was Mini) has a new **Taskbar monitor** section to pick the cards and a size (Small, Medium or Large).

### 2.2.16 · 2026-12-22
- Choose **Mini, Full or Taskbar only**.
- Mini with a single card on is just that card.
- New pop-up when a download starts: type, size and about how long it will take.

### 2.2.14 · 2026-12-22
- New: PC Manager in the taskbar. CPU, memory, download and upload next to the tray. Click to show or hide the widget.

### 2.2.13 · 2026-12-20
- Network monitor:
  - It starts only when you press Start.
  - It shows each app's connections with site, company, IP, port meaning, count, time and state.
  - New: Show closed, search and a details line.

### 2.2.12 · 2026-12-20
- Six new PC tools: Junk cleaner, Uninstaller (with leftovers), Built-in apps, Network monitor, Duplicates and Privacy.

### 2.2.11 · 2026-12-19
- PC Manager starts two minutes after Windows starts, so sign-in stays quick.

### 2.2.10 · 2026-12-18
- Clicking a download finished or failed notification opens the Downloads window instead of the Weather pop-out.

### 2.2.9 · 2026-12-17
- Bolder, clearer text on the Full and Mini monitors.

### 2.2.8 · 2026-12-17
- The Downloads window no longer flickers.

### 2.2.7 · 2026-12-17
- Every window opened from the widget is restyled to match the pop-outs: coloured buttons, boxed striped lists, Settings sections as cards, and a colourful Downloads sidebar.

### 2.2.6 · 2026-12-17
- Full monitor: music is a slim row under Volume, shown only while music plays.

### 2.2.5 · 2026-12-17
- A tidier Full monitor:
  - The date sits beside CPU, with a red dot when something is on.
  - Up time is on the CPU tile.
  - IP and Upload have their own boxes.
- The Today pop-out gets a Week tab.

### 2.2.4 · 2026-12-17
- New PC tools: **Disk space** and **App updates**.

### 2.2.3 · 2026-12-17
- The extension carries the app's version number.
- The default download folder is PC Manager.
- Fixes double pop-ups from the extension.

### 2.2.2 · 2026-12-17
- Fixes a browser extension error that let the browser's own download bubble show beside PC Manager's window.

### 2.2.1 · 2026-12-17
- Full monitor redesign:
  - CPU and Up time tiles.
  - A Battery section.
  - Blue Download and yellow Upload tiles with the local IP.
- Pop-outs no longer repeat what the monitor shows.

### 2.2.0 · 2026-12-17
- Security fixes:
  - encrypted cookies;
  - safe redirects;
  - checksum-verified updates and tools;
  - a relay pipe check;
  - a guard when importing a backup.
- Guided browser extension setup.
- Updates without a GitHub sign-in.

### 2.1.0 · 2026-12-15
- New PC tools: **Context menu** and **Registry cleaner** (with backup and Undo).

### 2.0.1 · 2026-12-13
- Full monitor: the Network card opens the Network pop-out.
- The Mini monitor shrinks properly.
- A PC tools button on the Full monitor.

### 2.0.0 · 2026-12-12
- Network pop-out: Ping, Devices, Wi-Fi and Speed buttons.
- Calendar pop-out: a timers row.
- **Removed:** Top apps, Startup apps, Quick toggles and Cleanup.

### 1.6.1 · 2026-12-11
- The Full monitor keeps its colours but drops the animations.

### 1.6.0 · 2026-12-11
- Full monitor: colourful two-tone cards, glowing separators and smooth motion.

### 1.5.1 · 2026-12-11
- PC tools widget.
- Widgets settings tab.
- Better speaker scan.
- A smaller Mini monitor.

### 1.5.0 · 2026-12-11
- Download schedule and copied-link downloads.
- PC tools: network tools, timers, auto actions and the weekly report.
- Mini player and playlists.
- More alerts.
- Settings export and import.
- Background update check.

### 1.4.5 · 2026-12-09
- The Network card's speed graph is green.

### 1.4.4 · 2026-12-09
- Removed the GPU bar from the Full monitor.

### 1.4.3 · 2026-12-09
- RAM and drives are shown as usage bars, with free space and percent.

### 1.4.2 · 2026-12-09
- A chime when a download finishes, and a low tone if one fails.

### 1.4.1 · 2026-12-09
- A slimmer Network card on the Full monitor.

### 1.4.0 · 2026-12-09
- The Full monitor shows details on its cards. Pop-outs remain only for Weather, Volume, Music and Calendar.

### 1.3.0 · 2026-12-09
- More accurate network speeds.
- Disk activity bars.
- A better weather model, and a notice when the weather is old.
- A calmer look.

### 1.2.4 · 2026-12-09
- Fixes casting: PC sound capture failed to start.

### 1.2.3 · 2026-12-09
- Calendar card: a bigger date tile.

### 0.2.0 · 2026-12-05
- Downloads window with Refresh link.
- Full monitor card choices.
- Settings > Downloads.
- Updates from GitHub Releases.

### 0.1.0
- The first PC Manager: widget, player, download manager and Speaker Cast in one app.
