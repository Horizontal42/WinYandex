# Changelog

All notable changes to the WinYandex project are documented in this file.

---
## [1.1.6] — 2027-01-01

### Hotfix
* **Taskbar Pin Grouping After Updates**: aligned the process `AppUserModelID` with Velopack's shortcut AUMID (`velopack.WinYandex`) instead of overriding it to `WinYandex`, so the updated app groups cleanly with the pinned taskbar icon instead of opening a duplicate icon.

---
## [1.1.5] — 2027-01-01

### Reliability & Data Safety
* **Cache Ownership & Verified Migration**: uses a dedicated `WinYandex.Cache` subfolder for new custom cache paths, validates entries and reparse points before cleanup to preserve unrelated files, and copies + verifies cache files before committing a move and removing originals ([#19](https://github.com/pixiemays/WinYandex/pull/19)).
* **Account Session Isolation & Dislike Reconciliation**: clears tokens and pending work on logout, scopes API requests and 401 handling to the active session, retries failed library reads, and reconciles server state if a dislike fails after unliking ([#20](https://github.com/pixiemays/WinYandex/pull/20)).
* **Bounded Wave History & Playback Guards**: bounds retained Wave played history to 100 entries on replenishment, persists playhead checkpoints separately, starts shuffle at the first playable track, and unifies Slopless handling across normal playback and crossfade ([#17](https://github.com/pixiemays/WinYandex/pull/17)).
* **Playlist Revision & Spotify Import Safety**: validates playlist revision and slot before track removal (including duplicates), defaults Spotify imports to private with a public opt-in, and counts confirmed playlist additions ([#18](https://github.com/pixiemays/WinYandex/pull/18)).
* **Per-Account Search History & Request Sharing**: isolates search history per signed-in account with serialized exit flushes, shares artist brief requests between covers and upcoming releases, and caches presaves briefly ([#21](https://github.com/pixiemays/WinYandex/pull/21)).
* **Updater Skip & Status Accuracy**: distinguishes failed/canceled update checks from up-to-date status, disables implicit Velopack startup apply so skipped releases stay skipped, and verifies the exact approved version before installing on exit ([#22](https://github.com/pixiemays/WinYandex/pull/22)).

### Testing
* **Offline Regression & Playback Suites**: added headless offline test suites (`tests/Regression`, `tests/Playback`) and expanded `tests/StreamFileInfo.Smoke` covering settings, LUFS bounds, account libraries, track filtering, Wave/shuffle transitions, and playlist integrity ([#16](https://github.com/pixiemays/WinYandex/pull/16), [#17](https://github.com/pixiemays/WinYandex/pull/17), [#18](https://github.com/pixiemays/WinYandex/pull/18)).

Thanks to [@K3MOR1](https://github.com/K3MOR1) for all contributions in this release!

---
## [1.1.4] — 2027-01-01

### New Features
* **All Artist Tracks View**: added a dedicated **All Tracks** view on the artist page that immediately shows popular tracks and loads the rest of the artist's catalog in parallel (up to 4 concurrent requests, capped at 5,000 tracks) with like/playback sync and quick back navigation ([#11](https://github.com/pixiemays/WinYandex/pull/11)).
* **Configurable Loudness Target (LUFS)**: added a target loudness slider (`-24` to `-6 LUFS`, default `-14 LUFS`) under Audio Settings for EBU R128 volume normalization with live gain recomputation ([#13](https://github.com/pixiemays/WinYandex/pull/13)).

### Security & Stability
* **Security Hardening**: blocked Zip Slip path traversal during `.wytheme` archive extraction with atomic temp-folder import, zeroed unmanaged credential buffers before freeing, added pre-launch SHA-256 re-verification on fallback installer execution, hardened OBS overlay `Host` validation and SSE client limits, validated `https://*.genius.com` for lyrics fetches, and restricted FckCensor file cleanup to managed files ([#10](https://github.com/pixiemays/WinYandex/pull/10)).
* **Audio, Cache & Startup Hardening**: synchronized crossfade transitions (`_crossfadeLock`), protected active cache entries during LRU eviction, added `IDisposable` + safe dirty-flag clearing to `SettingsService`, added `_authGeneration` guards for liked/disliked loads, added a 15-second cooldown to `YandexBypassProxy.ReportProxyFailure`, and hardened single-instance startup handling in `Program.cs` ([#14](https://github.com/pixiemays/WinYandex/pull/14)).
* **UI Lifecycle & Filter Fixes**: made `TrackListFilter` null-safe with atomic revisions and auto-scroll-to-top in Liked Tracks ([#9](https://github.com/pixiemays/WinYandex/pull/9)); fixed `App.xaml` `BasedOn` implicit button styles, `MiniEqualizerControl` viewport pausing, `WavePage` `ItemsRepeater` virtualization, `Bindings.StopTracking()` page cleanup, and ViewModel race/disposal guards across PlayerBar, Explore, Playlists, Search, Wave, and PinnedNavManager ([#15](https://github.com/pixiemays/WinYandex/pull/15)).

Thanks to [@Horizontal42](https://github.com/Horizontal42) for all contributions in this release!

---
## [1.1.3] — 2027-01-01

### Auto-Updates (Velopack)
* **Instant Delta Auto-Updates**: migrated installer and updater to Velopack (`1.2.161`) with automatic binary delta patches (~0.3 MB instead of downloading a full installer), seamless one-time silent cleanup of legacy Inno Setup installations (preserving all settings, tokens, cache, and shortcuts), and GitHub CDN fallback when API rate limits apply.
* **Update Modes & Modal Dialog**: replaced the top update banner with a theme-matched Fluent 2 update modal featuring Markdown release notes, inline download progress, **Update & Restart**, **On Exit** silent install, **Skip this version**, and configurable update modes in **Settings → About** (`Automatic`, `Notify and ask`, `Manual only`).

### Interface & Performance
* **Floating Settings Notifications**: removed the static top `InfoBar` in `ProfilePage` (no more vertical layout shifts when toggling options), routed action confirmations and errors to the floating bottom-center Toast, and silenced redundant toggle spam.
* **Theme-Aware Plus Badge**: redesigned the Yandex Plus badge on the Profile card to follow the active Light / Dark / OLED / Custom theme instead of hardcoded yellow/black colors.
* **~25% Smaller Distribution**: switched from the monolithic `Microsoft.WindowsAppSDK` metapackage to modular SDK packages (dropping ~48 MB of unused AI/ML/Search/Widgets runtimes), limited satellite resources to `ru;en`, disabled Release PDB output, cached the primary `UpdateManager`, and loaded only the active language changelog (~60 MB smaller install footprint, ~24 MB smaller setup executable).

---
## [1.1.2] — 2027-01-01

### Enhancements & Performance
* **SMTC Timeline & Seeking**: `AudioPlayerService` now reports playback position and duration to Windows `SystemMediaTransportControls` (~1 Hz updates plus immediate sync on play, pause, seek, and track changes) and handles `PlaybackPositionChangeRequested` so seeking works from Windows media flyouts and GSMTC clients ([#6](https://github.com/pixiemays/WinYandex/pull/6)).
* **Full Album Release Date & Unified Track Details**: added `Album.DisplayReleaseDateOrYear` for album headers in Explore and Playlists, unified the Track Details dialog into `TrackMenuHelper.ShowTrackDetailsDialogAsync` (adding release date and removing duplicate code from `PlayerBarViewModel`), auto-selected text when focusing the sidebar search box, sanitized downloaded track filenames (trailing dots/spaces, 120-char cap, Windows reserved device names), and reset recycled more-button state ([#7](https://github.com/pixiemays/WinYandex/pull/7)).
* **Parallel Track Loading & Artist Collection Fix**: `YandexMusicService.GetTracksAsync` now fetches batches of 100 tracks in parallel (up to 4 concurrent) with preserved order and per-batch error isolation, `EnsureLiked*` calls run in parallel without blocking artist/album/playlist pages, `_likedTracksLoaded` is marked on empty accounts, artist "In Your Collection" matches strictly by `artistId`, and `IsSingleOrEp` uses word-boundary `\bep\b` matching ([#8](https://github.com/pixiemays/WinYandex/pull/8)).

Thanks to [@Horizontal42](https://github.com/Horizontal42) for all contributions in this release!

---
## [1.1.1] — 2026-12-31

### Fixes & Stability
* **Settings Crash & Stutter Fix**: fixed a `NullReferenceException` (`0xc000027b`) crash and lag when switching settings categories and changing language by keeping lazy-loaded `ProfilePage` sections materialized via `Visibility` instead of tearing down `TwoWay` `x:Load` controls, updating `ComboBox` option lists in-place, and stopping `x:Bind` tracking on page unload.
* **Dynamic API Language**: `YandexMusicService` now sends `Accept-Language` dynamically (`en` / `ru`) based on the active UI language instead of hardcoding `ru`, and Explore reloads automatically when switching language.
* **Updater Hotfix Tag Support**: `UpdateService` now properly parses and compares post-release hotfix versions (`-hotfix`, `-hotfix.2`, `-fix`, `-hf`) as well as SemVer pre-release suffixes (`-alpha`, `-beta`, `-rc`).

---
## [1.1.0] — 2026-12-31

### Audio & Playback
* **Lossless (FLAC) & Data Saver (LQ)**: added streaming FLAC support (including `encraw` AES-128-CTR decryption with audio header validation and local caching) with seamless fallback to HQ when unavailable, plus a low-bitrate `LQ` mode for slow connections.
* **Audio Output Device Selector**: pick specific headphones, speakers, or virtual audio cables in sound settings while preserving playback position on switch.
* **Queue UI & Play History**: added upcoming queue management in Now Playing and PlayerBar (drag-and-drop reorder, item removal, clear upcoming) plus a recently played history view.
* **Sleep Timer & Playback Speed**: added a sleep timer (15/30/45/60 min or end of track with smooth fade-out) and playback speed control from `0.5×` to `2.0×`.
* **Custom Equalizer Presets**: save and delete personal 10-band equalizer presets.

### Navigation & Library
* **Navigation History**: added a Back/Forward stack with mouse side buttons (`XButton1`/`XButton2`) and `Alt+Left` / `Alt+Right` shortcuts.
* **Track Sorting**: added sorting in Liked Tracks, albums, and playlists by default order, title, artist, duration, and cached status.
* **New Releases Ordering**: sorted Home New Releases strictly descending by release date (newest on the left) and separated upcoming pre-saves from released albums.
* **Window State Persistence**: saves and restores window size, position, and maximized state with multi-monitor bounds validation.

### Interface & Performance
* **Track Row Redesign**: eliminated active-row layout shifts, refined the compact mini-equalizer overlay, polished accent highlights for Light, Dark, and Custom Themes, and replaced the heavy `CACHED` pill with a lightweight icon.
* **Now Playing Polish**: added composite cover transition animations, karaoke lyrics font-size controls, copy-lyrics button, and like-button pulse animation.
* **Formatted In-App Release Notes**: update release notes in Settings now render Markdown via `RichTextBlock` (headings, lists, bold, inline code, links).
* **Reduced RAM Usage**: removed `NavigationCacheMode.Required` from Profile, Search, and Wave pages, enforced `DecodePixelWidth` across covers, cleared hidden Now Playing backdrop textures, and added gentle working-set trimming on minimize to tray.

### FckCensor (v2.2.0 Parity)
* **Extended `list_v2.json` Parsing**: parses extra track and album metadata (`version`, `durationMs`, `artists`, `albums`, `releaseDate`, virtual entities) and checks `supportedVersions`.
* **Manual Replacement Editor**: replaced the plain file picker with a metadata dialog (optional audio file, title, version, artists, cover URL/file) and added a quick "Restore via FckCensor" action for unavailable tracks.
* **Database Controls in Settings**: displays live counters for remote/local replacements and exceptions, with manual refresh and local database clear actions.

---
## [1.0.0] — 2026-12-30

### Interface & Layout
* **Now Playing Header Drag Fix**: replaced synchronous Win32 `SC_DRAGMOVE` dragging with native WinUI 3 titlebar regions and `InputNonClientPointerSource` passthrough rects, fixing the header sticking to the mouse cursor; synchronized insets and fullscreen icons on `F11` and DPI changes.
* **Virtualization & Lazy Loading**: migrated track/album/playlist grids on Wave, Playlists, Explore, Artist, and Search pages to virtualized `ListView`/`ItemsRepeater` layouts, and added `x:Load` lazy loading for Search tabs and all 7 Profile settings sections.
* **Responsive Layout & Theme Contrast**: fixed card clipping on Artist/Search pages, removed hardcoded `360px` track title caps, made PlayerBar, Now Playing cover, LoginPage, and Playlists modals adapt cleanly to smaller windows, and fixed Light-theme hover/badge contrast.

### Performance & Responsiveness
* **UI Thread Optimization**: removed global recursive `CursorHelper` visual-tree reflection walks, eliminated UI-thread `EnableDependentAnimation` loops in `MiniEqualizerControl` and `Height` layout ticks in `GameOverlayWindow`, paused hidden animations (`BottomPlayerBar` behind drawer, `MarqueeTextControl`, `LoginPage` rings), and added `DecodePixelWidth` decoding + cached brushes/thumbnails.
* **Collections & State**: switched large track/catalog collections to `BulkObservableCollection` with 180 ms debounced filtering, zero-allocation `Span` track ID matching, coalesced `TrackPlaybackCoordinator` / 1 Hz `PlayerBarViewModel` updates, and lock-free `AudioCacheService.IsTrackCached` with off-UI cache size calculation.
* **Faster Startup & Clean Shutdown**: deferred cache index self-heal, `FckCensorService`, non-active custom themes, and auxiliary services off the startup UI thread, debounced atomic `settings.json` saves, and unified graceful shutdown via `App.ShutdownServices()`.

### Playback, Network & Integrations
* **Playback & API Stability**: fixed 250 ms `CheckCrossfade` retry storms, released `_outputLock` before track loads, cut periodic playback state writes to 15 s compact JSON, fixed premature proxy fallback and instrumental lyrics negative caching, and added cancellation/generation guards in ViewModels.
* **Integrations & Updates**: added backoff and proper disposal to `DiscordRpcService`, switched `ObsOverlayService` to a bounded `Channel` with 15 s SSE keepalive and no redundant polling while SSE is open, guarded duplicate taskbar COM calls in `TrayNotificationService`, fixed hung zombie termination in `Program.cs`, and added GitHub web-redirect fallback to `UpdateService`.

---
## [0.9.99] — 2026-12-15

### Playback
* Manual skips fade out the previous track immediately. Pause and sign-out cancel pending playback.
* Fixed queue progression after interrupted crossfades, seeking during quality changes, and late album radio responses.
* Added gradual loudness adjustments, an equalizer limiter, and automatic audio output recovery attempts.
* Track replacements take priority over cached originals. Hover over the quality badge for stream details, buffering events and the last audio error.

### Interface
* Search shows primary results sooner and offers a retry button on connection failure.
* Added loading indicators, cover transitions, and an Undo action for dislikes in the player and My Wave.

---
## [0.9.98] — 2026-12-13

### Lyrics & Genius
* **Singer & Section Annotations**: added Genius performer and section labels (`[Verse 1: Artist]`, `[Chorus: Artist A & Artist B]`) for both plain Genius lyrics and synchronized karaoke (Yandex / LRCLIB) lyrics via non-blocking background alignment.
* **Lyrics UI Polish**: rendered singer/section badges cleanly above lyric pills, removed duplicate `ListViewItem` hover/border chrome, and preserved click-to-seek and hand-cursor behavior.
* **Genius Fetch Fix**: fixed `curl.exe` URL escaping (`uri.AbsoluteUri` + `-L`), added HTTPS/host validation, and eliminated dynamic compiled-regex leaks in `LyricLine.ParseLrc`.

### Security & Stability
* **Update Verification Hardening**: sanitized update paths, removed shell command interpolation on restart, added chain revocation checks, and required SHA-256 verification.
* **Auth & Network Isolation**: prevented OAuth tokens from being sent to CDN/LRC hosts, cleared user/cache state cleanly on logout, and fixed `EnvironmentConfig` token resurrection and `SendRequestAsync` POST/timeout proxy fallback.
* **Playback & Cache Reliability**: synchronized queue/play-order access, fixed crossfade/quality-reload races and dual-playback edge cases, eliminated the 80% preload livelock, and made audio caching respect quality changes and `ContentLength`.
* **UI, Themes & Localization**: fixed background-thread `ProfileViewModel` initialization, playlist track removal under active search filter, settings reset on language switch, custom theme override cleanup, `YandexSans` persistence, `NavItemWave` routing, and missing localization strings.

---
## [0.9.97] — 2026-12-05

### "My Wave" (Rotor)
* **Rotor Session API**: migrated "My Wave" to session-based endpoints (`rotor/session/new`, `/tracks`, `/feedback`) with `settings2=true` fallback so recommendations evolve across batches instead of looping a cached pool.
* **Accurate Telemetry (`skip` / `trackFinished` / `dislike`)**: fixed `batch-id` query handling and `from` payload for station feedback, eliminated duplicate `trackStarted` events, and wired real playback position reporting across the player bar, crossfade transitions, media keys, and tray actions.
* **Queue Deduplication & Replenishment**: switched replenishment cursor to the last track in the queue with retry on duplicate batches, added a 200-track recent-history filter alongside disliked/unavailable filtering, and prevented `Repeat All` from looping Wave queues.

### Discord Rich Presence
* **Custom Text Templates**: added editable `Details` and `State` templates in Profile settings supporting `{title}`, `{artist}`, `{album}`, and `{app}` placeholders with instant presence updates.

### UI & Fixes
* **Now Playing Cover Crossfade**: fixed race conditions during rapid track switching by cancelling stale cover loads and preventing invisible layers from being promoted.

---
## [0.9.96] — 2026-11-24

### Playback
* **New Stream URL API**: added signed requests to `resources/v2/file-info` and support for the `fileInfo` response field. Previous endpoints remain available as fallbacks.
* **Audio Quality**: stream requests respect the selected AAC, MP3, or highest-bitrate preference and use the raw transport for direct playback.

---
## [0.9.95] — 2026-11-23

### Audio
* **Volume Normalization**: added normalization using R128 metadata, targeting −14 LUFS and taking True Peak into account. The profile setting is enabled by default.
* **Equalizer Bypass**: disabling the equalizer now removes its effects from the AudioGraph chain entirely.

### UI & Controls
* **New Record Icon**: updated the application, title bar, taskbar, tray, installer, and sign-in icons. Enlarged the symbol, added ICO sizes from 16 to 256 pixels, and matched window icon sizes to the monitor DPI.
* **Search Request Handling**: editing the query cancels the old request; selecting a suggestion no longer triggers a duplicate search, and pagination cannot append tracks from an older query. The loading indicator no longer shifts the buttons.
* **Keyboard Seeking**: while the seek slider has focus, arrow keys seek by 5 seconds, PageUp/PageDown by 10 seconds, and Home/End jump to the start or end of the track.
* **Return from Album to Playlist**: fixed the contextual Back button, sidebar selection, and detail view visibility.
* **Unavailable Track Reasons**: rights restrictions and other errors now have badges and tooltips distinct from upcoming releases.

### Startup & Fixes
* **Startup After a Crash**: added handling for stale single-instance registrations and a diagnostic startup log.
* **FckCensor Reports**: corrected the track type in report payloads.

---

## [0.9.94] — 2026-11-16

### Hardware Media Keys & Playback
* **Consolidated Media Key Routing**: moved all multimedia keys (`Play`, `Pause`, `Next`, `Previous`) to `MediaPlayer.CommandManager`, eliminating race conditions and double-skips between SMTC and background hooks (thanks to [@Horizontal42](https://github.com/Horizontal42)).
* **Rewind on Previous**: pressing `Previous` after 3 seconds rewinds the current track to `00:00`; pressing within the first 3 seconds or twice navigates to the previous track.
* **AudioGraph Guard & Debounce**: protected track auto-advance from empty carrier tracks and added debounce on rapid media key presses.

### UI & Navigation Polish
* **"In Your Collection" Section on Artist Pages**: artist page now features a dedicated section showing all liked tracks from this artist in your library, with one-click queue playback, track counter, and real-time like/unlike updates (thanks to [@Horizontal42](https://github.com/Horizontal42)).
* **Quick Album Navigation on Track Title Click**: clicking the track title in Liked Tracks, Explore, and Playlists opens the album page directly. When already inside an album, clicking the title starts track playback.
* **Sidebar Navigation & Cursor Fixes**: fixed item resolution for localized navigation items in sidebar, added pointer hand cursor for navigation items, and clicking the profile icon while on profile page resets view and scrolls to top.

---


## [0.9.93] — 2026-11-13

### Security Hardening & Update Verification
* **Windows DPAPI OAuth Token Encryption**: user session tokens are now encrypted using Windows Data Protection API (ProtectedData) bound to the current OS user, preventing cleartext token theft (thanks to [@psyattack](https://github.com/psyattack) in [#1](https://github.com/pixiemays/WinYandex/pull/1)).
* **Seamless Session Migration**: existing plaintext session files are automatically converted to DPAPI-encrypted payloads on first launch with zero re-login required.
* **Prevented Plaintext Leaks in .env**: eliminated writing active tokens into workspace environment files and added cleanup logic during authentication and logout.
* **Update Integrity & Authenticode Check**: the built-in updater now verifies SHA-256 checksums and validates Authenticode digital signatures via WinVerifyTrust before executing downloaded installer payloads.
* **Release SHA256SUMS.txt Generation**: GitHub Actions release pipeline now automatically generates and publishes SHA-256 checksums alongside every release build.

---

## [0.9.92] — 2026-11-12

### "My Wave" — Authentic Stations & Filters Fix
* **True Instrumental Mode**: "Without words" filter now connects directly to Yandex's native instrumental station with strict filtering of tracks containing lyrics.
* **Working Stream Tuning**: mood filters (Energetic, Calm, Cheerful, Melancholic), character filters (Favorites, Discover, Popular), and activity (Work & Focus) now reliably switch streams on the recommendation server.
* **Language & Genre Stations**: authentic support for Russian and International language streams, plus instant tuning for Rock, Electronic, Hip-Hop, and Indie.
* **Wave Page Grid Polish**: redesigned station cards layout with dynamic responsive rendering and error-free preset launch.

---

## [0.9.91] — 2026-11-12

### Now Playing
* **Smoother Track Transitions**: optimized artwork caching and GPU memory usage during long listening sessions, eliminating stutter.
* **Instant Lyrics Loading**: synchronized lyrics now load seamlessly without freezing the interface.
* **Polished Animations**: lyrics view resets cleanly to the top on track changes without layout jumps or animation conflicts.

### Media Controls & Hotkeys
* **Media Keys & Fn+F7 Fix**: pressing the play/pause hotkey after pausing now reliably resumes playback.
* **Consistent Response**: improved responsiveness of multimedia keys across system media controls and background states.

### My Wave
* **Better Track Variety**: resolved an issue causing frequent song repetitions when auto-replenishing the queue.
* **Accurate Recommendations**: completed plays are now properly reported to refine personal recommendations.
* **Wave Filters & Tuning**: integrated native stream tuning options (Mood, Activity, Character).

### Themes
* **Theme Submission**: one-click submission of custom themes directly to the community showcase.

---

## [0.9.9] — 2026-11-10

### Explore Page & My Wave Integration
* **Hero My Wave Section on Home**: integrated My Wave directly into the top of the "Explore" (Home) page with one-click play/pause, live "ON AIR" equalizer status badge, dynamic current track info, and feedback controls.
* **Mood & Genre Stations Carousel**: added a horizontal quick-switch preset carousel («My Wave», «Energetic», «Calm», «Focus», «Rock», «Electronic», «Hip-Hop», «Indie») with active station highlighting.
* **Streamlined Sidebar Navigation**: removed the standalone "My Wave" tab from the left sidebar for a cleaner navigation experience; added a dedicated modular toggle in Settings to control Home page display.
* **Polished Fluent Appearance**: hidden native horizontal scrollbar artifacts beneath the preset pills while keeping smooth touchpad and wheel panning.

### Custom Themes System & Hot-Reload
* **Custom Theme Packages (.wytheme & .json)**: introduced full support for community and user-made themes stored in `%AppData%\WinYandex\Themes\`. Themes can customize all surface, card, accent, and backdrop material colors.
* **Custom Background Wallpapers with Dynamic Dimming**: themes can bundle a background image (`backgroundImage`) with configurable tint overlay (`backgroundOpacity`) ensuring optimal contrast and readability.
* **Instant Live Hot-Reload**: saving edits to a theme file (Ctrl+S in Notepad or VS Code) updates the application UI instantaneously on the GPU without restarting.
* **Window Drag-and-Drop Installation**: dragging `.wytheme`, `.zip`, or `.json` files directly onto the WinYandex window automatically extracts and applies the theme with a confirmation toast.
* **One-Click URL Protocol & File Associations**: registered `winyandex://theme/install?url=...` protocol and `.wytheme` file extension in Windows for friction-free one-click installation from browsers or chat links.
* **Community Themes Showcase Gallery**: added an in-app community themes showcase in Settings backed by the dedicated [winyandex-themes](https://github.com/pixiemays/winyandex-themes) repository with a collapsible accordion and one-click install.
* **Full-Window Theme Lightbox Viewer**: clicking theme previews opens an immersive full-window modal viewer with darkened backdrop (closable via click or Esc).
* **Community Themes Card Polish**: prevented theme description truncation and added direct links to the community themes repository.
* **One-Click Import & Export**: quick actions in Settings allow exporting active themes into shareable `.wytheme` packages or opening the local themes folder.

### Privacy & Visual Refinements
* **Sidebar Profile Privacy**: replaced the user's personal display name in the navigation footer with a neutral "Profile" category title, ensuring personal identity isn't exposed during live streams or screenshots.
* **Seamless Custom Theme Backdrops**: eliminated the default darker content border and corner seams in `NavigationView`, delivering a cohesive background appearance across the entire window.
* **Backdrop Localization Polish**: refined system backdrop material labels in Russian localization (Mica, Mica Alt, Acrylic).

---

## [0.9.80] — 2026-11-09

### Manual Karaoke Lyrics Timing & Sync
* **Individual Lyrics Timing Adjustment**: added a dedicated "Timing" button in the Now Playing drawer for precision alignment between synced lyrics and audio.
* **Offset Range from -60s to +60s**: quick slider controls and step buttons (±0.5s, ±5s, Reset) easily correct timing for songs with non-standard spoken intros or audio desync.
* **Per-Track Persistent Storage**: configured offsets automatically save to local storage per track and apply immediately on future playback.
* **Dynamic Status Badge**: active timing offsets are reflected right on the badge (e.g. "Timing (+2.5 s)").

### Pinned Items Reordering (Drag & Drop)
* **Drag-and-Drop Sidebar Reordering**: pinned albums and playlists in the left navigation sidebar can now be freely rearranged via intuitive mouse drag-and-drop.
* **Persistent Custom Ordering**: user-defined order of pinned playlists and albums persists reliably across app restarts.

### Fluid Animations & Transitions
* **Choreographed Cascade Animations**: artwork, metadata, and track listings now open together with smooth, unified entrance animations.
* **Instant Responsive Navigation**: enhanced navigation responsiveness between sidebar sections, albums, and playlists.

### Now Playing Drawer Refinements
* **Fluid Badge Row Layout**: tags and quality badges (bitrate, synced lyrics, timing offset, mods) now flow naturally without artificial boundary constraints while preserving control alignment.
* **Refined Glass Title Bar**: now playing header visual background gracefully extends beneath Windows caption controls without blocking interaction.

### Game Overlay & System Polish
* **Hardware-Accelerated Overlay Animations**: game overlay card transitions migrated to native WinUI Storyboards, cutting idle GPU and CPU usage.
* **Resource & Memory Optimization**: album art decoding constrained to exact display dimensions and background visualization timers tuned.
* **Non-Blocking Tray Notifications**: system tray notifications prioritize fast native shell balloons, preventing UI thread pauses during track changes.

---

## [0.9.72.1] — 2026-11-03

### Process Lifecycle & Taskbar Launch
* **Fixed Taskbar Activation & Zombie Process Hang**: resolved an issue where clicking the pinned taskbar shortcut failed to launch or open the app while leaving an unresponsive process in Task Manager.
* **Zombie Process Detection & Auto-Recovery**: added automatic detection and termination of unresponsive or orphaned background instances during startup, ensuring fresh launches always succeed.
* **Guaranteed Clean Process Exit**: fixed window closing logic in unpackaged WinUI 3 mode to cleanly dispose background services (OBS Overlay, Discord RPC, Game HUD, Audio streams) and explicitly terminate the process instead of lingering indefinitely.
* **Reliable Window Foregrounding**: implemented thread-input attachment (AttachThreadInput / BringWindowToTop) to bypass Windows OS foreground restrictions when restoring from tray or taskbar shortcuts.

### UI & Alignment
* **Search Input Vertical Centering**: fixed vertical alignment of search and filter inputs across the app (Liked Tracks capsule, Explore and Playlists in-page filters, and main Search page), eliminating upward text offset caused by WinUI 3 template minimum height constraints.

---
## [0.9.72] — 2026-11-03

### Explore & Playlist View
* **Modern Playlist Detail Redesign**: redesigned the playlist and album view in Explore with unified natural scrolling (`ListView.Header`), placing artwork, description, and action controls in a seamless scrollable layout.
* **Refined Action Controls**: modern rounded action buttons for Play All, Shuffle, Like (Favorite), and Pin.
* **In-Playlist Search Filter**: quickly search and filter tracks within any opened playlist or album by track title, artist, or album name.
* **Clean Creator Branding**: normalized creator titles (replacing technical usernames like `yamusic-daily` with clean "Яндекс Музыка" / "Yandex Music").
* **Aligned Column Headers**: added visual column header strip (`TITLE`, `ALBUM`, duration) precisely aligned with track rows.

### Performance & Responsiveness
* **Volume Slider Smoothing**: eliminated lag and stuttering when rapidly dragging the volume slider by debouncing playback state serialization (1000ms) and breaking the slider event echo loop.
* **Rapid Track Skipping Optimization**: separated playback state updates from full library metadata scans, preventing thousands of redundant service queries and UI locks when quickly skipping tracks.
* **Smooth Now Playing Drawer Exit**: eliminated DWM compositor frame stutter during drawer collapse by keeping title bar reconfiguration stable until the animation finishes; fixed 1-frame opacity snap.
* **Instant Page Navigation & Memory Leak Prevention**: enabled page caching across all primary pages (`ExplorePage`, `PlaylistsPage`, `SearchPage`, `WavePage`, `ProfilePage`), eliminating repeated XAML visual tree reconstructions and memory retention.
* **CPU & Idle Optimizations**: optimized synchronized lyrics tracking (skipping redundant line passes) and suspended background JSON serialization in OBS Overlay when no clients are connected.

---

## [0.9.71.1] — 2026-11-03

### Performance & Window Management
* **Eliminated Window Drag Lag ("Jelly" Effect)**: resolved window movement latency and sluggishness by removing premature activation of the background Game Overlay window and removing full-screen transparent rasterization passes over Mica backdrops.
* **Instant Update Navigation**: clicking the update notification banner now immediately displays the new version details, changelog, and download button in Settings without requiring a manual update check.
* **Streamlined TitleBar Transitions**: removed redundant title bar registrations during Now Playing drawer transitions.

---

## [0.9.71] — 2026-11-02

### AI Music Filtering (Slopless Integration)
* **AI Track Detection**: built-in integration with [Slopless](https://github.com/tslyf/slopless-pulsesync) to identify AI-generated music.
* **Automated Actions**: option to automatically skip or dislike generated tracks during playback in My Wave and playlists.
* **Configurable Sensitivity**: choose between track-level and artist-level detection criteria, with an adjustable probability threshold.
* **Visual Badges**: neat probability badges displayed next to generated track titles across the player, Now Playing drawer, and track lists.
* **Optimized Caching**: fast local caching of detection results to prevent redundant network requests.
* **Attribution**: featured link to the original project [tslyf / slopless-pulsesync](https://github.com/tslyf/slopless-pulsesync) in settings.

### Lyrics
* **Mismatched Lyrics Fix**: resolved an issue where lyrics from unrelated songs could appear on instrumental pieces or tracks with short titles.
* **Instrumental Protection**: tracks without lyrics no longer display false or mismatched text.
* **Stricter Matching**: improved verification of titles, artists, and durations when searching for lyrics.

### Search History
* **Reliable History Saving**: search queries are now saved automatically when selecting a result or pausing typing, not just when pressing Enter.
* **Recent Search Suggestions**: clicking the search bar displays your recent queries for quick access.
* **Individual Item Removal**: added the ability to remove specific queries from search history.

### Window Management
* **Window Dragging in Now Playing**: the window can now be smoothly moved by dragging the top bar inside the Now Playing view.
* **Double-Click to Maximize**: double-clicking empty areas of the Now Playing header maximizes or restores the window.

---

## [0.9.7] — 2026-11-01

### Theming System & Visual Customization
* **New Color Themes**:
  * **OLED Black** — deep absolute black background (#000000) for maximum contrast and battery saving on OLED displays.
  * **Midnight Blue** — elegant deep blue night tone.
  * **Sepia Warm** — soft, warm palette for comfortable late-night listening sessions.
  * **Classic Dark & Light** — familiar dark and light Fluent themes.
* **Curated Nordic Accent Palette**:
  * Distinctive Nordic-inspired accents (Nordic Ice, Berry, Emerald, Mint, Gold, Purple, Coral).
  * **Custom HEX Color Picker**: enter any hex color code (#RRGGBB) to personalize your accent tone.
* **Interface Fonts**: choose between Inter, Segoe UI, and Yandex Sans.
* **Window Backdrops**: toggle seamlessly between Mica, Mica Alt, Acrylic, and Solid backgrounds.

### Categorized Settings (Profile & Preferences)
* **Segmented Navigation Bar**: settings are now neatly organized into dedicated categories (Profile, Audio, Appearance & Modules, Integrations, System, Storage, About, and All).
* **Smooth Category Animations**: tactile slide and fade-in transitions when navigating between settings categories.
* **Scroll & Layout Fixes**: resolved dead-zone strips and bottom padding clipping in settings scroll viewers.

### Modular Interface Customization
* **Sidebar Customization**: independently toggle visibility for Search, My Wave, Liked Tracks, and Playlists & Albums in the sidebar.
* **Player Bar Controls**: customize lower player items, including Lyrics, Equalizer, HQ quality badge, and compact volume slider.
* **Home Page Sections**: independently show or hide Home sections ("Curated for You", "New Releases", "Editorial Playlists", and "Chart").

### Smooth Navigation Transitions
* **Fluid Page Transitions**: integrated `EntranceNavigationTransitionInfo` across the entire application shell, providing fluid entrance animations when switching pages, browsing artists, and opening albums.

### Track Row Redesign
* **Dynamic Active Track Glow**: translucent accent tint (12.5% opacity) highlighting the currently playing track, dynamically adapting to your active accent color.
* **Fluent 2 Hover Effects**: translucent hover and selection overlays replacing flat gray boxes.
* **Refined 6px Thumbnails**: track artwork thumbnails and playing equalizer overlays now feature consistent modern 6px rounded corners across all pages.

### Liked Tracks & Playlists Polish
* **Modern Header Action Pills**: replaced clunky rectangular buttons with sleek Fluent 2 pills ("Play All", "Shuffle") with tactile cursors. Removed redundant refresh button.
* **Redesigned Search Capsule**: transformed the search input into a dedicated capsule featuring a left-aligned search icon, concise "Filter tracks..." placeholder, quick-clear `✕` button, and no underline artifact.
* **Seamless Viewport & Spacing**: removed the bottom dead-band gap so track lists scroll flush against the player bar, and balanced top padding (32px) matching Explore and Search pages.

### Game Overlay & Spotify Import
* **Game Overlay**: foundation service for in-game track notifications and overlay display.
* **Spotify Import**: service for migrating and matching Spotify playlists and tracks into Yandex Music.

---

## [0.9.61] — 2026-11-01

### Seamless Playback with VPN & System Proxy
* **No more VPN interruptions**: if you use a VPN or system proxy (Clash, v2rayN, Outline, etc.) for Discord or browsing, WinYandex now automatically routes Yandex requests directly. This eliminates geographic playback errors and access issues (403 Forbidden).
* **Smart automatic fallback**: if your local ISP blocks Yandex services directly, the app automatically switches to routing through your active proxy.
* **Queue skip protection**: if tracks are unavailable in the connected region, the player no longer silently skips through the entire playlist — it halts cleanly and informs you with a helpful toast notification.
* **Full-speed downloads**: saving tracks to disk now also bypasses the proxy to download at your connection's maximum bandwidth.
* **Customizable in settings**: an "Auto Bypass Proxy for Yandex" toggle has been added to the profile settings (enabled by default).

---

## [0.9.60] — 2026-11-01

### Now Playing Widget (OBS Studio)
* **Music on your screen**: you can now display the currently playing track in OBS Studio or Streamlabs using a standard Browser Source with a transparent background.
* **Three visual themes**:
  * **Glassmorphism Card (Glass)** — sleek translucent card with smooth background blur, dynamic artwork glow, live equalizer, and playback timeline.
  * **Vinyl Record (Vinyl)** — retro vinyl turntable deck featuring a record that slides out from the album sleeve and smoothly spins during playback, pausing neatly when you pause.
  * **Compact Pill (Pill)** — ultra-minimalistic pill overlay, perfectly sized to sit right under a webcam.
* **Smooth animations**: track transitions happen smoothly and cinematically without harsh jumps.
* **Interactive preview page**: visit `http://localhost:21337/` in any browser to test themes against different backgrounds (checkerboard, dark, green screen chroma key), toggle auto-hide on pause, and copy the ready-to-use link into OBS in one click.
* **Profile settings toggle**: easily enable/disable the widget or adjust its port directly from the in-app profile settings.

### Seamless My Wave on Album Completion
* **Music never stops**: when the last track of an album finishes playing, the player no longer fades into silence — it automatically transitions into a personalized My Wave stream matching the album's vibe.

---

## [0.9.52] — 2026-10-31

### Audio Equalizer Fixes & Frequency Editing
* **Fixed Frequency Sliders**: resolved a feedback loop where adjusting any equalizer frequency band caused `ProfileViewModel` to immediately reapply the dummy "Custom" preset, instantly snapping all sliders back to 0 dB.
* **Smart Custom Preset Preservation**: user-configured band gains are now persistently saved in `_customGains` and in `%LocalAppData%/YMusic/equalizer_settings.json`. Switching back to "Custom" from built-in presets (Rock, Pop, etc.) accurately restores the user's custom EQ curve instead of resetting gains.
* **Seamless EQ Auto-Activation**: adjusting any frequency band when the equalizer is toggled off now automatically activates the equalizer, immediately routing processed audio through the AudioGraph filter nodes.
* **Batch Update Event Suppression**: added `_isUpdatingBands` guard during preset application and settings loading to eliminate redundant event storms and prevent intermediate inconsistent states.
* **UI Polish**: formatted 0 dB labels cleanly as `"0 dB"`, tuned vertical sliders with `SmallChange="0.5"` / `LargeChange="2"`, and disabled overlay thumb tooltips to keep band labels clear and legible.

---

## [0.9.51] — 2026-10-29

### Instant Track Switching & Playback Optimization
* **Proactive Queue Preloader**: automatically resolves and background-caches upcoming tracks to the local audio disk cache (`%LocalAppData%/YMusic/Cache`) shortly after playback begins. When selecting the next track or skipping forward, playback starts instantaneously from the local SSD/disk (~10–15 ms) without waiting for network roundtrips.
* **In-Memory Stream Caching**: added a thread-safe cache (`_streamInfoCache`) in `YandexMusicService` with connection pooling (`SocketsHttpHandler`) and HTTP/2 support to eliminate redundant network roundtrips for track URLs.
* **Smart Queue Preservation**: clicking tracks within the active playlist or liked songs no longer clears and reshuffles the queue unnecessarily.
* **Immediate Audio Feedback**: when switching to cold tracks, the previous audio and playback timers stop immediately with generation-based cancellation to eliminate race conditions.

### System & Process Name Fix
* Configured assembly and application metadata (`AssemblyName`, `Product`, `AssemblyTitle`, `Description`, `Company`) so the app is correctly identified as **WinYandex** (`WinYandex.exe`) in Windows Task Manager, Process List, and system volume mixer.
* Updated installer, manifests, and documentation references.

---

## [0.9.5] — 2026-10-28

### Pre-Save Albums (Upcoming Releases)
* Added full support for upcoming and unreleased albums across the entire application.
* **Pre-save album page**: dedicated view featuring cover art, artist credits, release date countdown, and one-click pre-save action.
* **Liked Albums integration**: user pre-saved albums appear directly at the top of "Liked Albums" with high priority placement, clear `PRE-SAVE` status badge, and instant state toggle.
* **Search integration**: upcoming and pre-saved albums can now be found directly via Search, including in the Albums section and as the Best Result.
* **Fluent Design styling**: translucent acrylic violet styling with subtle borders and badges (`#2A8B5CF6` / `#C4B5FD`) designed to blend seamlessly into the UI.

### Instant Live Search in Navigation Bar
* **Search on first keystroke**: typing even a single character in the sidebar search box immediately triggers a search without requiring Enter.
* **Seamless navigation & persistent focus**: automatically routes to the Search page without losing keyboard focus or interrupting typing.
* **Bidirectional synchronization**: search queries stay perfectly synced in real time between the sidebar and the Search page input.
* **Fast response**: reduced search debounce to 240ms with immediate cancellation of stale queries for snappy results.

### Playback & Visual Transitions
* Replaced abrupt strobe track switching in Now Playing drawer with a smooth crossfade and subtle zoom transition.
* Added IDE F5 debugging configuration in `.vscode` (`tasks.json` and `launch.json`).

---

## [0.9.4] — 2026-10-24

### Track Context Menu
* Added a comprehensive track context menu accessible via right-click and "···" button across all views (Playlists, Liked Tracks, Search, Artist Page, Explore, Player Bar, and Now Playing drawer).
* **"My Wave by track"**: launch a personalized My Wave stream tuned to any selected track. If the track is currently playing, playback continues smoothly without interruption while the upcoming queue seamlessly updates to the wave stream.
* **Queue management**: added "Play next" (insert immediately after the current track) and "Add to end of queue".
* **"Don't like" (Dislike)**: added full dislike support synchronized with Yandex Music cloud. Disliked tracks are visually dimmed (semi-transparent) across all lists, and disliking the currently playing track skips it automatically.
* **"Add to playlist"**: dynamic submenu listing all user playlists with instant track addition via API.
* **"Share"**: instant copying of web track links to clipboard.
* **"Download to file"**: direct download of audio tracks to the user's `Downloads` folder with clean tagging (`Artist - Title.m4a` / `mp3`).
* **"Track details"**: modal dialog displaying comprehensive metadata (title, artists, album, year, duration, bitrate, codec, and track ID).
* **FckCensor integration**: quick options to replace censored tracks with local files, remove existing replacements, or report censorship directly from any list.

### UI & Notifications
* Added a global floating toast notification pill at the bottom of the window to confirm user actions (track added to playlist, link copied, file downloaded, added to queue, etc.).
* Visual dimming for disliked tracks across all track lists.
* Complete localization (English and Russian) for all new context menu items, toasts, and dialogs.

---

## [0.9.3] — 2026-10-24

### UI & Update System
* Improved visual styling of the Update Available card in settings: eliminated low-contrast white text on accent background, redesigned as a clean Fluent Card with accent border and dynamic system theme brushes.
* Added smooth scrolling (`ScrollViewer`) for the entire changelog list directly within the update card.
* Fixed update navigation from the main player notification banner: clicking the update button now smoothly scrolls down to the update section in settings.
* Seamless changelog integration: GitHub releases and the in-app update service now publish formatted release notes directly from `CHANGELOG.md` instead of a generic compare link.
* Added automatic cleanup of downloaded update installer files after installation and on app startup to reclaim disk space.

---

## [0.9.2] — 2026-10-24

### System Tray & App Lifecycle (Single Instance)
* Fixed re-opening the application when "hide to tray on close" is enabled: clicking desktop shortcuts or pinned taskbar icons now restores and activates the existing tray instance instead of launching a duplicate process.
* Implemented cross-process activation redirection (Windows AppLifecycle Single Instance) with proper window foreground handoff (`AllowSetForegroundWindow` / `SwitchToThisWindow`).

### Audio Cache & Storage
* Added ability to select custom directories and any drive (e.g. D:, E:) for audio cache storage, removing the restriction to drive C:.
* Added custom directory picker button with native Windows Explorer dialog.
* Added safe automated migration of previously cached tracks to the new location (with user confirmation).
* Added quick reset button to restore the default cache path on the system drive.
* Dynamic cache size calculation now accurately accounts for storage across all connected drives.

---

## [0.9.1] — 2026-10-24

### UI & Animations
* Added smooth entry and exit animations for full-screen Now Playing mode (slide up, fade, and subtle album art scale).
* Eliminated layout shifts and content jumping in the main panel when toggling Now Playing mode.
* Added smooth opening and closing animations for albums and playlists.
* Added crossfade transition when switching between albums.
* Fixed track table flickering during data loading.
* Replaced playback icon near "My Vibe" header with a neutral audio wave icon.
* Increased navigation sidebar width to 250 px to prevent text clipping.
* Added ability to like and unlike (add/remove from favorites) albums and playlists in headers and context menus.
* Added artist picker context menu when clicking tracks with multiple artists (in player bar, Now Playing, and track lists).
* Hid back button when navigating to pinned albums or playlists directly from the sidebar.
* Prevented re-triggering animation and reloading when clicking already opened albums or playlists.
* Fixed back navigation from albums: now returns directly to the originating page (including artist page) without intermediate playlist library display.
* Fixed quality badges and text clipping in Now Playing mode.
* Fixed clipping of Mute, equalizer, and lyrics buttons in the player bar.

### Audio Controls
* Increased volume slider width and added smooth mouse wheel adjustment.
* Added manual volume percentage input by clicking the numeric value.
* Refined speaker icon state for low volume levels.

### Performance
* Added in-memory caching for albums and playlists, eliminating redundant network calls.

### FckCensor v2
* Support for `list_v2.json` database.
* Restored blocked tracks in albums (AlbumSpoof).
* Re-uploaded track injection into artist pages (ArtistInsertion).
* Priority for synchronized LRCLIB lyrics on replaced tracks.
* Automatic inheritance of album art for recovered tracks.
* Dynamic audio stream duration detection and seek bar unlocking for blocked tracks.
* Added attribution links to original FckCensor repository in settings and context menus.

### Authentication & Session
* Added external system browser authentication with clipboard token capture.
* Added SSL security indicator badge to embedded login window and improved text wrapping.
* Clean playback stop, player collapse, and pinned items concealment on account logout.

---

## [0.9.0] — 2026-10-23

### Release
* Native Yandex Music desktop client built with WinUI 3 and .NET 8.
* "My Vibe" personalized stream support with dynamic moods and filters.
* Playback for tracks, playlists, albums, and artist discographies.
* Built-in 10-band equalizer with audio presets.
* Real-time synchronized lyrics display.
* Local disk LRU cache with gapless track preloading.
* Integrated FckCensor module for censored track replacement.
* Full integration with Windows SMTC, system tray, and Discord Rich Presence.
* Light and dark themes with Mica material effects.
* Global hotkeys and media key control.
