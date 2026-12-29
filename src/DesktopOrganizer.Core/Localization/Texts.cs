using System.Globalization;

namespace DesktopOrganizer.Core.Localization;

/// <summary>
/// User-visible text in Russian (the source language, used as the key) and English. Every layer calls
/// <see cref="T"/> / <see cref="F"/>; a missing English entry falls back to Russian and is caught by a test.
/// </summary>
public static class Texts
{
    public const string Russian = "ru", English = "en";
    private static volatile bool _english;
    public static string Language => _english ? English : Russian;
    public static event Action? LanguageChanged;

    /// <summary>"ru" or "en"; anything else follows the Windows display language.</summary>
    public static string Normalize(string? language) => language switch
    {
        Russian or English => language,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "ru" or "be" or "uk" or "kk" ? Russian : English,
    };
    public static void SetLanguage(string? language)
    {
        var english = Normalize(language) == English;
        if (english == _english) return;
        _english = english;
        LanguageChanged?.Invoke();
    }
    public static string T(string russian) => _english && Table.TryGetValue(russian, out var english) ? english : russian;
    public static string F(string russian, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(russian), args);
    public static bool HasTranslation(string russian) => Table.ContainsKey(russian);

    private static readonly Dictionary<string, string> Table = new(StringComparer.Ordinal)
    {
        ["Нет подтверждения, что этот объект скрыл DesktopOrganizer. Сделать его видимым?\n{0}"] = "DesktopOrganizer cannot verify who hid this item. Make it visible?\n{0}",
        ["Не удалось проверить или записать журнал скрытых значков."] = "Unable to verify or save the hidden item journal.",
        ["Не все значки удалось вернуть. Журналы сохранены. После выхода запустите DesktopOrganizer.App.exe --RestoreHidden=true для проверки скрытых файлов и откройте приложение для повтора размещения."] = "Some icons could not be restored. Recovery records were kept. After exit, run DesktopOrganizer.App.exe --RestoreHidden=true to review hidden files and reopen the app to retry placement.",
        ["Часть значков не удалось вернуть. Проверьте доступ к файлам и повторите восстановление."] = "Some icons could not be restored. Check file access and retry recovery.",
        ["Закройте кавычки в маске."] = "Close the quotation marks in the pattern.",
        ["Сначала создайте обычную группу."] = "Create a non-search group first.",
        ["Список неполный."] = "Partial list.",
        ["Совпадения по имени. Правила применяются только к новым объектам."] = "Name matches. Rules apply only to new items.",
        ["Для добавления перетащите значок с рабочего стола в группу."] = "To add an item, drag it from the desktop into a group.",
        ["Рабочий стол"] = "Desktop",
        ["Общий рабочий стол"] = "Shared desktop",
        ["Мои программы"] = "My programs",
        ["Для всех"] = "All users",
        ["Не удалось загрузить ярлыки."] = "Could not load shortcuts.",
        ["Выберите источник ярлыка."] = "Select a shortcut source.",
        ["Чтение значков…"] = "Reading icons…",
        ["Группировка недоступна. Проверьте рабочий стол."] = "Grouping unavailable. Check your desktop.",
        ["Резервный режим. Прокрутка ShellHook недоступна."] = "Fallback mode. ShellHook scrolling unavailable.",
        ["Проверьте доступ к журналу восстановления."] = "Check access to the recovery journal.",
        ["Карта рабочего стола"] = "Desktop map",
        ["Значки"] = "Icons",
        ["Новая группа"] = "New group",
        ["Сбросить"] = "Reset",
        ["Пока нет значков"] = "No icons yet",
        ["Не удалось разместить значки. Повторите попытку."] = "Could not position icons. Try again.",
        ["Проверьте права доступа."] = "Check permissions.",
        ["Проверьте, доступен ли файл."] = "Check that the file is available.",
        ["Сократите путь к файлу."] = "Shorten the file path.",
        ["Проверьте доступ к файлу и свободное место."] = "Check file access and available disk space.",
        ["Повторите попытку. Код ошибки 0x{0:X8}."] = "Try again. Error code 0x{0:X8}.",
        ["Проверьте маску и кавычки. Допускается до {0} правил по {1} символов."] = "Check the pattern and quotes. You can use up to {0} rules of {1} characters each.",
        ["Проверьте название шрифта, размер от 8 до 28 и цвета в формате #RRGGBB."] = "Check the font name, size (8 to 28) and colors (#RRGGBB).",
        ["Проверьте координаты и размеры. Ширина и высота должны быть больше нуля."] = "Check the coordinates and size. Width and height must be positive.",
        // Main window
        ["Свернуть окно"] = "Minimize window",
        ["Развернуть окно"] = "Maximize window",
        ["Скрыть в трей"] = "Hide to tray",
        ["⚙   Настройки"] = "⚙   Settings",
        ["▦   Fences"] = "▦   Fences",
        ["Место для важного.\nПорядок для остального."] = "Room for what matters.\nOrder for the rest.",
        ["DesktopOrganizer — группы"] = "DesktopOrganizer — groups",
        ["Рабочий стол подключён"] = "Desktop connected",
        ["Подключение к рабочему столу…"] = "Connecting to the desktop…",
        // Groups page
        ["01 / РАБОЧИЙ СТОЛ"] = "01 / DESKTOP",
        ["Группы рабочего стола"] = "Desktop groups",
        ["Всё важное — на своём месте."] = "Everything important in its place.",
        ["＋  Новая группа"] = "＋  New group",
        ["Групп: "] = "Groups: ",
        ["Пока здесь пусто.\nСоздайте первую группу."] = "Nothing here yet.\nCreate your first group.",
        ["Значков: "] = "Icons: ",
        ["РАЗВЁРНУТА"] = "EXPANDED",
        ["СВЁРНУТА"] = "COLLAPSED",
        ["К рабочему столу ↗"] = "Show desktop ↗",
        ["Группа {0}"] = "Group {0}",
        ["Загружено групп: {0}. Изменения сохраняются автоматически."] = "Groups loaded: {0}. Changes are saved automatically.",
        ["Сохранено групп: {0}. {1:T}"] = "Groups saved: {0}. {1:T}",
        ["Изменение на рабочем столе. Сохранение после отпускания мыши."] = "Changing on the desktop. Saved when you release the mouse.",
        ["Изменение отменено."] = "Change cancelled.",
        ["Предпросмотр. Изменения сохраняются автоматически."] = "Preview. Changes are saved automatically.",
        ["Ширина"] = "Width",
        ["Высота"] = "Height",
        ["{0}: введите конечное число."] = "{0}: enter a finite number.",
        // Group appearance
        ["ОФОРМЛЕНИЕ ГРУППЫ"] = "GROUP APPEARANCE",
        ["Выберите группу"] = "Select a group",
        ["Заголовок"] = "Title",
        ["Название"] = "Name",
        ["Шрифт"] = "Font",
        ["Размер"] = "Size",
        ["От 8 до 28; высота заголовка остаётся прежней"] = "8 to 28; the title bar height stays the same",
        ["Жирный"] = "Bold",
        ["Курсив"] = "Italic",
        ["Выравнивание"] = "Alignment",
        ["Слева"] = "Left",
        ["По центру"] = "Center",
        ["Справа"] = "Right",
        ["Цвет текста"] = "Text color",
        ["Панель заголовка"] = "Title bar",
        ["Цвет"] = "Color",
        ["Непрозрачность: "] = "Opacity: ",
        ["Основной фон"] = "Background",
        ["Рамка"] = "Border",
        ["Изменения видны на рабочем столе и сохраняются автоматически."] = "Changes appear on the desktop and are saved automatically.",
        ["Авто-сортировка"] = "Auto-sort",
        ["Новые файлы на рабочем столе с подходящим именем сами попадут в эту группу. Через ; или пробел: *.png; *.lnk; Steam*"] =
            "New desktop files with a matching name join this group automatically. Separate with ; or spaces: *.png; *.lnk; Steam*",
        ["Сохранить правила"] = "Save rules",
        ["Удалить группу"] = "Delete group",
        ["Авто-сортировка выключена."] = "Auto-sort is off.",
        ["Новые подходящие файлы будут попадать в эту группу."] = "New matching files will join this group.",
        ["Размер шрифта: введите число от 8 до 28."] = "Font size: enter a number from 8 to 28.",
        // Color picker
        ["Выбрать цвет"] = "Choose color",
        ["Открыть палитру"] = "Open palette",
        ["Палитра"] = "Palette",
        ["Оттенок"] = "Hue",
        ["Точный цвет HEX"] = "Exact HEX color",
        ["Используйте #RRGGBB"] = "Use #RRGGBB",
        // Settings page
        ["02 / ПРЕДПОЧТЕНИЯ"] = "02 / PREFERENCES",
        ["Настройки"] = "Settings",
        ["Обратная связь"] = "Feedback",
        ["Сообщить об ошибке"] = "Report a bug",
        ["Сообщения об ошибках публикуются на GitHub."] = "Bug reports are posted publicly on GitHub.",
        ["Не удалось открыть браузер. Форму можно найти на GitHub во вкладке Issues."] = "Could not open the browser. You can find the form on GitHub under Issues.",
        ["Ваш рабочий стол. Ваш привычный ритм."] = "Your desktop. Your rhythm.",
        ["ЯЗЫК"] = "LANGUAGE",
        ["Язык интерфейса"] = "Interface language",
        ["Применяется сразу: окно, меню в трее и сообщения."] = "Applies immediately: window, tray menu and messages.",
        ["ГРУППЫ НА РАБОЧЕМ СТОЛЕ"] = "DESKTOP GROUPS",
        ["Раскрывать свёрнутый Fence при наведении"] = "Expand a collapsed group on hover",
        ["Раскрытие и сворачивание без дополнительной задержки. После ухода курсора группа вернётся в своё свёрнутое состояние."] =
            "Expands and collapses without extra delay. When the pointer leaves, the group returns to its collapsed state.",
        ["АНИМАЦИЯ ГРУПП"] = "GROUP ANIMATION",
        ["Плавное раскрытие и сворачивание"] = "Smooth expand and collapse",
        ["Раскрытие · секунды"] = "Expand · seconds",
        ["Сворачивание · секунды"] = "Collapse · seconds",
        ["От 0 до 3 секунд. 0 — мгновенно. Изменение сохраняется после выхода из поля и применяется к кнопке в заголовке и hover-раскрытию."] =
            "0 to 3 seconds. 0 is instant. Saved when you leave the field; applies to the title button and hover expand.",
        ["ЗАПУСК И ФОНОВАЯ РАБОТА"] = "STARTUP AND BACKGROUND",
        ["Запуск вместе с Windows"] = "Start with Windows",
        ["Запускать DesktopOrganizer вместе с Windows"] = "Start DesktopOrganizer with Windows",
        ["Автоматически запускать DesktopOrganizer в трее при входе в Windows. Только для вашего пользователя, без прав администратора."] =
            "Start DesktopOrganizer in the tray when you sign in to Windows. Only for your account, no administrator rights.",
        ["ПОВЕДЕНИЕ ОКНА"] = "WINDOW BEHAVIOR",
        ["Порядок остаётся, даже когда окно закрыто."] = "The order stays even when the window is closed.",
        ["Крестик скрывает окно в системный трей. Группы продолжают работать на рабочем столе. Один клик по значку возвращает это окно."] =
            "The close button hides the window to the system tray. Groups keep working on the desktop. One click on the tray icon brings this window back.",
        ["Чтобы полностью завершить приложение, выберите «Выход» в меню значка в трее."] = "To quit completely, choose “Exit” in the tray icon menu.",
        ["Немного порядка.\nБольше пространства."] = "A little order.\nMore space.",
        ["Не удалось прочитать или сохранить настройки. "] = "Could not read or save settings. ",
        ["Не удалось изменить или прочитать автозапуск. "] = "Could not change or read the startup setting. ",
        ["Длительность должна быть от 0 до 3 секунд."] = "Duration must be between 0 and 3 seconds.",
        ["Настройки недоступны или повреждены. Исходный settings.json сохранён; исправьте файл и откройте настройки снова."] =
            "Settings are unavailable or damaged. The original settings.json is kept; fix the file and open Settings again.",
        // Forest UI: shell, overview, rules
        ["Обзор"] = "Overview",
        ["Группы"] = "Groups",
        ["Правила"] = "Rules",
        ["Поиск"] = "Search",
        ["Начните с первой группы"] = "Start with your first group",
        ["Группа собирает значки рабочего стола в одну рамку. Создайте её здесь и перенесите значки внутрь."] =
            "A group gathers desktop icons into one frame. Create it here and drag icons inside.",
        ["Ничего не найдено."] = "Nothing found.",
        ["Открыть группу"] = "Open group",
        ["Группа пока пуста. Перетащите значки в неё на рабочем столе."] = "This group is empty. Drag icons into it on the desktop.",
        ["{0} группа"] = "{0} group", ["{0} группы"] = "{0} groups", ["{0} групп"] = "{0} groups",
        ["{0} элемент"] = "{0} item", ["{0} элемента"] = "{0} items", ["{0} элементов"] = "{0} items",
        ["{0} правило"] = "{0} rule", ["{0} правила"] = "{0} rules", ["{0} правил"] = "{0} rules",
        ["{0} значок"] = "{0} icon", ["{0} значка"] = "{0} icons", ["{0} значков"] = "{0} icons",
        ["{0} совпадение"] = "{0} match", ["{0} совпадения"] = "{0} matches", ["{0} совпадений"] = "{0} matches",
        ["Свёрнута"] = "Collapsed",
        ["Развёрнута"] = "Expanded",
        ["Выберите группу для правила."] = "Choose a group for the rule.",
        ["Введите маску, например *.pdf"] = "Enter a mask, for example *.pdf",
        ["Введите маску, чтобы увидеть подходящие файлы на рабочем столе."] = "Enter a mask to see matching files on the desktop.",
        ["Новый файл на рабочем столе попадает в первую группу, чья маска ему подходит. Уже разложенные значки правила не двигают."] =
            "A new desktop file joins the first group whose mask matches it. Icons that are already placed are never moved by a rule.",
        ["Маска"] = "Mask",
        ["Группа"] = "Group",
        ["Действия"] = "Actions",
        ["Правил пока нет. Добавьте первое ниже."] = "No rules yet. Add the first one below.",
        ["Удалить"] = "Remove",
        ["Новое правило"] = "New rule",
        ["Например: *.pdf; Отчёт*; *.lnk"] = "For example: *.pdf; Report*; *.lnk",
        ["Добавить правило"] = "Add rule",
        // Rules page help
        ["Правила сами раскладывают новые файлы рабочего стола по группам."] = "Rules sort new desktop files into groups for you.",
        ["Как это работает"] = "How it works",
        ["Правило — это маска имени файла и группа. Когда на рабочем столе появляется новый файл (скачали, сохранили, создали ярлык), программа сама кладёт его в группу, чья маска ему подходит."] =
            "A rule is a file-name mask plus a group. When a new file appears on the desktop (downloaded, saved, a new shortcut), the app puts it into the group whose mask matches.",
        ["Впишите маску внизу: по ней узнаётся тип файла. Звёздочка * заменяет любые символы, поэтому *.pdf — это все файлы PDF."] =
            "Type a mask below: it tells the file type. The asterisk * stands for any characters, so *.pdf means every PDF file.",
        ["Выберите группу и нажмите «Добавить правило». Справа сразу видно, какие файлы с рабочего стола подошли бы."] =
            "Choose a group and press “Add rule”. The preview on the right shows which desktop files would match.",
        ["Дальше всё работает само. Уже разложенные значки правила не двигают; если подходят несколько групп, файл попадёт в первую из списка."] =
            "From then on it works by itself. Rules never move icons that are already placed; if several groups match, the file goes to the first one in the list.",
        ["Примеры масок"] = "Mask examples",
        ["программы и установщики"] = "programs and installers",
        ["ярлыки, в том числе игр и приложений"] = "shortcuts, including games and apps",
        ["документы; несколько масок пишутся через точку с запятой"] = "documents; separate several masks with a semicolon",
        ["картинки и скриншоты"] = "pictures and screenshots",
        ["всё, что начинается со слова Steam"] = "everything that starts with the word Steam",
        ["*отчёт*"] = "*report*",
        ["всё, где в названии есть «отчёт»"] = "everything with “report” in its name",
        ["короткая запись: программа сама превратит её в *.pdf. Большие и маленькие буквы не различаются."] =
            "short form: the app turns it into *.pdf. Upper and lower case do not matter.",
        ["Готовые маски — нажмите, чтобы подставить:"] = "Ready-made masks — click to use:",
        ["Программы"] = "Programs",
        ["Ярлыки"] = "Shortcuts",
        ["Документы"] = "Documents",
        ["Таблицы"] = "Spreadsheets",
        ["Картинки"] = "Pictures",
        ["Видео"] = "Video",
        ["Музыка"] = "Music",
        ["Архивы"] = "Archives",
        // Forest UI: groups page and settings
        ["Список групп"] = "Group list",
        ["Внешний вид группы"] = "Group appearance",
        ["Предпросмотр"] = "Preview",
        ["Браузер"] = "Browser",
        ["Редактор"] = "Editor",
        ["Терминал"] = "Terminal",
        ["Общие"] = "General",
        ["Оформление"] = "Appearance",
        ["Тема"] = "Theme",
        ["Как в Windows"] = "Match Windows",
        ["Светлая"] = "Light",
        ["Тёмная"] = "Dark",
        ["Применяется сразу. «Как в Windows» следует режиму приложений в параметрах Windows."] =
            "Applies immediately. “Match Windows” follows the app mode in Windows settings.",
        ["Группы на рабочем столе"] = "Desktop groups",
        ["Поиск программ"] = "Find an app",
        ["Добавить поиск"] = "Add search",
        ["Загрузка ярлыков…"] = "Loading shortcuts…",
        ["Совпадений нет"] = "No matches",
        ["Открыть"] = "Open",
        ["Не удалось открыть ярлык."] = "Could not open the shortcut.",
        ["Исправить общие ярлыки"] = "Fix shared shortcuts",
        ["Перенести эти ярлыки или завершить прерванный перенос на личный рабочий стол? Они исчезнут с рабочих столов других учётных записей. Привязки к группам сохранятся.\n\n{0}"] =
            "Move these shortcuts to your personal desktop or finish an interrupted move? They will be removed from the desktop of other Windows accounts. Their group assignments will be kept.\n\n{0}",
        ["Перенесено общих ярлыков: {0}."] = "Shared shortcuts moved: {0}.",
        ["Не удалось завершить перенос: {0}. Проверьте права и наличие одноимённых ярлыков."] =
            "Could not finish moving: {0}. Check permissions and whether a shortcut with the same name already exists.",
        ["Окно и трей"] = "Window and tray",
        ["Всегда скрывать значки свёрнутых групп"] = "Always hide icons of collapsed groups",
        ["Включено: значки скрываются сразу после сворачивания. Выключено: пока курсор остаётся на заголовке, группу можно быстро раскрыть повторно."] =
            "On: icons are hidden when the group collapses. Off: the group can reopen quickly while the pointer stays on its title bar.",
        // Tray and lifetime
        ["Превышен лимит прокрутки. Группы развёрнуты по высоте содержимого."] = "Scrolling capacity exceeded. Groups now fit their contents.",
        ["Вернуть группы на экран"] = "Bring groups on screen",
        ["Отменить быстрое скрытие"] = "Undo Quick-Hide",
        ["Открыть DesktopOrganizer"] = "Open DesktopOrganizer",
        ["Выход"] = "Exit",
        ["Не удалось загрузить иконку трея."] = "Could not load the tray icon.",
        ["Не удалось добавить значок DesktopOrganizer в трей."] = "Could not add the DesktopOrganizer icon to the tray.",
        ["Не удалось настроить события значка DesktopOrganizer."] = "Could not set up the DesktopOrganizer tray icon events.",
        ["Не удалось сохранить оформление группы. Повторите выход после устранения ошибки записи."] =
            "Could not save the group appearance. Fix the write error and exit again.",
        ["Не удалось завершить работу безопасно. Приложение продолжает работать.\n"] = "Could not exit safely. The application keeps running.\n",
        ["Дождитесь завершения перемещения значков и повторите выход."] = "Wait until icons finish moving, then exit again.",
        ["Дождитесь завершения изменения Fence и повторите выход."] = "Wait until the group change finishes, then exit again.",
        ["Сначала закройте DesktopOrganizer через трей → «Выход»: он сам вернёт скрытые ярлыки."] =
            "First close DesktopOrganizer from the tray → “Exit”: it restores hidden icons itself.",
        ["DesktopOrganizer уже запущен для этой папки данных."] = "DesktopOrganizer is already running for this data folder.",
        ["Рабочий стол уже занят другим экземпляром DesktopOrganizer."] = "Another DesktopOrganizer instance is already using this desktop.",
        ["Скрытые ярлыки возвращены: {0}. Отсутствуют на диске: {1}."] = "Hidden icons restored: {0}. Missing on disk: {1}.",
        ["Возвращено: {0}. Не удалось вернуть {1}:\n{2}"] = "Restored: {0}. Could not restore {1}:\n{2}",
        ["Не удалось запустить DesktopOrganizer.\n{0}"] = "DesktopOrganizer could not start.\n{0}",
        // Desktop status
        ["Отключите «Упорядочить значки автоматически» на рабочем столе для группировки иконок."] =
            "Turn off “Auto arrange icons” on the desktop to group icons.",
        ["Не удалось прочитать {0} из {1} иконок: {2}"] = "Could not read {0} of {1} icons: {2}",
        ["Сетка Explorer временно отключена; восстановится при закрытии приложения."] =
            "Explorer's grid is temporarily off; it is restored when the application closes.",
        // Startup registration
        ["Предыдущая копия DesktopOrganizer недоступна. Запускать эту копию вместе с Windows?"] =
            "The previous copy of DesktopOrganizer is unavailable. Start this copy with Windows?",
        ["Автозапуск занят другой командой. Заменить её запуском этой копии DesktopOrganizer?"] =
            "Another command uses this startup entry. Replace it with this copy of DesktopOrganizer?",
        ["Значение автозапуска имеет другой формат."] = "The startup entry has an unexpected format.",
        ["Настройка автозапуска изменилась. Обновите её и повторите попытку."] = "The startup entry changed. Refresh and try again.",
        ["Требуется абсолютный путь к исполняемому файлу приложения."] = "An absolute path to the application executable is required.",
        ["Путь слишком длинный для Windows Run. Переместите приложение в папку с более коротким путём."] =
            "The path is too long for Windows Run. Move the application to a folder with a shorter path.",
        ["Исполняемый файл приложения не найден."] = "The application executable was not found.",
        ["Windows не сохранила настройку автозапуска."] = "Windows did not save the startup setting.",
        // Storage
        ["Ожидался массив групп."] = "An array of groups was expected.",
        ["Группа не может быть null."] = "A group cannot be null.",
        ["Идентификаторы групп должны быть уникальными."] = "Group identifiers must be unique.",
        ["Иконка не может принадлежать нескольким группам."] = "An icon cannot belong to several groups.",
        ["Группы должны иметь уникальные идентификаторы."] = "Groups must have unique identifiers.",
        ["Не удалось прочитать группы. Изменения заблокированы, чтобы сохранить исходный файл. Проверьте доступ и перезапустите приложение."] =
            "Could not read the groups. Changes are blocked to keep the original file. Check access and restart the application.",
        ["Не удалось сохранить изменения. Предыдущее состояние сохранено. Проверьте доступ к папке и свободное место, затем повторите действие."] =
            "Could not save changes. The previous state is kept. Check folder access and free space, then try again.",
        ["Файл групп повреждён. Исходный файл сохранён: {0}. Можно создавать новые группы."] =
            "The groups file is damaged. The original file is kept: {0}. You can create new groups.",
        ["Файл групп повреждён, и его резервную копию создать не удалось. Изменения заблокированы. Проверьте доступ и перезапустите приложение."] =
            "The groups file is damaged and could not be backed up. Changes are blocked. Check access and restart the application.",
        // Model validation
        ["Не более {0} правил авто-сортировки."] = "At most {0} auto-sort rules.",
        ["Неверное правило авто-сортировки «{0}». Пример: *.png; *.lnk; Steam*"] = "Invalid auto-sort rule “{0}”. Example: *.png; *.lnk; Steam*",
        ["Слишком много правил авто-сортировки."] = "Too many auto-sort rules.",
        ["Недопустимый идентификатор desktop icon."] = "Invalid desktop icon identifier.",
        ["Недопустимое имя desktop icon."] = "Invalid desktop icon name.",
        ["Идентификатор группы не может быть пустым."] = "The group identifier cannot be empty.",
        ["Название должно содержать от 1 до 100 символов без управляющих символов."] = "The name must be 1 to 100 characters without control characters.",
        ["Координаты должны быть конечными числами."] = "Coordinates must be finite numbers.",
        ["Ширина и высота должны быть конечными числами больше нуля."] = "Width and height must be finite numbers greater than zero.",
        ["Назначения иконок должны иметь уникальные идентификаторы."] = "Icon assignments must have unique identifiers.",
        ["Шрифт: укажите название от 1 до 100 символов."] = "Font: enter a name of 1 to 100 characters.",
        ["Размер шрифта: от 8 до 28. Высота заголовка фиксирована."] = "Font size: 8 to 28. The title bar height is fixed.",
        ["Неизвестное выравнивание текста."] = "Unknown text alignment.",
        ["Цвет: введите HEX в формате #RRGGBB."] = "Color: enter HEX as #RRGGBB.",
        ["Непрозрачность должна быть от 0 до 100%."] = "Opacity must be between 0 and 100%.",
        // Desktop Fence context menu
        ["Свернуть группу"] = "Collapse group",
        ["Развернуть группу"] = "Expand group",
        ["Настроить группу…"] = "Configure group…",
        ["Создать новую группу"] = "Create new group",
        // Built-in updater
        ["Обновления"] = "Updates",
        ["Текущая версия"] = "Current version",
        ["Установленная версия"] = "Installed version",
        ["Переносимая версия (ZIP)"] = "Portable version (ZIP)",
        ["Проверять обновления автоматически"] = "Check for updates automatically",
        ["Фоновая проверка новых версий на GitHub Releases. При выходе обновления появится уведомление; установка начинается только после вашего подтверждения."] =
            "Check GitHub Releases for new versions in the background. You will be notified when an update is ready; installation starts only after your confirmation.",
        ["Проверить обновления"] = "Check for updates",
        ["Проверка обновлений ещё не выполнялась."] = "Updates have not been checked yet.",
        ["Проверка обновлений…"] = "Checking for updates…",
        ["Установлена последняя версия ({0})."] = "You have the latest version ({0}).",
        ["Доступна новая версия: {0}."] = "A new version is available: {0}.",
        ["Доступна версия {0}"] = "Version {0} is available",
        ["Загрузка обновления {0}…"] = "Downloading update {0}…",
        ["Проверка целостности файла…"] = "Verifying package integrity…",
        ["Обновление загружено и проверено."] = "Update downloaded and verified.",
        ["Завершение работы и запуск установки…"] = "Closing the app and starting installation…",
        ["Не удалось выполнить обновление."] = "Update could not be completed.",
        ["Доступно обновление DesktopOrganizer {0}"] = "DesktopOrganizer {0} update is available",
        ["Доступно обновление {0}"] = "Update {0} available",
        ["Вышла новая версия DesktopOrganizer. Нажмите, чтобы открыть настройки и установить обновление."] =
            "A new version of DesktopOrganizer is out. Click to open Settings and install the update.",
        ["Установить обновление"] = "Install update",
        ["Скачать и обновить"] = "Download and update",
        ["Установить"] = "Install",
        ["Подробнее"] = "Details",
        ["Отмена"] = "Cancel",
        ["Что нового"] = "Release notes",
        ["Скрыть уведомление об обновлении"] = "Dismiss update notification",
        ["{0:0}% · {1:0.#} / {2:0.#} МБ"] = "{0:0}% · {1:0.#} / {2:0.#} MB",
        ["{0:0.#} МБ"] = "{0:0.#} MB",
        ["Не удалось подключиться к GitHub. Проверьте интернет-соединение и повторите попытку."] =
            "Could not connect to GitHub. Check your internet connection and try again.",
        ["Превышен лимит запросов к GitHub. Повторите проверку чуть позже."] =
            "GitHub API rate limit exceeded. Try checking again later.",
        ["Не удалось проверить данные выпуска. Вы можете открыть страницу релизов на GitHub."] =
            "Could not verify release information. You can open the GitHub Releases page manually.",
        ["В этом выпуске не найден подходящий пакет обновления для вашей установки."] =
            "No matching update package was found for this installation.",
        ["Контрольная сумма файла обновления не совпала. Установка отменена из соображений безопасности."] =
            "The update file checksum did not match. Installation was cancelled for safety.",
        ["Нет прав на запись в папку приложения. Перенесите переносимую версию в доступную папку или установите обновление вручную."] =
            "No write permission for the application folder. Move the portable copy to a writable folder or update manually.",
        ["Не удалось сохранить или распаковать файлы обновления. Проверьте свободное место на диске."] =
            "Could not save or extract update files. Check available disk space.",
        ["Автоматическая установка отключена в режиме предпросмотра."] =
            "Automatic installation is disabled in preview mode.",
        ["Не удалось открыть браузер. Обновления можно скачать на GitHub в разделе Releases."] =
            "Could not open the browser. You can download updates from GitHub Releases.",
        ["Не все значки удалось вернуть, поэтому обновление не запущено. Журналы сохранены. После выхода запустите DesktopOrganizer.App.exe --RestoreHidden=true для проверки скрытых файлов."] =
            "Some icons could not be restored, so the update was not started. Recovery journals were kept. After exit, run DesktopOrganizer.App.exe --RestoreHidden=true to check hidden files.",
        ["Установить обновление DesktopOrganizer {0}?\n\nПриложение закроется, восстановит значки и запустит установку новой версии."] =
            "Install DesktopOrganizer {0}?\n\nThe app will close, restore icons, and start installing the new version.",
        ["Не удалось применить обновление. Предыдущая версия сохранена.\n{0}"] =
            "Could not apply the update. The previous version was restored.\n{0}",
        ["Не удалось запустить установщик обновления.\n{0}"] =
            "Could not launch the update installer.\n{0}",
    };
}
