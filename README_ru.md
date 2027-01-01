<p align="center">
  <img src="assets/logo.png" alt="WinYandex" width="120" height="120" />
</p>

<h1 align="center">WinYandex</h1>

<p align="center">
  <strong>Современный нативный клиент Яндекс Музыки для Windows 10/11</strong>
</p>

<p align="center">
  <a href="README.md">English</a> • <strong>Русский</strong>
</p>

<p align="center">
  <a href="https://github.com/pixiemays/WinYandex"><img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D4?logo=windows" alt="Platform" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet" alt=".NET 8" /></a>
  <a href="https://github.com/microsoft/WindowsAppSDK"><img src="https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D4" alt="WinUI 3" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue.svg" alt="License" /></a>
</p>

<p align="center">
  <img src="images/banner.png" alt="WinYandex Banner" width="900" />
</p>

---

**WinYandex** — быстрый и легковесный десктопный плеер для Яндекс Музыки, разработанный с нуля на нативном стеке Windows (WinUI 3 + Windows App SDK + C# .NET 8) взамен веб-оболочки Electron.

<p align="center">
  <img src="images/now_playing.jpg" alt="Режим «Сейчас играет» с синхронизированными текстами" width="850" />
</p>

<p align="center">
  <img src="images/wave.jpg" alt="Моя волна и фильтры настроения" width="850" />
</p>

<p align="center">
  <img src="images/playlist.jpg" alt="Просмотр плейлистов с отметками кэша и FCK" width="850" />
</p>

<p align="center">
  <img src="images/album.jpg" alt="Просмотр альбомов и организация закреплений" width="850" />
</p>

---

## Возможности

| Раздел | Ключевые функции |
| :--- | :--- |
| **Звук** | Lossless **FLAC** (`encraw` AES-128-CTR) и **LQ**, gapless-предзагрузка, кроссфейд, **EBU R128** (−14 LUFS), 10-полосный EQ (свои пресеты + bit-perfect байпас), выбор устройства вывода, скорость (`0.5×–2.0×`), таймер сна, локальный **LRU-кэш** (`0 мс`) |
| **Интерфейс и темы** | Нативный **WinUI 3** (Mica/Acrylic), Dark / OLED / Midnight / Sepia / Light + кастомные `.json` / `.wytheme` с hot-reload и обоями, шрифты **Inter / Yandex Sans / Segoe UI**, переключение RU/EN без перезапуска |
| **Плеер и тексты** | Панель **«Сейчас играет»**, синхронизированные тексты с подстройкой тайминга (±0.5 с), подписи исполнителей/секций **Genius**, размер шрифта, очередь (drag-and-drop) и история прослушиваний |
| **Яндекс и утилиты** | **Моя волна** (Rotor Session API + фильтры настроения/характера/жанров), **FckCensor** (`list_v2.json` + редактор подмен), фильтр ИИ-треков **Slopless**, импорт из **Spotify**, сортировка треков и история переходов (`XButton1`/`XButton2`) |
| **Интеграции** | Виджет для **OBS** (`localhost:21337/widget`), **игровой оверлей**, **Discord RPC** (шаблоны текста), **SMTC** и медиаклавиши, кнопки на панели задач, системный трей и Toast-уведомления |

---

## Отличия форка от оригинала (`pixiemays/WinYandex`)

Этот форк основан на `upstream/main` (`v1.1.1`) и включает следующие доработки и исправления:

- **Все треки артиста** — на главной странице артиста остаются топ-10 популярных треков, а кнопка **«Все треки (N)»** открывает отдельную страницу с автоматической параллельной загрузкой всех треков (до 4 потоков, лимит 5 000).
- **Полные даты выхода альбомов** — отображение полной даты релиза (если она есть в API) на страницах альбомов в разделах «Обзор» и «Коллекция» (`Album.DisplayReleaseDateOrYear`).
- **Настраиваемая громкость EBU R128** — параметр `LoudnessTargetLufs` (`-24..-6`, по умолчанию `-14.0`) в настройках звука.
- **Локальная статистика прослушиваний** — подсчёт времени и количества прослушанных треков на этом устройстве (`PlaybackStatisticsService`, график по дням и кнопка сброса в профиле, RU/EN).
- **Прогресс и перемотка в Windows SMTC** — отправка таймлайна (~1 Гц, а также сразу при play/pause/seek/смене трека) и обработка `PlaybackPositionChangeRequested`.
- **Ускорение загрузки медиатеки и артистов** — параллельный `GetTracksAsync` (до 4 батчей по 100 треков с изоляцией ошибок), неблокирующий параллельный старт `EnsureLiked*`, ранний запуск «В вашей коллекции» и строгий матч по `artistId`.
- **UX и диалоги** — единый диалог «Информация о треке» из плеера и списков (`TrackMenuHelper.ShowTrackDetailsDialogAsync`), автовыделение текста в поле поиска при фокусе, точное определение EP (`\bep\b`) и санитизация имён скачиваемых файлов.
- **Безопасность и стабильность** — защита от Zip Slip и path traversal в кастомных темах, обязательная повторная проверка SHA-256 перед запуском установщика, проверка `Host` и лимит SSE до отправки заголовков в OBS-виджете, обнуление буфера `pBlob` перед освобождением, строгая проверка `HTTPS` + `genius.com`, синхронизация кроссфейда и исправления жизненного цикла во Views, ViewModels и сервисах.

---

## Установка и запуск

### 1. Установщик Setup (Рекомендуется)
Скачайте актуальный установщик `WinYandex-v*-Setup-x64.exe` из раздела [Releases](https://github.com/pixiemays/WinYandex/releases/latest). Установщик настроит ярлыки в меню «Пуск» и на рабочем столе.

### 2. Портативная версия (ZIP)
Скачайте архив `WinYandex-win-x64-portable.zip` из раздела [Releases](https://github.com/pixiemays/WinYandex/releases/latest), распакуйте в любую папку и запустите `WinYandex.exe`. Приложение полностью автономно и не требует установки сторонних библиотек.

---

## Сборка из исходников

### Требования
* Windows 10 (1809+) или Windows 11
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* Visual Studio 2022 (с компонентами разработки под Windows) или VS Code с C# Dev Kit

### Сборка и запуск:
```powershell
# Клонирование репозитория
git clone https://github.com/pixiemays/WinYandex.git
cd WinYandex

# Запуск в режиме разработки
dotnet run --project src/YMusic.WinUI/YMusic.WinUI.csproj
```

### Упаковка релиза и дистрибутивов:
```powershell
powershell -ExecutionPolicy Bypass -File scripts/package_release.ps1
```
*Файлы дистрибутива сохраняются в каталог `dist/`.*

---

## Архитектура и стек

* **Интерфейс:** Windows App SDK (WinUI 3) + .NET 8
* **Архитектура:** MVVM (CommunityToolkit.Mvvm) + Dependency Injection (Microsoft.Extensions.DependencyInjection)
* **Аудио:** Windows.Media.Audio.AudioGraph + Windows.Media.Playback.MediaPlayer
* **Шрифты:** Inter Variable & Yandex Sans Text
* **Безопасность:** Windows DPAPI (`System.Security.Cryptography.ProtectedData`) и проверка SHA-256 / Authenticode при обновлении
* **Интеграции:** DiscordRichPresence, Windows.Media.SystemMediaTransportControls, Windows.UI.Notifications и Win32 Shell_NotifyIconW

---

## Отказ от ответственности (Disclaimer)

* WinYandex является неофициальным клиентом с открытым исходным кодом.
* Товарные знаки «Яндекс», «Яндекс Музыка» и связанные с ними сервисы принадлежат ООО «Яндекс».
* Проект не аффилирован с компанией Яндекс.
* Для доступа к личной медиатеке и прослушивания треков в высоком качестве требуется активная подписка Яндекс Плюс.

---

## Благодарности / Credits

Особая благодарность контрибьюторам, помогающим развивать WinYandex и повышать его безопасность:
* [@psyattack](https://github.com/psyattack) — аудит безопасности, шифрование OAuth-токенов через Windows DPAPI и проверка контрольных сумм SHA-256 при обновлении ([#1](https://github.com/pixiemays/WinYandex/pull/1)).
* [@Horizontal42](https://github.com/Horizontal42) — централизация обработки медиаклавиш, секция «В вашей коллекции» и экран «Все треки» у артистов, переход в альбом по клику на название трека, навигация сайдбара, прогресс и перемотка в SMTC, полная дата релиза и единый диалог сведений о треке, параллельная загрузка батчей треков, настраиваемая целевая громкость (LUFS), усиление безопасности и фиксы стабильности аудио/кэша/UI ([#2](https://github.com/pixiemays/WinYandex/pull/2), [#3](https://github.com/pixiemays/WinYandex/pull/3), [#4](https://github.com/pixiemays/WinYandex/pull/4), [#5](https://github.com/pixiemays/WinYandex/pull/5), [#6](https://github.com/pixiemays/WinYandex/pull/6), [#7](https://github.com/pixiemays/WinYandex/pull/7), [#8](https://github.com/pixiemays/WinYandex/pull/8), [#9](https://github.com/pixiemays/WinYandex/pull/9), [#10](https://github.com/pixiemays/WinYandex/pull/10), [#11](https://github.com/pixiemays/WinYandex/pull/11), [#13](https://github.com/pixiemays/WinYandex/pull/13), [#14](https://github.com/pixiemays/WinYandex/pull/14), [#15](https://github.com/pixiemays/WinYandex/pull/15)).
* [@K3MOR1](https://github.com/K3MOR1) — защита и верификация переноса кэша, изоляция сессий аккаунта и откат при сбое дизлайка, ограничение истории Волны и фиксы shuffle/Slopless, проверка ревизий плейлистов и безопасный импорт Spotify, история поиска по аккаунтам, точность статусов/пропуска обновлений и офлайн-тесты ([#16](https://github.com/pixiemays/WinYandex/pull/16), [#17](https://github.com/pixiemays/WinYandex/pull/17), [#18](https://github.com/pixiemays/WinYandex/pull/18), [#19](https://github.com/pixiemays/WinYandex/pull/19), [#20](https://github.com/pixiemays/WinYandex/pull/20), [#21](https://github.com/pixiemays/WinYandex/pull/21), [#22](https://github.com/pixiemays/WinYandex/pull/22)).

---

## Лицензия

Распространяется под свободной копилефт-лицензией [GNU General Public License v3.0](LICENSE). Все модификации и производные работы обязаны оставаться открытыми под той же лицензией. Проект защищён от закрытия исходного кода и проприетарной перепродажи.
