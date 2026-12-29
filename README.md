<p align="center">
  <img src="assets/logo.png" alt="WinYandex" width="120" height="120" />
</p>

<h1 align="center">WinYandex (Horizontal42 Fork)</h1>

<p align="center">
  <strong>Modern native desktop client for Yandex Music on Windows 10/11</strong>
</p>

<p align="center">
  <strong>English</strong> • <a href="README_ru.md">Русский</a>
</p>

<p align="center">
  <a href="https://github.com/Horizontal42/WinYandex"><img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D4?logo=windows" alt="Platform" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet" alt=".NET 8" /></a>
  <a href="https://github.com/microsoft/WindowsAppSDK"><img src="https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D4" alt="WinUI 3" /></a>
  <a href="https://github.com/pixiemays/WinYandex/releases/tag/v0.9.99"><img src="https://img.shields.io/badge/Upstream-v0.9.99-brightgreen" alt="Upstream v0.9.99" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue.svg" alt="License" /></a>
</p>

<p align="center">
  <img src="images/banner_en.png" alt="WinYandex Banner" width="900" />
</p>

---

**WinYandex** is a fast and lightweight desktop player for Yandex Music, built from scratch on the native Windows stack (WinUI 3 + Windows App SDK + C# .NET 8) as an alternative to the Electron web wrapper.

This repository is a maintained fork of [pixiemays/WinYandex](https://github.com/pixiemays/WinYandex) (currently synced with upstream **v0.9.99**), adding Lossless FLAC streaming, warm pre-buffering, a full playback queue, listening statistics, artist collection sections, and stability/audit fixes.

<p align="center">
  <img src="images/now_playing.jpg" alt="Now Playing mode with synchronized lyrics" width="850" />
</p>

<p align="center">
  <img src="images/wave.jpg" alt="My Wave infinite stream with mood and activity filters" width="850" />
</p>

<p align="center">
  <img src="images/playlist.jpg" alt="Playlist view with cache and anti-censor badges" width="850" />
</p>

<p align="center">
  <img src="images/album.jpg" alt="Album view with drag-and-drop pinned playlists" width="850" />
</p>

---

## What's Different in This Fork

All upstream features from `pixiemays/WinYandex` up to **v0.9.99** are kept (including Genius annotations, audio output recovery, Rotor session API, Discord RPC templates, cover crossfade, dislike undo, and OAuth WebView leak protection). On top of upstream, this fork adds:

### Audio & Lossless Playback
* **Lossless FLAC Streaming** — Local HTTP proxy (`FlacStreamProxy`) with on-the-fly AES-CTR decryption (`AesCtrHelper`) for playing Yandex Music Lossless streams directly in Windows `AudioGraph`.
* **Quality-Aware Disk Cache** — Auto-detects the actual audio container format from file headers (`.mp4`, `.flac`, `.mp3`, `.aac`), matches cached entries against the preferred quality (allowing upgrades from lossy to FLAC), and avoids duplicate background downloads when streaming via the local FLAC proxy.
* **Extended Quality Badges** — Displays actual stream quality badges: `FLAC`, `AAC` / `AAC <bitrate>k`, `320k`, `<bitrate>k`, plus `FILE` / `WEB` for FckCensor replacements.
* **Warm Pre-Buffering (20s Ahead)** — Creates and buffers the next track's `MediaSourceAudioInputNode` 20 seconds before the current track ends (`PreloadedAudioNode`) for instant transitions without silence gaps.
* **Dynamic Loudness Normalization** — Real-time loudness normalization with configurable target LUFS and hardware limiter, toggling smoothly without restarting playback.
* **Crossfade & Playback Stability Fixes** — Crossfade EOF guard so finishing tracks don't abort active transitions, reliable auto-advance and duration resolution for streaming nodes, removal of an unmanaged frame output node memory leak, and consolidated SMTC / hardware media key routing.

### Queue, Stats & Library UX
* **Interactive Playback Queue Flyout** — Popup queue with drag-and-drop reordering, removing items, direct track playback, and shuffle-aware order updates when clicking tracks.
* **Listening Statistics** — Local playback tracking (`PlaybackStatisticsService`) showing total, today, and 7-day track counts and listening time, with a daily bar chart on the Profile page.
* **Artist Page Enhancements** — Added **"In Your Collection"** (your liked tracks by the artist) and **Wave history** sections, plus async cached collection loading and fixed track options flyout crashes.
* **Full Album Release Dates** — Shows the full release date (not just the year) in album details, cards, and track info.
* **Quick Album Navigation** — Click a track title to jump straight to its album across Playlists, Liked Tracks, and Explore.
* **Liked Track Added Dates** — Displays when tracks were added to favorites.

### Reliability, Security & Architecture
* **Window Placement Persistence** — Saves and restores window position and size across launches (debounced).
* **Runtime Localization Messaging** — Broadcasts language changes via `WeakReferenceMessenger` (`LanguageChangedMessage`) for consistent live updates across views.
* **Audit & Lifecycle Fixes** — Hardened single-instance check, global exception logging, path-traversal guards in file operations, UI-thread marshaling fixes, optimistic like/unlike toggles with rollback, and bounded teardown on exit.
* **Architecture Docs** — Added [`docs/winyandex_architecture_specification.md`](docs/winyandex_architecture_specification.md).

---

## Core Features (Inherited from Upstream)

* **Fluent Design** — Windows 11 style interface with Mica material, fluid transitions, and dark/light theme switching.
* **Sharp Typography** — Inter Variable by default, with options for Yandex Sans or Segoe UI Variable.
* **Disk Audio Cache (LRU)** — Local track cache (`%LocalAppData%/YMusic/Cache`) for instant repeat playback.
* **Gapless Playback** — Preloads upcoming track stream and lyrics.
* **Synchronized Lyrics & Genius Annotations** — Slide-up Now Playing panel with real-time scrolling, per-track timing offset (±0.5s), and Genius singer annotations.
* **In-Game Overlay & OBS Widget** — Compact overlay over fullscreen games and built-in local web widget (`http://localhost:21337/widget`).
* **10-Band Equalizer** — 31 Hz to 16 kHz with built-in presets and bypass.
* **My Wave** — Personalized infinite stream with mood and activity filters.
* **FckCensor** — Substitutes censored tracks with original uncensored versions (local file or remote URL).
* **Discord Rich Presence & Spotify Import** — Customizable RPC status and playlist migration from Spotify.
* **Windows Integration** — SMTC, Taskbar Thumbnail Toolbar, System Tray, and Toast notifications.
* **Bilingual Interface** — Instant switching between Russian and English without restart.

---

## Building from Source

### Prerequisites
* Windows 10 (1809+) or Windows 11
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* Visual Studio 2022 (with Windows app development workload) or VS Code with C# Dev Kit

### Build and Run
```powershell
# Clone this fork
git clone https://github.com/Horizontal42/WinYandex.git
cd WinYandex

# Run in development mode
dotnet run --project src/YMusic.WinUI/YMusic.WinUI.csproj
```

### Release x64 Build
```powershell
dotnet build src/YMusic.WinUI/YMusic.WinUI.csproj -c Release -p:Platform=x64
```
> **Note for unpackaged deployment:** when copying build output from `src/YMusic.WinUI/bin/x64/Release/net8.0-windows10.0.26100.0/win-x64/`, also copy `WinYandex.pri` to `resources.pri` in the target folder so XAML resources resolve properly.

### Smoke Tests
```powershell
dotnet run --project tests/StreamFileInfo.Smoke/StreamFileInfo.Smoke.csproj
```

### Packaging Releases
```powershell
powershell -ExecutionPolicy Bypass -File scripts/package_release.ps1
```
*Distribution artifacts are output to the `dist/` directory.*

---

## Syncing with Upstream

```powershell
git remote add upstream https://github.com/pixiemays/WinYandex.git
git fetch upstream --tags
git merge upstream/main
```

---

## Architecture & Tech Stack

* **UI:** Windows App SDK (WinUI 3) + .NET 8
* **Architecture:** MVVM (CommunityToolkit.Mvvm)
* **Audio:** Windows AudioGraph / MediaFoundation / NAudio + local AES-CTR `FlacStreamProxy`
* **Fonts:** Inter Variable & Yandex Sans Text
* **Integrations:** DiscordRichPresence, Windows.Media.SystemMediaTransportControls, Microsoft.Windows.AppNotifications

---

## Disclaimer

* WinYandex is an unofficial open-source client.
* "Yandex", "Yandex Music", and associated trademarks belong to Yandex LLC.
* This project is not affiliated with or endorsed by Yandex.
* An active Yandex Plus subscription is required to access your personal library and stream high-quality audio.

---

## Contributors & Credits

* Upstream project by [@pixiemays](https://github.com/pixiemays/WinYandex).
* [@psyattack](https://github.com/psyattack) — security audit, Windows DPAPI OAuth token encryption, and SHA-256 update integrity verification ([#1](https://github.com/pixiemays/WinYandex/pull/1)).
* [@Horizontal42](https://github.com/Horizontal42) — this fork, hardware media keys consolidation, artist "In Your Collection" section, quick album navigation, and sidebar navigation polish ([#2](https://github.com/pixiemays/WinYandex/pull/2)).

---

## License

Distributed under the free copyleft [GNU General Public License v3.0](LICENSE). All modifications and derivative works must remain open-source under the same license. This protects the project from being closed-sourced or commercially repackaged.
