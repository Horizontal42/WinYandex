<p align="center">
  <img src="assets/logo.png" alt="WinYandex" width="120" height="120" />
</p>

<h1 align="center">WinYandex (форк Horizontal42)</h1>

<p align="center">
  <strong>Современный нативный клиент Яндекс Музыки для Windows 10/11</strong>
</p>

<p align="center">
  <a href="README.md">English</a> • <strong>Русский</strong>
</p>

<p align="center">
  <a href="https://github.com/Horizontal42/WinYandex"><img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D4?logo=windows" alt="Platform" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet" alt=".NET 8" /></a>
  <a href="https://github.com/microsoft/WindowsAppSDK"><img src="https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D4" alt="WinUI 3" /></a>
  <a href="https://github.com/pixiemays/WinYandex/releases/tag/v0.9.99"><img src="https://img.shields.io/badge/Upstream-v0.9.99-brightgreen" alt="Upstream v0.9.99" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue.svg" alt="License" /></a>
</p>

<p align="center">
  <img src="images/banner.png" alt="WinYandex Banner" width="900" />
</p>

---

**WinYandex** — быстрый и легковесный десктопный плеер для Яндекс Музыки, разработанный с нуля на нативном стеке Windows (WinUI 3 + Windows App SDK + C# .NET 8) взамен веб-оболочки Electron.

Этот репозиторий — форк [pixiemays/WinYandex](https://github.com/pixiemays/WinYandex) (синхронизирован с оригиналом до версии **v0.9.99**). В нём добавлены стриминг Lossless FLAC, предбуферизация за 20 секунд до конца трека, интерактивная очередь, статистика прослушивания, расширенная страница артиста и ряд фиксов стабильности и безопасности.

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

## Чем форк отличается от оригинала

Все возможности оригинального `pixiemays/WinYandex` вплоть до **v0.9.99** сохранены (аннотации Genius, восстановление устройства вывода, Rotor session API, шаблоны Discord RPC, кроссфейд обложек, отмена дизлайка, защита OAuth WebView от утечек). Поверх оригинала в форке добавлено:

### Аудио и Lossless
* **Стриминг Lossless FLAC** — локальный HTTP-прокси (`FlacStreamProxy`) с расшифровкой AES-CTR на лету (`AesCtrHelper`) для прямого воспроизведения FLAC-потоков Яндекс Музыки через Windows `AudioGraph`.
* **Умный дисковый кэш с учётом качества** — автоопределение реального контейнера по заголовку файла (`.mp4`, `.flac`, `.mp3`, `.aac`), проверка соответствия кэша выбранному качеству (с возможностью апгрейда lossy → FLAC) и отключение дублирующей фоновой загрузки для локального FLAC-прокси.
* **Расширенные бейджи качества** — фактическое отображение качества потока: `FLAC`, `AAC` / `AAC <битрейт>k`, `320k`, `<битрейт>k`, а также `FILE` / `WEB` для замен FckCensor.
* **Тёплая предбуферизация за 20 с** — за 20 секунд до окончания текущего трека заранее создаётся и буферизуется `MediaSourceAudioInputNode` следующего трека (`PreloadedAudioNode`), что убирает паузы при переключении.
* **Динамическая нормализация громкости** — расчёт громкости в реальном времени с настраиваемым целевым уровнем LUFS и аппаратным лимитером; переключается без перезапуска трека.
* **Стабильность кроссфейда и воспроизведения** — защита активного кроссфейда от ложного EOF, исправлено автопереключение и определение длительности для потоковых узлов, убрана утечка неуправляемой памяти (frame output node), централизована маршрутизация SMTC и аппаратных медиаклавиш.

### Очередь, статистика и интерфейс
* **Интерактивная очередь воспроизведения** — всплывающая панель очереди с перетаскиванием треков (drag-and-drop), удалением, прямым запуском и корректным учётом порядка при перемешивании (shuffle).
* **Статистика прослушивания** — локальный сервис (`PlaybackStatisticsService`) считает количество треков и время прослушивания за всё время, сегодня и за последние 7 дней (со столбчатой диаграммой в профиле).
* **Доработки страницы артиста** — секции **«В вашей коллекции»** (лайкнутые треки артиста) и история треков из Волны, асинхронная подгрузка коллекции из кэша и фикс падения меню трека.
* **Полная дата выхода альбома** — отображение полной даты релиза (не только года) в карточке альбома, на плитках и в информации о треке.
* **Быстрый переход в альбом** — клик по названию трека открывает его альбом из плейлистов, «Мне нравится» и раздела «Обзор».
* **Дата добавления трека** — отображение даты добавления в избранное.

### Надёжность, безопасность и архитектура
* **Сохранение положения и размера окна** — позиция окна сохраняется (с debounce) и восстанавливается при следующем запуске.
* **Обновление локализации через мессенджер** — рассылка смены языка через `WeakReferenceMessenger` (`LanguageChangedMessage`) для согласованного обновления интерфейса без перезапуска.
* **Фиксы после полного аудита** — усиленная проверка единственного экземпляра приложения, глобальное логирование исключений, проверки path-traversal, безопасный маршалинг на UI-поток, оптимистичный лайк/дизлайк с откатом при ошибке и ограниченное по времени завершение сервисов при закрытии.
* **Документация по архитектуре** — добавлена спецификация [`docs/winyandex_architecture_specification.md`](docs/winyandex_architecture_specification.md).

---

## Базовые возможности (из оригинала)

* **Fluent Design** — интерфейс в стиле Windows 11 с материалом Mica, плавными переходами и переключением тёмной и светлой тем.
* **Чёткая типографика** — шрифт Inter Variable по умолчанию с возможностью выбрать Yandex Sans или Segoe UI Variable.
* **Дисковый аудио-кэш (LRU)** — локальное сохранение треков (`%LocalAppData%/YMusic/Cache`) для мгновенного повторного воспроизведения.
* **Бесшовное воспроизведение (Gapless)** — предзагрузка следующего трека и текста.
* **Синхронизированные тексты и аннотации Genius** — панель «Сейчас играет» с построчной прокруткой, индивидуальным сдвигом тайминга (±0.5 с) и аннотациями исполнителей.
* **Игровой оверлей и виджет для OBS** — компактное окно поверх полноэкранных игр и локальный веб-виджет (`http://localhost:21337/widget`).
* **10-полосный эквалайзер** — частоты от 31 Гц до 16 кГц с пресетами и байпасом.
* **Моя волна** — бесконечный поток музыки с фильтрами настроения и занятий.
* **FckCensor** — замена цензурированных треков на оригинальные версии (локальный файл или ссылка).
* **Discord Rich Presence и импорт из Spotify** — настраиваемые шаблоны статуса и перенос плейлистов.
* **Интеграция с Windows** — SMTC, кнопки на миниатюре в панели задач, системный трей и Toast-уведомления.
* **Двуязычный интерфейс** — мгновенное переключение между русским и английским без перезапуска.

---

## Сборка из исходников

### Требования
* Windows 10 (1809+) или Windows 11
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* Visual Studio 2022 (с компонентами разработки под Windows) или VS Code с C# Dev Kit

### Сборка и запуск
```powershell
# Клонирование форка
git clone https://github.com/Horizontal42/WinYandex.git
cd WinYandex

# Запуск в режиме разработки
dotnet run --project src/YMusic.WinUI/YMusic.WinUI.csproj
```

### Релизная сборка x64
```powershell
dotnet build src/YMusic.WinUI/YMusic.WinUI.csproj -c Release -p:Platform=x64
```
> **Важно при ручном копировании (unpackaged):** при переносе файлов из `src/YMusic.WinUI/bin/x64/Release/net8.0-windows10.0.26100.0/win-x64/` обязательно скопируйте `WinYandex.pri` под именем `resources.pri` в целевую папку, иначе XAML-ресурсы страниц не подгрузятся.

### Smoke-тесты
```powershell
dotnet run --project tests/StreamFileInfo.Smoke/StreamFileInfo.Smoke.csproj
```

### Упаковка релиза
```powershell
powershell -ExecutionPolicy Bypass -File scripts/package_release.ps1
```
*Файлы дистрибутива сохраняются в каталог `dist/`.*

---

## Синхронизация с оригиналом

```powershell
git remote add upstream https://github.com/pixiemays/WinYandex.git
git fetch upstream --tags
git merge upstream/main
```

---

## Архитектура и стек

* **Интерфейс:** Windows App SDK (WinUI 3) + .NET 8
* **Архитектура:** MVVM (CommunityToolkit.Mvvm)
* **Аудио:** Windows AudioGraph / MediaFoundation / NAudio + локальный AES-CTR `FlacStreamProxy`
* **Шрифты:** Inter Variable & Yandex Sans Text
* **Интеграции:** DiscordRichPresence, Windows.Media.SystemMediaTransportControls, Microsoft.Windows.AppNotifications

---

## Отказ от ответственности (Disclaimer)

* WinYandex является неофициальным клиентом с открытым исходным кодом.
* Товарные знаки «Яндекс», «Яндекс Музыка» и связанные с ними сервисы принадлежат ООО «Яндекс».
* Проект не аффилирован с компанией Яндекс.
* Для доступа к личной медиатеке и прослушивания треков в высоком качестве требуется активная подписка Яндекс Плюс.

---

## Благодарности / Credits

* Оригинальный проект: [@pixiemays](https://github.com/pixiemays/WinYandex).
* [@psyattack](https://github.com/psyattack) — аудит безопасности, шифрование OAuth-токенов через Windows DPAPI и проверка контрольных сумм SHA-256 при обновлении ([#1](https://github.com/pixiemays/WinYandex/pull/1)).
* [@Horizontal42](https://github.com/Horizontal42) — этот форк, централизация обработки медиаклавиш, секция «В вашей коллекции» у артистов, переход в альбом по клику на название трека и навигация сайдбара ([#2](https://github.com/pixiemays/WinYandex/pull/2)).

---

## Лицензия

Распространяется под свободной копилефт-лицензией [GNU General Public License v3.0](LICENSE). Все модификации и производные работы обязаны оставаться открытыми под той же лицензией. Проект защищён от закрытия исходного кода и проприетарной перепродажи.
