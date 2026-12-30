# DotNetCommander — актуальний стан проєкту

> Цей файл — єдине джерело правди про **поточний** стан коду для AI-обв'язки (Harness,Agent).
> Плани на майбутнє й етапи розвитку — виключно в `ROADMAP.md`, тут їх не дублюємо.

## Проєктна документація та порядок читання

Перед зміною коду прочитай документи, що стосуються завдання:

| Документ | Призначення |
|---|---|
| `AGENTS.md` | Цей файл: поточний стан коду, структура, команди збірки й тестів, практичні поради |
| `AI_MODERNIZATION_GUIDELINES.md` | Методологія модернізації: цикл виконання завдання, верифікація, Definition of Done, правила для AI-функцій |
| `COMMENTS.md` | Архітектурні пояснення й технічні інваріанти |
| `ROADMAP.md` | Плани та черговість завдань |
| `CHANGE.md` | Історія змін |

Пріоритет у разі розбіжностей:

1. Фактичний код і результат його збірки. Якщо цей файл суперечить коду, довіряй коду й повідом про розбіжність.
2. `AGENTS.md` — що є зараз і як це збирати та перевіряти.
3. `COMMENTS.md` — які інваріанти не можна порушувати.
4. `AI_MODERNIZATION_GUIDELINES.md` — як виконувати зміни.
5. `ROADMAP.md` — що планується; він не описує поточний стан.

Якщо пріоритет усе одно неоднозначний, не обирай зручний варіант: назви конфлікт і запитай користувача.

## Опис проєкту
**DotNetCommander** — двопанельний файловий менеджер у стилі Total Commander / Norton Commander / Double Commander на Windows Forms.
Namespace: `DotNetCommander`

Поточна активна збірка:
- `Commander.NET.csproj` — `net8.0-windows10.0.22621.0`
- Версія: `1.12.1` 

Історична збірка:
- `DotNetCommander.csproj` — оригінальний .NET Framework-проєкт

## Точка входу
- `Program.cs` — `Main()` запускає `AppForm`

## Основні форми та вікна
- `Application/AppForm.cs` — головне вікно, меню (включно з `Help` → `README.md`, `CHANGE.md`, `ROADMAP.md`, `About`), панель дисків, дві файлові панелі, командний рядок та нижня смуга F-кнопок
- `Dialogs/Operations/FormCopy.cs` — асинхронний діалог копіювання/переміщення з прогресом і скасуванням
- `Dialogs/Operations/FormDelete.cs` — асинхронний діалог видалення з прогресом і скасуванням
- `Dialogs/Operations/FormFileConflict.cs` — діалог конфлікту файлів для `copy/move`
- `Dialogs/Operations/FormArchiveOperation.cs` — асинхронний діалог створення й розпакування архівів з прогресом і скасуванням
- `Dialogs/Common/FormSettings.cs` — commander-style `Options` з категоріями `View`, `Editor`, `Rich Text`, `Operations`, `AI organizer`, `Performance`
- `Dialogs/Common/FormAiModels.cs` — каталог моделей вибраного Ollama endpoint із фільтрами capabilities, розширеними параметрами та вибором моделі за замовчуванням
- `Dialogs/Common/FormVectorIndex.cs` — асинхронна індексація активної фізичної папки у локальний per-root VectorStore з прогресом і скасуванням
- `Dialogs/Common/FormSemanticSearch.cs` — semantic search та мінімальний RAG-діалог за індексованими файлами з top-K джерелами, форматованим Markdown-відображенням відповіді й відкриттям її в окремому вікні для збереження
- `Dialogs/Common/FormAbout.cs` — `About` з версією, описом, шляхами до виконуваного файла і `user.config`
- `Dialogs/Common/FormKeyboardHelp.cs` — спільне commander-style вікно клавіатурної довідки з локалізованою таблицею shortcut/action
- `Dialogs/Common/FormNewFile.cs` — commander-style створення нового файла з вибором редактора
- `Dialogs/Common/FormNewFolder.cs` — commander-style створення каталогів і підкаталогів
- `Viewers/Images/ImageView.cs` — інтерактивний перегляд зображень із zoom/pan/status bar та EXIF; EXIF-залежності лежать у цій самій гілці
- `Editors/Text/TextEdit.cs` — редактор текстових і Markdown-файлів
- `Editors/RichText/RtfEdit.cs` — редактор RTF і фоновий Markdown-to-RTF renderer з таблицями, списками, цитатами, links, локальними images та вкладеним inline-форматуванням
- `Viewers/Csv/CsvView.cs` — окремий переглядач CSV-подібних файлів разом із CSV loader
- `Viewers/Compare/` — side-by-side порівняння (`Shift+F3`): текстові алгоритми `Classic` / `Myers`, ручні якори, перенесення і добровільна локальна статистика; окремі CSV, image і binary режими
- `Viewers/Raw/RawFileView.cs` — потоковий RAW/Hex viewer для довільних файлів із block navigation, hexadecimal offsets та ASCII column
- `Dialogs/Legacy/` — legacy допоміжні діалоги (`InputBox`, `frmOptions`, `frmWait`) зі збереженим старим API, але вже зі спільною типографікою та візуальним стилем актуальних службових форм

