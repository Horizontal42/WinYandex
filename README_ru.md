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

* **Fluent Design и кастомные темы** — интерфейс в стиле Windows 11 с эффектами Mica/Acrylic, встроенными темами (Dark, OLED, Midnight, Sepia, Light) и пользовательскими темами `.json` / `.wytheme` с hot-reload и фоновыми обоями.
* **Чёткая типографика** — экранный шрифт Inter по умолчанию с возможностью выбора фирменного Yandex Sans или системного Segoe UI Variable в настройках.
* **Lossless (FLAC), HQ и экономия трафика (LQ)** — потоковый FLAC (включая расшифровку `encraw` AES-128-CTR с автоматическим fallback на HQ), высокое качество AAC/MP3 и режим `LQ` для слабого соединения.
* **Дисковый аудио-кэш (LRU)** — сохранение прослушанных треков в локальный кэш (`%LocalAppData%/YMusic/Cache`) для мгновенного повторного воспроизведения (0 мс) без расхода трафика.
* **Бесшовное воспроизведение (Gapless) и звук** — предзагрузка следующего трека на 80% прогресса, кроссфейд, нормализация громкости EBU R128 (−14 LUFS с True Peak лимитером), скорость воспроизведения (`0.5×–2.0×`), таймер сна и выбор устройства вывода звука.
* **Очередь воспроизведения и история** — управление очередью «Далее» (drag-and-drop перестановка, удаление, очистка) и журнал недавно прослушанных треков в панели плеера и «Сейчас играет».
* **Синхронизированные тексты и аннотации Genius** — выдвижная панель воспроизведения с караоке в реальном времени, подписями исполнителей/секций из Genius, настройкой размера шрифта, копированием текста и сдвигом тайминга (±0.5 с, сохраняется для каждого трека).
* **Игровой оверлей** — компактное всплывающее окно прямо поверх полноэкранных игр и приложений без необходимости сворачиваться по Alt+Tab.
* **Виджет для OBS** — встроенный локальный сервер (`http://localhost:21337/widget`) для вывода стильной анимированной карточки текущего трека на стрим.
* **10-полосный эквалайзер** — настройка звуковых частот от 31 Гц до 16 кГц со встроенными и пользовательскими пресетами, а также bit-perfect байпасом при отключении.
* **Моя волна** — персональный бесконечный поток музыки на базе Rotor Session API прямо на Главной странице и в отдельном разделе с фильтрами настроения, характера, занятия, языка и жанров.
* **FckCensor и Slopless** — автоматическая замена цензурированных треков по базе `FckCensorData` (`list_v2.json`) с редактором ручных подмен (аудио + метаданные), а также опциональная фильтрация ИИ-треков через Slopless.
* **Навигация и медиатека** — история переходов Назад/Вперёд (`XButton1`/`XButton2`, `Alt+Left`/`Alt+Right`), сортировка треков в плейлистах/альбомах/любимых и запоминание размеров и позиции окна с проверкой мониторов.
* **Discord Rich Presence** — отображение названия трека, исполнителя, обложки альбома и статуса воспроизведения с настраиваемыми шаблонами `Details`/`State`.
* **Импорт плейлистов из Spotify** — перенос плейлистов в Яндекс Музыку.
* **Интеграция с Windows**:
  * System Media Transport Controls (SMTC) — системное окно управления и поддержка мультимедийных клавиш клавиатуры и гарнитур.
  * Taskbar Thumbnail Toolbar — управление воспроизведением прямо из миниатюры на панели задач Windows.
  * Системный трей — иконка в трее Windows с контекстным меню и опцией сворачивания при закрытии окна.
  * Toast-уведомления — всплывающие системные баннеры при переключении песен.
* **Двуязычный интерфейс** — мгновенное переключение между русским и английским языками без перезапуска приложения.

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
* [@Horizontal42](https://github.com/Horizontal42) — централизация обработки медиаклавиш, секция «В вашей коллекции» у артистов, переход в альбом по клику на название трека и навигация сайдбара ([#2](https://github.com/pixiemays/WinYandex/pull/2), [#3](https://github.com/pixiemays/WinYandex/pull/3), [#4](https://github.com/pixiemays/WinYandex/pull/4), [#5](https://github.com/pixiemays/WinYandex/pull/5)).

---

## Лицензия

Распространяется под свободной копилефт-лицензией [GNU General Public License v3.0](LICENSE). Все модификации и производные работы обязаны оставаться открытыми под той же лицензией. Проект защищён от закрытия исходного кода и проприетарной перепродажи.
