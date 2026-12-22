using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Application = System.Windows.Application;
using System.Windows.Data;
using System.Windows.Media;

namespace ClipboardMiniBridge.Services;

internal static class LocalizationService
{
    private static readonly Dictionary<string, (string En, string Uk)> Texts = new()
    {
        ["Буфер обмена"] = ("Clipboard contents", "Буфер обміну"),
        ["Свернуть окно"] = ("Minimize window", "Згорнути вікно"),
        ["Закрепить поверх остальных окон"] = ("Keep on top", "Закріпити поверх інших вікон"),
        ["Открыть обычное окно"] = ("Open expanded window", "Відкрити звичайне вікно"),
        ["Скрыть в трей"] = ("Hide to tray", "Сховати в трей"),
        ["Все"] = ("All", "Усі"),
        ["Закреплённые"] = ("Pinned", "Закріплені"),
        ["Очистить"] = ("Clear", "Очистити"),
        ["Очистить историю; закреплённые записи сохраняются по умолчанию"] = ("Clear history; pinned entries are kept by default", "Очистити історію; закріплені записи залишаються за замовчуванням"),
        ["Текст"] = ("Text", "Текст"),
        ["Изображения"] = ("Images", "Зображення"),
        ["Нажмите, чтобы скопировать запись в буфер обмена Windows"] = ("Click to copy this entry to the Windows clipboard", "Натисніть, щоб скопіювати запис до буфера обміну Windows"),
        ["Удалить эту запись"] = ("Delete this entry", "Видалити цей запис"),
        ["Предпросмотр изображения недоступен"] = ("Image preview unavailable", "Попередній перегляд зображення недоступний"),
        ["Закрепить запись"] = ("Pin entry", "Закріпити запис"),
        ["Копировать"] = ("Copy", "Копіювати"),
        ["История пока пуста"] = ("Your history is empty", "Історія поки порожня"),
        ["Здесь будут появляться скопированные тексты и изображения. История хранится локально на этом компьютере."] = ("Copied text and images will appear here. History is stored locally on this computer.", "Тут з’являтимуться скопійовані тексти й зображення. Історія зберігається локально на цьому комп’ютері."),
        ["Устройства"] = ("Devices", "Пристрої"),
        ["Управление подключениями и настройками каждого устройства."] = ("Manage connections and settings for each device.", "Керуйте підключеннями та налаштуваннями кожного пристрою."),
        ["Подключённые устройства"] = ("Connected devices", "Підключені пристрої"),
        ["Пока нет сопряжённых устройств"] = ("No paired devices yet", "Поки немає з’єднаних пристроїв"),
        ["Открыть настройки устройства"] = ("Open device settings", "Відкрити налаштування пристрою"),
        ["Передать буфер"] = ("Send clipboard", "Передати буфер обміну"),
        ["Отвязать"] = ("Unpair", "Від’єднати"),
        ["Здесь отображаются устройства с подтверждённым сопряжением."] = ("Devices with confirmed pairing appear here.", "Тут відображаються пристрої з підтвердженим з’єднанням."),
        ["Сохранённые устройства"] = ("Saved devices", "Збережені пристрої"),
        ["Сохранённых устройств пока нет"] = ("No saved devices yet", "Збережених пристроїв поки немає"),
        ["Не в сети · ранее сопряжено"] = ("Offline · previously paired", "Не в мережі · раніше з’єднано"),
        ["Отозвать"] = ("Revoke", "Відкликати"),
        ["Доступные устройства"] = ("Available devices", "Доступні пристрої"),
        ["Новых устройств пока не обнаружено"] = ("No new devices found", "Нових пристроїв поки не виявлено"),
        ["Сопрячь"] = ("Pair", "З’єднати"),
        ["Устройства обнаруживаются через KDE Connect в локальной сети. Пока они не сопряжены, обмен буфером отключён."] = ("Devices are discovered through KDE Connect on the local network. Clipboard sync stays disabled until pairing is complete.", "Пристрої виявляються через KDE Connect у локальній мережі. Обмін буфером вимкнено, доки їх не з’єднано."),
        ["Сетевое обнаружение запускается…"] = ("Starting network discovery…", "Запуск виявлення пристроїв у мережі…"),
        ["‹  Назад"] = ("‹  Back", "‹  Назад"),
        ["Устройство"] = ("Device", "Пристрій"),
        ["Телефон"] = ("Phone", "Телефон"),
        ["Планшет"] = ("Tablet", "Планшет"),
        ["Телевизор"] = ("TV", "Телевізор"),
        ["Ноутбук"] = ("Laptop", "Ноутбук"),
        ["Компьютер"] = ("Computer", "Комп’ютер"),
        ["Сопряжено"] = ("Paired", "З’єднано"),
        ["Обнаружено · не сопряжено"] = ("Discovered · not paired", "Виявлено · не з’єднано"),
        ["Настройки синхронизации"] = ("Synchronization settings", "Налаштування синхронізації"),
        ["Буфер обмена — текст"] = ("Clipboard — text", "Буфер обміну — текст"),
        ["Автоматически отправлять изменения с этого компьютера"] = ("Automatically send changes from this computer", "Автоматично надсилати зміни з цього комп’ютера"),
        ["Разрешить отправку содержимого с пометкой менеджера паролей"] = ("Allow sending content marked by a password manager", "Дозволити надсилання вмісту з позначкою менеджера паролів"),
        ["Включить текстовую синхронизацию"] = ("Enable text synchronization", "Увімкнути синхронізацію тексту"),
        ["Буфер обмена — изображения"] = ("Clipboard — images", "Буфер обміну — зображення"),
        ["Отдельный плагин изображений. Автоматическая отправка выполняется только для подключённых и сопряжённых устройств, где этот плагин включён."] = ("A separate image plugin. Automatic sending is available only for connected and paired devices where this plugin is enabled.", "Окремий плагін зображень. Автоматичне надсилання доступне лише для підключених і з’єднаних пристроїв, на яких цей плагін увімкнено."),
        ["Максимальный размер исходящего изображения"] = ("Maximum outgoing image size", "Максимальний розмір вихідного зображення"),
        ["МиБ"] = ("MiB", "МіБ"),
        ["Настройки"] = ("Settings", "Налаштування"),
        ["Общие параметры приложения. Настройки плагинов задаются отдельно для каждого устройства."] = ("General application settings. Plugin settings are configured separately for each device.", "Загальні параметри програми. Налаштування плагінів задаються окремо для кожного пристрою."),
        ["Поведение приложения"] = ("Application behavior", "Поведінка програми"),
        ["Автозапуск"] = ("Startup", "Автозапуск"),
        ["Запускать приложение вместе с Windows"] = ("Start the app with Windows", "Запускати програму разом із Windows"),
        ["Режим запуска"] = ("Startup mode", "Режим запуску"),
        ["Какое окно показывать после запуска приложения"] = ("Which window to show when the app starts", "Яке вікно показувати після запуску програми"),
        ["Компактное окно"] = ("Compact window", "Компактне вікно"),
        ["Большое окно"] = ("Expanded window", "Велике вікно"),
        ["Внешний вид"] = ("Appearance", "Зовнішній вигляд"),
        ["Тема оформления"] = ("Theme", "Тема оформлення"),
        ["Автоматически по Windows, светлая или тёмная"] = ("Automatic (Windows), light or dark", "Автоматично (Windows), світла або темна"),
        ["Автоматически"] = ("Automatic", "Автоматично"),
        ["Светлая"] = ("Light", "Світла"),
        ["Тёмная"] = ("Dark", "Темна"),
        ["Язык приложения"] = ("Application language", "Мова програми"),
        ["История буфера обмена"] = ("Clipboard history", "Історія буфера обміну"),
        ["Максимум записей"] = ("Maximum entries", "Максимум записів"),
        ["Количество последних незакреплённых записей. Закреплённые не учитываются."] = ("Number of recent unpinned entries to keep. Pinned entries are excluded.", "Кількість останніх незакріплених записів. Закріплені не враховуються."),
        ["Срок хранения"] = ("Retention period", "Термін зберігання"),
        ["Срок хранения незакреплённых записей. Закреплённые сохраняются бессрочно."] = ("How long to keep unpinned entries. Pinned entries are kept indefinitely.", "Як довго зберігати незакріплені записи. Закріплені зберігаються безстроково."),
        ["5 записей"] = ("5 entries", "5 записів"),
        ["10 записей"] = ("10 entries", "10 записів"),
        ["25 записей"] = ("25 entries", "25 записів"),
        ["50 записей"] = ("50 entries", "50 записів"),
        ["100 записей"] = ("100 entries", "100 записів"),
        ["7 дней"] = ("7 days", "7 днів"),
        ["14 дней"] = ("14 days", "14 днів"),
        ["30 дней"] = ("30 days", "30 днів"),
        ["90 дней"] = ("90 days", "90 днів"),
        ["180 дней"] = ("180 days", "180 днів"),
        ["365 дней"] = ("365 days", "365 днів"),
        ["Неограниченно"] = ("Unlimited", "Необмежено"),
        ["Язык интерфейса"] = ("Interface language", "Мова інтерфейсу"),
        ["Автоматически — по языку Windows"] = ("Automatic — follow Windows display language", "Автоматично — за мовою Windows"),
        ["Русский"] = ("Русский", "Русский"),
        ["Українська"] = ("Українська", "Українська"),
        ["English"] = ("English", "English"),
        ["Данные приложения"] = ("Application data", "Дані програми"),
        ["Резервная копия включает настройки и локальную историю, включая изображения. В ней могут быть конфиденциальные данные из буфера обмена — храните ZIP-файл безопасно."] = ("The backup includes settings and local history, including images. It may contain sensitive clipboard data — keep the ZIP file secure.", "Резервна копія містить налаштування та локальну історію, зокрема зображення. Вона може містити конфіденційні дані з буфера обміну — зберігайте ZIP-файл у безпечному місці."),
        ["Создать резервную копию"] = ("Create backup", "Створити резервну копію"),
        ["Восстановить из копии"] = ("Restore from backup", "Відновити з копії"),
        ["Перед восстановлением текущие данные сохраняются в отдельную резервную копию. Идентификаторы и сертификаты устройств сюда не входят."] = ("Before restoring, current data is saved to a separate backup. Device IDs and certificates are not included.", "Перед відновленням поточні дані зберігаються в окрему резервну копію. Ідентифікатори та сертифікати пристроїв до неї не входять."),
        ["О приложении"] = ("About", "Про програму"),
        ["Лёгкий Windows-клиент синхронизации буфера обмена на основе KDE Connect."] = ("A lightweight Windows clipboard client based on KDE Connect.", "Легкий клієнт буфера обміну для Windows на основі KDE Connect."),
        ["Сохранить журнал диагностики"] = ("Save diagnostic log", "Зберегти журнал діагностики"),
        ["Журнал содержит только события сетевого обнаружения и ошибки. Максимальный размер ограничен."] = ("The log contains only network discovery events and errors. Its maximum size is limited.", "Журнал містить лише події виявлення пристроїв у мережі та помилки. Його максимальний розмір обмежено."),
        ["Открыть проект на GitHub"] = ("Open project on GitHub", "Відкрити проєкт на GitHub"),
        ["Буфер"] = ("Clipboard", "Буфер"),
        ["Нет записей по выбранным условиям"] = ("No entries match the selected filters", "Немає записів за вибраними умовами"),
        ["Попробуйте переключить вкладку или фильтр, чтобы увидеть другие записи."] = ("Try changing the tab or filter to see other entries.", "Спробуйте змінити вкладку або фільтр, щоб побачити інші записи."),
        ["Удалить также закреплённые записи"] = ("Also delete pinned entries", "Також видалити закріплені записи"),
        ["Очистка истории"] = ("Clear history", "Очищення історії"),
        ["Очистить историю буфера обмена? Закреплённые записи по умолчанию останутся."] = ("Clear clipboard history? Pinned entries will be kept by default.", "Очистити історію буфера обміну? Закріплені записи залишаться за замовчуванням."),
        ["Отмена"] = ("Cancel", "Скасувати"),
        ["Файл изображения для этой записи не найден."] = ("The image file for this entry could not be found.", "Файл зображення для цього запису не знайдено."),
        ["Выбрать резервную копию"] = ("Choose a backup", "Вибрати резервну копію"),
        ["Резервная копия Clipboard Mini Bridge (*.zip)|*.zip"] = ("Clipboard Mini Bridge backup (*.zip)|*.zip", "Резервна копія Clipboard Mini Bridge (*.zip)|*.zip"),
        ["Резервная копия настроек и локальной истории успешно создана."] = ("The settings and local history backup was created successfully.", "Резервну копію налаштувань і локальної історії успішно створено."),
        ["Текущие настройки и локальная история будут заменены данными из выбранной копии. Перед заменой приложение автоматически сохранит текущие данные в отдельный ZIP-файл. Продолжить?"] = ("Current settings and local history will be replaced with data from the selected backup. The app will first save the current data to a separate ZIP file. Continue?", "Поточні налаштування та локальну історію буде замінено даними з вибраної копії. Перед заміною програма автоматично збереже поточні дані в окремий ZIP-файл. Продовжити?"),
        ["Восстановление резервной копии"] = ("Restore backup", "Відновлення резервної копії"),
        ["Журнал пока пуст. Запустите приложение и дождитесь попытки обнаружения устройств."] = ("The log is empty. Start the app and wait for a device discovery attempt.", "Журнал поки порожній. Запустіть програму й дочекайтеся спроби виявлення пристроїв."),
        ["Сохранить журнал сетевого обнаружения"] = ("Save network discovery log", "Зберегти журнал мережевого виявлення"),
        ["Текстовый журнал (*.log;*.txt)|*.log;*.txt"] = ("Text log (*.log;*.txt)|*.log;*.txt", "Текстовий журнал (*.log;*.txt)|*.log;*.txt"),
        ["Журнал диагностики сохранён."] = ("Diagnostic log saved.", "Журнал діагностики збережено."),
        ["Открепить от остальных окон"] = ("Unpin from other windows", "Відкріпити від інших вікон"),
        ["Вернуться в компактное окно"] = ("Return to compact window", "Повернутися до компактного вікна"),
        ["Устройство больше не подключено или уже сопряжено."] = ("The device is no longer connected or is already paired.", "Пристрій більше не підключено або його вже з’єднано."),
        ["Сопряжение"] = ("Pairing", "З’єднання"),
        ["Сопряжение KDE Connect"] = ("KDE Connect pairing", "З’єднання KDE Connect"),
        ["Проверочный код: "] = ("Verification code: ", "Код перевірки: "),
        ["Сравните код с тем, который отображается на другом устройстве. "] = ("Compare the code with the one shown on the other device. ", "Порівняйте код із тим, що відображається на іншому пристрої. "),
        ["Если вы доверяете этому устройству и коды совпадают, нажмите «Да»."] = ("If you trust this device and the codes match, select “Yes”.", "Якщо ви довіряєте цьому пристрою й коди збігаються, натисніть «Так»."),
        ["Запрос сопряжения KDE Connect"] = ("KDE Connect pairing request", "Запит на з’єднання KDE Connect"),
        ["Изображение превышает установленный лимит "] = ("Image exceeds the configured limit ", "Зображення перевищує встановлений ліміт "),
        [" МиБ для этого устройства."] = (" MiB for this device.", " МіБ для цього пристрою."),
        ["Плагин изображений для этого устройства выключен. Включите его в настройках устройства."] = ("The image plugin is disabled for this device. Enable it in the device settings.", "Плагін зображень для цього пристрою вимкнено. Увімкніть його в налаштуваннях пристрою."),
        ["Не удалось отправить изображение. Устройство должно быть подключено и сопряжено."] = ("Could not send the image. The device must be connected and paired.", "Не вдалося надіслати зображення. Пристрій має бути підключений і з’єднаний."),
        ["Текстовый плагин для этого устройства выключен. Включите его в настройках устройства."] = ("The text plugin is disabled for this device. Enable it in the device settings.", "Текстовий плагін для цього пристрою вимкнено. Увімкніть його в налаштуваннях пристрою."),
        ["В буфере Windows сейчас нет текста или поддерживаемого изображения."] = ("There is no text or supported image in the Windows clipboard.", "У буфері Windows зараз немає тексту або зображення підтримуваного формату."),
        ["Отправка содержимого с пометкой менеджера паролей запрещена настройками этого устройства."] = ("Sending content marked by a password manager is disabled in this device's settings.", "Налаштування цього пристрою забороняють надсилання вмісту з позначкою менеджера паролів."),
        ["Не удалось отправить текст. Устройство должно быть подключено и сопряжено."] = ("Could not send text. The device must be connected and paired.", "Не вдалося надіслати текст. Пристрій має бути підключений і з’єднаний."),
        ["Отзыв доверия"] = ("Revoke trust", "Відкликання довіри"),
        ["Удаление сопряжения"] = ("Remove pairing", "Видалення з’єднання"),
        ["Удалить сопряжение с этим устройством? Для повторного обмена данными потребуется сопрячь его заново."] = ("Remove pairing with this device? You will need to pair it again to exchange data.", "Видалити з’єднання з цим пристроєм? Для повторного обміну даними потрібно буде з’єднати його знову."),
        ["запрашивает сопряжение."] = ("is requesting to pair.", "надсилає запит на з’єднання."),
        ["Сравните его с кодом на Android-устройстве и подтвердите запрос там. "] = ("Compare it with the code on the Android device and confirm the request there. ", "Порівняйте його з кодом на пристрої Android і підтвердьте запит там. "),
        ["Не подтверждайте сопряжение, если коды не совпадают."] = ("Do not confirm pairing if the codes do not match.", "Не підтверджуйте з’єднання, якщо коди не збігаються."),
        ["Выход"] = ("Exit", "Вихід"),
        ["★ Закреплено"] = ("★ Pinned", "★ Закріплено"),
        ["☆ Закрепить"] = ("☆ Pin", "☆ Закріпити"),
        ["Поиск активен · UDP "] = ("Discovery active · UDP ", "Пошук активний · UDP "),
        ["Не удалось запустить сетевое обнаружение: "] = ("Could not start network discovery: ", "Не вдалося запустити виявлення пристроїв у мережі: "),
        ["Подключено устройств: "] = ("Connected devices: ", "Підключено пристроїв: "),
        ["Поиск активен · обнаружено устройств: "] = ("Discovery active · devices found: ", "Пошук активний · виявлено пристроїв: "),
        ["Поиск активен, но не удалось отправить UDP-объявление: "] = ("Discovery is active, but the UDP announcement could not be sent: ", "Пошук активний, але не вдалося надіслати UDP-оголошення: "),
        ["ОК"] = ("OK", "Гаразд"),
        ["Да"] = ("Yes", "Так"),
        ["Нет"] = ("No", "Ні"),
        ["Открыть буфер обмена"] = ("Open clipboard", "Відкрити буфер обміну"),
        ["Этот компьютер"] = ("This computer", "Цей комп’ютер"),
        ["Не удалось изменить автозапуск Windows."] = ("Could not change Windows startup settings.", "Не вдалося змінити налаштування автозапуску Windows."),
        ["Не удалось сохранить настройки приложения."] = ("Could not save application settings.", "Не вдалося зберегти налаштування програми."),
        ["Не удалось загрузить постоянную идентичность устройства. Приложение остановлено, чтобы не создавать новый ID и не нарушить существующие сопряжения."] = ("Could not load the persistent device identity. The app will exit to avoid creating a new ID and breaking existing pairings.", "Не вдалося завантажити постійну ідентичність пристрою. Програму буде закрито, щоб не створювати новий ID і не порушити наявні з’єднання."),
        ["Clipboard Mini Bridge — ошибка идентичности"] = ("Clipboard Mini Bridge — identity error", "Clipboard Mini Bridge — помилка ідентичності"),
        ["Clipboard Mini Bridge — сопряжение"] = ("Clipboard Mini Bridge — pairing", "Clipboard Mini Bridge — з’єднання"),
        ["Устройство «"] = ("Device “", "Пристрій «"),
        ["»? Для повторного обмена данными потребуется сопрячь его заново. Его настройки буфера обмена будут сохранены."] = ("”? You will need to pair it again to exchange data. Its clipboard settings will be preserved.", "»? Для повторного обміну даними потрібно буде з’єднати його знову. Налаштування буфера обміну буде збережено."),
        ["Отозвать доверие устройства «"] = ("Revoke trust for device “", "Відкликати довіру до пристрою «"),
        ["Не удалось открыть локальную историю буфера обмена. Исходные данные не были перезаписаны."] = ("Could not open local clipboard history. Existing data was not overwritten.", "Не вдалося відкрити локальну історію буфера обміну. Початкові дані не перезаписано."),
        ["Не удалось загрузить список доверенных устройств. Существующие данные не изменены."] = ("Could not load the trusted-device list. Existing data was not changed.", "Не вдалося завантажити список довірених пристроїв. Наявні дані не змінено."),
        ["Не удалось скопировать запись в буфер обмена."] = ("Could not copy the entry to the clipboard.", "Не вдалося скопіювати запис до буфера обміну."),
        ["Не удалось сохранить изменения истории буфера обмена."] = ("Could not save clipboard history changes.", "Не вдалося зберегти зміни історії буфера обміну."),
        ["Не удалось создать резервную копию."] = ("Could not create the backup.", "Не вдалося створити резервну копію."),
        ["Не удалось восстановить резервную копию. Исходные данные по возможности сохранены."] = ("Could not restore the backup. Existing data has been preserved where possible.", "Не вдалося відновити резервну копію. Початкові дані, наскільки можливо, збережено."),
        ["Данные восстановлены. Предыдущая версия сохранена отдельно:\n"] = ("Data restored. Previous version saved separately:\n", "Дані відновлено. Попередню версію збережено окремо:\n"),
        ["Не удалось восстановить параметр автозапуска Windows: "] = ("Could not restore the Windows startup setting: ", "Не вдалося відновити параметр автозапуску Windows: "),
        ["Не удалось сохранить журнал диагностики."] = ("Could not save the diagnostic log.", "Не вдалося зберегти журнал діагностики."),
        ["Не удалось открыть страницу проекта."] = ("Could not open the project page.", "Не вдалося відкрити сторінку проєкту.")
    };

