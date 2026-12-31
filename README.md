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

* **Fluent Design & Custom Themes** — Windows 11 style visual interface featuring Mica/Acrylic backdrops, built-in themes (Dark, OLED, Midnight, Sepia, Light), and custom `.json` / `.wytheme` themes with hot-reload and background wallpapers.
* **Sharp Typography** — Inter Variable display font by default, with settings to select official Yandex Sans or system Segoe UI Variable.
* **Lossless (FLAC), HQ & Data Saver (LQ)** — Streaming FLAC playback (including `encraw` AES-128-CTR decryption with automatic HQ fallback), AAC/MP3 high quality, and low-bitrate `LQ` mode.
* **Disk Audio Cache (LRU)** — Caches played tracks locally (`%LocalAppData%/YMusic/Cache`) for instant subsequent playback (0 ms) without wasting network bandwidth.
* **Gapless Playback & Audio Controls** — Preloads the upcoming track at 80% progress, supports crossfade, EBU R128 loudness normalization (−14 LUFS with True Peak limiter), playback speed (`0.5×–2.0×`), sleep timer, and output audio device selection.
* **Queue UI & Play History** — Manage upcoming tracks (drag-and-drop reorder, remove, clear upcoming) and browse recently played history directly from Now Playing or the Player Bar.
* **Synchronized Lyrics & Genius Annotations** — Slide-up Now Playing panel with real-time synchronized lyrics, singer/section annotations from Genius, font-size controls, copy-to-clipboard, and per-track timing offset adjustment (±0.5s).
* **In-Game Overlay** — Compact popup overlay displayed directly over full-screen games and apps without needing to Alt+Tab.
* **OBS Widget** — Built-in local web server (`http://localhost:21337/widget`) to display an animated currently playing track widget on streams.
* **10-Band Equalizer** — Audio frequency adjustment from 31 Hz to 16 kHz with built-in and custom user presets, plus bit-perfect bypass when disabled.
* **Vibe (My Wave)** — Personalized infinite music stream via Rotor Session API integrated on the Home screen and dedicated Wave view, with mood, character, activity, language, and genre filters.
* **FckCensor & Slopless** — Automatic uncensored track replacement via `FckCensorData` (`list_v2.json`) with a manual metadata/file replacement editor, plus optional Slopless AI-track detection and filtering.
* **Navigation & Library Tools** — Back/Forward navigation history (`XButton1`/`XButton2`, `Alt+Left`/`Alt+Right`), track sorting in playlists/albums/likes, and persisted multi-monitor window bounds.
* **Discord Rich Presence** — Displays track name, artist, album art, and playback status with customizable `Details`/`State` templates.
* **Spotify Playlist Import** — Migrate your favorite Spotify playlists into Yandex Music.
* **Windows Integration**:
  * System Media Transport Controls (SMTC) — System overlay and full support for hardware multimedia keys and headsets.
  * Taskbar Thumbnail Toolbar — Control playback right from the Windows taskbar thumbnail preview.
  * System Tray — Windows tray icon with context menu and minimize-to-tray support on window close.
  * Toast Notifications — Native popup banners when switching tracks.
* **Bilingual Interface** — Instant runtime switching between Russian and English without restarting the application.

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
* [@Horizontal42](https://github.com/Horizontal42) — hardware media keys consolidation, artist "In Your Collection" section, quick album navigation, and sidebar navigation polish ([#2](https://github.com/pixiemays/WinYandex/pull/2), [#3](https://github.com/pixiemays/WinYandex/pull/3), [#4](https://github.com/pixiemays/WinYandex/pull/4), [#5](https://github.com/pixiemays/WinYandex/pull/5)).

---

## License

Distributed under the free copyleft [GNU General Public License v3.0](LICENSE). All modifications and derivative works must remain open-source under the same license. This protects the project from being closed-sourced or commercially repackaged.