## Ключові компоненти
- `Browsers/FileSystem/FileBrowser.cs` — основна файлова панель на `ListView`; watcher-події коалесцяться через `DirectoryRefreshCoalescer` (refresh після 350 мс тиші, максимум раз на 1.5 с під час storm, re-arm на `FileSystemWatcher.Error`)
- `Browsers/BrowserPanelBase.cs` — базовий контракт для фізичних і майбутніх віртуальних панелей: location, items, selection, capabilities, navigation, refresh
- `Browsers/Archives/` — read-only archive panel, читання entries, сортування за колонками та матеріалізація окремих файлів для Quick View / `F3`
- `Browsers/Gedcom/` — ієрархічна GEDCOM-панель для всіх level-0 tags (`INDI`, `FAM`, `NOTE` та інші), типізовані каталоги персон/сімей, generic records, `F3` повного запису, груповий export через `F5`, Quick View родинного графа та векторні піктограми статі
- `Browsers/DataSets/` — read-only DataSet-панель для `.dsx`: таблиці, рядки, schema relations і безпечне XML-читання зі strict-first fallback для невалідних XML 1.0 символів
- `Browsers/Search/` — панель результатів асинхронного пошуку за маскою/regex та вмістом із прогресом і скасуванням
- `Browsers/Compound/` — read-only CFBF/OLE2 provider: storages, streams, класифікація документа та безпечна матеріалізація окремих потоків; embedded streams (`ObjectPool`, CLSID) вважаються ненадійними: `Enter` не запускає їх через системну асоціацію, зовнішнє відкриття — лише явна дія «Open externally...» з попередженням
- `ThirdParty/OpenMcdf/` — локальний source snapshot OpenMcdf, який компілюється безпосередньо в `DotNetCommander.dll`; upstream commit зафіксований, MPL-2.0 збережено, окрема DLL і NuGet не використовуються
- `Controls/Preview/` — загальний Quick View та інтерактивний перегляд зображень
- `Controls/Navigation/` — breadcrumb-навігація та її сегментні кнопки
- `Services/Operations/FileOperationService.cs` — планування та виконання `copy/move/delete`; енумерація не спускається в reparse points (junction-лінки пропускаються при копіюванні й знімаються як лінки при `move`/`delete`), read-only атрибути знімаються перед delete/overwrite, при копіюванні зберігаються `Hidden`/`System`/`ReadOnly`-атрибути джерела; ACL-відмова під час обходу дерева дає `DirectoryAccessDeniedException` → структурований `CompletedWithErrors` без виконаних дій, conflict-скан не падає, deny-окремого файла йде через failure handler
- `Services/AI/AiOrganizationService.cs` — локальний Ollama-клієнт для безпечного JSON-планування впорядкування файлів за метаданими, обмеженими фрагментами тексту й явно вибраними зменшеними зображеннями для vision-моделей; модель не виконує файлові операції напряму
- `Services/AI/VectorStore.cs`, `VectorStoreRegistry.cs`, `VectorIndexService.cs` — binary snapshot format v2, настраюване центральне сховище окремих per-root індексів, Ollama embeddings, incremental indexing, linear top-K і RAG glue
- `Services/Archives/ArchiveService.cs` — виконання створення й безпечного розпакування архівів на стандартних API .NET 8; визначення типу делеговано `FileTypeClassifier`
- `Application/CommandService.cs` — виконання основних commander-команд і відкриття внутрішніх viewer/editor форм
- `Services/Files/` — доступ до файлової системи, класифікація типів, XML-aware визначення кодування тексту та process-wide кеш shell-іконок
- `Services/UI/DialogStyleService.cs` — типографіка та спільний стиль службових діалогів
- `Infrastructure/Platform/Windows/WinContextMenu.cs` — shell-дії `Open`, `Open with...`, `Properties`, запуск у persistent console
- `Infrastructure/Platform/Windows/WinCommandLine.cs` — виконання введених команд через Windows command processor у каталозі активної панелі
- `Infrastructure/Platform/Windows/LongPathPolicy.cs` — політика extended-length (`\\?\`) префіксів для Win32/shell-викликів; застосовується на `SHGetFileInfo`, `ShellExecuteEx` і запусках процесів через failure-retry; `app.manifest` декларує `longPathAware`
- `Infrastructure/Settings/SettingsStorage.cs`, `StableSettingsProvider.cs` — стабільний `%LOCALAPPDATA%\DotNetCommander\user.config` для `Settings.Default`; імпорт вибраного старого конфіга перевіряє типи й створює резервну копію поточного файла
- `Infrastructure/Diagnostics/PerfTrace.cs` — вимкнена за замовчуванням допоміжна трасировка продуктивності
- `LogService` — централізоване логування (застосовується поступово в критичних сценаріях)

## Поточні можливості
- двопанельна навігація по файловій системі з адресним рядком і панеллю дисків;
- `Tools -> AI folder organizer...` формує через Ollama перевірюваний план переміщення/перейменування файлів верхнього рівня активної фізичної папки пакетами настроюваного розміру; контракт вимагає `move/skip/need_content` для кожного файла, один раз повторює запит для пропущених елементів і показує progress/elapsed/ETA. Режими `Auto`, metadata-only і metadata+content керують контекстом; окремий summary-only режим описує папку без файлових дій. Для vision-моделі користувач явно вибирає до 12 зображень, переглядає зменшені JPEG-копії й підтверджує надсилання. `/api/tags` постачає список, параметри й capabilities моделей, у planner-комбо потрапляють completion-моделі, а розширена таблиця доступна з `Options -> AI organizer -> Models`. Підстави з метаданих і тексту перевіряються локально; опис зображення є твердженням моделі й потребує перевірки користувачем, тому відповідні дії початково не вибрані. Виконання лише після підтвердження через `FileOperationService`, без видалення, перезапису та виходу за межі папки;
- `Tools -> Index folder...`, `Semantic search...` і `Ask indexed files...` створюють/оновлюють локальні per-root vector indexes через Ollama `/api/embed`, виконують linear top-K та формують обмежений RAG-контекст для `/api/chat`; формат v2 фіксує model digest і vector dimension, а шлях, окремий embedding endpoint, embedding-модель, типи файлів і ліміти доступні в `Options`;
- `Alt+F7` запускає фоновий пошук у каталозі за маскою/regex, текстом, розміром і датою зміни; результати відображаються як `SearchBrowser`, підтримують preview, copy/move/delete та перехід до розташування знахідки через `Ctrl+G` або контекстне меню; `Ctrl+F` фіксує поточні результати й показує їх у пасивній панелі як read-only перелік («Feed to passive panel»); діалог пошуку показує сесійну історію останніх 10 запитів із повним відновленням полів і кнопкою очищення;
- Файлова, GEDCOM та DataSet-панелі використовують `AddressBar` із компактними breadcrumb-сегментами та mouse-friendly кнопками `Back`, `Up` і `Refresh`, що викликають ті самі команди, що `Backspace`, `Ctrl+PgUp` і `Ctrl+R`;
- фізична панель підтримує інверсію виділення (`Num *`), вибір і зняття вибору за маскою (`Num +`/`Num -`) та копіювання повних шляхів, імен і відносних шляхів у буфер як текст; помилки метаданих одного елемента не скасовують список усього каталогу;
- commander-style командний рядок під панелями: запуск програм і команд із параметрами в каталозі активної панелі, історія через `Up/Down`, фокус через `Ctrl+L`, `Ctrl+Enter` вставляє назву поточного елемента, `Shift+Enter` залишає консоль відкритою;
- `Quick View` для тексту, зображень і невеликих CSV-подібних файлів;
- Quick View асинхронно показує text, formatted RTF/Markdown, image, CSV, GEDCOM graph і Word Binary plain text; text/RTF fonts та size limits беруться з `Options`, для plain text видно визначене кодування;
- Quick View і `ImageView` по `F3` спільно використовують `InteractiveImageViewControl`: zoom-at-cursor колесом, `+`/`-`, pan, reset-to-fit; масштаб і розміри показуються в status рядку без накладки поверх зображення;
- для image Quick View і `ImageView` status рядок доповнюється описом із `descript.ion` у каталозі зображення; parser підтримує quoted filenames, UTF-8/BOM та системне ANSI-кодування;
- `Quick View` у GEDCOM-панелі показує інтерактивний родинний граф вибраної особи з pan/zoom; `F3` відкриває повний текст поточного GEDCOM-запису;
- GEDCOM-панель відкривається кореневим каталогом типів: `Persons (INDI)`, `Families (FAM)`, `Notes (NOTE)` і динамічними розділами для решти тегів нульового рівня;
- вбудоване порівняння файлів (`Shift+F3`): текстові `Classic` / `Myers`, ручні якори, перенесення рядків і добровільна статистика; окремі CSV, image і binary режими;
- `F3` відкриває binary/archive файли у потоковому RAW/Hex viewer; binary/unknown файли без бінарних керівних символів у першому 1 KiB класифікуються як текстові (з урахуванням BOM і XML declaration), а `Ctrl+F3` примусово показує RAW для будь-якого вибраного файла незалежно від розширення;
- `F3` для Word Binary `.doc`/CFBF витягує main story як plain text через `FIB`, `0Table`/`1Table` і `CLX/Piece Table`; те саме працює для потоку `WordDocument` усередині `CompoundBrowser` та в Quick View, а `Ctrl+F3` лишається RAW;
- текстовий viewer, Quick View і text compare враховують BOM та `encoding="..."` з XML declaration (зокрема `windows-1251` у `.fb2`), а `TextEdit` зберігає виявлене кодування;
- великі RTF, text та image файли не блокуються загальним preview-size limit; ліміт `9 MiB` застосовується лише до Markdown-to-RTF render, після нього `F3` переходить у RAW;
- окремі вікна для `ImageView`, `TextEdit`, `RtfEdit`, `CsvView`;
- `TextEdit`, `RtfEdit`, `ImageView` та `CsvView` мають `F1`-help; `RtfEdit`, `ImageView` і `CsvView` використовують структуроване commander-style вікно довідки замість `MessageBox`;
- `RtfEdit` локалізовано для `EN/UK/DE`; plain text і Markdown зберігають визначене кодування, а Markdown preview підтримує fenced code, списки, цитати, links, локальні images, emoji та вкладені styles;
- drag-and-drop з `Explorer`, інших файлових менеджерів і між панелями;
- конфлікт-орієнтовані `copy/move` з `overwrite`, `skip`, `rename` і масовими рішеннями (`apply to all`);
- стійкі пакетні `copy/move/delete`: помилка окремого елемента підтримує retry/skip/cancel, завершення показує структурований підсумок, а операції виконуються через неблокуючу послідовну чергу;
- створення архівів через `Alt+F5` і розпакування через `Alt+F9`; підтримуються `ZIP`, `TAR`, `TAR.GZ` / `TGZ`, path traversal блокується;
- вхід у підтримуваний архів подвійним кліком або `Enter` як у каталог; відкритий архів тимчасово відображається як логічний пристрій у drive toolbar і зникає після виходу;
- `Backspace` відновлює попередній список поточної панелі навіть між різними фізичними/архівними пристроями; `Ctrl+PgUp` завжди переходить лише до батьківського каталогу;
- `Ctrl+PgDn` відкриває `.ged` як GEDCOM-панель, `.dsx` як DataSet-панель, перевіряє archive signature, а потім тихо пробує прочитати інші файли як DataSet XML незалежно від розширення;
- `Ctrl+PgDn` також розпізнає CFBF/OLE2 signature незалежно від розширення та відкриває `CompoundBrowser`; звичайний `Enter` для Office-документів лишається системним відкриттям;
- DataSet-панель показує каталоги `Tables` і `Relations`, довільні колонки/рядки таблиць та parent/child columns зв’язків; режим read-only, читання виконується у фоні, а після секундної затримки показується неблокувальний `Wait`;
- Quick View і `F3` матеріалізують лише вибраний файл архіву в тимчасовий session-каталог; `F5` копіює вибрані записи до пасивної файлової панелі; в GEDCOM-панелі `F5` експортує всі виділені записи як окремі файли з розширенням тегу;
- сортування за колонками у `FileBrowser` і `ArchiveBrowser`: `..` завжди перший, а опційне `Options -> View` групування окремо сортує каталоги перед файлами у файловій панелі;
- перемикання режимів перегляду: `Details`, `List`, `Small Icons`, `Large Icons`, `Tiles`;
- shell-дії для файлів: `Open`, `Open with...`, `Properties` (через `WinContextMenu`);
- `Shift+Enter` для запуску `.bat/.cmd/.exe/.com/.ps1` у консолі, що не закривається;
- `Ctrl+R` для ручного refresh активної панелі, плюс опційне автооновлення каталогу при зовнішніх змінах;
- `Ctrl+N` відкриває порожній текстовий документ у фізичній панелі або нову розмову в чатах; шлях документа запитується під час першого збереження;
- `Shift+F4`, `Shift+F5`, `Shift+F6`, `F7` для commander-style створення файла, копії з новим іменем, перейменування та створення каталогу; після `F7` новий каталог типово відкривається, це можна змінити в `Options`;
- жива нижня F-панель показує `Shift` / `Alt` / `Ctrl` в окремій крайній комірці, залишає непідтримувані модифіковані кнопки порожніми й відображає `Ctrl+F3` RAW/Hex;
- меню `Help` з `About`, перевіркою оновлень за останнім GitHub-релізом і переглядом `README.md`, `CHANGE.md`, `ROADMAP.md`;
- збереження геометрії головного вікна з відновленням maximized-стану і перевіркою монітора;
- налаштування шрифтів, ширин колонок, CSV preview, directory watching, мови інтерфейсу, окремо `RtfEdit` / Markdown preview і типографіки службових діалогів;
- запам'ятовування останнього шляху для кожного диска окремо по кожній панелі;
- локалізація `EN`, `DE`, `UK`;
- Windows-специфіка: іконки, `.lnk`, список дисків, безпечніший shell API без `x86-only` interop-залежності; long-path hardening: `longPathAware`-маніфест, `LongPathPolicy`-ретраї на shell-межах, BCL-операції покриті можливостями .NET 8.

## Архітектурні орієнтири
- UI-логіка поки що зосереджена переважно в `AppForm` і `FileBrowser`.
- Файлові операції та частина команд уже винесені в `FileOperationService`, `CommandService`, `FileSystemService`.
- Локалізація централізована через `Language.cs` і ресурси `Resources/Language*.resx`.
- `OS.cs` лишається фасадом між Windows- і Unix-специфічною логікою, хоча практичний фокус проєкту зараз — Windows.
- `Dialogs/Common/` і `Dialogs/Operations/` — актуальні службові діалоги; `Dialogs/Legacy/` — сумісний legacy-шар, візуально вирівняний через `DialogStyleService`.
- `FileBrowser`, `ArchiveBrowser`, `GedcomBrowser`, `DataSetBrowser`, `SearchBrowser` і `CompoundBrowser` наслідують `BrowserPanelBase`; `FileBrowser` лишається сумісним host-контролом для `AppForm` і перемикає фізичний/віртуальні режими без заміни панелі у layout.

## Спільний контракт viewer-форм
- Viewer-форми мають `KeyPreview = true` і обробляють глобальні клавіші через `ProcessCmdKey`, щоб shortcut працював незалежно від дочірнього control у фокусі.
- `Esc` завжди закриває viewer. Якщо триває фонова операція, закриття спочатку сигналізує її cancellation; завершення async-коду не повинно оновлювати вже закриті або disposed controls.
- `F1` відкриває спільний локалізований `FormKeyboardHelp` із фактичним переліком команд саме цієї форми; довгий неструктурований `MessageBox` для нових або оновлених viewer-форм не використовуємо.
- Повторне читання поточного файла, якщо воно підтримується viewer-ом, доступне через `F5`; `Ctrl+R` може бути рівнозначним shortcut для узгодженості з файловими панелями. Toolbar-команда і shortcut мають викликати один метод.
- Viewer показує поточний файл/режим і корисний підсумок у title, toolbar або status bar; тривалі операції показують progress і дають явне скасування.
- Геометрія окремого viewer-вікна відновлюється між відкриттями; координати та розмір запам'ятовуються лише у `FormWindowState.Normal`, щоб не зберігати maximized/minimized bounds як звичайний розмір.
- Видимі підписи, help-тексти, status/error повідомлення додаються до `Resources/Language.resx`, `Language.uk.resx` і `Language.de-DE.resx`; винятки проходять через `LogService` перед показом локалізованої помилки.
- Специфічні можливості залишаються локальними для viewer-а: zoom/pan для images, block navigation для RAW, table selection/copy для CSV тощо. Спільний контракт не повинен стирати корисну спеціалізацію.

## Структура проєкту
```text
DotNetCMD/
├── Program.cs
├── Application/
│   ├── AppForm.cs / .Designer.cs / .resx
│   └── CommandService.cs
├── Browsers/
│   ├── BrowserPanelBase.cs
│   ├── Archives/         # ArchiveBrowser + catalog
│   ├── Compound/         # CompoundBrowser (CFBF/OLE2, read-only)
│   ├── DataSets/         # DataSet XML loader, tables and relations browser
│   ├── FileSystem/       # FileBrowser + watcher coalescer + designer/resources
│   ├── Gedcom/           # browser, catalog, graph, icons
│   └── Search/           # SearchBrowser (результати асинхронного пошуку)
├── Controls/
│   ├── Navigation/       # AddressBar controls
│   └── Preview/          # Quick View controls
├── Dialogs/
│   ├── Common/           # About, Settings, New File/Folder
│   ├── Operations/       # Copy, Delete, Conflict, Archive
│   └── Legacy/           # InputBox, frmOptions, frmWait
├── Editors/
│   ├── Text/
│   └── RichText/
├── Viewers/
│   ├── Csv/              # viewer + loader
│   ├── Compare/
│   ├── Raw/              # streaming RAW/Hex viewer
│   └── Images/           # ImageView + EXIF dependencies
├── Services/
│   ├── AI/               # AiOrganizationService, VectorStore*, VectorIndexService (Ollama)
│   ├── Archives/
│   ├── Files/
│   ├── Operations/
│   └── UI/
├── Infrastructure/
│   ├── Diagnostics/
│   ├── Localization/
│   ├── Platform/         # OS.cs facade
│   │   └── Windows/      # WinContextMenu, WinCommandLine, LongPathPolicy
│   └── Settings/
├── Resources/
│   ├── Language.resx
│   ├── Language.de-DE.resx
│   ├── Language.uk.resx
│   └── icon.ico / icon512.ico
├── Properties/
│   ├── Settings.settings
│   ├── Settings.Designer.cs
│   ├── Resources.resx
│   └── Resources.Designer.cs
├── ThirdParty/
│   └── OpenMcdf/
│       └── src/          # локальний source snapshot OpenMcdf
└── Tests/                      # тестовий проєкт (xUnit)
    ├── DotNetCommander.Tests.csproj
    ├── TemporaryDirectory.cs
    ├── FileTypeClassifierTests.cs
    ├── TextFileEncodingServiceTests.cs
    ├── SearchServiceTests.cs
    ├── SearchQueryHistoryTests.cs
    ├── FileOperationServiceTests.cs
    ├── CsvTableLoaderTests.cs
    ├── DataSetCatalogServiceTests.cs
    ├── GedcomCatalogServiceTests.cs
    ├── LongPathPolicyTests.cs
    ├── DirectoryRefreshCoalescerTests.cs
    ├── ArchiveExtractionSafetyTests.cs
    ├── CompoundSecurityTests.cs
    ├── CompoundParsingTests.cs
    ├── AiImagePreparationTests.cs
    └── FileSystemServiceTests.cs
```

## Збірка
- Базова команда: `dotnet build Commander.NET.csproj`
- Тести: `dotnet test Tests/DotNetCommander.Tests.csproj`; `Tests\**` виключено з компіляції основного проєкту, доступ до internal-типів — через `InternalsVisibleTo`. Фактичний результат і кількість тестів визначаються поточним запуском.
- Платформа: Windows / WinForms
- Активна збірка працює в `AnyCPU/x64` режимі без обов'язкової `x86-only` shell-залежності

## Відомі поточні обмеження

- автоматичні тести є лише для частини сервісів (`Tests/`: classifier, encoding, search filters, search query history, archive extraction safety, compound embedded-stream classification, `FileOperationService` copy/move/delete/conflicts включно з junction/reparse, атрибутами та ACL-відмовами, path helpers, CSV loader, DataSet XML reader, GEDCOM catalog parser, CFBF parsing/container path safety, `LongPathPolicy`); UI покриті тестами відсутні;
- немає CI;
- drag-and-drop shell integration ще не доведений до повного Explorer-like рівня;
- автооновлення каталогу стабілізовано через `DirectoryRefreshCoalescer`, але edge-case shell-сценарії масових зовнішніх змін ще не перевірялися вручну;
- UI-консистентність між viewer/editor формами ще не доведена до спільного стандарту help/hotkeys/menus;
- `Dialogs/Legacy/` зберігає legacy API і структуру, хоча його візуальний стиль уже узгоджено з актуальними діалогами.
- архівна панель поки read-only: доступні навігація, preview/open і copy-out через `F5`; rename/delete/create/paste всередині архіву не підтримуються, reparse points під час пакування навмисно пропускаються.

## Практичні поради для AI-обв'язки та агентів

- Робочий цикл завдання, перевірки за типом змін і Definition of Done — у `AI_MODERNIZATION_GUIDELINES.md`; тут лише специфіка поточного коду.
- Зміни мінімальні й обмежені завданням: без «тихого» рефакторингу сусіднього коду й без нових залежностей без обґрунтування.
- Перед зміною публічного контракту (`BrowserPanelBase`, `BrowserPanelCapabilities`, сигнатури `Services/`) знайди всі реалізації та місця використання й погодь зміну з користувачем.
- Не стверджуй, що збірка чи тести пройшли, якщо не запускала їх; у підсумку вказуй, що реально перевірено, а що ні.
- Після завершення завдання онови `CHANGE.md`; якщо зміна впливає на план — `ROADMAP.md`.
- Перед командами контролю версій визнач систему для поточної робочої копії: для `.hg` використовуй Mercurial (`hg status`, `hg log`), для `.git` — Git (`git status`, `git log`). Якщо присутні обидва або систему не вдалося визначити, перевір контекст проєкту й за потреби уточни у користувача, яку систему вважати основною.
- Якщо змінюєш AI-функції (`Services/AI/`, AI organizer, векторний індекс), дотримуйся розділу 8 гайдлайнів: модель не виконує файлові операції напряму, її відповідь — недовірений ввід, ключі не потрапляють у код і логи, мережеві виклики йдуть поза UI-потоком зі скасуванням.
- Якщо змінюєш текст інтерфейсу, перевіряй `Resources/Language.resx` і принаймні fallback в `EN`.
- Якщо змінюєш гарячі клавіші або поведінку панелі, перевіряй `AppForm` і `FileBrowser` разом.
- Якщо змінюєш файлові операції, не розмазуй логіку назад у форми — краще розвивати `FileOperationService`.
- Якщо змінюєш архівні формати або сигнатури, роби це у `FileTypeClassifier`; виконання pack/unpack і перевірки extraction paths лишаються в `ArchiveService`, захист від виходу за каталог призначення не послаблюй.
- Нові типи панелей будуй від `BrowserPanelBase` і описуй дозволені операції через `BrowserPanelCapabilities`, а не через перевірки конкретного UI-класу.
- Якщо змінюєш shell-інтеграцію, тестуй окремо файли, папки, `.lnk`, `.bat/.cmd` і сценарії без файлової асоціації.
- Після змін у `Services/` запускай `dotnet test Tests/DotNetCommander.Tests.csproj` і додавай нові випадки до наявних тестових класів замість окремих одноразових перевірок.
- Для форм типу `Viewer` і `Editor` бажано підтримувати `F1` як коротку довідку про доступні дії та їхні гарячі клавіші саме в цій формі.
- Зараз проєкт переважно відповідає цим орієнтирам, але в коді ще залишилися структурні legacy-острівці: API класів у `Dialogs/Legacy/`, старий EXIF-код у `Viewers/Images/` і частина UI-рядків без повної локалізації.
- Плани, етапи й майбутні фічі — дивись `ROADMAP.md`, а не сюди; цей файл описує лише те, що вже реально є в коді.

## Інтегровані можливості CFBF/OLE2

- Експорт потоків і сховищ, bounded export вкладених payload, метадані OLE та звіт цілісності доступні в CompoundBrowser. Best-effort експорт відновлює лише доступні потоки, не ремонтує файл і не перевіряє підписи.
- Тимчасові сесії мають блокування та асинхронне очищення. Пошук усередині потоків CFBF не інтегровано.
