# BDM — Beg Download Manager (v3.4.0)

Native Windows (.NET 8 WPF) multi-threaded download manager with an IDM-inspired desktop layout, bundled `yt-dlp` + `FFmpeg` media engine, Velopack auto-updates, and Chrome/Edge browser integration.

## Key Features (v3.4.0)
- **Multi-Threaded Segmented Engine**: 1–16 dynamic HTTP Range connections, persistent pause/resume across restarts, per-download and global speed limiting, and exact byte-size integrity verification.
- **Bundled Video Engine (`yt-dlp` + `FFmpeg`)**: Pre-bundled at build time into `tools/` with in-app `yt-dlp` version checking & safe self-updating (`Options → Video Engine`), cookies-from-browser (`None/Chrome/Edge/Firefox`), `.srt` subtitle downloads (manual + auto-generated), and whole-playlist enumeration/queueing.
- **Proxy & Authentication**: Global HTTP/SOCKS5 proxy with optional credentials (applied to both `HttpClient` and `yt-dlp`) and per-download HTTP Basic Auth — all passwords stored DPAPI-encrypted at rest (`CurrentUser`).
- **Queue & Table Usability**: Move Up / Move Down / Move to Top / Move to Bottom queue reordering persisted across restarts, clickable column sorting (`▲`/`▼`), drag-and-drop URL(s) onto the window, and timed scheduler.
- **Chrome/Edge Extension (Manifest V3)**: Automatic download interception with configurable Capture Filter (extensions, minimum size, excluded domains), right-click context menus (`Download with BDM` and `Download all links with BDM`), and floating video grabber button.
