# DesktopOrganizer

`Ctrl+K` открывает поиск на обзоре. Карточки групп доступны по Tab и открываются клавишей Enter или пробелом. При поиске программ выберите источник, если у нескольких ярлыков совпадают имена. Скрытые и системные ярлыки исключены.

При первом запуске используется тёмный графит. В настройках можно выбрать светлую тему или следовать за Windows. Высокая контрастность и отключение анимации учитывают системные настройки.

Для масок с пробелами и запятыми используйте кавычки (`"Мои фото*.jpg"; "Отчёт, 1*"`). Знак `?` соответствует одному символу Unicode без нормализации пути. Побеждает первая подходящая обычная группа. Временные файлы и системные виртуальные объекты не сортируются. При внешнем переносе из Проводника нужны события начала и конца OLE, отпускание на рабочем столе и совпадение всех новых объектов. Если источник, например браузер, не даёт подтверждения, действуют обычные правила. Для ручного назначения перетащите готовый значок с рабочего стола.

Для групп и парковки лимит JSON составляет 64 МиБ, для настроек 64 КиБ. Поддерживаются до 4096 групп и 100000 привязок, глубина 16. Координаты и края ограничены ±16777216 пикселями. Рядом с группами и настройками сохраняется предыдущая версия `.previous`. При превышении лимита сохраните исходный файл и проверьте его перед повторным открытием.

