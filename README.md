<div align="center">

<img src="docs/images/icon-512.png" alt="DesktopOrganizer" width="84" height="84" />

# DesktopOrganizer

**Free, open-source desktop icon organizer for Windows 10/11 — real Explorer icons, rounded translucent groups, scrolling, Quick-Hide, and Neutral Graphite UI.**

**Бесплатный open-source органайзер значков рабочего стола Windows 10/11: настоящие значки Проводника, скруглённые полупрозрачные группы, прокрутка колёсиком, Quick-Hide и интерфейс Neutral Graphite.**

[![Build](https://github.com/saintose1/DesktopOrganizer/actions/workflows/build.yml/badge.svg)](https://github.com/saintose1/DesktopOrganizer/actions/workflows/build.yml)
[![Latest Release](https://img.shields.io/github/v/release/saintose1/DesktopOrganizer?label=Release&color=171717)](https://github.com/saintose1/DesktopOrganizer/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-4CC38A.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-26262A.svg)](https://github.com/saintose1/DesktopOrganizer/releases/latest)

[**⬇ Скачать последнюю версию / Download Latest Release (v0.8.1)**](https://github.com/saintose1/DesktopOrganizer/releases/latest)

[Режимы / Modes](#modes) · [Что нового в 0.8.1](#whats-new) · [Русский](#ru) · [English](#en) · [Восстановление / Recovery](docs/RECOVERY.md) · [Сборка / Build](#build)

</div>

---

<div align="center">

### Группы на рабочем столе / Desktop Fences in Action
*Hover-раскрытие с попиксельной обрезкой (`NM_CUSTOMDRAW`), прокрутка колёсиком внутри компактной группы и мгновенный Quick-Hide по двойному клику.*

<img src="docs/images/demo-desktop-fences.gif" alt="DesktopOrganizer Fences: hover expand, mouse-wheel scrolling, and Quick-Hide" width="800" />

### Интерфейс v0.8.0 — Neutral Graphite Dark & Neutral Light
*Карта рабочего стола, живой предпросмотр рамок, автосортировка с предпросмотром совпадений и мгновенное переключение тёмной и светлой тем.*

<img src="docs/images/demo-ui-tour.gif" alt="DesktopOrganizer v0.8.0 UI tour: Overview, Groups editor, Rules, and Dark/Light theme switch" width="840" />

</div>

<table>
  <tr>
    <td align="center" width="33.3%">
      <a href="docs/images/preview-overview-dark.png"><img src="docs/images/preview-overview-dark.png" alt="Overview — Neutral Graphite Dark" /></a><br/>
      <sub><b>Обзор / Overview</b> · Neutral Graphite Dark</sub>
    </td>
    <td align="center" width="33.3%">
      <a href="docs/images/preview-editor-dark.png"><img src="docs/images/preview-editor-dark.png" alt="Groups & Live Editor — Neutral Graphite Dark" /></a><br/>
      <sub><b>Редактор / Groups Editor</b> · Live Preview</sub>
    </td>
    <td align="center" width="33.3%">
      <a href="docs/images/preview-overview-light.png"><img src="docs/images/preview-overview-light.png" alt="Overview — Neutral Light" /></a><br/>
      <sub><b>Светлая тема / Light Mode</b> · Neutral Light</sub>
    </td>
  </tr>
</table>

---

> DesktopOrganizer собирает настоящие значки Проводника в группы на рабочем столе Windows 10/11 x64. По умолчанию приложение пытается загрузить **нативную DLL внутрь `explorer.exe`**. Чтобы посмотреть только интерфейс, используйте `--NoDesktop=true` с отдельной папкой данных.
>
> DesktopOrganizer groups real Explorer icons on Windows 10/11 x64. By default it attempts to load **a native DLL inside `explorer.exe`**. To preview the interface alone, use `--NoDesktop=true` with a separate data folder.
>
> Этот документ описывает исходники ветки. Статус испытаний и ограничения перед выпуском приведены в [ROADMAP.md](ROADMAP.md). / This guide describes this source tree. See the [roadmap](ROADMAP.md) for outstanding acceptance tests. Check the version and revision of any downloaded build.

<a id="whats-new"></a>
## Что нового в 0.8.1 / What’s New in 0.8.1

- **Встроенный апдейтер и проверка версий** — фоновая и ручная проверка новых выпусков на GitHub Releases прямо из **Настроек**, системное уведомление в трее и баннер в окне при выходе новой версии, проверка SHA-256 по манифесту выпуска и установка по вашему подтверждению (для Inno Setup и переносимого ZIP с откатом).
- **Включает все новинки 0.8.0** — интерфейс **Neutral Graphite Dark** и **Neutral Light** с Картой рабочего стола и `Ctrl+K`, протокол **ShellHook v2** со встроенной проверкой SHA-256, обновлённые журналы восстановления `parked-icons.json` v2 и `hidden-icons.json` v2.

- **Built-in updater & version checker** — automatic background and manual checks against GitHub Releases right from **Settings**, native tray notification and in-app banner when a newer version is available, SHA-256 manifest verification, and user-confirmed installation for both Inno Setup and rollback-safe portable ZIP copies.
- **Includes all 0.8.0 highlights** — **Neutral Graphite Dark** & **Neutral Light** UI with Desktop Map and `Ctrl+K`, **ShellHook v2** with built-in SHA-256 verification, and crash-safe `parked-icons.json` v2 / `hidden-icons.json` v2 recovery journals.

<a id="modes"></a>
## Режимы / Modes

| Возможность / Feature | Native · ShellHook | Fallback · без активной DLL / no active DLL |
|---|---|---|
| Подключение / Connection | Приложение проверяет SHA-256 и пытается подключить `DesktopOrganizer.ShellHook.dll` в потоке рабочего стола Explorer. / The app checks the digest and attempts to attach the DLL on Explorer’s desktop thread. | При недоступной DLL приложение работает через Win32 и Shell COM из своего процесса. / If the DLL is unavailable, the app uses Win32 and Shell COM from its own process. |
| Группы / Groups | Заголовок, меню по правому клику, скруглённые углы, перемещение и размер. / Title bar, right-click menu, rounded corners, drag and resize. | Те же действия с группой. / Same group controls. |
| Сворачивание / Collapse | Обработка `NM_CUSTOMDRAW` скрывает значки без установки файлового атрибута Hidden. Прежние записи Hidden обрабатываются отдельно. / Custom draw hides icons without setting Hidden. Previous Hidden entries are handled separately. | Парковка вне экрана. Для подходящих локальных файлов возможен атрибут Hidden. Облачные и неподтверждённые объекты остаются припаркованными. / Offscreen parking. Eligible local files may be marked Hidden. Cloud and unverified items stay parked. |
| Настройка «Всегда скрывать» / Always hide | Фильтр отрисовки действует независимо от этой настройки. / Draw filtering applies either way. | При выключенной настройке обработка Hidden может откладываться, пока курсор на заголовке. / When off, applying Hidden may wait until the pointer leaves the title bar. |
| Анимация и колесо / Animation and wheel | Частичная обрезка по рамке, прокрутка верхней группы и индикатор. Ctrl+колесо остаётся у Explorer. / Partial clipping, scrolling in the topmost group and a scroll indicator. Ctrl+wheel stays with Explorer. | Значки появляются целиком. Группа расширяется по содержимому, прокрутки внутри нет. / Whole icons, group sized to fit, no in-group scrolling. |
| Quick-Hide | Двойной щелчок по свободному фону вне групп и позиций значков. / Double-click an empty area away from groups and icon positions. | Недоступно. / Unavailable. |
| Возврат / Recovery | Отменить быстрое скрытие, затем Выход. При сбое проверить парковку, сетку и отрисовку. / Undo Quick-Hide, then Exit. Check parking, grid and rendering after failure. | Выход, затем при необходимости возврат атрибутов и проверка позиций. / Exit, then restore attributes if necessary and check positions. |

**64 группы / groups · 2048 значков / items.** При превышении любого лимита обрезка и прокрутка отключаются, группы расширяются по содержимому и возможен резервный путь Hidden даже при загруженной DLL. Это пределы моста. Для профиля действуют отдельные ограничения. / Exceeding either limit disables clipping and scrolling. Groups expand to fit and the fallback Hidden policy can apply even with the DLL loaded. These limits apply to the bridge. Profile limits are listed below.

В обоих режимах Explorer сохраняет владение значками. Приложение может менять их позиции и временно отключать привязку к сетке. Видимость вне экрана не гарантирует, что объект исключён из действий Explorer. Перед массовым удалением или открытием раскройте группы и проверьте выделение. / In both modes Explorer owns the items. The app can reposition them and temporarily suspend grid snapping. Offscreen items may participate in Explorer commands. Expand groups and verify selection before bulk actions.

<a id="ru"></a>
## Русский

### Установка и первый запуск

1. Выберите комплект одной версии на [странице выпусков](https://github.com/saintose1/DesktopOrganizer/releases/latest). Установщик `DesktopOrganizer-<версия>-setup.exe` работает для текущего пользователя (без прав администратора). Переносимый `DesktopOrganizer-<версия>-win-x64.zip` полностью распакуйте в отдельную папку. В обоих пакетах уже встроена среда .NET 10. Не смешивайте файлы разных сборок.
2. Проверьте, что Windows показывает значки. В меню рабочего стола снимите **Вид → Упорядочить значки автоматически**. Запустите `DesktopOrganizer.App.exe`. Один рабочий стол обслуживает один экземпляр независимо от папки данных.
3. Откройте **Группы**, создайте группу и перетащите в неё значки. Тяните за заголовок, края или углы. Alt временно отключает привязку к краям и соседним группам. Щёлкните заголовок правой кнопкой для настройки. В редакторе есть живой предпросмотр, выравнивание заголовка и **Сбросить**.
4. На **Обзоре** есть карта групп. Ctrl+K переводит фокус в поиск. Для карточек работают Tab, Enter и пробел. Через **Группы → Добавить поиск** можно создать отдельную кнопку поиска программ на рабочем столе. Она ищет ярлыки рабочего стола и меню «Пуск». При совпадении имён выберите источник. Enter открывает результат, Esc закрывает поиск.
5. В **Настройках** выберите русский или английский язык, тему, раскрытие при наведении, длительность анимаций и проверку обновлений. Для новых профилей используется **Neutral Graphite Dark**. Доступны **Neutral Light**, тема Windows и системная высокая контрастность. Учитывается отключение анимации в Windows. Значки приложения и трея различаются.

### Правила и общие ярлыки

В **Правилах** задайте, например, `*.png; *.lnk; Steam*`. Заключайте маски с разделителями в кавычки — `"Мои фото*.jpg"; "Отчёт, 1*"`. Знак `?` соответствует одному символу Unicode. Первой срабатывает подходящая обычная группа. Предпросмотр показывает совпадения по имени. Создание правила не переносит уже назначенные объекты. Исключаются виртуальные объекты и известные временные имена, включая `.tmp`, `.part` и `.crdownload`.

Внешний перенос из Проводника требует подтверждения OLE, места отпускания и состава новых объектов. Если подтверждения нет, например при загрузке из браузера, дождитесь готового файла и перенесите его с рабочего стола. К новым файлам по-прежнему применяются правила.

**Исправить общие ярлыки** переносит назначенные общие `.lnk` на личный рабочий стол. **Другие пользователи потеряют эти ярлыки.** Требуются подтверждение и права на исходные файлы. При конфликте имён файлы не заменяются. Резервные копии и журналы находятся в `shared-shortcut-backups`. Для продолжения прерванного переноса повторите команду.

### Возврат и обновление

Крестик закрывает окно и оставляет приложение в трее. Повторный запуск с той же папкой и режимом в том же сеансе запрашивает показ окна. Windows может оставить фокус в другом приложении. `--StartInTray=true` и `--Quiet=true` не вызывают окно при повторном запуске. Если монитор отключён, команда **Вернуть группы на экран** сохраняет временные видимые позиции.

Чтобы прекратить интеграцию, выберите **Выход** в трее. Отключите автозапуск в настройках, если не хотите возобновлять её после входа. Для повторного включения запустите приложение обычным способом. Отдельного переключателя DLL нет. Для проверки fallback используйте отдельную копию ZIP в тестовой ВМ, как указано в [плане приёмки](docs/RELEASE-CHECKLIST.md). При нормальном подключении в `Logs` есть запись `ShellHook.Attached` для текущего запуска. Отсутствие DLL отмечается как `ShellHook.Missing`.

**После сбоя** откройте [RECOVERY.md](docs/RECOVERY.md), доступный также в папке приложения. Команда `--RestoreHidden=true` возвращает файловые атрибуты. Она не перемещает значки и не исправляет слой Проводника. Проверьте результат глазами и мышью.

Встроенный проверщик обновлений ищет новые стабильные выпуски на GitHub Releases (автоматически в фоне или по кнопке **Настройки → Проверить обновления**). При выходе новой версии появляется системное уведомление в трее и баннер в окне. Установка выполняется только после вашего подтверждения: приложение проверяет SHA-256 пакета по манифесту выпуска, штатно завершает работу с возвратом значков и запускает обновление (Inno Setup для установленной версии или безопасную замену с откатом для переносимой ZIP). При необходимости обновиться можно и вручную: завершите восстановление в каждом профиле, выйдите через трей и скопируйте папку данных. Для установленной версии используйте новый Setup или штатное удаление Windows. При блокировке DLL сохраните работу, выйдите из сеанса Windows и повторите после входа.

<a id="en"></a>
## English

### Install and start

1. Download the latest matching build from [Releases](https://github.com/saintose1/DesktopOrganizer/releases/latest). Run the per-user `DesktopOrganizer-<version>-setup.exe` (no admin rights required) or extract the entire `DesktopOrganizer-<version>-win-x64.zip` to a separate folder. Both packages bundle the .NET 10 runtime. Keep all binaries from the same build.
2. On the Windows desktop, enable **View → Show desktop icons** and turn off **Auto arrange icons**. Start `DesktopOrganizer.App.exe`. Only one instance can manage a desktop, even with separate data directories.
3. In **Groups**, create a group and drag desktop icons into it. Drag the title bar to move, or the edges and corners to resize. Hold Alt to bypass snapping to edges and nearby groups. Right-click the title bar to configure it. The editor includes live preview, title alignment and **Reset**.
4. **Overview** has a Desktop Map. Ctrl+K focuses search. Use Tab and Enter or Space to open a card. **Groups → Add search** creates a desktop shortcut search button for Desktop and Start menu entries. Choose the source for duplicate names. Enter opens the result and Esc closes search.
5. In **Settings**, choose Russian or English, theme, hover expansion, animation duration and update checks. New profiles use **Neutral Graphite Dark**. You can select **Neutral Light** or follow Windows. The app respects high contrast and disabled animations. The application and tray have distinct icons.

### Rules and shared shortcuts

Under **Rules**, try `*.png; *.lnk; Steam*`. Quote patterns containing separators, such as `"My photos*.jpg"; "Report, 1*"`. A question mark matches one Unicode scalar. The first matching regular group wins. Preview shows name matches. Adding a rule leaves existing assignments in place. Virtual objects and known temporary names including `.tmp`, `.part` and `.crdownload` are excluded.

External drops from Explorer require matching OLE events, release location and new items. If the source cannot be confirmed, as with some browser downloads, wait for the file and drag it from the desktop. Rules can still assign new items.

**Fix shared shortcuts** moves assigned public `.lnk` files to your personal desktop. **Other users lose those shortcuts.** Each move requires permission and confirmation. Name conflicts do not overwrite existing files. Backups and journals are under `shared-shortcut-backups`. Repeat the command to resume an interrupted move.

### Recovery and updates

Closing the window keeps the app in the tray. Launching the same profile and mode again in your session requests that the owner show its window. Windows may keep focus elsewhere. Repeat launches with `--Quiet=true` or `--StartInTray=true` leave the window alone. After disconnecting a monitor, **Bring groups on screen** saves the temporary visible positions.

To stop integration, choose **Exit** from the tray. Turn off startup in Settings to keep it off after sign-in. Launch normally to resume. There is no separate DLL toggle. To verify fallback, use a separate ZIP copy in a disposable VM as described in the [release checklist](docs/RELEASE-CHECKLIST.md). Check the current run in `Logs` for `ShellHook.Attached` or, if the DLL is missing, `ShellHook.Missing`.

**After a crash**, follow [RECOVERY.md](docs/RECOVERY.md), also included in the application folder. `--RestoreHidden=true` handles file attributes only. Check positions, visibility and mouse input separately.

The built-in updater checks GitHub Releases for newer stable versions (automatically in the background or via **Settings → Check for updates**). When a newer release is available, a tray notification and in-app banner appear. Installation starts only after your confirmation: the app verifies the package SHA-256 against the release manifest, performs a graceful exit that restores icons, and hands off to Inno Setup (for installed copies) or a rollback-safe staged applier (for portable ZIP copies). You can also update manually by exiting from the tray, backing up your data directory, and running the new Setup or extracting the new ZIP. For a locked DLL, save your work, sign out and retry after signing in.

## Данные и конфиденциальность / Data and privacy

- Папка по умолчанию для обоих пакетов / Default profile for both packages — `%LOCALAPPDATA%\DesktopOrganizer`. Параметр `--StorageDirectory` меняет каталог, но не изолирует рабочий стол. / A custom data directory alone still uses the real desktop.
- `fences.json`, `settings.json` — снимки групп и настройки. Предыдущая версия хранится в `.previous`. Сохраните все копии до ручного восстановления при остановленном приложении. / Group and settings snapshots have separate previous versions. Keep all copies before manual recovery with the app stopped.
- Группы и парковка / Groups and parking — 64 MiB per file. Настройки / Settings — 64 KiB. До / Up to 4096 groups, 100000 assignments and 16 JSON levels. Координаты и границы / Coordinates and edges — ±16777216 px.
- `hidden-icons.json`, `parked-icons.json`, `shell-view.json`, `desktop-presentation.json` — журналы возврата файлов, позиций, сетки и отрисовки. / File visibility, position, view and presentation recovery journals. Keep unresolved records private and intact.
- В новых журналах приложения (`Logs`, до 14 файлов по 10 МиБ) остаются компонент, этап, числовые показатели и тип ошибки с HRESULT. Не публикуйте старые логи, пути, снимки экрана или файлы профиля. / New application logs retain component, stage, numeric metrics and error type with HRESULT. Keep old logs, paths, captures and profiles private.
- В **Настройках** открывается [публичная форма ошибки](https://github.com/saintose1/DesktopOrganizer/issues/new?template=bug_report.yml). В сборке из исходников `DesktopOrganizer.Diagnostics --report-preview` показывает версию, сборку Windows и счётчики поверхностей при доступном Explorer. Проверьте текст перед отправкой. / **Settings** opens the public issue form. The source-built diagnostic preview requires Explorer and displays version, Windows build and surface counts. Review it before sharing.

<a id="build"></a>
## Сборка и проверка / Build and verify

Windows x64, PowerShell 7, .NET 10 SDK (`global.json`), NuGet, MSYS2 UCRT64 g++ or MSVC x64 Developer PowerShell. Для запуска обычной сборки нужен .NET 10 Desktop Runtime. / Framework-dependent builds require the .NET 10 Desktop Runtime.

Из корня репозитория / From the repository root

```powershell
if (Test-Path ./.tools/dotnet/dotnet.exe) {
    $env:DOTNET_ROOT = (Resolve-Path ./.tools/dotnet).Path
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}
foreach ($configuration in 'Debug','Release') {
    dotnet build DesktopOrganizer.sln --artifacts-path ./artifacts/astra -c $configuration -warnaserror
    if ($LASTEXITCODE) { throw 'Build failed' }
    dotnet test DesktopOrganizer.sln --artifacts-path ./artifacts/astra -c $configuration --no-build
    if ($LASTEXITCODE) { throw 'Tests failed' }
}
dotnet ./artifacts/astra/bin/DesktopOrganizer.Diagnostics/release/DesktopOrganizer.Diagnostics.dll --self-test
dotnet ./artifacts/astra/bin/DesktopOrganizer.Benchmarks/release/DesktopOrganizer.Benchmarks.dll --ui-self-test
```

MSBuild собирает DLL в изолированном obj, проверяет PE, импорты и экспорты и встраивает SHA-256 в Infrastructure. Выбор компилятора — `-p:ShellHookCompiler=g++.exe` или `-p:ShellHookCompiler=cl.exe`. По умолчанию при доступности выбран MSVC. / MSBuild builds the hook in obj, verifies the binary and embeds its digest. MSVC takes priority when available. Both test configurations require the DLL and use private windows for native tests.

Только просмотр интерфейса / UI-only preview

```powershell
$profileDir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
& ./artifacts/astra/bin/DesktopOrganizer.App/release/DesktopOrganizer.App.exe --NoDesktop=true --StorageDirectory $profileDir
```

В этом режиме нет подключения к Explorer, трея, управления автозапуском и восстановления. / This mode skips Explorer integration, the tray, startup registration and recovery. Never combine it with `--RestoreHidden=true`.

Локальный неподписанный пакет / Local unsigned package

```powershell
./scripts/publish.ps1 -Compiler g++.exe -ArtifactRoot ./artifacts/astra
```

Для MSVC замените компилятор на `cl.exe`. Для обязательной сборки установщика добавьте `-RequireInstaller -Iscc <путь-к-ISCC.exe>` с Inno Setup 6. / Use `cl.exe` for MSVC. Add `-RequireInstaller -Iscc <path-to-ISCC.exe>` for mandatory Inno Setup 6 packaging. ZIP, Setup and provenance go under the selected artifact root. The [release checklist](docs/RELEASE-CHECKLIST.md) covers verification, signing and manual tests.

## Архитектура и ограничения / Architecture and limits

- [Core](src/DesktopOrganizer.Core/README.md) — модели, геометрия, правила и размещение / models, geometry, rules and placement.
- App — WPF, MVVM, DI, Neutral UI, [иконки / icons](src/DesktopOrganizer.App/Assets/Branding/README.md). Infrastructure — Win32, Shell COM, хранение / storage. ShellHook — C++ x64, `WH_CALLWNDPROC` bootstrap, subclasses on `SHELLDLL_DefView` and `SysListView32`, protocol v2. Нет полноэкранного overlay или WPF-копий значков. / No fullscreen overlay or WPF icon replicas.
- На живом рабочем столе состояние хоста проверяется каждые 2 с, значки дополнительно опрашиваются каждые 15 с. / See [performance](docs/PERFORMANCE.md) for timer conditions and measurement limits.
- При неподтверждённом возврате callback отключённая DLL может оставаться в Explorer до завершения процесса. При сбое возврат сетки, отрисовки и позиций требует проверки. / If callback completion is uncertain, an inactive DLL can remain mapped until Explorer exits. Check grid, rendering and positions after a failure.
- Тесты не подтверждают физический ввод, mixed DPI, работу всех версий Explorer или длительную работу с Wallpaper Engine. / Physical input, mixed DPI, Explorer variants and long Wallpaper Engine sessions require separate validation. [История инцидента / Incident history](docs/EXPLORER-EXIT-RECOVERY.md).
