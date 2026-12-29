# Roadmap

## Статус текущей ветки

[Режимы и ограничения](README.md#modes) · [Восстановление](docs/RECOVERY.md) · [Приёмка пакета](docs/RELEASE-CHECKLIST.md) · [CI по ревизиям](https://github.com/saintose1/DesktopOrganizer/actions/workflows/build.yml)

Версия в исходниках — 0.8.1. Для проверки конкретной сборки сопоставьте SHA исходной ревизии в provenance с результатом CI. Числа тестов в архиве относятся только к старым ревизиям. Открытые проверки ниже остаются условиями выпуска 1.0.

| Область | Реализовано | Локальные проверки и границы API replay | Физическая приёмка текущей ветки |
|---|---|---|---|
| ShellHook x64 | Подключение по умолчанию, протокол v2, NM_CUSTOMDRAW, прокрутка, Quick-Hide | Скрытые окна теста и настоящий SysListView32 в процессе тестов. Реальный Explorer не использовался | Открыта |
| Резервный режим | Парковка, атрибут Hidden с проверкой файлов, журнал возврата | Контракты, ошибки журналов, локальные файлы. Нет replay живого рабочего стола | Открыта |
| Группы и правила | Меню заголовка, скруглённые углы, оформление, перенос, маски | Геометрия, события, сверка назначений. Нужен настоящий OLE | Открыта |
| Neutral Graphite Dark и Neutral Light | Новые значки приложения, трея и категорий, карта, клавиатура и RU/EN | WPF без показа окна, размеры и векторные ресурсы, сценарии смены языка | Открыта |
| Выход и обслуживание | Обычный выход, восстановление, установщик, ZIP и встроенный проверщик/установщик обновлений | Проверки журналов, парсер GitHub Releases, SHA-256, откат portable-обновления, сборка и статическая сверка пакета. Требуются физические установка, автообновление и удаление | Открыта |

Отдельно остаётся решение о поддержке других архитектур Windows. Не считать исторические результаты подтверждением отсутствия вспышек, зависаний, OOM или безусловной выгрузки DLL.

## Открытые проверки

- [ ] Повторить длительный тест с Wallpaper Engine и обычными обоями. Сравнить память, USER/GDI, DWM, отклик и восстановление после потери оболочки. Отдельно воспроизвести [инцидент с невидимым рабочим столом](docs/EXPLORER-EXIT-RECOVERY.md) на ВМ. Проверить и видимость, и клики.
- [ ] Сверить иконки в Explorer, установщике, меню «Пуск» и трее после обновления. Проверить комплект на чистой Windows без установленного .NET.
- [ ] Снять на ВМ сопоставимые Debug и Release замеры по [протоколу](docs/PERFORMANCE.md). Устаревший константный ноль SetWindowPos не считать измерением.

- [ ] Проверить повторный запуск из трея в отдельной сессии, фокус, разные профили, смену языка при пустом выборе и видимость ошибок в RU/EN.

- [ ] Повторить в одноразовых профилях с 0/3/52/520 объектами native и fallback, завершение тестового хоста извне, сверку идентификаторов и позиций после восстановления.

- [ ] Проверить обезличенный вывод --report-preview и отдельные opt-in режимы захвата в изолированном профиле.

- [ ] Проверить Ctrl+K, Tab, Narrator, совпадающие имена ярлыков, перенос окна между мониторами и ввод в RU/EN при масштабе 125–200%.

- [ ] Проверить Graphite Dark, Neutral Light, контрастные темы Windows, обновление трея и отключённые анимации на Windows 10/11.

- [ ] Проверить события внешнего OLE, rename и задержку создания файла, многоэлементные переносы и KFM при смене состояния облака.

- [ ] Проверить на NTFS блокировки и аварийный обрыв при замене профиля и возврате из .previous.

- [ ] Проверить на ВМ обновление с v0.7.0, встроенное обновление из Настроек (для Setup с `/WAITPID`/`/RELAUNCH` и для переносимого ZIP) и повтор той же версии, отмену и отказ копирования, занятую ShellHook, выход из трея из Quick-Hide, повреждённые журналы, отключённый Explorer, тихое удаление и чужую запись Run. Проверить возврат старого комплекта, отсутствие рестарта оболочки и очистку освобождённых версионных DLL.

- [ ] Проверить чистую матрицу CI на MSVC и UCRT64, защищённый тег и Authenticode с реальным сертификатом. Сверить хеши DLL до подписи, после publish, распаковки и установки.

- [ ] Проверить перенос общих ярлыков в двух профилях с разными ACL, перенаправленными папками, ADS и сбоем после изменения привязки. Проверить откат preview одной группы при переносе другой.

- [ ] Проверить физические координаты при 150% + 100% слева, смену только DPI и обрыв RDP во время capture. Проверить возврат предпочтительных позиций после reconnect, видимость и остаток журнала при нехватке ячеек.

- [ ] Проверить scroll и drop на ВМ у границ 64/65 групп, 2048/2049 элементов, смену размеров значков и одновременное возвращение Hidden.

- [ ] Проверить WM_PAINT, WM_PRINT и Peek, ошибки GDI, клип и thumb при drag/resize и параллельной анимации. Сверить число реальных вызовов Shell для полного финального кадра и пустой группы.

- [ ] На стенде проверить смену ListView с тем же числом элементов, потерю ShellHook при Quick-Hide и прокрутке, повтор TaskbarCreated и отмену выхода Windows до и после подтверждения WPF.

- [ ] Проверить hidden-icons.json v2 при завершении сеанса, изменении статуса Cloud Files, перенаправленном Desktop и обновлении со старого списка путей. Сверить остаток, код возврата и подтверждение в UI.

- [ ] Проверить выбор и команды Explorer на ВМ с одноразовыми файлами. Матрица включает Quick-Hide, collapse, scroll, Ctrl+A, Shift, ввод по имени, Enter, F2, Delete, рамку, меню, OLE и UI Automation. Сопоставить выделение и фокус с реальной областью показа. Проверить возврат Quick-Hide на отрицательных координатах.

## Обратная связь

- [x] Кнопка в настройках открывает существующую форму сообщения об ошибке в GitHub Issues.

## Архив этапов разработки

Далее сохранены сведения о прежних версиях и планах на момент каждого этапа. Архивные команды могут обращаться к живому рабочему столу. Для новых испытаний пользуйтесь только текущими инструкциями выше.

<details>
<summary>История разработки и прежние результаты</summary>

## Стабилизация Explorer — октябрь 2026

- _План этапа._ Критический exit/crash incident: после исчезновения процесса остаётся невидимый и mouse-transparent desktop layer. Пользовательский desktop восстановлен однократным разрешённым restart Explorer без изменения 65 позиций; причина завершения и предотвращение повторения ещё не подтверждены: [recovery](docs/EXPLORER-EXIT-RECOVERY.md).
- [x] Удалён layered/color-key режим Explorer ListView и обходной mouse forwarding; native parent-backed transparency сохраняет wallpaper, body и прямой Explorer input. Debug/Release — 360 tests, 0 warnings/errors: [исправление](docs/FIX-WALLPAPER-NATIVE-COMPOSITION.md).
- [x] Пользователь подтвердил native marquee, перенос обычного значка, повторный collapse/expand и выход новой native-composition сборки: обои, значки и ЛКМ/ПКМ после выхода работают.
- _План этапа._ Длительная работа с Wallpaper Engine и отдельное подтверждение physical multi-icon OLE drag новой сборки; причина прежнего OOM остаётся открытой.

- [x] Локальная точка возврата `pre-explorer-stabilization-20261013`, пользовательские данные сохранены отдельно.
- [x] Активация прозрачности ListView после создания/render/Z-order собственных поверхностей; обратимое восстановление исходных свойств.
- [x] Восстановление сброшенных Explorer background/styles без записи позиций и без repaint исправного состояния.
- [x] Shell create/delete/rename notifications; удаление только после подтверждения отсутствия, уплотнение только изменившейся группы.
- [x] Неполные snapshots не заменяют последний пригодный cache и не сбрасывают assignments; transient read не завершает живую Shell session и не восстанавливает grid посреди drag.
- [x] Drop layout ограничен изменившимися группами; обычный outside drop не пишет Fence JSON.
- [x] Настоящий пользовательский drag подтвердил: Explorer переносит parked items в видимую сетку; отрицательная и положительная парковка одинаково нормализуются.
- [x] Адресный возврат только вытолкнутых, не перетаскивавшихся items свёрнутых групп в их прежние координаты, в общей drop transaction без Arrange/JSON.
- [x] Debug/Release: 359 tests, 0 warnings/errors; regression для наблюдавшегося OLE reflow, сохранности обычного drop point и отмены idle read при новом жесте.
- [x] Пользователь подтвердил устранение постоянного выпадения после исправления parking lifecycle: [проверка](docs/FIX-NATIVE-OLE-PARKING.md).
- _План этапа._ Убрать короткую вспышку между native OLE reflow и parking commit.
- [x] Ускорен post-drop snapshot через проверенные Shell identities; idle inventory read отменяется при press, release обслуживается с Input priority. Физическое отсутствие flash ещё не подтверждено.
- [x] Повторный native smoke больше не воспроизводит чёрный фон при startup surfaces после удаления color key; дальнейшая физическая/длительная проверка остаётся выше.
- [x] Debug/Release: 0 warnings/errors, 350 tests; actual Shell/API smoke и восстановление всех 65 исходных позиций.
- _План этапа._ Подтверждение реальными mouse/OLE gestures с Wallpaper Engine: новый ярлык, обычный drag рядом с expanded/collapsed Fences, multi-drag и hover.
- Отчёт и оставшиеся ручные проверки: [Explorer stabilization](docs/STABILIZATION-EXPLORER-20261017.md).

## Приватный checkpoint v0.1.0

- [x] README приведён к текущему Lavender HUD UI, customization, tray/autostart и animation pipeline.
- [x] Пользовательское состояние, логи, dumps, SDK/cache и временные outputs исключены из Git.
- Существующий `pre-ui-redesign-stable` сохраняется как точка возврата до UI.
- Commit/tag `v0.1.0` предназначены для приватного source backup, без installer или публичных binaries.

## Быстрый hover Fence

- [x] Искусственные задержки временного раскрытия и сворачивания убраны (0 мс); один переход через Dispatcher без native timer floor.
- [x] Повторные mouse move не перезапускают неизменившийся deadline.
- [x] Сохранены защита активных gestures и ручное collapsed state.

## Анимация collapse/expand

- [x] Плавная высота stable native surfaces с ease-in/out, без изменения нормальной высоты модели.
- [x] Независимые длительности раскрытия/сворачивания 0–3 с в Settings; 0 отключает анимацию.
- [x] Сохранение в settings.json, совместимость с прежними настройками без новых полей.
- [x] Настоящие icons и Fence используют один DWM progress/easing; один bulk/targeted redraw на изменившийся кадр.
- [x] Локальный slide/reveal и parking по целым glyph bounds, без изменения region чужого ListView.
- [x] Убран неустойчивый animation viewport; совместимость с legacy recovery journal сохранена.
- [x] Collapse завершает Shell hide при уходе последнего glyph; в последних кадрах только Fence height, без отложенного Shell finish.
- [x] Prepared Shell identities/coordinates, без SetRedraw(false) и JSON на кадрах; persistence после verification.
- [x] Убран повторный SetRedraw(true) на кадрах: одно завершение на transition, без двойного Explorer repaint.
- [x] Тесты easing, длительностей, сохранения, Dispatcher completion/cancellation и ошибок renderer.
- _План этапа._ Физическая проверка плавности hover/кнопки, icon gestures и Win+D после анимации.
- [x] Animation cadence от DWM при скрытом WPF окне; coalescing очереди и абсолютное cubic easing.
- [x] Cached height-only native presentation: без WPF rasterization и роста DIB; пустой Fence без Explorer repaint.
- [x] Измерение 0,15/0,25/0,4 с, FPS/интервалов, ULW/region времени и количества repaint.
- [x] Тесты coalescing, ошибок clock, поздних callbacks и абсолютной геометрии при дробных координатах/DPI.

## Новый UI — Lavender HUD / MagicPath

- [x] Приватный MagicPath-проект, референс и dog branding на canvas.
- [x] Прототипы Fences и Settings, сборка и осмотр превью.
- [x] Исходные branding/reference assets сохранены в проекте.
- [x] Пользовательское согласование Lavender HUD.
- [x] Перенос в WPF: navigation, reusable theme resources, MVVM Settings.
- [x] Настоящий current-user autostart с чтением Windows state; GUI enable/readback/disable.
- [x] Multi-size application/tray ICO и подключение к EXE/window/taskbar/tray.
- [x] Debug/Release: 0 warnings/errors, 223 tests в каждой конфигурации. UI create/edit/restart, Settings, resize, hide/show проверены.
- _План этапа._ Финальная физическая проверка tray single click, Win+D, OLE multi-drag и всех desktop жестов после UI.

## Трей перед редизайном UI

- [x] Постоянный native notification icon, один клик для существующего MainWindow.
- [x] Крестик скрывает окно; desktop integration продолжает работать.
- [x] Native menu «Открыть DesktopOrganizer» / «Выход».
- [x] Graceful exit: завершение операций, возврат parked icons, освобождение Explorer properties.
- [x] Unit tests lifetime; manual checklist в docs/MILESTONE-TRAY.md.
- [x] Подготовлено проверенное состояние для stable commit и tag `pre-ui-redesign-stable`.
- [x] Редизайн главного UI по согласованному MagicPath Lavender HUD.

## Этап 1 — Каркас

- [x] Solution и проекты Core, Infrastructure, App.
- [x] Ссылки между проектами с независимым Core.
- [x] WPF-окно и основа MVVM.
- [x] Generic Host и Dependency Injection.
- [x] Файловое логирование с ротацией.
- [x] Общие настройки сборки, .gitignore и документация.
- [x] Успешная проверка `dotnet build` (SDK 10.0.401; 0 ошибок, 0 предупреждений).

## Этап 2 — Модель и настройки

- [x] Уточнить сценарий: создание, изменение, удаление, восстановление после перезапуска.
- [x] Модель Fence и правила имени, координат и размеров в Core.
- [x] JSON-хранилище групп в Infrastructure, безопасная замена файла.
- [x] Сохранение повреждённого JSON отдельно и предупреждение в UI.
- [x] Тесты модели, ViewModel и хранения: 41 тест, все проходят.

## Этап 3 — UI групп

- [x] Реализовать создание, переименование и удаление групп.
- [x] Добавить редактирование X/Y/Width/Height и сохранение применённых изменений.
- [x] Добавить команды ViewModel и проверки ввода.
- [x] Проверить сценарий в WPF: две группы, изменение, удаление, перезапуск и повреждённый JSON.
- Позднее добавлены оформление и размещение групп.
- _План этапа._ Проверить клавиатурную навигацию, DPI и несколько мониторов.

## Этап 4 — Интеграция с рабочим столом

- [x] Исследовать native child/layered windows вместо reparent WPF или fullscreen overlay.
- [x] Интерфейс Core, изолированный Win32 discovery/host в Infrastructure/Interop.
- [x] Проверка HWND/class/PID/parent, диагностика Progman/WorkerW/DefView/icon list.
- [x] Отдельная desktop surface для каждого видимого Fence и live-синхронизация.
- [x] Автоматический повторный discovery раз в 2 секунды и восстановление surfaces в коде.
- [x] Проверка реального desktop, Show Desktop, создания/изменения/удаления и перезапуска приложения.
- [x] Manual checklist и read-only диагностика HWND/стилей/реальных экранных пикселей.
- [x] Сборка без ошибок/предупреждений, все 50 тестов проходят.
- _План этапа._ Проверить восстановление после реального перезапуска Explorer.
- _План этапа._ Проверить конфигурацию WorkerW, mixed DPI и несколько мониторов.
- [x] Чтение/организация иконок вынесены в отдельный запрошенный milestone этапа 6.

## Этап 5 — Интерактивные desktop Fences

- [x] Drag за header без пересоздания HWND и bitmap при перемещении.
- [x] Resize всех краёв/углов, стандартные курсоры, минимум 180 × 90 DIP.
- [x] Общая геометрия header actions для rendering и hit testing.
- [x] Collapse/expand, IsCollapsed в JSON, Height хранит нормальную высоту.
- [x] Live preview в модели; одна запись после interaction; rollback при отмене/ошибке.
- [x] Мониторные work areas, отрицательные координаты, защита доступности заголовка.
- [x] Build: 0 ошибок/предупреждений; 82 теста, включая geometry DPI и persistence.
- [x] Запуск, реальная desktop surface, native parent/стили и восстановление после запуска.
- _План этапа._ Подтвердить мышью drag, все 8 resize handles, collapse/expand и restart после жестов.
- _План этапа._ Реальные 125/150%, несколько мониторов, Win+D и Explorer restart во время gesture.
- [x] Пользователь запросил следующий отдельный milestone desktop icons.

## Этап 6 — Производительность и настоящие desktop icons

Функциональность реализована, программные проверки реального Explorer проходят.
Ручной acceptance ещё не закрыт; checklist в docs/MILESTONE-ICONS.md.

- [x] Измерения исходного pipeline и отчёт docs/PERFORMANCE.md.
- [x] Кеши DPI/геометрии, лёгкий native drag, WPF rasterization только заголовка.
- [x] Прозрачное тело и region hole; input тела достигает SysListView32.
- [x] Настоящий ListView reader, data-only remote memory, Shell stable identities.
- [x] Позиционирование через IFolderView2 на STA worker, coalescing move batches.
- [x] Post-drop assignment/removal/transfer без перехвата штатного OLE Explorer.
- [x] Grid, совместное движение, resize relayout, offsets и JSON migration.
- [x] Временное отключение Explorer snap-to-grid и штатное восстановление настройки.
- [x] Debug Mean/Max/Updates/sec после gesture, без per-pixel logging.
- [x] 112 unit tests: assignment, matching, transforms, grid, resize, migration, rollback, selection regression.
- [x] Реальный Explorer при 150%: три ярлыка, move/resize/collapse/restore/removal;
  исходные позиции после smoke восстановлены.
- [x] Полный повторный запуск App, две группы и две настоящие иконки восстановлены.
- _План этапа._ Реальные быстрые mouse gestures, восемь resize handles, OLE drop и запуск иконки.
- _План этапа._ Win+D, реальные 100/125%, mixed DPI, WorkerW и Explorer restart.

## Этап 7 — Визуальная стабильность и синхронизация

- [x] Воспроизведён ghosting старого GDI frame с 10 настоящими icons.
- [x] Body/frame — стабильные layered HWND; uniform body ниже Explorer icon layer.
- [x] Обратимая прозрачность ListView, recovery исходных properties после crash.
- [x] Shell SetRedraw(true), DeferWindowPos собственных HWND, один clipped damage HRGN.
- [x] Dedicated desktop collapse/expand: positioning/repaint → verify → persist, rollback.
- [x] Return journal заранее, без JSON/recovery записи в visual critical path.
- [x] Агрегированные Debug update/icon/repaint/latency metrics, без frame logging.
- [x] Debug/Release: 0 warnings/errors; 146 тестов зелёные.
- [x] Actual Explorer API replay: empty/10 icons, drag/resize, collapse/expand, restart;
  исходные позиции и ListView properties восстановлены после проверки.
- [x] Просмотрены реальные снимки: single current frame, uniform alpha, icons следуют за Fence.
- _План этапа._ Подтвердить физические быстрые gestures, OLE in/out, double click и субъективную
  синхронность на мониторе по docs/MILESTONE-RENDERING.md.
- _План этапа._ Другие Explorer builds, реальные 100/125%, mixed DPI, WorkerW, crash/restart Explorer.

## Этап 8 — Подготовка к выпуску

Текущий stabilization: docs/STABILIZATION-EXPLORER-GESTURES.md.

- [x] Explicit Explorer gesture state; captured actual Shell selected set и общий group drop target.
- [x] Multi-drag in/out: весь dragged set, один affected layout proposal и commit.
- [x] Shared pre-DOWN selected set/initial positions; Shell hit-test различает пустой desktop и прозрачное место внутри icon.
- [x] Стабильный ListView backing во время marquee; без Fence свойства не меняются.
- _План этапа._ Подтвердить native marquee pixels физическим жестом: A/B 0–6; новый основной режим — native outline.
- [x] Final read/layout/bulk внутри короткой STA redraw lease; readback/journal/save после redraw.
- [x] Удалены per-item fallback и повторные bulk writes при успешном post-drop; timestamps включают composition repaint.
- [x] Native lease/property и five-item positioning probes с восстановлением.
- [x] Обычный пустой desktop click не переключает composition; marquee guard только после drag threshold.
- [x] Selective NOREDRAW Z-order batch; immediate reorder correction, без повторной foreground activation.
  Native probe: 8 ListView raises / 2 Fence, 0 extra repaint/bitmap presents; обычный click подтверждён пользователем.
- [x] Пользователь подтвердил: обычный пустой desktop click больше не вызывает мигание.
- [x] Убрано переключение wallpaper/color-key backing при marquee в основной сборке.
  Native outline активен на период background selection; 0 наших composition redraw.
  Tradeoff — отсутствие полупрозрачной заливки selection rectangle.
- [x] Property probe: меняется только double-buffering bit; repeat/cancel/disable/shutdown restore.
- [x] API regression нового режима: empty/10 icons, drag/resize/collapse/restart;
  все 54 позиции и исходные свойства восстановлены. Debug/Release: 0 warnings/errors, 206 tests.
- [x] Пользователь подтвердил: marquee больше не мигает при постоянном outline.
- [x] Исправлена регрессия icon drag от постоянного отключения двойной буферизации:
  buffer включён для icon/OLE/positioning; scoped outline готовится до native DOWN.
- [x] No-op/assignment-only drop: 0 bulk, 0 redraw; изменяемый layout — 1 bulk/1 redraw.
  Freeze только на positioning, без enumeration/layout. Реальный probe ~4,7 ms.
- [x] Debug/Release 0 warnings/errors; 207 tests. API smoke: assignment/grid,
  drag/resize/collapse/restart/drop-out; все 54 исходные позиции восстановлены.
- _План этапа._ Physical acceptance новой сборки: marquee без регрессии, single/multi icon
  drag desktop/Fence in/out без видимого flash, обычные клики.
- [x] GetSelection/IShellItemArray вместо пропускающего items обхода GetSelectedItem;
  реальный probe: 0,1,2,3 → полный set из 4, anchor и initial positions, пустой set без ошибки.
- [x] Regression: узкий Fence принимает 6 spread-out items целиком, высота растёт для всех rows; общий drop out.
- [x] Debug/Release: 0 warnings/errors; 206 tests в каждой конфигурации.
- [x] Actual API rendering regression: empty/10 icons, drag/resize/collapse/restart;
  полный snapshot 54 icons и original properties восстановлены после проверки.
- _План этапа._ Manual acceptance: native marquee pixels, group OLE in/out, blink, double click,
  collapse/restart и быстрые реальные Fence gestures. Milestone не закрыт до подтверждения
  сценариев A–D реальной мышью. API replay не считается этим acceptance.

Текущее точечное исправление input: docs/FIX-EXPLORER-SELECTION.md.
Повторное исправление: async Raw Input handoff заменён узким WH_MOUSE_LL router,
с маршрутизацией только пропущенного DOWN до DefView. После сообщения пользователя
о застывании курсора удалено подавление WM_MOUSEMOVE/UP; captured Explorer получает
настоящие события. Debug/Release build без warnings/errors, 174 unit tests и
headless native hook lifecycle проходят. Отдельная GUI-копия и реальная surface
проверены; Explorer рамка выделения и multiple-icon drag проверяются пользователем.

- _План этапа._ Добавить интеграционные проверки и диагностику.
- _План этапа._ Проверить производительность и доступность UI.
- Позднее добавлены скрипт упаковки, установщик и руководство обновления.

Post-drop flash и застывание припаркованных значков: устойчивый re-park, быстрая реакция
(docs/FIX-DROP-FLASH-REDRAW-HOLD.md). Здесь указан исторический период опроса. Сейчас проверка хоста и инвентаризации раздельны.
- _План этапа._ Физически подтвердить отсутствие вспышки при drop и поведение при удалении.

## 0.2.0 — 7 ноября 2026

- [x] Ручное восстановление скрытых значков `--RestoreHidden=true`. Установка и удаление требуют отдельного подтверждения готовности через `--PrepareForMaintenance=true`.
- [x] Окно настроек создаётся по требованию и освобождается при закрытии в трей.
- [x] Привязка Fence к краям экрана и соседним Fence; авто-сортировка новых файлов по маскам.
- [x] MIT License, GitHub Actions (build/test/publish/installer), Inno Setup (per-user), README EN.
- [x] Координатор разнесён на partial-файлы (drop, concealment, transitions, auto-sort).
- Позднее в ShellHook добавлены прокрутка и обрезка значков в NM_CUSTOMDRAW.
- Позднее реализованы Quick-Hide и меню заголовка. Приёмка на нескольких мониторах остаётся открытой.
- _План этапа._ Автообновление (после первых релизов на GitHub).

## 0.3.0 — 7 ноября 2026

- [x] Английский язык интерфейса: таблица переводов в Core, `{l:Tr}` для XAML, переключение на лету,
  выбор в Настройках (по умолчанию — язык Windows). Тест не даёт оставить строку без перевода.

## 0.4.0 — Лесной интерфейс (17 ноября 2026)

- [x] Референсы из ChatGPT (`design/refs/`): экраны, баннер, листы значков и мха. Ассеты вырезаны в `Assets/Forest`.
- [x] Темы Forest Dark/Light на DynamicResource, `ThemeManager`, настройка темы (как в Windows / светлая / тёмная) в `settings.json`.
- [x] Новая оболочка: заголовок окна, боковое меню, страницы «Обзор», «Группы», «Правила», «Настройки».
- [x] «Обзор»: баннер, статистика со склонением, карточки групп, поиск, переход в группу по клику.
- [x] «Правила»: список масок всех групп, добавление/удаление, предпросмотр совпадений.
- [x] «Лесной стиль» для выбранной группы и живой предпросмотр группы в редакторе.
- [x] `--NoDesktop=true` для проверки окна без служб рабочего стола и трея. Отдельная память каждого ShellHook, ручные desktop smoke только с `--isolated-session`. Физическая проверка в тестовой ВМ ещё нужна.
- [x] Release: 0 предупреждений/ошибок, 400 тестов; GUI проверен на копии данных в обеих темах и на английском.
- [x] Иконки приложения и трея в стиле Forest (векторный папоротник, 8 размеров).
- [x] Быстрое повторное раскрытие свёрнутой группы, пока указатель остаётся на её заголовке.
- [x] Сворачивание: quadratic ease-out вместо ease-in-out; анимации окна (`Views/Motion`) с учётом настроек Windows.
- _План этапа._ Физически проверить мгновенное раскрытие наведением и кликом, drop рядом со свёрнутой группой, перетаскивание из другого окна.
- _План этапа._ Физически проверить группу с «Лесным стилем» на рабочем столе поверх обоев и Wallpaper Engine.
- _План этапа._ Раздел «Профили» из референса: нужна реальная реализация (сохранение/применение раскладок), пока не добавлен.
- _План этапа._ Debug-сборка перед коммитом (при работе приложения из bin/Debug файлы заблокированы).

## Системная интеграция и плавность Fences

- [x] Стабильные парковочные слоты при переключении групп. Анимация и мгновенный переход передают в Shell только значки своей группы.
- [x] Точечная перерисовка использует поиск по Shell identity без копирования всего снимка рабочего стола на каждом кадре.
- [x] Shell/API smoke с двумя группами подтвердил размер позиционных пакетов и неизменные координаты припаркованного значка соседней группы.
- [x] Подготовка анимации читает актуальные позиции и границы только выбранной группы. На реальном Explorer чтение 1–2 значков заняло 0,58–1,23 мс, полный fallback после удаления тестового элемента — 23,87 мс. Это время чтения, а не задержка до первого показанного кадра.
- [x] На реальном Explorer подтвердить выборочное чтение до и после перехода без повторного позиционирования. Соседняя группа сохранила свои координаты.
- [x] Измерить переходы 0,15/0,25/0,4 с с 1, 5 и 12 временными элементами Explorer. Все 18 сценариев прошли, исходные координаты рабочего стола подтверждены после очистки.
- [x] Измерить восстановление скрытого атрибутом элемента: 651 мс в проверке, из них около 625 мс между уведомлением Shell и появлением элемента в снимке.
- [x] Раскрытие двигает первый ряд на видимое расстояние. Значки, ранее убранные атрибутом Hidden, также участвуют в общем переходе после того, как Explorer вернёт их в представление.
- [x] Обычный drop читает позиции только назначенных значков свёрнутых групп при стабильном снимке Explorer. При изменении состава рабочего стола используется проверенное полное чтение.
- [x] Убрано фоновое восстановление всех свёрнутых значков после паузы. Скрытые элементы возвращаются по запросу на раскрытие конкретной группы.
- _План этапа._ Повторить физический drop с ярлыками общего рабочего стола без права записи атрибутов. На такой конфигурации Explorer может показать значок между завершением жеста и возвратом за экран.
- [x] Перенос общих ярлыков в личный профиль после подтверждения и отдельная группа поиска программ.
- _План этапа._ Покадровая проверка быстрого физического drop на рабочем столе и drop из окна Проводника в обоих режимах скрытия. Отдельно сравнить запуск анимации после простоя с эталоном.

## Очистка архитектуры и оптимизация простоя

- [x] Удалён неиспользуемый код прежних подходов (`ExplorerBackgroundMouse`, `MarqueeCompositionGate`, неиспользуемый `NativeSelection` state); диагностические пробы (`DesktopDiagnostics`, `ProbeSelectionEnumeration`, `ProbeRedrawVisibility`) вынесены из production `Infrastructure` в `tools/DesktopOrganizer.Diagnostics`.
- [x] Снижена фоновая нагрузка в простое. `_inputTimer` (16 мс) работает только во время активного drag/resize/capture Fence; `WM_INPUT` hover-проверка коалесцируется до ~60 Гц с O(1) проверкой окон и нулевыми аллокациями в `ScheduleHoverDeadline`; `RemoteListViewBuffer` переиспользуется на время жизни `Session` вместо `OpenProcess`/`VirtualAllocEx` на каждое чтение.
- [x] Надёжность: `OnSessionEnding` пытается восстановить скрытые атрибутом `Hidden` и (в пределах короткого таймаута) припаркованные значки; устранена утечка подписки `Texts.LanguageChanged` в `MainWindowViewModel`; состояния `DesktopIntegrationService` и `DesktopIconCoordinator` приведены к явным enum (`PresentationPhase`, `CoordinatorState`), критичные `async void` заменены на отслеживаемые `Task`.
- [x] При Reveal ожидание инвентаризации проходит с включённым redraw. Бюджет 1,2 с и 8 попыток не прерывает отдельный COM-вызов. Проверить на стенде задержки появления значков, rebind и восстановление сетки после kill.
- Для устранения конфликта с работающей копией сборки перенесены в отдельный artifacts path.

## Нативная интеграция Explorer уровня Stardock Fences (`DesktopOrganizer.ShellHook.dll`)

- [x] Нативная C++ Win32 DLL `DesktopOrganizer.ShellHook.dll` (UCRT64 `g++` или MSVC x64, системные библиотеки Windows и UCRT, без загрузки .NET CLR в `explorer.exe`). Однократный bootstrap через `WH_CALLWNDPROC` → `SetWindowSubclass` на `SHELLDLL_DefView`/`SysListView32` → немедленный unhook и условная выгрузка (`FreeLibraryAndExitThread`). При закрытии или потере хоста требуется снять оба subclass и подтвердить возврат UI-потока после крайнего callback. При неопределённости отключённая DLL остаётся до конца процесса.
- [x] Shared-memory мост (`ShellHookBridge.cs`, v2, 10880 байт, три слота, один владелец рабочего стола на сеанс Windows, ABI проверен `static_assert` и тестами): мгновенное скрытие в `NM_CUSTOMDRAW` (`CDRF_SKIPDEFAULT`) без установки `FileAttributes.Hidden` при активной обрезке, попиксельная обрезка иконок (`IntersectClipRect` + `RestoreDC`) при анимации и прокрутке.
- [x] Журнал парковки v2. Подготовка до перемещения, проверка после возврата, сохранение неопределённых записей. Сбой после фиксации состава не откатывает значки.
- [x] Прокрутка колёсиком мыши внутри Fence (`FenceScrollGeometry`, `WM_MOUSEWHEEL` с сохранением `Ctrl+Wheel` зума) и индикатор полосы прокрутки.
- [x] Quick-Hide по двойному клику по пустому рабочему столу (`WM_LBUTTONDBLCLK` → `SetQuickHide`).
- [x] Контекстное меню заголовка Fence по ПКМ (Свернуть/Развернуть, Настроить, Создать новую, Удалить) с локализацией RU/EN.
- [x] Сглаженные скруглённые углы (anti-aliased SDF rounded rect + `CreateRoundRectRgn`) в `NativeFenceSurface` и `FenceBitmapRenderer`.
- [x] Release: 0 ошибок/предупреждений, 395 тестов (включая сквозной нативный тест `DesktopOrganizer.ShellHook.dll` на реальном `SysListView32`).
- _План этапа._ Физическая проверка на реальном интерактивном рабочем столе Windows 11: скролл, анимация с обрезкой, Quick-Hide двойным кликом, ПКМ по заголовку и чистая выгрузка DLL при выходе.

</details>