[![Build](https://github.com/saintose1/DesktopOrganizer/actions/workflows/build.yml/badge.svg)](https://github.com/saintose1/DesktopOrganizer/actions/workflows/build.yml)
· MIT License · [Русская версия ниже](#возможности)

**English.** An open-source desktop organizer for Windows 10/11 in the spirit of Fences: group your real
desktop icons into translucent panels that collapse, expand on hover, snap to screen edges and to each
other, and automatically collect new files by name rules (`*.png; *.lnk; Steam*`). Icons stay real
Explorer items — clicks, double-clicks, drag and drop work natively; the optional native ShellHook runs inside Explorer, without a desktop overlay.

Use **Undo Quick-Hide** in the tray to recover visibility. If Explorer restarts, the tray retries registration and the settings window opens after repeated failures.

Wheel scrolling uses the topmost group. Above 64 groups or 2048 desktop items the layout expands to fit instead of applying partial clipping.

**Fix shared shortcuts** affects other accounts. Each confirmed file has its own recovery record and backup under `shared-shortcut-backups`. Reopen the same action to finish an interrupted move. Conflicting files are left untouched.

**Исправить общие ярлыки** влияет на другие учётные записи. Для каждого файла в `shared-shortcut-backups` сохраняются журнал и резервная копия. Для продолжения прерванного переноса повторите команду. При конфликте существующие файлы сохраняются.

Unplugging a monitor temporarily projects missing groups onto an available display. **Bring groups on screen** in the tray saves their visible positions.

При отключении монитора пропавшие группы временно отображаются на доступном экране. Команда **Вернуть группы на экран** в трее сохраняет видимые позиции.

Колесо управляет верхней группой. При превышении 64 групп или 2048 значков рабочего стола группы расширяются по содержимому. Частичная обрезка отключена.

Команда **Отменить быстрое скрытие** в трее возвращает видимость. После перезапуска Explorer приложение повторяет регистрацию трея. При нескольких сбоях откроется окно настроек.
The interface is available in English and Russian (Settings → Language).

- **Install:** download `DesktopOrganizer-<version>-setup.exe` (per-user, no admin rights) or the portable
  zip from [Releases](https://github.com/saintose1/DesktopOrganizer/releases). No .NET runtime required.
- **Maintenance** — before updating or uninstalling, choose **Exit** in the tray. Setup checks desktop recovery before replacing files. If it reports a busy session, incomplete recovery or a locked module, keep the old installation and the recovery files. Retry after resolving the reported issue. Setup never restarts Explorer. Moving a portable copy requires confirming a new startup entry in Settings.

- **Recovery** — when the native hook is unavailable, the fallback may hide eligible local items. After a crash run `DesktopOrganizer.App.exe --RestoreHidden=true`.
  Unverified legacy entries require individual consent. Quiet recovery preserves unresolved records and exits with code 1.
- **Build** with the .NET 10 SDK and MSYS2 UCRT64 g++ or an MSVC x64 developer prompt. Both `dotnet build DesktopOrganizer.sln` and `dotnet test DesktopOrganizer.sln` build and verify the native DLL. Use `scripts/publish.ps1 -Compiler g++.exe` or `-Compiler cl.exe` to package it.

Windows-приложение для организации настоящих значков рабочего стола в группы **Fences**.
Группы отображаются непосредственно на desktop Explorer, сохраняются между запусками
и продолжают работать при скрытом главном окне.

## Возможности

- Создание, переименование и удаление Fences.
- Drag за заголовок, resize за края/углы, collapse/expand прямо на desktop.
- Hover expand свёрнутой группы с возвратом ручного состояния после ухода курсора.
- Настоящие Explorer icons: штатные клики, double-click, multi-select, multi-drag
  и перенос значков или выделенной группы внутрь/наружу Fence. Это не WPF-копии.
- Скруглённые углы групп, плавная анимация сворачивания/раскрытия с попиксельной обрезкой значков
  внутри рамки Fence (через нативную C++ DLL `DesktopOrganizer.ShellHook.dll` в потоке рабочего стола Explorer).
- Прокрутка колёсиком мыши внутри компактных групп с индикатором полосы прокрутки.
- Quick-Hide переключается двойным кликом по свободному фону. Выберите место вне групп и физических позиций значков, в том числе при показе рабочего стола обратно. Скрытые через ShellHook элементы теряют выделение и фокус. После раскрытия выберите нужные значки заново.
- Контекстное меню заголовка Fence по ПКМ: свернуть/развернуть, настроить группу, создать новую, удалить.
- При подключённой `DesktopOrganizer.ShellHook.dll` свёрнутые группы скрываются мгновенно в `NM_CUSTOMDRAW`
  без изменения файлового атрибута `Hidden` и без вспышек при drop (если DLL недоступна, сохраняется
  резервный out-of-process режим).
- Кастомизация шрифта, размера, bold/italic, выравнивания и цвета заголовка;
  независимые цвета/прозрачность header, body и border, live preview и color picker.
- Длительности collapse/expand в Settings. Fence и значки используют общий animation
  progress. Раскрытие и сворачивание позиционируют значки выбранной группы;
  пользовательские данные не записываются на каждом кадре.
- UI **Forest** (0.4.0): страницы «Обзор», «Группы», «Правила», «Настройки»; тёмная и светлая темы
  (переключение в Настройках, по умолчанию как в Windows); баннер и мшистые значки категорий.
  Подробнее: [docs/UI-FOREST.md](docs/UI-FOREST.md).
- Страница «Правила»: все маски авто-сортировки списком, добавление/удаление и предпросмотр совпадений на рабочем столе.
- Кнопка «Лесной стиль» в редакторе группы применяет тёмно-зелёный вид к выбранной группе.
- Свёрнутые группы держат значки скрытыми до раскрытия. После ручного сворачивания
  быстрый повторный клик доступен, пока курсор остаётся на заголовке. Опция
  «Всегда скрывать значки свёрнутых групп» скрывает их и в этом случае.
- Трей: крестик скрывает окно, один клик показывает его. «Выход» сохраняет состояние,
  возвращает временно скрытые значки и корректно освобождает ресурсы.
- Autostart для текущего пользователя через HKCU Run, без прав администратора.
- Привязка Fence при перетаскивании: к краям экрана и к соседним Fence (Alt — без привязки).
- Авто-сортировка: в «Оформление группы → Авто-сортировка» задаются маски имён
  (`*.png; *.lnk; Steam*`); новые файлы на рабочем столе сами попадают в первую подходящую Fence.
- В резервном режиме локальные объекты могут получать атрибут Hidden. Облачные и неподтверждённые объекты остаются припаркованными.
  Закройте приложение через трей. Для аварийного возврата выполните `DesktopOrganizer.App.exe --RestoreHidden=true` с тем же каталогом данных.
  Для старого списка путей и незавершённых операций потребуется подтверждение каждого скрытого объекта. При `--Quiet=true` эти записи сохраняются, при неполном возврате код выхода 1.
  Журнал `hidden-icons.json` версии 2 привязан к пользователю Windows и идентификаторам файлов. После переноса объекта за пределы исходной папки верните его туда перед повтором.
- «Группы → Исправить общие ярлыки» переносит назначенные общие `.lnk` после подтверждения.
  Привязки сохраняются, оригиналы остаются в `shared-shortcut-backups` внутри папки данных.
  Перенос выполняется при наличии прав на исходный ярлык и свободного имени на личном рабочем столе.
- «Группы → Добавить поиск» создаёт перемещаемую кнопку поиска на рабочем столе.
  Она ищет ярлыки рабочего стола и меню «Пуск». Enter открывает результат, Esc закрывает окно.
- «Настройки → Обратная связь» открывает форму сообщения об ошибке в [GitHub Issues](https://github.com/saintose1/DesktopOrganizer/issues/new?template=bug_report.yml).
- Окно настроек создаётся только при открытии и освобождается при закрытии в трей (меньше памяти).
- Установщик без прав администратора и portable zip собираются `scripts/publish.ps1` и GitHub Actions.
- Язык интерфейса: русский или английский (Настройки → Язык), по умолчанию — язык Windows.
- JSON persistence, безопасная запись, обработка повреждённых данных,
  логирование и восстановление подключения после потери Explorer.

## Требования

- Windows 10/11 x64 с рабочим столом Explorer; приложение WPF, только для Windows.
- .NET 10 SDK для сборки (`global.json` допускает стабильные SDK 10.0.100 и новее в ветке 10.0).
- .NET 10 Desktop Runtime для запуска готовой framework-dependent сборки.
- При первом восстановлении зависимостей нужен доступ к NuGet.
- В меню desktop **Вид → Упорядочить значки автоматически** должно быть выключено.
- Для сборки DLL нужен MSYS2 UCRT64 g++ или MSVC в x64 Developer PowerShell. Задайте `-p:ShellHookCompiler=g++.exe` или `-p:ShellHookCompiler=cl.exe`. Без параметра приоритет у доступного cl.exe. Для автономной сборки DLL используйте `./src/DesktopOrganizer.ShellHook/build.ps1 -Compiler g++.exe`.

## Сборка и тесты

Откройте PowerShell в корне клонированного репозитория:

```powershell
dotnet restore DesktopOrganizer.sln
dotnet build DesktopOrganizer.sln -c Debug --no-restore
dotnet build DesktopOrganizer.sln -c Release --no-restore
dotnet test DesktopOrganizer.sln -c Debug --no-build
dotnet test DesktopOrganizer.sln -c Release --no-build
./scripts/publish.ps1 -Compiler g++.exe
```

MSBuild каждый раз собирает ShellHook в отдельном каталоге obj. Хеш DLL встроен в Infrastructure и проверяется до загрузки. Локальный publish проверяет PE, импорты, экспорты и ZIP. Ключ `-RequireInstaller` требует Inno Setup 6, путь можно указать через `-Iscc`. Публичный выпуск требует защищённого тега `v<Version>`, environment `release`, секретов `SIGNING_PFX` (base64) и `SIGNING_PASSWORD`, переменной `RELEASE_THUMBPRINT`. Без них подписанный выпуск не создаётся. В provenance указаны ревизия, инструменты и хеши.

Для `v0.1.0` проверены обе конфигурации: **0 ошибок/предупреждений,
303 теста проходят в каждой**. Unit tests не заменяют проверку настоящих mouse/OLE
жестов, визуальной плавности и конкретной конфигурации Explorer.

После точечных исправлений Explorer integration проверены Debug/Release и **360 тестов
в каждой конфигурации**. Проверки на настоящем Explorer включают создание desktop item,
удаление/уплотнение, rename, изоляцию обычного перемещения и восстановление состояния.
Границы этих API-проверок и ручной checklist: [Explorer stabilization](docs/STABILIZATION-EXPLORER-20261017.md).
Отдельно воспроизведён native OLE reflow скрытых значков и добавлен адресный возврат
вытолкнутых items в прежнюю парковку: [Native OLE parking](docs/FIX-NATIVE-OLE-PARKING.md).
Для короткой post-drop вспышки ускорены чтение текущих позиций и обработка отпускания мыши;
исчезновение видимого flash ещё требует физической проверки. Для чёрных областей с
Wallpaper Engine удалён layered/color-key режим Explorer ListView; используется его
штатная прозрачность и native input. Проверки и ограничения:
[Native wallpaper composition](docs/FIX-WALLPAPER-NATIVE-COMPOSITION.md).
Возврат вытолкнутых Explorer значков в parking сделан устойчивым (без «застывания»),
реакция на drop ускорена; idle-опрос Explorer снижен с 250 ms до 2 s:
[Post-drop flash](docs/FIX-DROP-FLASH-REDRAW-HOLD.md). Возврат скрытых объектов и позиций при завершении сеанса требует проверки на стенде.

Журнал возврата `parked-icons.json` версии 2 сохраняет план до перемещения. Приложение читает старый массив координат. При неполном возврате записи остаются для следующего запуска. Перед откатом на старую версию завершите приложение через трей и сохраните резервную копию профиля.

Состояние временно отключённой сетки и перерисовки хранится в `shell-view.json`. Возврат применяется только при совпадении процесса Explorer, времени его старта и окон представления. При зависании Shell служба удерживает удалённый буфер до завершения вызова.

## Изолированные проверки

В одном сеансе Windows только одна копия может управлять рабочим столом независимо от каталога данных. Устанавливайте DLL и приложение из одной сборки. Версия 2 протокола не использует общую память версии 1.

Для проверки окна используйте `--NoDesktop=true --StorageDirectory <отдельная папка>`. Без пути создаётся отдельный временный профиль. Режим открывает только окно, без трея, автозапуска, миграции, восстановления файлов и подключения к Explorer. Не совмещайте его с `--RestoreHidden=true`.
Для Benchmarks и изменяющих рабочий стол проб Diagnostics первый аргумент — `--isolated-session`. Он подтверждает, что вы используете отдельный тестовый сеанс Windows. Пробы работают с настоящей оболочкой, запускайте их только в тестовой ВМ после выхода из продукта.

## Запуск

Повторный обычный запуск возвращает окно из трея для той же папки данных, учётной записи, сессии Windows и режима. `--Quiet=true`, `--StartInTray=true` и команды восстановления не вызывают окно. Если Windows ограничивает передачу фокуса, выберите открытое окно на панели задач.

```powershell
dotnet run --project src/DesktopOrganizer.App -c Release
```

После сборки запускайте EXE напрямую или создайте на него обычный ярлык Windows:

```powershell
& ./src/DesktopOrganizer.App/bin/Release/net10.0-windows/DesktopOrganizer.App.exe
```

Запуск сразу в трее:

```powershell
& ./src/DesktopOrganizer.App/bin/Release/net10.0-windows/DesktopOrganizer.App.exe --StartInTray=true
```

На странице **Fences** создайте группу и настройте внешний вид. Позицию и размер
меняйте мышью на desktop. Перенесите значки в её тело: header/рамка принимают
ввод Fence, content пропускает штатный ввод Explorer. На странице **Settings**
доступны autostart, hover expand и длительности анимации.

Закрытие окна сохраняет процесс в трее. Для полного завершения выберите
**ПКМ по значку трея → Выход**; перед заменой сборки завершайте приложение так же.
Автозапуск привязан к пути EXE. После переноса portable-копии включите его в настройках и подтвердите замену. При слишком длинном пути недоступна только эта настройка.
Перед обновлением или удалением выберите **Выход** в трее. Установщик проверяет восстановление значков и свойств Проводника. Если приложение занято или возврат не подтверждён, сохраните старую установку и журналы. Устраните причину и повторите попытку. Установщик не перезапускает Проводник. Старая занятая версионная DLL может остаться до следующего обслуживания. При блокировке удаления выйдите из сеанса Windows и повторите после входа. Для дополнительных профилей завершите восстановление с их собственным каталогом данных.
Установщик: `DesktopOrganizer-<версия>-setup.exe` из GitHub Releases или `scripts/publish.ps1`.

## Данные и приватность

Автономные проверки `DesktopOrganizer.Diagnostics --self-test` и `DesktopOrganizer.Benchmarks --ui-self-test` не подключаются к рабочему столу. Реальные smoke-сценарии запускайте с `--isolated-session` только в одноразовом профиле. Для сохранения изображений в Benchmarks после этого флага явно добавьте `--include-images`. Закройте приложение в том же сеансе. Для проверки после аварийного прерывания сравните исходный снимок с инвентарём после восстановления и проверьте оставшиеся тестовые файлы. Не удаляйте файлы только по префиксу имени.

Новые локальные снимки позиций содержат `Complete`, `Count`, `Positions`. Восстановление также принимает старые массивы. Неполное перечисление или пропавший объект блокируют замену снимка.

В журнал записываются этап, компонент, числовые показатели и тип ошибки с HRESULT. Для публичного отчёта сначала просмотрите вывод `DesktopOrganizer.Diagnostics --report-preview`. В нём только версия, сборка Windows и количество поверхностей. Файлы позиций содержат пути и нужны для локального восстановления. Снимки экрана могут захватить другие приложения. Получайте их только явной командой в изолированном профиле и не публикуйте без проверки. Старые логи предыдущих версий могут содержать личные данные.

По умолчанию группы, settings, recovery journals и логи находятся в
`%LOCALAPPDATA%\DesktopOrganizer`. Для проверки без изменения основного профиля:

```powershell
dotnet run --project src/DesktopOrganizer.App -- --StorageDirectory "$env:TEMP/DesktopOrganizer-manual-check"
```

GitHub используется как **приватный backup исходников**. Пользовательские
`fences.json`, settings, логи, dumps, `.tools`, SDK/cache и результаты проверок
исключены из Git. При необходимости отдельно сохраните папку профиля пользователя.

## Архитектура

- `DesktopOrganizer.Core` — immutable models, validation, чистая геометрия и расчёт прокрутки.
- `DesktopOrganizer.ShellHook` — нативная C++ Win32 DLL (сборка для x64) для `SetWindowSubclass` на `SHELLDLL_DefView`/`SysListView32`, `NM_CUSTOMDRAW` скрытия/обрезки, скролла и Quick-Hide.
- `DesktopOrganizer.Infrastructure` — JSON, Windows settings, Win32/Shell COM interop и `ShellHookBridge`.
- `DesktopOrganizer.App` — WPF/MVVM, DI, presentation, страницы и tray lifecycle.
- `tests/DesktopOrganizer.Tests` — unit/contract и сквозные нативные `SysListView32` tests.
- `tools/` — исходники диагностических, benchmark и branding utilities;
  их локальные outputs не входят в repository.

Приложение не подменяет Explorer, использует нативную DLL в процессе Explorer и не создаёт полноэкранный overlay. При неподтверждённом возврате из обработчика отключённая DLL может оставаться загруженной до завершения Explorer.

## Ограничения и checkpoints

Иерархия Explorer зависит от Windows; неизвестная конфигурация может давать
Disconnected. Shell API не гарантирует атомарный compositor commit между процессами.
Настоящие значки при анимации появляются/скрываются целиком, без fade или частичного
обрезания; частота зависит от нагрузки Explorer. Mixed-DPI и полный logout/login
с autostart требуют проверки на конкретном компьютере.

- `v0.1.0` — checkpoint с Lavender HUD, customization, tray и animation polish.
- `pre-ui-redesign-stable` — сохранённая точка возврата до редизайна интерфейса.
- `pre-explorer-stabilization-20261013` — локальная точка возврата перед исправлением
  wallpaper composition, удаления элементов и изоляции desktop drag.
- [Roadmap](ROADMAP.md), [Forest UI](docs/UI-FOREST.md), [прежний UI Lavender HUD](docs/UI-DESIGN-MAGICPATH.md),
  [animation pipeline / checklist](docs/FENCE-ANIMATION-PIPELINE.md),
  [tray lifecycle](docs/MILESTONE-TRAY.md), [Explorer rendering](docs/MILESTONE-RENDERING.md).

Milestone reports в `docs/` сохранены как история разработки; описание старого UI
в них относится к соответствующему этапу.
