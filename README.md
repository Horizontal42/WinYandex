<p align="center">
  <img src="assets/logo.png" alt="WinYandex" width="120" height="120" />
</p>

<h1 align="center">WinYandex</h1>

<p align="center">
  <strong>Modern native desktop client for Yandex Music on Windows 10/11</strong>
</p>

<p align="center">
  <strong>English</strong> • <a href="README_ru.md">Русский</a>
</p>

<p align="center">
  <a href="https://github.com/pixiemays/WinYandex"><img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D4?logo=windows" alt="Platform" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet" alt=".NET 8" /></a>
  <a href="https://github.com/microsoft/WindowsAppSDK"><img src="https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D4" alt="WinUI 3" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue.svg" alt="License" /></a>
</p>

<p align="center">
  <img src="images/banner_en.png" alt="WinYandex Banner" width="900" />
</p>

---

**WinYandex** is a fast and lightweight desktop player for Yandex Music, built from scratch on the native Windows stack (WinUI 3 + Windows App SDK + C# .NET 8) as an alternative to the Electron web wrapper.

<p align="center">
  <img src="images/now_playing_en.jpg" alt="Now Playing mode with synchronized lyrics" width="850" />
</p>

<p align="center">
  <img src="images/wave_en.jpg" alt="My Wave infinite stream with mood and activity filters" width="850" />
</p>

<p align="center">
  <img src="images/playlist_en.jpg" alt="Playlist view with cache and anti-censor badges" width="850" />
</p>

<p align="center">
  <img src="images/album_en.jpg" alt="Album view with drag-and-drop pinned playlists" width="850" />
</p>

---

## Features

| Category | Highlights |
| :--- | :--- |
| **Audio** | Lossless **FLAC** (`encraw` AES-128-CTR) & **LQ**, gapless preload, crossfade, **EBU R128** (−14 LUFS), 10-band EQ (custom presets + bit-perfect bypass), output device selector, speed (`0.5×–2.0×`), sleep timer, local **LRU cache** (`0 ms`) |
| **UI & Themes** | Native **WinUI 3** (Mica/Acrylic), Dark / OLED / Midnight / Sepia / Light + custom `.json` / `.wytheme` themes with hot-reload & wallpapers, **Inter / Yandex Sans / Segoe UI**, instant RU/EN switching |
| **Player & Lyrics** | Slide-up **Now Playing**, synced karaoke lyrics with per-track offset (±0.5s), **Genius** singer/section annotations, font scaling, drag-and-drop **Queue** & play history |
| **Yandex & Tools** | **My Wave** (Rotor Session API + mood/activity/genre filters), **FckCensor** (`list_v2.json` + manual editor), **Slopless** AI-track filter, **Spotify** import, track sorting & Back/Forward history (`XButton1`/`XButton2`) |
| **Integrations** | **OBS Widget** (`localhost:21337/widget`), **In-Game Overlay**, **Discord RPC** (custom templates), **SMTC** & media keys, Taskbar controls, System Tray & Toast notifications |

---

## Fork Additions (vs `pixiemays/WinYandex`)

This fork is based on `upstream/main` (`v1.1.1`) and includes the following additions and fixes:

- **All Artist Tracks View** — keeps the top 10 popular tracks on the artist page and adds an **All tracks (N)** button opening a dedicated view that loads all tracks in parallel (up to 4 concurrent requests, 5,000-track cap).
- **Full Album Release Dates** — displays the full formatted release date (when available) on album pages across Explore and Playlists via `Album.DisplayReleaseDateOrYear`.
- **Configurable EBU R128 Target Loudness** — adjustable `LoudnessTargetLufs` (`-24` to `-6`, default `-14.0`) in audio settings.
- **Local Playback Statistics** — tracks listening time and played track counts locally (`PlaybackStatisticsService`, RU/EN UI in Profile with daily chart and Reset button).
- **Windows SMTC Timeline & Seeking** — reports playback progress (~1 Hz, plus immediate updates on play/pause/seek/track change) and handles `PlaybackPositionChangeRequested`.
- **Faster Library & Artist Loading** — parallelizes `GetTracksAsync` (up to 4 concurrent batches of 100 tracks with per-batch error isolation), runs `EnsureLiked*` non-blockingly in parallel, starts artist "In Your Collection" loading immediately, and matches collection tracks strictly by `artistId`.
- **UX & Dialog Polish** — unified Track Details dialog reused from the player bar (`TrackMenuHelper.ShowTrackDetailsDialogAsync`), auto-select-all on `NavAutoSuggestBox` focus, word-boundary EP detection (`\bep\b`), and safer download filename sanitization.
- **Security & Stability Hardening** — Zip Slip and path traversal protection in custom themes, mandatory SHA-256 re-verification before running updates, `Host` header validation and pre-header SSE client limit in the OBS widget, `pBlob` zeroing before free in credential storage, strict `HTTPS` + `genius.com` checks for lyrics fetching, synchronized crossfade handling, and lifecycle/dispose fixes across Views, ViewModels, and services.

---

## Installation & Getting Started

### 1. Setup Installer (Recommended)
Download the latest `WinYandex-v*-Setup-x64.exe` installer from the [Releases](https://github.com/pixiemays/WinYandex/releases/latest) section. The installer sets up Start menu and Desktop shortcuts.

### 2. Portable Version (ZIP)
Download the portable `WinYandex-win-x64-portable.zip` archive from [Releases](https://github.com/pixiemays/WinYandex/releases/latest), extract to any folder, and run `WinYandex.exe`. The application is fully standalone and requires no extra dependencies.

---

## Building from Source

### Prerequisites
* Windows 10 (1809+) or Windows 11
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* Visual Studio 2022 (with Windows app development workload) or VS Code with C# Dev Kit

### Build and Run:
```powershell
# Clone the repository
git clone https://github.com/pixiemays/WinYandex.git
cd WinYandex

# Run in development mode
dotnet run --project src/YMusic.WinUI/YMusic.WinUI.csproj
```

### Packaging Releases and Distributions:
```powershell
powershell -ExecutionPolicy Bypass -File scripts/package_release.ps1
```
*Distribution artifacts are output to the `dist/` directory.*

---

## Architecture & Tech Stack

* **UI:** Windows App SDK (WinUI 3) + .NET 8
* **Architecture:** MVVM (CommunityToolkit.Mvvm) + Dependency Injection (Microsoft.Extensions.DependencyInjection)
* **Audio:** Windows.Media.Audio.AudioGraph + Windows.Media.Playback.MediaPlayer
* **Fonts:** Inter Variable & Yandex Sans Text
* **Security:** Windows DPAPI (`System.Security.Cryptography.ProtectedData`) & SHA-256 / Authenticode update verification
* **Integrations:** DiscordRichPresence, Windows.Media.SystemMediaTransportControls, Windows.UI.Notifications & Win32 Shell_NotifyIconW

---

## Disclaimer

* WinYandex is an unofficial open-source client.
* "Yandex", "Yandex Music", and associated trademarks belong to Yandex LLC.
* This project is not affiliated with or endorsed by Yandex.
* An active Yandex Plus subscription is required to access your personal library and stream high-quality audio.

---

## Contributors & Credits

Special thanks to the contributors who help make WinYandex better and more secure:
* [@psyattack](https://github.com/psyattack) — security audit, Windows DPAPI OAuth token encryption, and SHA-256 update integrity verification ([#1](https://github.com/pixiemays/WinYandex/pull/1)).
* [@Horizontal42](https://github.com/Horizontal42) — hardware media keys consolidation, artist "In Your Collection" section & full "All Tracks" catalog view, quick album navigation, sidebar navigation polish, SMTC timeline seeking, album release date & unified track details dialog, parallel track batch loading, configurable EBU R128 loudness target (LUFS), security hardening, and audio/cache/UI lifecycle stability fixes ([#2](https://github.com/pixiemays/WinYandex/pull/2), [#3](https://github.com/pixiemays/WinYandex/pull/3), [#4](https://github.com/pixiemays/WinYandex/pull/4), [#5](https://github.com/pixiemays/WinYandex/pull/5), [#6](https://github.com/pixiemays/WinYandex/pull/6), [#7](https://github.com/pixiemays/WinYandex/pull/7), [#8](https://github.com/pixiemays/WinYandex/pull/8), [#9](https://github.com/pixiemays/WinYandex/pull/9), [#10](https://github.com/pixiemays/WinYandex/pull/10), [#11](https://github.com/pixiemays/WinYandex/pull/11), [#13](https://github.com/pixiemays/WinYandex/pull/13), [#14](https://github.com/pixiemays/WinYandex/pull/14), [#15](https://github.com/pixiemays/WinYandex/pull/15)).
* [@K3MOR1](https://github.com/K3MOR1) — cache ownership & verified migration, account session isolation & dislike reconciliation, bounded Wave playback history & shuffle/Slopless guards, playlist revision verification & Spotify import hardening, per-account search history, update skip/status accuracy, and offline regression/playback test suites ([#16](https://github.com/pixiemays/WinYandex/pull/16), [#17](https://github.com/pixiemays/WinYandex/pull/17), [#18](https://github.com/pixiemays/WinYandex/pull/18), [#19](https://github.com/pixiemays/WinYandex/pull/19), [#20](https://github.com/pixiemays/WinYandex/pull/20), [#21](https://github.com/pixiemays/WinYandex/pull/21), [#22](https://github.com/pixiemays/WinYandex/pull/22)).

---

## License

Distributed under the free copyleft [GNU General Public License v3.0](LICENSE). All modifications and derivative works must remain open-source under the same license. This protects the project from being closed-sourced or commercially repackaged.
