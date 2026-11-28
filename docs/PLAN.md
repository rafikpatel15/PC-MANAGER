# PC Manager build plan

1. **Foundation** - fork of PC Monitor 6.2.2 with the PC Manager identity, v0.1.0. DONE (awaiting approval)
2. **Speakers** - BUILT. Verified offline (capture -> WAV stream); the Cast leg (discovery, LAUNCH/LOAD, playback, reconnect) is NOT yet verified on a real speaker. Done: loopback, stream, Cast v2, discovery, reconnect, tray submenu, widget casting row, Speakers tab (cast/stop/scan, volume per speaker), remember last speaker + resume on start. Not done: "mute PC speakers while casting" (needs a safe hardware-mute check), casting row on the Full face. Reference: `d:\repos\SPEAKER-CAST\src`.
3. **Library / Player** - DONE: Library tab (queue list, search, play, add files/folder, clear); finished audio downloads join the library without autoplay.
4. **Downloads** - DONE: engine, Downloads tab, New download window, Browser setup, extension + relay, widget Downloads row, completion/failure balloons. Verified: pipe -> download of a 12 MB local file via the relay protocol. Not verified: real browser extension install, media (yt-dlp) downloads, resume after restart.
5. **Combined installer** - BUILT (installer.iss: app, host, extension, --register at install, --unregister at uninstall; dist\PCManager-Setup-0.1.0.exe). Not run on a clean PC. Settings migrate from PC Monitor on first run.

Decisions: name PC Manager; PCM/WAV audio (no MP3/Lame); Google Cast only; all PC audio; downloads open in built-in player; old apps stay untouched until this works; MEDIA-DOWNLOADER and YT-DOWNLOADER out of scope.

Known TODO: Update.cs points at a placeholder (`pc-manager-update.invalid`) so PC Manager never self-updates from PC Monitor's site.