    private static readonly Dictionary<string, string> ReverseEn = Texts.GroupBy(x => x.Value.En).ToDictionary(x => x.Key, x => x.First().Key, StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ReverseUk = Texts.GroupBy(x => x.Value.Uk).ToDictionary(x => x.Key, x => x.First().Key, StringComparer.Ordinal);

    public static event EventHandler? LanguageChanged;
    public static string LanguageMode { get; private set; } = "System";
    public static string CurrentLanguage { get; private set; } = ResolveLanguage("System");

    public static void SetLanguageMode(string? mode)
    {
        LanguageMode = mode is "ru" or "uk" or "en" ? mode : "System";
        CurrentLanguage = ResolveLanguage(LanguageMode);
        if (Application.Current is { } app)
        {
            foreach (Window window in app.Windows)
                ApplyToWindow(window);
        }
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string T(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
        var key = value;
        if (ReverseEn.TryGetValue(key, out var enKey)) key = enKey;
        else if (ReverseUk.TryGetValue(key, out var ukKey)) key = ukKey;
        if (Texts.TryGetValue(key, out var translated))
            return CurrentLanguage switch
            {
                "ru" => key,
                "uk" => string.IsNullOrWhiteSpace(translated.Uk) ? translated.En : translated.Uk,
                _ => translated.En
            };

        foreach (var entry in Texts.OrderByDescending(x => x.Key.Length))
        {
            var candidates = new[]
            {
                (Prefix: entry.Key, Source: entry.Key),
                (Prefix: entry.Value.En, Source: entry.Key),
                (Prefix: entry.Value.Uk, Source: entry.Key)
            };
            foreach (var candidate in candidates)
            {
                if (candidate.Prefix.Length <= 12 ||
                    !value.StartsWith(candidate.Prefix, StringComparison.Ordinal))
                    continue;

                var translatedPrefix = CurrentLanguage switch
                {
                    "ru" => candidate.Source,
                    "uk" => string.IsNullOrWhiteSpace(entry.Value.Uk) ? entry.Value.En : entry.Value.Uk,
                    _ => entry.Value.En
                };
                return translatedPrefix + value[candidate.Prefix.Length..];
            }
        }

        var separator = value.IndexOf("\n\n", StringComparison.Ordinal);
        if (separator > 0 && Texts.TryGetValue(value[..separator], out var prefix))
        {
            var translatedPrefix = CurrentLanguage switch { "ru" => value[..separator], "uk" => prefix.Uk, _ => prefix.En };
            return translatedPrefix + value[separator..];
        }
        return value;
    }

    public static void ApplyToWindow(Window window)
    {
        var visited = new HashSet<DependencyObject>();
        Visit(window);

        void Visit(DependencyObject node)
        {
            if (!visited.Add(node)) return;
            if (node is Window w && !BindingOperations.IsDataBound(w, Window.TitleProperty))
                w.Title = T(w.Title);
            if (node is TextBlock tb && !BindingOperations.IsDataBound(tb, TextBlock.TextProperty))
                tb.Text = T(tb.Text);
            if (node is ContentControl cc && cc.Content is string text &&
                !BindingOperations.IsDataBound(cc, ContentControl.ContentProperty))
                cc.Content = T(text);
            if (node is HeaderedContentControl hc && hc.Header is string header &&
                !BindingOperations.IsDataBound(hc, HeaderedContentControl.HeaderProperty))
                hc.Header = T(header);
            if (node is HeaderedItemsControl hi && hi.Header is string itemsHeader &&
                !BindingOperations.IsDataBound(hi, HeaderedItemsControl.HeaderProperty))
                hi.Header = T(itemsHeader);
            if (node is FrameworkElement fe && fe.ToolTip is string tip)
                fe.ToolTip = T(tip);

            try
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    Visit(VisualTreeHelper.GetChild(node, i));
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                // Logical-only WPF elements do not expose visual children.
            }

            foreach (var child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject logicalChild)
                    Visit(logicalChild);
        }
    }

    private static string ResolveLanguage(string mode)
    {
        if (mode is "ru" or "uk" or "en") return mode;
        var windowsLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return windowsLanguage is "ru" or "uk" ? windowsLanguage : "en";
    }
}
