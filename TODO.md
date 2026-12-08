# TODO — gv-rv

Відкриті пункти: 64–67 (етап 7: перенесення на Linux/macOS).

## Виконані етапи (Етап 1: локальний/SMB переглядач та інсталятор)
- [x] 1. Створити базову структуру рішення (`gv-rv.sln`, `gv-rv.Core`, `gv-rv` WPF `x86`, `gv-rv.Tests`).
- [x] 2. Уточнити формат папок/файлів GeoVision 8.9.1, зафіксувати в `docs/` і реалізувати `ArchiveSegment` + `ArchiveIndexer` + юніт-тести.
- [x] 3. Реалізувати `TimelineService` та юніт-тести навігації по таймлайну.
- [x] 4. Реалізувати базовий WPF-інтерфейс (`MainWindow`, легкий Metro UI, теми День/Ніч, локалізація EN/UK, дерево камера→дата→записи з тривалістю, нижня панель відтворення).
- [x] 5. Оптимізація, локальний інсталятор Inno Setup (`build.ps1`, `.NET 8 x86`, `VC++ 2008 x86`, тиха реєстрація `GeoCodecReg`) та синхронізація з GitHub.

---

## Поточні завдання (Етап 2: сумісність та надійність відтворення архівів)
- [x] 6. **Діагностика й авторемонт пошкоджених/нефіналізованих `.avi` (`AviRepairService`)** — реалізовано потоковий ремонт заголовків і добудову `idx1` у тимчасовий кеш `%TEMP%` без зміни оригіналів, інтегровано в `LocalDirectoryArchiveSource` та асинхронне підвантаження.
- [x] 7. **Збереження налаштувань у теці з програмою (`gv-rv.settings.json`)** — автозбереження і відновлення при запуску мови (`EN/UK`), теми (`День/Ніч`) та останньої теки архіву, включно з правами запису `users-modify` у `{app}` в інсталяторі.
- [x] 8. **Лінива індикація пошкоджених файлів (`!`) та оптимізація швидкодії (`v1.0.6`)** — фонова перевірка лише відкритої камери/дати з `!` у дереві, `O(log N)` пошук та кеш дат у `TimelineService`, кеш тек і `ValueSpan` у `GeoVisionFileNameParser`, паралельний скан підтек в `ArchiveIndexer`, одноразове відкриття потоку в `AviRepairService`, A/B-swap `MediaElement` у `CameraTileControl`, рендеринг таймлайну через `StreamGeometry`, асинхронні переходи сегментів і реліз без `.pdb`.

---

## Першочергові завдання
- [x] 14. **Оновлення програми з GitHub Releases (`andysu/gv-rv`)** — перевірка нової версії через GitHub Releases API, завантаження інсталятора `gv-rv-setup-v*-win-x86.exe` у `%TEMP%` та запуск оновлення з інтерфейсу.
  - Погоджено: 2026-12-05; уточнення 2026-12-05: виконувати першим перед скіном.
  - План: (1) моделі (`GitHubReleaseInfo`, `UpdateCheckResult`) та `GitHubUpdateService` у `gv-rv.Core` + юніт-тести в `gv-rv.Tests`; (2) інтеграція в `AppSettings` (автоперевірка при старті) та UI (кнопка перевірки оновлень, діалог із Release Notes, прогрес завантаження, запуск інсталятора).
  - Перевірка: створено `GitHubReleaseInfo.cs`, `GitHubUpdateService.cs`, `GitHubUpdateServiceTests.cs` (5 тестів), `UpdateDialog.xaml(.cs)`, інтегровано в `MainWindow` і `AppSettings`; XML `.xaml`/`.resx` та паритет ключів EN/UK валідні (`OK`); `dotnet test`/`dotnet build` потребують Windows `.NET 8 SDK`.
- [x] 15. **Класичний скін інтерфейсу «GeoVision ViewLog» (`ClassicViewLog`)** — третя перемикана тема інтерфейсу, максимально наближена до класичного ViewLog (сріблястий корпус, круглі металеві кнопки, синій LCD-дисплей, права панель дерева/подій та вертикальний тулбар).
  - Погоджено: 2026-12-05; уточнення 2026-12-05: реалізувати як третю тему поруч із `Metro Light` / `Metro Dark`, без додавання кнопки збереження скріншота (`BMP/PNG`), виконувати після пункту 14.
  - План: (1) `AppThemeMode` (`Light`, `Dark`, `ClassicViewLog`) у `AppSettings` (зі зворотною сумісністю `IsDarkTheme`) та `ThemeManager` + тести; (2) `ClassicViewLogTheme.xaml` (металеві градієнти, круглі кнопки, синій LCD-дисплей, жовто-чорний OSD у `CameraTileControl`); (3) адаптація макета `MainWindow` під режим `ClassicViewLog` із збереженням наявного функціоналу.
  - Перевірка: створено `AppThemeMode.cs`, `ClassicViewLogTheme.xaml`, додано стилі в `MetroStyles.xaml`, адаптовано `MainWindow.xaml(.cs)`, `CameraTileControl.xaml`, `ThemeManager.cs`, `AppSettingsStore.cs` та тест у `AppSettingsStoreTests.cs`; XML `.xaml`/`.resx` (9/9), паритет ключів EN/UK та паритет ключів тем валідні (`OK`); `dotnet test`/`dotnet build` потребують запуску на Windows.
- [x] 16. **Виправлення збірки WPF (`SeekRelative`) і автотести паритету ресурсів/тем** — усунути помилку компіляції `CS0103` у `MainWindow.xaml.cs` після коміту `463b63a` та закріпити перевірку `.resx`/темових словників у `gv-rv.Tests`.
  - Погоджено: 2026-12-05
  - План: (1) винести `SeekRelative(TimeSpan delta)` у `MainWindow.xaml.cs` для `ClassicSeekBackButton_Click`, `ClassicSeekForwardButton_Click` та `Key.Left`/`Key.Right`; (2) додати юніт-тести паритету ключів `Strings.resx` ↔ `Strings.uk.resx` і словників тем (`LightTheme`, `DarkTheme`, `ClassicViewLogTheme`) у `gv-rv.Tests`; (3) перевірити `dotnet build gv-rv.sln -c Release` і `dotnet test gv-rv.Tests/gv-rv.Tests.csproj`.
  - Перевірка: виправлено `SeekRelative` у `MainWindow.xaml.cs`, додано `ResourceAndThemeParityTests.cs`, пройдено `dotnet build gv-rv.sln -c Release` (0 помилок) та `dotnet test` (47/47), зібрано `gv-rv-setup-v1.0.11-win-x86.exe` (`Directory.Build.props` → `1.0.11`).
- [x] 17. **Фолбек `/releases` при `HTTP 404` в `GitHubUpdateService` та явний вибір 3 тем у Metro і `ClassicViewLog`** — прибирати помилку `HTTP 404` при pre-release/відсутності stable-релізу та зробити перемикання `День / Ніч / ViewLog` і повернення з `ClassicViewLog` очевидним у 1 клік.
  - Погоджено: 2026-12-05
  - План: (1) у `GitHubUpdateService` при `404` на `/releases/latest` робити фолбек на `/releases?per_page=10` (найновіший non-draft реліз; якщо релізів ще немає — повертати `IsUpdateAvailable = false` без помилки `HTTP 404`) + тести в `GitHubUpdateServiceTests`; (2) у `TopMetroToolbar` замінити кнопку `ThemeToggleButton` на `ComboBox` вибору теми (`День` / `Ніч` / `ViewLog`), а на правій панелі `ClassicRightRail` додати меню вибору теми (`День` / `Ніч` / `ViewLog`) по кліку на круглу кнопку теми; (3) оновити `README.md`, перевірити `dotnet build`, `dotnet test` і зібрати новий інсталятор через `build.ps1`.
  - Перевірка: додано фолбек `/releases?per_page=10` у `GitHubUpdateService.cs` + тест у `GitHubUpdateServiceTests.cs`, додано `ThemeComboBox` і `ClassicThemeButton` меню в `MainWindow.xaml(.cs)`, `ThemeLabel` у `Strings(.uk).resx`, оновлено `README.md`; пройдено `48/48` тестів і зібрано `gv-rv-setup-v1.0.12-win-x86.exe` (`Directory.Build.props` → `1.0.12`).
- [x] 18. **Автоматичне закриття спливаючого вікна кодека GeoVision (`Defog / Stabilization`)** — прибрати повторну появу модального діалогу `2106` (`Defog` / `Stabilization`) від `GeoCodec`/`GX264` при відкритті фрагментів у `gv-rv`.
  - Погоджено: 2026-12-05
  - План: (1) винести в `gv-rv.Core` чисте правило розпізнавання сигнатури діалогу (`CodecDialogMatcher`) і покрити юніт-тестами в `gv-rv.Tests`; (2) додати у `gv-rv` перехоплювач `CodecDialogSuppressor` (`SetWinEventHook` на `EVENT_OBJECT_SHOW` для поточного процесу, що закриває діалог `#32770` із `"Defog"`/`"Stabilization"` через `IDCANCEL`/`WM_CLOSE`) та підключити його в `MainWindow`; (3) перевірити `dotnet build`, `dotnet test` і зібрати новий інсталятор через `build.ps1`.
  - Перевірка: створено `CodecDialogMatcher.cs`, `CodecDialogMatcherTests.cs` (2 тести), `CodecDialogSuppressor.cs`, підключено в `MainWindow.xaml.cs`; пройдено `50/50` тестів, зібрано `gv-rv-setup-v1.0.13-win-x86.exe` (`Directory.Build.props` → `1.0.13`) та підтверджено користувачем у живому перегляді.
- [x] 19. **Аналіз відео й виділення фрагментів із реальним рухом** — дослідити наявність службових міток руху в реальних `.avi` архіву та реалізувати швидке виявлення руху через VFW-декодування ключових кадрів (`msvfw32.dll` + `GeoCodecReg`) із кешем і відображенням на таймлайні.
  - Погоджено: 2026-12-05; уточнення 2026-12-05: помітний маркер руху в списку фрагментів, аналіз лише у відкритій камері й відкритому періоді таймлайну, затінення списку під час пошуку.
  - План: (1) перевірити структуру 1 зразкового `.avi` з архіву на службові чанки/події; (2) прототип VFW-декодера (`msvfw32.dll`) у `gv-rv.Core` для витягування зменшених кадрів за інтервалом; (3) детектор міжкадрової різниці (з порогом, маскою OSD і фільтром нічного шуму) + дисковий кеш; (4) відображення інтервалів руху на таймлайні та навігація «Наступний рух» у UI + тести.
  - Перевірка: створено `MotionAnalysisModels.cs`, `MotionDetector.cs`, `AviMotionAnalyzer.cs`, `MotionDetectorTests.cs`, `AviMotionAnalyzerTests.cs`, додано методи `DailyTimelineHelper` і тести в `DailyTimelineHelperTests.cs`, інтегровано UI (`MainWindow.xaml(.cs)`, `ArchiveTreeNodes.cs`, `Strings(.uk).resx`) з бейджем у списку, обмеженням відкритим вікном таймлайну й затіненням списку; пройдено `55/55` тестів і зібрано `gv-rv-setup-v1.0.15-win-x86.exe` (`Directory.Build.props` → `1.0.15`).
- [x] 20. **Іконка застосунку й інсталятора (`gv-rv.ico`)** — додати іконку в стилі GeoVision RemoteView / ViewLog на фоні українського прапора.
  - Погоджено: 2026-12-05
  - План: (1) згенерувати іконку (камера/монітор GeoVision на фоні українського прапора) та зібрати багаторозмірний `gv-rv/Resources/gv-rv.ico` (`256, 48, 32, 16`); (2) підключити `ApplicationIcon` і `Resource` у `gv-rv.csproj`, `Icon` у `MainWindow.xaml` та `UpdateDialog.xaml`, `SetupIconFile` у `installer/gv-rv.iss`; (3) додати тест валідності `gv-rv.ico`, перевірити `dotnet build`/`dotnet test` і зібрати новий setup через `build.ps1`.
  - Перевірка: створено `gv-rv/Resources/gv-rv.ico` (`256/48/32/16` RGBA), підключено в `gv-rv.csproj`, `MainWindow.xaml`, `UpdateDialog.xaml` і `installer/gv-rv.iss`, додано тест у `ResourceAndThemeParityTests.cs`; пройдено `56/56` тестів і зібрано `gv-rv-setup-v1.0.16-win-x86.exe` (`Directory.Build.props` → `1.0.16`).
- [x] 21. **Прогресивне завантаження тривалості й блокування неготових фрагментів у списку** — візуально позначати недозавантажені фрагменти сірим кольором, блокувати їх вибір до появи реальної тривалості та оновлювати список порціями.
  - Погоджено: 2026-12-05
  - План: (1) додати `IsInspected` і `CanSelect` у `SegmentTreeNode` (для `DateTreeNode` вибір завжди дозволений); (2) у `MainWindow.xaml(.cs)` показувати неготові фрагменти сірим, блокувати їх вибір у `TreeView` (`Focusable`/`IsHitTestVisible` та перевірка в `SelectedItemChanged`/`MouseDoubleClick`), а в `InspectNodesInBackgroundAsync` оновлювати UI порціями в міру перевірки файлів; (3) додати юніт-тест, перевірити `dotnet build`/`dotnet test` і зібрати новий setup через `build.ps1`.
  - Перевірка: додано `IsInspected`/`CanSelect`/`ApplyInspectionResult` у `ArchiveTreeNodes.cs`, прив'язку `Focusable`/`IsHitTestVisible` і тригер `CanSelect == False` у `MainWindow.xaml`, порційне оновлення кожні 120 мс у `MainWindow.xaml.cs`, тест у `ResourceAndThemeParityTests.cs`; пройдено `57/57` тестів і зібрано `gv-rv-setup-v1.0.17-win-x86.exe` (`Directory.Build.props` → `1.0.17`).
- [x] 22. **Пауза/продовження відтворення кліком по вікну відео** — перемикати паузу та відтворення лівим кліком миші по області відео, коли запис уже відкритий.
  - Погоджено: 2026-12-05
  - План: (1) додати обробник `MouseLeftButtonDown` на `VideoViewportFrame` у `MainWindow.xaml(.cs)` для перемикання паузи/відтворення при `GetPrimaryTile() is not null`; (2) додати перевірку в `ResourceAndThemeParityTests.cs` і опис у `README.md`; (3) перевірити `dotnet build`/`dotnet test` і зібрати новий setup через `build.ps1`.
  - Перевірка: додано `VideoViewportFrame_MouseLeftButtonDown` у `MainWindow.xaml(.cs)`, перевірку в `ResourceAndThemeParityTests.cs` та опис у `README.md`; пройдено `57/57` тестів і зібрано `gv-rv-setup-v1.0.18-win-x86.exe` (`Directory.Build.props` → `1.0.18`).
- [x] 23. **Компактні списки камер і фрагментів відео** — зменшити розмір шрифту та вертикальні відступи у списках камер і записів, щоб поміщалося більше фрагментів без прокрутки.
  - Погоджено: 2026-12-05
  - План: (1) у `MainWindow.xaml(.cs)` зменшити відступи/ширину бічної панелі, висоту блоку камер (`112`), шрифт і вертикальний padding у `DateTreeNode`/`SegmentTreeNode`/`TreeViewItem`; (2) у `MetroStyles.xaml` зробити компактний `ListBoxItem` (`Padding="8,2.5"`, `FontSize="12"`); (3) перевірити `dotnet build`/`dotnet test` і зібрати новий setup через `build.ps1`.
  - Перевірка: зменшено ширину бічної панелі (`235`/`230`), висоту списку камер (`112`), шрифт і padding у `MainWindow.xaml` та `MetroStyles.xaml`; пройдено `57/57` тестів і зібрано `gv-rv-setup-v1.0.19-win-x86.exe` (`Directory.Build.props` → `1.0.19`).
- [x] 24. **Пошук руху за вибраною камерою і днем із підтвердженням та поступовим відкриттям фрагментів** — перевіряти вибір камери/дати, запитувати підтвердження, затемнювати всі фрагменти дня та одразу розблоковувати кожен фрагмент (чорний або оранжевий) у міру завершення його перевірки.
  - Погоджено: 2026-12-05; уточнення 2026-12-05: робити фрагменти доступними одразу після обробки кожного, не чекаючи завершення всього дня; після закінчення показувати кількість знайдених фрагментів із рухом.
  - План: (1) додати `IsMotionPending` у `SegmentTreeNode` і тригер сірого кольору у `MainWindow.xaml` (без `MotionSidebarOverlay`); (2) додати перевірку вибору камери/дня, діалог підтвердження (`Strings(.uk).resx`), поетапне оновлення кожного фрагмента по ходу `AnalyzeMotionButton_Click` по всьому вибраному дню та підсумок знайдених фрагментів у `MainWindow.xaml.cs`; (3) оновити `README.md`, перевірити `dotnet build`/`dotnet test` і зібрати новий setup через `build.ps1`.
  - Перевірка: додано `IsMotionPending` у `ArchiveTreeNodes.cs`, прибрано `MotionSidebarOverlay` у `MainWindow.xaml`, додано підтвердження, поетапне відкриття кожного фрагмента і підсумок (`MotionCompletedFormat`) у `MainWindow.xaml.cs` та `Strings(.uk).resx`, оновлено `README.md`; пройдено `57/57` тестів і зібрано `gv-rv-setup-v1.0.21-win-x86.exe` (`Directory.Build.props` → `1.0.21`).
- [x] 25. **Два варіанти інсталятора (повний і легкий) та пріоритет легкого оновлення у програмі** — збирати й публікувати на GitHub Releases два інсталятори (`gv-rv-setup-v*-win-x86.exe` з рантаймами/кодеками та `gv-rv-update-v*-win-x86.exe` лише з оновленням застосунку), а автооновлення в програмі налаштувати на пріоритетний пошук легкого пакета з резервом на повний.
  - Погоджено: 2026-12-05
  - План: (1) додати в `installer/gv-rv.iss` прапорець `LiteInstaller` (пропуск `.NET 8`, `VC++ 2008`, `GeoCodecReg`) і налаштувати `build.ps1` на генерацію обох `.exe` у `dist/`; (2) оновити `GitHubUpdateService` (`DefaultLiteInstallerPrefix = "gv-rv-update-"`, пріоритет легкого пакета над `gv-rv-setup-`) і додати тести в `GitHubUpdateServiceTests`; (3) оновити `README.md`, зібрати реліз `v1.0.22`, перевірити тести та викласти обидва `.exe` у GitHub Release.
  - Перевірка: додано режим `LiteInstaller` у `installer/gv-rv.iss` та двопакетну збірку в `build.ps1`, оновлено `GitHubUpdateService.cs` (`DefaultLiteInstallerPrefix`, `IsLiteWindowsX86InstallerAsset`) і додано 2 тести у `GitHubUpdateServiceTests.cs`, оновлено `README.md`; пройдено `59/59` тестів, зібрано `gv-rv-setup-v1.0.22-win-x86.exe` (`67.09 MB`) і `gv-rv-update-v1.0.22-win-x86.exe` (`2.47 MB`).
- [x] 26. **Кнопка довідки по роботі (`HelpDialog`) та випуск оновлення в GitHub** — додати кнопку довідки (у Metro та Classic інтерфейсах і за клавішею `F1`), яка відкриває локалізоване вікно (`EN / UK`) з описом призначення всіх кнопок, таймлайна та гарячих клавіш, і випустити реліз на GitHub для оновлення з програми.
  - Погоджено: 2026-12-05
  - План: (1) додати ключі довідки в `Strings.resx` / `Strings.uk.resx`; (2) створити `HelpDialog.xaml(.cs)` із підтримкою тем; (3) додати `HelpButton`, `ClassicHelpButton` і гарячу клавішу `F1` у `MainWindow.xaml(.cs)`; (4) оновити `README.md`, зібрати `v1.0.23` (`build.ps1 -Bump Patch`), прогнати тести й випустити GitHub Release з обома інсталяторами.
  - Перевірка: додано ключі довідки (`Help*`) у `Strings.resx` / `Strings.uk.resx`, створено `HelpDialog.xaml(.cs)`, додано `HelpButton`, `ClassicHelpButton` та `Key.F1` у `MainWindow.xaml(.cs)`, оновлено `README.md`; пройдено `59/59` тестів, зібрано `gv-rv-setup-v1.0.23-win-x86.exe` (`67.09 MB`) і `gv-rv-update-v1.0.23-win-x86.exe` (`2.47 MB`).
- [x] 27. **Відображення номера активної камери (`CH1`, `CH2`, `CH3`) у синьому LCD-дисплеї** — замінити статичне `{count}CH` у `ClassicLcdGridText` на номер поточної камери (`CH{номер}`) та оновлювати його при виборі камери й запуску відтворення.
  - Погоджено: 2026-12-05
  - План: (1) додати `UpdateClassicLcdCameraText()` у `MainWindow.xaml.cs` і викликати при перебудові сітки, зміні камери та відтворенні; (2) прогнати тести, зібрати `v1.0.24` (`build.ps1 -Bump Patch`) і випустити GitHub Release.
  - Перевірка: додано `UpdateClassicLcdCameraText()` у `MainWindow.xaml.cs` з викликами в `PopulateRecordingsTreeForPrimaryCamera()` і `RebuildVideoGrid()`; пройдено `59/59` тестів, зібрано `gv-rv-setup-v1.0.24-win-x86.exe` (`67.09 MB`) і `gv-rv-update-v1.0.24-win-x86.exe` (`2.47 MB`).
- [x] 28. **Автоматичне приховування кнопки «Наступний рух» коли немає інтервалів руху** — прибирати (`Visibility.Collapsed`) кнопки `NextMotionButton` і `ClassicNextMotionButton`, коли за вибраний день немає знайдених інтервалів руху, щоб сусідні кнопки зсувалися, і показувати лише тоді, коли кнопка активна.
  - Погоджено: 2026-12-05
  - План: (1) задати `Visibility="Collapsed"` за замовчуванням у `MainWindow.xaml`; (2) перемикати `Visibility` в `UpdateMotionButtonsState()` у `MainWindow.xaml.cs`; (3) прогнати тести, зібрати `v1.0.25` (`build.ps1 -Bump Patch`) і випустити GitHub Release.
  - Перевірка: задано `Visibility="Collapsed"` для `NextMotionButton` і `ClassicNextMotionButton` у `MainWindow.xaml` та перемикання `Visibility` в `UpdateMotionButtonsState()` у `MainWindow.xaml.cs`; пройдено `59/59` тестів, зібрано `gv-rv-setup-v1.0.25-win-x86.exe` (`67.09 MB`) і `gv-rv-update-v1.0.25-win-x86.exe` (`2.47 MB`).
- [x] 29. **Очищення старих релізів на GitHub і автоочищення при випуску нових** — видалити всі старі GitHub Releases (`v1.0.10`..`v1.0.24`), залишивши лише `v1.0.25`, та додати в `build.ps1` параметр `-PublishRelease`, який при публікації нової версії автоматично видаляє попередні релізи.
  - Погоджено: 2026-12-06
  - План: (1) видалити старі релізи та їхні теги на GitHub через `gh release delete --yes --cleanup-tag`; (2) додати `-PublishRelease` у `build.ps1` та оновити `README.md`; (3) зафіксувати зміни в `TODO.md`, закомітити й запушити.
  - Перевірка: видалено старі релізи `v1.0.10`, `v1.0.15`, `v1.0.16`, `v1.0.21`, `v1.0.22`, `v1.0.23`, `v1.0.24` на GitHub (залишено лише `v1.0.25`), додано `-PublishRelease` і `-ReleaseNotes` у `build.ps1`, оновлено `README.md`, перевірено синтаксис `build.ps1` і `dotnet test`.
- [x] 30. **Дослідження й документування HTTP + WebSocket протоколу `GeoHttpServer` (порт `80`)** — розібрати HTTP API авторизації, камер і списку сегментів (`PlayBack.htm`, `CommandData.cgi`, `EventQuery.htm`), а також WebSocket-протокол відтворення з `WebSocket/js/gvplayer.min.js` на живому сервері та зафіксувати специфікацію у `docs/remote-http-ws-protocol.md`.
  - Погоджено: 2026-12-06
  - План: (1) перевірити HTTP-ендпоінти запиту камер, дат і пагінації сегментів; (2) витягти з `gvplayer.min.js` URL, handshake, команди керування та формат бінарних медіа-фреймів, перевірити на тестовому сегменті; (3) створити `docs/remote-http-ws-protocol.md` та оновити `README.md`.
  - Перевірка: перевірено `/webcam_login`, `/Webcam_ext.htm`, `/CommandData.cgi`, `/WebSocket/PlayBack.htm` (пагінація та JSON `rpb_list_data`) і handshake `ws://<host>:80/rpb` (`binary`, 85-байтний `IOCPLink` + `INIT_IDENTIFY` із `SYSTEMTIME`), розібрано `rpb.worker.js` та `GvClientModule.wasm`; оформлено `docs/remote-http-ws-protocol.md` і оновлено `README.md`.

---

## Етап 2 (продовження): Дослідження віддаленого протоколу та відеопотоків (окремий додаток)
> Мета етапу: не чіпаючи основний застосунок `gv-rv`, створити окремий дослідницький додаток (sandbox/CLI або міні-утиліту) для повного дослідження протоколу `GeoHttpServer` (`80`, HTTP + WebSocket `/rpb` і `/live`) та сумісності з `VLSvr` (`5552`), щоб знайти спосіб витягувати дані про архів камер і транслювати відеопотоки архіву та в реальному часі. Зафіксовано у [docs/remote-http-ws-protocol.md](docs/remote-http-ws-protocol.md).
- [x] 31. **Окремий дослідницький додаток для протоколу GeoVision (`gv-rv.Probe` або окремий sandbox-проєкт)** — винести експерименти з HTTP/WebSocket і TCP-сокетами в окремий консольний/тестовий застосунок поза основним `gv-rv`.
  - Погоджено: 2026-12-06 (створення `gv-rv.Probe` + дослідження порту `5552` разом із пунктом 10).
  - Перевірка: створено `gv-rv.Probe` (`tcp`, `ws`, `proxy` hex-логер), зібрано без попереджень, перевірено `ws 192.0.2.10 80 /rpb` (отримано 85 байтів `INIT_IDENTIFY`), досліджено мережевий обмін порту `5552` і зафіксовано в `docs/remote-viewlog-protocol.md`.
- [x] 32. **Витяг даних про архів камер із сервера** — реалізувати в окремому додатку авторизацію (`POST /webcam_login`), отримання списку камер (`Webcam_ext.htm` → `GetCameraList()`), доступних дат і повного списку сегментів архіву (`POST /WebSocket/PlayBack.htm` із пагінацією) та перевірити швидкість і повноту даних.
  - Погоджено: 2026-12-06 (використати HTTP `80` як еталонну перевірку перед перенесенням на `5552`).
  - План: (1) додати команду `http-index` у `gv-rv.Probe/Program.cs` (вхід `/webcam_login`, список камер `Webcam_ext.htm`, пагінація `WebSocket/PlayBack.htm`); (2) перевірити витяг камер, дат і записів на `192.0.2.10:80`; (3) зафіксувати результат у `TODO.md`.
  - Перевірка: створено `gv-rv.Probe/GeoHttpIndexClient.cs` і команду `http-index` у `Program.cs`; на `192.0.2.10:80` за `9.70 с` отримано всі `8` камер і `1507` сегментів за `2026-12-06` (`Cam 01`: 214, `Cam 02`: 431, `Cam 03`: 85, `Cam 04`: 97, `Cam 05`: 57, `Cam 06`: 54, `Cam 07`: 487, `Cam 09`: 82).
- [x] 33. **Отримання відеопотоку архіву та трансляція відеопотоків у реальному часі (`/rpb` і `/live`)** — розібрати бінарні команди `GvClientModule.wasm` (`check_user`, `seek`, `play`, `pause`, `on_cmd_avi`, `on_cmd_wave`) для `ws://<host>:80/rpb` (архів) та `ws://<host>:80/live` (реальний час), перевірити прийом, формат кадрів/кодеків і можливість декодування/ретрансляції потоку в реальному часі.
  - Погоджено: 2026-12-06
  - План: (1) перевірити `LiveView.htm` / `live.worker.js` та розібрати в `GvClientModule.wasm` бінарні команди `check_user`, `seek`, `play`, `start_video` й формат відео/аудіо пакетів; (2) додати команди `ws-rpb` і `ws-live` у `gv-rv.Probe` та перевірити отримання реальних кадрів із `192.0.2.10`; (3) зафіксувати у `docs/remote-http-ws-protocol.md` та `TODO.md`.
  - Перевірка: через `GvClientModule.wasm` + `MiniWebSocket` отримано реальний архівний відеопотік із `ws://192.0.2.10:80/rpb` (`check_user` `163 B` → `SERVER-NAME`, `seek` `149 B` → `704x576 GMP4`, `play` `89 B` → кадри `0x00/0x07`: key `37357 B` + delta `~24 KB`); для живого потоку зафіксовано, що `ws://80/live` дає `404`, натомість відкрито нативні порти `4550` (`FC-21-00-00` = `8700`) і `5550`; оновлено `docs/remote-http-ws-protocol.md` і `gv-rv.Probe`.
- [x] 34. **Завантаження та відтворення віддалених фрагментів (`/rpb` → тимчасовий `.avi`-кеш)** — реалізувати динамічне кодування `check_user`, завантаження кадрів фрагмента через `ws://<host>:<httpPort>/rpb`, збірку валідного `.avi` (`AviMuxer`) у `%TEMP%\gv-rv-remote-cache\` та підключення до `RemoteViewLogArchiveSource.MaterializeSegmentAsync`.
  - Погоджено: 2026-12-06
  - План: (1) розібрати кодування `check_user` (`0x04/0x04`) і заголовок кадру `0x00/0x07` із `GvClientModule.wasm`; (2) реалізувати `RemoteWsPlaybackClient`, `AviMuxer` та кешування в `RemoteViewLogArchiveSource`; (3) додати тести у `gv-rv.Tests`, перевірити на живому сервері та випустити `v1.0.27`.
  - Перевірка: розібрано Blowfish LE (`0x243F6A88` / `S0` у `GvClientModule.wasm`), створено `GeoBlowfishCipher.cs`, `AviMuxer.cs`, `RemoteWsPlaybackClient.cs` і підключено кеш у `RemoteViewLogArchiveSource.cs`; на `192.0.2.10:80` завантажено `20261206000139001.avi` (`9 184 704` B, `IsValid=True`, `Healthy=True`, `15.00 с`); пройдено `65/65` тестів і зібрано `gv-rv-setup-v1.0.27-win-x86.exe` (`67.11 MB`) та `gv-rv-update-v1.0.27-win-x86.exe` (`2.49 MB`).
- [x] 35. **Збереження облікових даних сервера та порційне завантаження (lazy loading) віддаленого архіву** — зберігати хост/порти/логін/пароль (DPAPI) лише після успішного з'єднання, очищати попередній список записів під час старту завантаження та підвантажувати архів порціями (спочатку Камера 1 за сьогодні, далі решту днів і камер у фоні).
  - Погоджено: 2026-12-06
  - План: (1) розширити `AppSettings` і `RemoteConnectDialog` захищеним збереженням параметрів підключення та логіна/пароля (DPAPI) після успішного з'єднання; (2) очищати поточний UI/індекс на старті `LoadArchiveSourceAsync`; (3) реалізувати порційне завантаження в `RemoteViewLogArchiveSource` і прогресивне оновлення UI в `MainWindow` без скидання активного відтворення; (4) додати модульні тести та зібрати оновлення.
  - Перевірка: створено `SecretProtector.cs` (DPAPI `CryptProtectData`/`CryptUnprotectData`), розширено `AppSettings.cs` і `RemoteConnectDialog.xaml.cs`, додано `UpdateIndexPreservingSelection` в `ArchiveSessionController.cs`, реалізовано порційне завантаження (`IProgress<ArchiveIndexResult>`) у `RemoteViewLogArchiveSource.cs`, очищення списку та інкрементальне оновлення дерева (`MergeRecordingsTreeForPrimaryCamera`) у `MainWindow.xaml.cs`, додано тести у `RemoteLazyLoadingAndSecretTests.cs`; пройдено `67/67` тестів, зібрано `gv-rv-setup-v1.0.28-win-x86.exe` (`67.11 MB`) та `gv-rv-update-v1.0.28-win-x86.exe` (`2.49 MB`).
- [x] 36. **Виправлення таймауту `/rpb` через інтернет та індикатор завантаження (спінер) у вікні відео** — збільшити таймаути в `RemoteWsPlaybackClient`, замінити тихий `OperationCanceledException` при таймауті на `TimeoutException`, показувати детальну помилку в `FailCurrentSegment` і відображати круговий індикатор завантаження в `CameraTileControl` під час завантаження фрагмента з сервера.
  - Погоджено: 2026-12-06
  - План: (1) збільшити таймаути (25 с перший кадр, 5 с між кадрами) і кидати `TimeoutException` у `RemoteWsPlaybackClient`; (2) додати анімований спінер (`ShowLoading` / `HideLoading`) у `CameraTileControl.xaml(.cs)`; (3) показувати спінер у `MaterializeAndLoadTileAsync` та виводити помилку замість тихого падіння в `MainWindow.xaml.cs`; (4) перевірити тести та випустити `v1.0.29`.
  - Перевірка: збільшено таймаути (25 с / 5 с) і додано `TimeoutException` у `RemoteWsPlaybackClient.cs`, додано `LoadingOverlay` (`ShowLoading`/`HideLoading`) у `CameraTileControl.xaml(.cs)`, оброблено винятки в `MaterializeAndLoadTileAsync` (`MainWindow.xaml.cs`); пройдено `67/67` тестів, зібрано `gv-rv-setup-v1.0.29-win-x86.exe` (`67.11 MB`) та `gv-rv-update-v1.0.29-win-x86.exe` (`2.49 MB`).
- [x] 37. **Вимірювання пінгу до сервера та адаптивне коригування таймаутів** — при старті (якщо збережено логін/хост) і при підключенні вимірювати RTT (ICMP Ping з резервним TCP connect RTT) та автоматично підбирати таймаути для HTTP-індексації та `/rpb`-потоку.
  - Погоджено: 2026-12-06
  - План: (1) створити `RemoteTimeoutProfile` та `RemoteLatencyProbe` у `gv-rv.Core`; (2) передавати `RemoteTimeoutProfile` у `RemoteHttpArchiveClient`, `RemoteWsPlaybackClient` і `RemoteViewLogArchiveSource`; (3) виконувати замір пінгу у фоні при `MainWindow_Loaded` (за наявності збережених даних) та під час тесту/підключення в `RemoteConnectDialog` і `OpenRemoteButton_Click`; (4) додати юніт-тести та випустити оновлення.
  - Перевірка: створено `RemoteLatencyProbe.cs` (`RemoteTimeoutProfile` + ICMP/TCP RTT замір), підключено до `RemoteHttpArchiveClient.cs`, `RemoteWsPlaybackClient.cs`, `RemoteViewLogArchiveSource.cs`, `RemoteConnectDialog.xaml.cs` і `MainWindow.xaml.cs`, додано тест `RemoteTimeoutProfile_ScalesTimeoutsByMeasuredRtt` у `RemoteLazyLoadingAndSecretTests.cs`; пройдено `68/68` тестів, зібрано `gv-rv-setup-v1.0.30-win-x86.exe` (`67.12 MB`) та `gv-rv-update-v1.0.30-win-x86.exe` (`2.49 MB`).
- [x] 38. **Завершення дослідження протоколу `5552` (`VLSvr`) та перевірка в `gv-rv.Probe`** — розібрати точний формат RSA-блоку авторизації `0x04/0x04`, пакування дат (`0x05/0x11`), структури сегментів (`0x05/0x02`) та читання кадрів AVI (`0x00/0x12`..`0x00/0x01`), додати команду `vl5552` у `gv-rv.Probe`, перевірити на живому сервері й зафіксувати у `docs/remote-viewlog-protocol.md`.
  - Погоджено: 2026-12-06
  - План: (1) проаналізувати мережеві дампи `5552` щодо RSA-логіну, дат/сегментів і читання кадрів; (2) додати команду `vl5552` у `gv-rv.Probe` та перевірити завантаження 1 `.avi` через порт `5552`; (3) оновити `docs/remote-viewlog-protocol.md`.
  - Перевірка: розкрито RSA `Authority` (`:` / `@` / `~^o^y~`, CryptoAPI LE), `0x05/0x11` (`yyyyMMdd`), `0x05/0x02` (`MMddHHmmss`), `0x00/0x02` (`frameIndex@73, fileHandle@81`); через `gv-rv.Probe vl5552 192.0.2.10 5552` завантажено `Event20261206002758001.Avi` (`383` кадри, `9 577 996` B, `Valid=True`); оновлено `docs/remote-viewlog-protocol.md`.
- [x] 39. **Нативний TCP-клієнт `RemoteViewLogClient` у `gv-rv.Core`** — реалізувати асинхронний клієнт поверх `TcpClient` + `IocpFrameCodec` (RSA-логін, камери/дати, сегменти, читання AVI-кадрів через `AviMuxer`, адаптивні таймаути `RemoteTimeoutProfile`) та покрити тестами на hex-фікстурах.
  - Погоджено: 2026-12-06
  - Перевірка: створено `RemoteViewLogClient.cs` у `gv-rv.Core` та `RemoteViewLogClientTests.cs` (4 тести на hex-фікстурах `0x05/0x11`, `0x05/0x02`, `0x05/0x08`, `0x00/0x12`, RSA LE); пройдено `72/72` тестів.
- [x] 40. **Перемикання `RemoteViewLogArchiveSource` і UI повністю на порт `5552`** — перевести `RemoteViewLogArchiveSource` на `RemoteViewLogClient` (із порційним lazy loading та `.avi`-кешем), прибрати поле HTTP-порту `80` з `RemoteConnectDialog`, оновити замір пінгу на порт `5552`, довідку, `README.md`, тести й випустити реліз.
  - Погоджено: 2026-12-06
  - Перевірка: переведено `RemoteViewLogArchiveSource.cs` на `RemoteViewLogClient` (TCP `5552`, із порційним lazy loading і `.avi`-кешем), прибрано `HttpPortTextBox` із `RemoteConnectDialog.xaml(.cs)`, оновлено замір пінгу на порт `5552` у `MainWindow.xaml.cs` і довідку в `Strings(.uk).resx` та `README.md`; пройдено `72/72` тестів, зібрано `gv-rv-setup-v1.0.31-win-x86.exe` (`67.12 MB`) та `gv-rv-update-v1.0.31-win-x86.exe` (`2.5 MB`).
- [x] 41. **Фільтрація активних камер та прискорення завантаження AVI через порт `5552`** — прибрати неактивні канали (9..16 із порожнім списком дат) у `RemoteViewLogClient.ParseCameraInfoResponse` та замінити покадровий послідовний `ReadFrame` (`30–50 с` на фрагмент) на швидке потокове/пакетне читання (pipelining `0x00/0x02` або потокове/блочне читання).
  - Погоджено: 2026-12-07
  - План: (1) фільтрувати канали без дат (`AvailableDates.Count == 0` / невалідний `LastWriteTime`) у `RemoteViewLogClient.ParseCameraInfoResponse`; (2) перевірити в `gv-rv.Probe` на `192.0.2.10:5552` найшвидший режим передачі (pipelining / потокове або блочне читання); (3) перенести його в `RemoteViewLogClient.DownloadSegmentToAviAsync`, оновити тести й випустити `v1.0.32`.
  - Перевірка: реалізовано фільтрацію неактивних камер у `RemoteViewLogClient.ParseCameraInfoResponse`, увімкнено `NoDelay = true` та батчевий TCP pipelining `0x00/0x02` (`batch=16`) у `RemoteViewLogClient.ReadFramesPipelinedAsync` і `GeoTcp5552Client`; на `192.0.2.10:5552` завантажено `383` кадри (`9 577 996` B) за `3218 мс` (`Valid=True`) та підтверджено порожні дати для неактивної камери 10; пройдено `75/75` тестів (`RemoteViewLogClientTests`), зібрано `gv-rv-setup-v1.0.32-win-x86.exe` (`57.47 MB`) і `gv-rv-update-v1.0.32-win-x86.exe` (`2.5 MB`).
  - Коміти: 218ce75, e395d19
- [x] 42. **Дослідження механізму отримання відео в реальному часі (Live View, порти `4550` / `5550`)** — розібрати бінарний протокол живого відеопотоку (порти `4550` / `5550`) на основі мережевого обміну для подальшої реалізації перегляду Live View в **окремому додатку**, перевірити прийом live-кадрів у `gv-rv.Probe` та зафіксувати специфікацію у `docs/remote-live-protocol.md`.
  - Погоджено: 2026-12-07; уточнення 2026-12-07: перегляд Live View реалізовувати в окремому додатку.
  - План: (1) перехопити сесію Live View через `gv-rv.Probe proxy` на портах `4550` і `5550`; (2) реалізувати прототип `live4550` у `gv-rv.Probe` для авторизації, старту потоку камери та прийому реальних відеокадрів; (3) зафіксувати специфікацію у `docs/remote-live-protocol.md` (з метою інтероперабельності).
  - Перевірка: виправлено логування `<5 B` пакетів у `gv-rv.Probe/Program.cs`, розібрано двоканальний обмін `4550` + `5550` (4-байтні теги `01/02`, кодування пароля `44 00`, команди `0A`/`5C`/`60`/`01 00`), реалізовано `GeoLive4550Client.cs` (`live4550`) та зафіксовано специфікацію в `docs/remote-live-protocol.md`; на живому сервері за `5 с` отримано `129 chunks` (`2 322 892 B`) живого відео `GMP4` та `5 chunks` (`1152 B`) телеметрії/подій.
  - Коміти: 0828700, dbbff76, b96e41b
- [x] 43. **Окремий Live View додаток `gv-live` (Етапи 1–2: протокол, декодер, WPF UI)** — реалізувати `RemoteLiveClient`, `VfwFrameDecoder` і моделі у `gv-rv.Core`, юніт-тести в `gv-rv.Tests` та окремий `win-x86` WPF-проєкт `gv-live` із `WriteableBitmap`, сіткою `1 / 4 / 8`, повноекранним режимом, EN/UK локалізацією, Day/Night темами та DPAPI-збереженням облікових даних у `gv-live.settings.json`.
  - Погоджено: 2026-12-07
  - Перевірка: реалізовано `RemoteLiveModels.cs`, `RemoteLiveClient.cs`, `VfwFrameDecoder.cs` у `gv-rv.Core`, 6 нових юніт-тестів у `RemoteLiveClientTests.cs` та проєкт `gv-live\gv-live.csproj` у `gv-rv.sln`; збірка `gv-rv.sln` (`Release`) пройшла з `0` помилками та `0` попередженнями, пройдено `82/82` тестів (`gv-rv.Tests`).
  - Коміти: 5459895
- [x] 44. **Жива перевірка `gv-live` на реальному сервері (Етап 3)** — перевірити відтворення живих потоків у `gv-live`, відкриття всіх камер за бітовою маскою активних каналів, вибір потоку `Stream 1 / Stream 2` та адаптивну сітку під максимальну площу вікна.
  - Погоджено: 2026-12-07
  - Перевірка: виправлено парсинг `serverInfo`/`0x77` через `ReadFramed4550ResponseAsync` та бітову маску `0x017F` на зміщенні `13` (`8/8` камер запущено одночасно ~20 fps), додано вибір `Stream 1 / Stream 2`, згортану панель камер та адаптивну сітку `Auto / 1 / 4 / 6 / 8`; підтверджено на живому сервері, пройдено `83/83` тестів.
  - Коміти: 5459895, 92b94d0
- [x] 45. **Спільний інсталятор та оновлення для `gv-rv` і `gv-live`, версія в заголовку та повноекранний старт (`v1.0.35`)** — додати версію з `Directory.Build.props` у заголовок вікон обох програм (`AppVersionHelper`), відкриття обох вікон на весь екран (`WindowState="Maximized"`) та вибір компонентів (`gv-rv`, `gv-live` або обидва) у повному інсталяторі й пакеті оновлення.
  - Погоджено: 2026-12-07
  - Перевірка: створено `AppVersionHelper.cs`, оновлено `MainWindow.xaml(.cs)` в `gv-rv` та `gv-live`, `build.ps1` та `installer/gv-rv.iss` (`[Components]` `gvrv`/`gvlive`); пройдено `83/83` тестів, зібрано `gv-rv-setup-v1.0.35-win-x86.exe` (`67.14 MB`) і `gv-rv-update-v1.0.35-win-x86.exe` (`2.52 MB`).
  - Коміти: e934e83, 8e188e0

---

## Етап 4: тести та впорядкування документації
- [x] 46. **Тести паритету ресурсів і тем для `gv-live`** — закріпити в `gv-rv.Tests` ту саму перевірку, що вже є для `gv-rv`: однакові непорожні ключі `Strings.resx` ↔ `Strings.uk.resx`, однаковий набір `x:Key` у `LightTheme.xaml` ↔ `DarkTheme.xaml` та валідність XML усіх `.xaml`/`.resx` проєкту `gv-live`.
  - Погоджено: 2026-12-07
  - План: (1) параметризувати наявні тести в `ResourceAndThemeParityTests.cs` за назвою проєкту (`gv-rv`, `gv-live`); (2) перевірити паритет ключів скриптом на macOS (dotnet відсутній); (3) `dotnet test gv-rv.Tests/gv-rv.Tests.csproj` на Windows.
  - Перевірка: тести локалізації та валідності XML стали `Theory` для `gv-rv`/`gv-live`, додано `LiveThemeDictionaries_HaveMatchingKeys`; Python-еквівалент перевірок пройшов (`gv-live`: 8 XML, 33 ключі resx, 14 ключів тем; `gv-rv`: 12 XML, 101 ключ). Після пункту 46 тестів 86 (у звіті помилково названо 87); `dotnet test` на Windows 2026-12-07 разом із тестами 52.1 — `94/94`.
- [x] 47. **Формат `TODO.md` за `docs-workflow`** — додати на початок файлу перелік відкритих пунктів і рядки `Коміти:` для пунктів 41–45 за `git log`.
  - Погоджено: 2026-12-07
  - План: (1) шапка з відкритими пунктами; (2) `Коміти:` у пунктах 41–45; (3) перевірка відносних посилань `TODO.md`.
  - Перевірка: додано шапку та `Коміти:` у пункти 41–45; відносне посилання `docs/remote-http-ws-protocol.md` валідне.

---

## Етап 5: швидкодія відтворення віддаленого архіву через інтернет (порт `5552`)
> Мета: скоротити час до початку відтворення будь-якого фрагмента та час переходу між фрагментами, коли сервер доступний через інтернет.
> Погоджено: 2026-12-07 (план 48–52, модель `opus` / `high`). Причини затримок за аналізом коду: відтворення лише після повного завантаження фрагмента; пачки по 16 запитів кадрів зі стоп-очікуванням (кожна пачка коштує повний RTT); одне TCP-з'єднання з `_ioGate` для кліку та фонового завантаження; скасування фонового завантаження скидає з'єднання й вимагає повторного RSA-входу; повторне завантаження фрагмента, який уже вантажиться фоном; до 3 запитів пошуку файлу перед відкриттям.
- [x] 48. **Базові заміри** — поетапний хронометраж у `gv-rv.Probe vl5552` (підключення+вхід, пошук файлу, відкриття, кадри, МБ/с, RTT) і запис базових цифр через інтернет.
  - План: (1) додати хронометраж етапів і RTT у `GeoTcp5552Client`/`Program.cs`; (2) користувач запускає на Windows проти сервера через інтернет; (3) записати базові цифри в цей пункт.
  - Перевірка (2026-12-07, сервер через інтернет, RTT `79 мс`): додано `bench5552` (`Bench5552.cs`) і поетапний час у `vl5552`; коміт `79ff9a5`.
    - Вхід і індекс: TCP `99 мс`, рукостискання `75 мс`, ключ RSA `209 мс`, вхід `283 мс` (роздільник `:` після двох невдалих спроб), разом через `RemoteViewLogClient` `632 мс`; камера `292 мс`; список записів за день `116 мс` (247 сегментів).
    - Пошук файлу `82 мс`, відкриття AVI `83 мс` (по одному RTT).
    - `vl5552`, сегмент 20:10:08 (нічний): 410 кадрів, `10.6 MB` за `3.8 с`, `2.65 MB/s` (пачки по 16).
    - `bench5552`, 5 денних сегментів 12:10–12:14: `0.43–1.28 MB/s`; кліп 60 с / `75.2 MB` завантажується `132 с`; відношення «завантаження / тривалість кліпу» `1.05–3.06`.
    - Скасування фонового завантаження й повторне відкриття: повторне підключення з входом додає близько `0.6 с`, на тлі завантаження фрагмента несуттєво.
  - Коміти: 8daebea, 79ff9a5
  - Висновок: основна затримка — обсяг даних (денний кліп ~10 Мбіт/с) при відтворенні лише після повного завантаження; вигода пунктів 49 і 51 обмежена.
- [x] 48a. **Уточнювальні заміри: обмеження каналу чи одного з'єднання** — `par5552`: одночасне завантаження того самого фрагмента через 1, 2, 4 і знову 1 з'єднання (сумарна й на з'єднання МБ/с); параметр часу фрагмента для `vl5552`.
  - Погоджено: 2026-12-07; уточнення 2026-12-07: після 48a змінити порядок — за обмеження одного з'єднання новий пункт «паралельне завантаження фрагмента кількома з'єднаннями», далі 52 (реалізація показу до кінця завантаження); за обмеження каналу — одразу 52; пункти 49–51 після цього.
  - План: (1) команда `par5552` у `gv-rv.Probe`; (2) параметр `[yyyy-MM-ddTHH:mm:ss]` у `vl5552`; (3) користувач запускає на Windows; (4) висновок і порядок наступних пунктів у цьому записі.
  - Перевірка (2026-12-07, RTT `77 мс`, денний сегмент 12:14:39, 192 кадри, `10.3 MB`, кадри `50–100 KB`): `par5552` — раунди 1/2/4/1 з'єднання: сумарно `0.50` / `1.13` / `1.58` / `2.57 MB/s` (на з'єднання `0.50` / `0.57` / `0.39` / `2.57`); `vl5552` на тому самому сегменті відразу після — `0.49 MB/s` (`21.2 с`). Нічний сегмент (кадри ~25 KB) — `2.10–2.65 MB/s`.
  - Висновок: швидкість каналу/сервера коливається в 5 разів між прогонами з інтервалом у хвилини, що перекриває ефект кількості з'єднань; однозначно розрізнити обмеження каналу й одного з'єднання не вдалося. Навіть за найкращих `2.6 MB/s` денний кліп 60 с (`75 MB`) вантажиться ~29 с, тож показ до кінця завантаження (52) потрібен в обох випадках.
  - Коміти: f6a61ad, 86ba7cb
  - Рішення 2026-12-07: перейти до пункту 52; окремий пункт паралельного завантаження одного фрагмента не додавати, ефект кількох з'єднань виміряти в пункті 50.
- [x] 49. **Безперервна черга запитів кадрів** (увійшов до 52.2, окремо не виконується; закрито 2026-12-08 разом із розділом) — замінити пачки по 16 зі стоп-очікуванням на ковзне вікно (32–64 запити в дорозі з урахуванням RTT) і писати кадри одразу у файл; дослідити блочне читання `Type=0x01, Cmd=0x02` у `Probe`.
  - План: (1) ковзне вікно в `RemoteViewLogClient.ReadFramesPipelinedAsync`; (2) потоковий запис AVI; (3) перевірка `0x01/0x02` у `Probe`; (4) тести на hex-фікстурах і повторний замір.
- [x] 50. **Окреме з'єднання для фонового завантаження** — розвести завантаження за кліком і фонове на різні з'єднання, скасовувати фонове без розриву з'єднання (закрити файл і дочитати хвіст), приєднуватися до вже запущеного завантаження того самого фрагмента.
  - План: (1) пул з'єднань (основне + фонове) у `RemoteViewLogArchiveSource`; (2) м'яке скасування; (3) спільне завантаження одного фрагмента; (4) тести скасування й спільного завантаження.
  - Переглянутий план погоджено 2026-12-07 (після 52.4 окремі з'єднання сесій уже є; вузьке місце — розрив з'єднання при кожному переході): (1) скасування читання кадрів у `RemoteViewLogClient` без розриву: нові запити не надсилаються, відповіді в дорозі (до 16) дочитуються з межею 1 с, з'єднання й відкритий файл лишаються; за перевищення межі чи помилки протоколу — скидання, як раніше; (2) збереження кліпу й завантаження в кеш приєднуються до вже запущеного завантаження того самого фрагмента; (3) тести скасування й дочитування на підставному сервері; (4) `play5552` на Windows — порівняння часу переходу з 1,1–1,2 с; (5) `build.ps1`: видаляти локальний тег старого релізу лише за його наявності. Модель `opus` / `high`.
  - Зроблено: м'яке скасування в `ReadFramesPipelinedAsync` (окремий токен мережевих операцій, межа дочитування 1 с), `ConnectionId` у дескрипторі файлу та `IsOpenOnCurrentConnection`, `RemoteViewLogFrameSource` зберігає відкритий файл після скасування; `SharedTaskRunner` для `MaterializeSegmentAsync`; `build.ps1`. Після рев'ю виправлено 5 знахідок (гонка прапорця скасування, зайве скидання з'єднання за застарілим дескриптором, закриття дескриптора з іншого з'єднання, повторне завантаження після скасованого, застарілий опис).
  - Перевірка (2026-12-07, Windows, RTT `84 мс`): `dotnet test` — `132/132` (9 нових). `play5552`: перший кадр після переходу в середину `0.53 с` (було `1.24 с`), назад `0.38 с` (`1.22 с`), 8x `0.63 с` (`1.17 с`); наступний фрагмент на вимогу — відкриття `0.16 с` (`0.90 с`), перший кадр `0.28 с` (`1.23 с`). Кадр у цільовій точці — `2.1 с` і `7.0 с`, як і раніше (дочитування від ключового кадру обмежене каналом).
  - Документація: README (структура `gv-rv.Core`), `docs/remote-viewlog-protocol.md` §3.8.
  - Прийнято: 2026-12-07.
  - Коміти: d6589b4, eefc287
- [x] 51. ~~**Попереднє завантаження сусідніх фрагментів**~~ — фонове завантаження наступного й попереднього фрагмента активної камери з обмеженням паралельності, менше запитів пошуку файлу (кеш шляхів).
  - План: (1) черга пріоритетів фонових завантажень; (2) оптимізація пошуку файлу; (3) тести та замір часу переходу.
  - Скасовано 2026-12-07 (рішення користувача «Замінити план»): після 52.4 і 50 наступний фрагмент на вимогу дає перший кадр за `0.28 с`, підготовлений — `0 мс`; обмеження — канал, фонове повне завантаження сусідів забирало б смугу в поточного відтворення. Замінено пунктом 51a.
- [x] 51a. **Проміжні кадри після переходу** — поки сесія дочитує від ключового кадру до цільової точки, показувати декодовані проміжні кадри замість нерухомого ключового; обсяг даних не змінюється, цільова точка з'являється так само.
  - Погоджено: 2026-12-07 (модель `opus` / `medium`).
  - План: (1) `RemotePlaybackSession`: кадри між ключовим і ціллю передаються на декодування й показ одразу, з прискореним ходом до цілі, далі звичайне відтворення з цілі; (2) модульні тести сесії; (3) `play5552`: рядок «перший рух після переходу»; замір на Windows.
  - Уточнення при виконанні: з відомим інтервалом сесія й раніше показувала кадри від ключового, але в темпі 1x, тож прискорений хід скорочує й час до цілі (у плані помилково сказано, що він не зміниться).
  - Зроблено: `RemotePlaybackSession` — режим `_catchUpTarget` у `Tick()` (найновіший готовий кадр перед ціллю, годинник стоїть на цілі), спільний `Present`; три тести переходу оновлено, два нові (кадри до цілі без руху годинника; перехід на паузі доходить до цілі); `play5552` — рядок «first motion». Рев'ю — без знахідок.
  - Перевірка (2026-12-07, Windows, RTT `80 мс`): `dotnet test` — `134/134`. `play5552`: перехід у середину — перший кадр `0.31 с`, рух `0.32 с`, ціль `0.52 с` (було `2.10 с`); назад на 6 с — `0.18` / `0.19` / `1.19 с` (було `6.99 с`); 8x — перший ключовий кадр `0.16 с`.
  - Документація: README (відтворення з віддаленого сервера), `docs/remote-viewlog-protocol.md` §3.8.
  - Прийнято: 2026-12-07.
  - Коміти: 1cf64c8, 75437a7
- [x] 52. **Дослідження: старт відтворення до кінця завантаження** — лише аналіз і звіт: (а) частковий AVI для `MediaElement`; (б) власний показ кадрів через `VfwFrameDecoder` + `WriteableBitmap`, як у `gv-live`.
  - Погоджено: 2026-12-07 (після 48a).
  - Результат аналізу (2026-12-07):
    - (а) `MediaElement` відкриває лише завершений файл і визначає тривалість при відкритті; дописуваний AVI він не бачить. Робочий варіант — нарізка фрагмента на AVI по 2–3 с від ключового кадру з A/B-перемиканням плеєрів: помітні ривки на стиках, перехід у середину кліпу можливий лише після завантаження всього до цієї точки, велика кількість файлів.
    - (б) Протокол `5552` читає кадри за номером (`0x00/0x02`), тож показ можна почати з будь-якого місця фрагмента. `VfwFrameDecoder` + `WriteableBitmap` уже перевірені в `gv-live` (8 камер одночасно). `VideoAdjustmentEffect` і OSD застосовні до `Image` так само, як до `MediaElement`. Локальні файли лишаються на `MediaElement`.
    - Рекомендовано (б). Очікуваний час до першого кадру — близько 0,3–0.5 с (пошук + відкриття + перша пачка кадрів) замість 8–132 с. Якщо канал повільніший за бітрейт відео (заміри 48/48a), відтворення йтиме зі швидкістю завантаження з паузами на буферизацію — без змін на сервері цього не уникнути.
    - Побічна знахідка (потребує перевірки): у кадрах з порту `5552` байти метаданих `rfResp[77..92]` нульові, тому `RemoteViewLogClient` позначає ключовим лише кадр 0. У кешованих віддалених AVI в `idx1` тоді один ключовий кадр: пошук руху (`AviMotionAnalyzer` бере лише ключові кадри з `idx1`) аналізує по одному кадру на фрагмент, а перемотка в `MediaElement` може бути повільною. Виправлення — визначати ключовий кадр за типом VOP у потоці MPEG-4 (`00 00 01 B6`, `vop_coding_type == 0`).
  - Рішення 2026-12-07: варіант (б); план 52.1–52.5 погоджено, пункт 49 входить до 52.2, пункти 50–51 — після 52.5.

---

## Етап 5a: показ віддалених фрагментів до кінця завантаження (варіант (б) пункту 52)
- [x] 52.1. **Перевірка ключових кадрів і декодування на реальних кадрах** — визначення ключових кадрів за потоком MPEG-4/H.264, інтервал між ними, час декодування кадру 704×576 через VFW, незалежність декодування від ключового кадру.
  - Погоджено: 2026-12-07 (модель `sonnet` / `medium`).
  - План: (1) `VideoKeyFrameDetector` у `gv-rv.Core` + модульні тести на синтетичних кадрах; (2) команда `avikeys <file.avi>` у `gv-rv.Probe` (без мережі: файли `bench5552`/`par5552` і оригінальні локальні AVI); (3) користувач запускає на Windows; (4) висновок у цьому записі.
  - Перевірка (2026-12-07, `avikeys`, 6 віддалених AVI з `bench5552` + 1 оригінальний локальний AVI GeoVision):
    - Оригінальний AVI: `idx1` має 3 ключові кадри, визначення за потоком збігається повністю (0 розбіжностей). У потоці `GMP4` код `00 00 01 B6` є лише в ключових кадрах; решта кадрів не містить його і класифікується як `Unknown` (для `IsKeyFrame` — неключовий).
    - Віддалені AVI з кешу: в `idx1` позначено лише кадр 0, у потоці 2–9 ключових кадрів — побічну знахідку пункту 52 підтверджено.
    - Інтервал ключових кадрів 135–168 кадрів (~5,4–6,7 с при 23–25 fps), переважно сталий у межах файлу (один файл: 47, далі 129). Ключовий кадр ~100–113 KB, інші ~55 KB.
    - Декодування VFW 704×576: типово 9–10 мс/кадр (~100 fps на потік), окремі піки до секунд (ймовірно, діалог кодека `Defog/Stabilization`, у `Probe` немає `CodecDialogSuppressor`). Для 8x потрібно 124–200 fps — повним декодуванням недосяжно.
    - Новий декодер від ключового кадру K: вихід на K відрізняється від послідовного проходу, на K+2 — ідентичний; неключовий кадр новим декодером не декодується (помилка). Декодування з ключового кадру працює, перший вихід нового декодера відкидати.
  - Наслідки для 52.2–52.4: позначати ключові кадри за потоком при завантаженні (виправляє пошук руху й перемотку кешованих фрагментів); перехід у середину кліпу — від найближчого попереднього ключового кадру (до ~6 с відео до цільової точки); для віддалених фрагментів на 4x–8x показувати лише ключові кадри (~100 KB на 6 с відео); перший кадр після створення декодера не показувати.
  - Рішення 2026-12-07: для віддалених фрагментів на 4x–8x показувати лише ключові кадри (погоджено користувачем).
  - Тести: `dotnet test` — `94/94` (8 нових у `VideoKeyFrameDetectorTests`). Документація: `docs/remote-viewlog-protocol.md` (ключові кадри, команди `Probe`).
  - Коміти: e33e55b
- [x] 52.2. **Ядро: потокове завантаження кадрів** — відкриття файлу й читання діапазону кадрів потоком з безперервною чергою запитів, поступовий запис AVI-кешу, правильні позначки ключових кадрів; тести на фікстурах.
  - Погоджено: 2026-12-07 (модель `opus` / `high`).
  - План: (1) `ProgressiveAviWriter` (покадровий запис AVI у `.part`, `idx1` і заголовки при завершенні), `AviMuxer.WriteAvi` поверх нього; (2) у `RemoteViewLogClient`: `OpenSegmentAsync`, `ReadFramesAsync` (ковзне вікно 16 запитів, довільні/розріджені номери кадрів, ключові кадри за потоком, зупинка й дочитування на кінці файлу), `CloseSegmentAsync`; `DownloadSegmentToAviAsync` пише кадри одразу у файл; (3) тести з фейковим сервером у пам'яті (`RemoteFrameStreamingTests`); (4) `dotnet test` і повторний `bench5552` на Windows.
  - Перевірка (2026-12-07, RTT `74 мс`): `avikeys` на 6 нових файлах `bench5552` — позначки ключових кадрів у `idx1` збігаються з потоком (0 розбіжностей; раніше в `idx1` був лише кадр 0). Швидкість `bench5552` на тих самих денних сегментах — `0.33–0.56 MB/s` (база 48: `0.43–1.28 MB/s`): у цей час канал обмежував передачу, ковзне вікно приросту не дало. Піки часу декодування в `avikeys` (1,6–2,8 с) — очікування кнопки OK у діалозі кодека `Defog`; на завантаження в `bench5552` діалог не впливає (VFW там не викликається). `dotnet test` на Windows — `100/100` (7 нових у `RemoteFrameStreamingTests`, 1 тест видалено в пункті 53).
  - Прийнято: 2026-12-07.
  - Коміти: c607b1c, ee3df19
- [x] 52.3. **Ядро: `RemotePlaybackSession`** — буфер кадрів, годинник відтворення 0,5x–8x, пауза, перехід у довільну точку від ключового кадру, стан буферизації; модульні тести з підставним джерелом кадрів.
  - Погоджено: 2026-12-07 (модель `opus` / `high`).
  - Зроблено: `RemotePlaybackSession` (канал стиснених кадрів, 4 буфери декодованих, `Tick()` для UI, пауза, швидкість, перехід, буферизація, повтори після помилок), `KeyFrameMap`, `PlaybackClock`, `IVideoFrameDecoder`, `IRemoteFrameSource` / `RemoteViewLogFrameSource`; у потоковому читанні таймер неактивності не діє, поки сесія тримає кадр (повний буфер на паузі). Після рев'ю: перший кадр показується одразу як статичний; режим лише ключових кадрів запитує їх одразу; перехід без відомого інтервалу починає з останнього ключового кадру перед ціллю; зміна швидкості одразу після переходу й швидке перемикання швидкостей; звільнення сесії під час відкриття. `avikeys`: перевірка подвійного декодування ключового кадру.
  - Перевірка (2026-12-07, Windows): `dotnet test` — `119/119` (19 нових у `RemotePlaybackSessionTests`). `avikeys`: другий вихід подвійного декодування відрізняється від послідовного на ~2–2,6% байтів (середня різниця 0,21–0,29), перший вихід свіжого декодера — на ~78% (5,8–6,0), після стрибка — на ~11% (1,2–1,3).
  - Відкрито для наступних пунктів: кожен перехід заново підключається до сервера (кілька RTT) — пункт 50; сесії потрібне окреме з'єднання, щоб не блокувати індекс і завантаження — пункт 52.4.
  - Документація: README (структура `gv-rv.Core`), `docs/remote-viewlog-protocol.md` §3.7–3.8.
  - Прийнято: 2026-12-07.
  - Коміти: 6007aee
- [x] 52.4. **Інтерфейс: режим показу кадрів у `CameraTileControl`** — `Image` + `WriteableBitmap`, шейдер, OSD, спінер буферизації; інтеграція в `MainWindow` (відкриття, наступний фрагмент, таймлайн, швидкість, пауза, збереження кліпу).
  - Погоджено: 2026-12-07 (модель `opus` / `high`).
  - План погоджено 2026-12-07: (1) фрагмент із локального кешу — `MediaElement`, як раніше; інакше — сесія `RemotePlaybackSession`; (2) окреме з'єднання з сервером на кожну плитку з віддаленим відтворенням, повторно використовується для наступних фрагментів плитки; індекс і збереження кліпу — окремим з'єднанням, як раніше; (3) `CameraTileControl`: `Image` + `WriteableBitmap` з `Tick()` на кадрі рендеру, той самий шейдер і мітка часу, спінер у стані буферизації, кінець і помилка — тими самими подіями; (4) після повного прочитання поточного фрагмента — завчасне відкриття сесії наступного на паузі, без повного завантаження наступного фрагмента; (5) `MainWindow`: перемотування, швидкість, пауза — у сесію, позиція й тривалість — із сесії, інтервал ключових кадрів запам'ятовується для камери; збереження кліпу без змін; (6) тести Core на вибір режиму, ручна перевірка на Windows (старт, перемотування, 1x/2x/8x, пауза, межа фрагментів, сітка 4 камер, збереження кліпу), перевірка дизайну після змін UI.
  - Зроблено: `RemoteViewLogArchiveSource` — пул з'єднань для сесій (`CreatePlaybackSession`, `TryGetLocalSegmentPath`); `CameraTileControl` — `Image` + `WriteableBitmap`, `Tick()` на рендері, спінер у буферизації, підготовлена сесія наступного фрагмента; `MainWindow` — вибір режиму, слоти з'єднань, перехід усередині фрагмента без нової сесії, інтервал ключових кадрів на камеру, межа 20 збійних фрагментів поспіль, очікування звільнення сесій перед закриттям джерела. Відхилення від плану (2): у сітці одне з'єднання на плитку, друге — лише в режимі однієї камери для підготовки наступного фрагмента; підготовка наступного фрагмента діє й після кешованого фрагмента. Після рев'ю виправлено 8 знахідок (знахідка про номери камер у заголовках існувала до змін, не стосується пункту).
  - Перевірка: 4 нові тести (`RemotePlaybackSessionTests` — 2, `RemoteSessionPlaybackSourceTests` — 2). Збірка, `dotnet test` і ручна перевірка — на Windows (на Mac немає `dotnet`); геометрію WPF у цьому середовищі не перевірено.
  - Відкрито: кількість одночасних з'єднань, яку дозволяє сервер, невідома (до 3 в одній камері, до 5 у сітці 4 камер); перехід скидає з'єднання читання — пункт 50.
  - Документація: README (відтворення з віддаленого сервера), `docs/remote-viewlog-protocol.md` §3.8.
  - Прийнято: 2026-12-07.
  - Коміти: 963a1e5
- [x] 52.5. **Жива перевірка через інтернет і реліз** — повторний `bench5552` проти бази пункту 48, збірка й публікація оновлення.
  - Погоджено: 2026-12-07.
  - Уточнення 2026-12-07 («Так, додати play5552»): (1) команда `play5552` у `gv-rv.Probe` — `RemotePlaybackSession` зі справжнім декодером VFW: час до першого кадру й до відтворення, перехід у середину й назад, перший кадр на 8x, відкриття наступного фрагмента звичайне й підготовлене завчасно; для порівняння — повне завантаження фрагмента (шлях до 52.4); (2) користувач запускає `play5552` і `bench5552` на Windows, цифри записуються в цей пункт поруч із базою 48; (3) реліз — користувач запускає `build.ps1 -Bump Patch -PublishRelease` (версія 1.0.36). Модель `opus` / `medium`.
  - Заміри (2026-12-07, Windows, RTT `77 мс`, камера 1, денні сегменти 12:13–12:23):
    - `play5552`: перший кадр після кліку `1.6 с` (з підключенням і входом; відкриття `1.26 с`), відтворення `2.1 с`; 5 с на 1x — 15,4 кадру/с без буферизації. Перехід у середину: перший кадр `1.24 с`, цільова точка `2.8 с`; назад на 10% (6 с): перший кадр `1.06 с`, цільова точка `7.3 с` (від ключового кадру 0 треба дочитати ~93 кадри, ~5 MB). 8x: перший ключовий кадр `1.1 с`, далі 0,8 кадру/с (інтервал 147 кадрів ≈ 9,5 с відео). Наступний фрагмент на вимогу: перший кадр `1.19 с`; підготовлений заздалегідь: `0 мс` після перемикання (підготовка `0.75 с` у фоні). Повне завантаження того самого фрагмента — `3.0 с` (`10.3 MB`, `3.46 MB/s`).
    - `bench5552`: `1.43–2.70 MB/s`, «завантаження / тривалість» `0.31–0.79` (база 48: `0.43–1.28 MB/s`, `1.05–3.06`); 60-секундний кліп `50.4 MB` — `18.7 с` до початку відтворення без сесії. Канал коливається між прогонами (48a), тож різниця зі швидкістю бази не приписується змінам коду.
    - Висновок: старт фрагмента — ~1,2–1,6 с замість повного завантаження (`3–43 с` у цьому прогоні); перехід між фрагментами в режимі однієї камери без затримки. Залишаються: перехід далеко від ключового кадру (до ~9,5 с відео дочитується до показу цільової точки) і рідкі кадри на 4x–8x через великий інтервал ключових кадрів.
  - Реліз (2026-12-07): `build.ps1 -Bump Patch -PublishRelease` на Windows — тести `123/123`, інсталятори `gv-rv-setup-v1.0.36-win-x86.exe` (67,16 MB) і `gv-rv-update-v1.0.36-win-x86.exe` (2,54 MB), GitHub Release `v1.0.36` опубліковано, реліз `v1.0.35` видалено. Після видалення скрипт зупинився з помилкою `git tag -d` (локального тегу `v1.0.35` на Windows не було); на результат релізу не вплинуло.
  - Документація: `docs/remote-viewlog-protocol.md` (команда `play5552`); версія `1.0.36` у `Directory.Build.props`.
  - Прийнято: 2026-12-07.
  - Коміти: eb35414, f62acc8, 6ce799a

---

## Безпека
- [x] 53. **Прибрати реальні облікові дані з тестів** — тест `BuildCheckUserFrame_MatchesCapturedWasmEncryption` у `GeoBlowfishAndAviMuxerTests.cs` містив справжні логін і пароль сервера (перехоплений вектор шифрування WASM).
  - Погоджено: 2026-12-07; уточнення 2026-12-07: «прибрати тест».
  - Перевірка: тест видалено; `git grep` пароля в робочому дереві — 0 збігів. Пароль лишається в історії Git (коміти `ee20b00`, `75048d7`); переписування історії не виконувалось. Ім'я користувача ще трапляється в `RemoteHttpArchiveClientTests.cs` і `RemoteViewLogClientTests.cs` з фіктивними паролями. `GeoBlowfishCipher.BuildCheckUserFrame` (застарілий шлях `/rpb`, порт `80`) тепер без тесту.
  - Залишається за користувачем: змінити пароль облікового запису на сервері GeoVision.

---

## Діалог кодека `Defog` у `gv-live` і `Probe`
- [x] 54. **Автоматичне закриття діалогу кодека `Defog/Stabilization` у `gv-live` і `gv-rv.Probe`** — діалог з'являється при створенні VFW-декодера й чекає OK; у `gv-live` зупиняє показ камери, у `avikeys` дає секундні піки часу декодування. У `gv-rv` закриття вже є (пункт 18), але живе лише в проєкті `gv-rv`.
  - Погоджено: 2026-12-07 (модель `sonnet` / `medium`); уточнення 2026-12-07: діалог з'являється також у `gv-live`.
  - План: (1) перенести `CodecDialogSuppressor` у `gv-rv.Core` без зміни логіки, `gv-rv` — на спільну версію; (2) режим із власним потоком обробки повідомлень для консольних програм; (3) `gv-live` — увімкнення при старті, вимкнення при виході; (4) `Probe avikeys` — увімкнення на час аналізу; (5) збірка, `CodecDialogMatcherTests`, ручна перевірка на Windows: `gv-live` і `avikeys` без діалогу.
  - Перевірка (2026-12-07, Windows): `dotnet test` — `100/100`; `avikeys` на `D:\tmp` — діалог не з'являвся, максимум декодування кадру `33,86 мс` (раніше піки `1,6–2,8 с`); у `gv-live` діалог не з'являвся. README: шлях `CodecDialogSuppressor.cs` у дереві проекту.
  - Прийнято: 2026-12-07.
  - Коміти: b3421c2

---

## Відкладено (Етап 3: опитування сервера через порт Remote ViewLog `5552`)
> Поки відкладено (частково досліджено каркас протоколу: 5-байтний фреймінг `[0x00, uint32 len]`, `GVNet_Header` `byte[1]=Type 0..7`, `byte[2]=Cmd`).
- [x] 9. **Абстракція джерела архіву та моделі підключення (`IArchiveSource`)** — уніфікувати локальну теку та віддалений сервер у `gv-rv.Core`:
  - `ArchiveSourceKind` (`LocalDirectory`, `RemoteViewLogServer`), `RemoteViewLogConnectionOptions` (`Host`, `Port = 5552`, `Username`, `Password`, таймаути), підтримка віддалених сегментів у `ArchiveSegment`.
  - Інтерфейс `IArchiveSource` (`LoadIndexAsync`, `MaterializeSegmentAsync`) та реалізація `LocalDirectoryArchiveSource` поверх `ArchiveIndexer`.
  - Юніт-тести контрактів і валідації параметрів підключення (`ArchiveSourceTests`).
- [x] 10. **Дослідження й документування бінарного протоколу Remote ViewLog (`VLSvr`, TCP `5552`)** — визначити точний формат пакетів на базі трафіку штатного `ViewLog` / аналізу бінарників `VLSvr` із `DVRNVR_V8.9.1A`:
  - Погоджено: 2026-12-06 (дослідження локального `RemoteViewlog` і перевірка через `gv-rv.Probe` на `192.0.2.10:5552`).
  - План: (1) додати в `gv-rv.Probe proxy` розбір фреймів `IOCPLink` (`[0x00, uint32 len]`) та запис повного hex/ASCII-дампу в лог у `scratch`; (2) запустити `proxy 5552 192.0.2.10 5552` і підключити `ViewLog.exe` до `127.0.0.1:5552`; (3) зафіксувати структуру команд і hex-фікстури в `docs/remote-viewlog-protocol.md`.
  - Перевірка: перехоплено реальну сесію `ViewLog V17.4.5.0 ↔ 192.0.2.10:5552` через `gv-rv.Probe proxy`; розібрано й задокументовано в `docs/remote-viewlog-protocol.md` handshake (`0x04/0x00`), RSA-авторизацію (`0x04/0x03`, `0x04/0x04`), keepalive (`0x04/0x07`), список камер/дат (`0x05/0x11`), таймлайн (`0x05/0x02`), пошук файлу (`0x05/0x08`) та відкриття/закриття AVI (`0x00/0x12`, `0x00/0x01`).
  - Handshake та автентифікація (`Username` / `Password`).
  - Запит списку камер і доступних дат архіву.
  - Запит списку записів (сегментів, подій, міток часу початку/закінчення) за камеру та дату.
  - Протокол отримання відеопотоку / експорту `.avi`-фрагмента за часовим інтервалом.
  - Зафіксувати структуру кадрів, коди команд і hex-фікстури в `docs/remote-viewlog-protocol.md`.
- [x] 11. **TCP-клієнт `RemoteViewLogClient` та `RemoteViewLogArchiveSource` у `gv-rv.Core`:**
  - Погоджено: 2026-12-06
  - План: (1) реалізувати `IocpFrameCodec` (`[0x00, uint32 len]` із захистом максимальної довжини), `GvNetHeader`/`SYSTEMTIME` та `RemoteHttpArchiveClient` (`webcam_login`, `GetCameraList()`, пагінація `PlayBack.htm`); (2) реалізувати `RemoteViewLogArchiveSource : IArchiveSource` для побудови `ArchiveIndexResult`; (3) додати юніт-тести на hex-фікстурах та HTML/JSON-відповідях у `gv-rv.Tests`.
  - Перевірка: створено `IocpFrameCodec.cs`, `RemoteHttpArchiveClient.cs`, `RemoteViewLogArchiveSource.cs` у `gv-rv.Core` та `IocpFrameCodecTests.cs`, `RemoteHttpArchiveClientTests.cs` у `gv-rv.Tests`; збірка `gv-rv.sln` (`0 Warning(s)`), пройдено `63/63` тестів.
  - Асинхронний клієнт (`TcpClient` / `NetworkStream`) з `CancellationToken`, таймаутами та перевіркою максимальної довжини кадру (захист від пошкоджених або нескінченних заголовків).
  - Побудова `ArchiveIndexResult` із даних сервера для прозорої роботи з `TimelineService` та `ArchiveSessionController`.
  - Юніт-тести парсера/серіалізатора пакетів на записаних hex-фікстурах без залежності від мережі.
- [x] 12. **Підвантаження віддалених фрагментів і діалог підключення в WPF UI:**
  - Погоджено: 2026-12-06
  - План: (1) додати ресурси `EN/UK` і створити `RemoteConnectDialog.xaml(.cs)` (Host/IP, HTTP порт `80`, порт `5552`, логін, пароль, кількість днів, тест з'єднання); (2) додати кнопку підключення до сервера у Metro та Classic панелях `MainWindow.xaml(.cs)` та підключити `RemoteViewLogArchiveSource` до `ArchiveSessionController` і дерева сегментів; (3) перевірити `dotnet build` і `dotnet test` та оновити `TODO.md`/`README.md`.
  - Перевірка: додано ключі локалізації у `Strings.resx` / `Strings.uk.resx`, створено `RemoteConnectDialog.xaml(.cs)`, додано `OpenRemoteButton`, `ClassicOpenRemoteButton` і `LoadArchiveSourceAsync` у `MainWindow.xaml(.cs)`, у `QueueTreeHealthInspection` забезпечено показ тривалості віддалених сегментів (`IsRemote`); збірка `gv-rv.sln` (`0 Warning(s)`), пройдено `63/63` тестів (включно з паритетом ресурсів).
  - Діалог/панель «Підключити сервер Remote ViewLog» (IP/хост, порт `5552`, логін, пароль, тест з'єднання).
  - Локальний тимчасовий кеш завантажених/попередньо завантажених `.avi`-фрагментів із автоочищенням для відтворення в `CameraTileControl`.
- [x] 13. **Інтеграційна перевірка на живому сервері GeoVision та випуск релізу:**
  - Погоджено: 2026-12-06
  - План: (1) оновити `HelpBody` у `Strings.resx` / `Strings.uk.resx` (опис кнопки «Сервер»); (2) перевірити індексування на живому сервері `192.0.2.10`; (3) зібрати `v1.0.26` (`build.ps1 -Bump Patch -PublishRelease`), оновити `TODO.md`, закомітити й запушити.
  - Перевірка: оновлено довідку `HelpBody` у `Strings.resx` / `Strings.uk.resx`, перевірено індексування на `192.0.2.10:80` (`8` камер, `215` сегментів на `Cam 01` за `2.61 с`), пройдено `63/63` тестів, зібрано `gv-rv-setup-v1.0.26-win-x86.exe` (`67.1 MB`) та `gv-rv-update-v1.0.26-win-x86.exe` (`2.48 MB`).
  - Тестування на реальному сервері (помилки авторизації, обрив мережі, таймаути, великі архіви 1–2 місяці).
  - Перезбірка інсталятора через `build.ps1` та оновлення `README.md`.

---

## Деталі завдань (Етап 1)

- [x] 1. Створити базову структуру рішення (`gv-rv.sln`, `gv-rv.Core`, `gv-rv` WPF `x86`, `gv-rv.Tests`) — підготувати каркас .NET 8 із примусовим таргетом `x86` для роботи з 32-бітними кодеками GeoVision та окремим тестовим проєктом.
  - Погоджено: 2026-11-28
  - Перевірка: `gv-rv.sln` і проєкти зібрано та протестовано на Windows `.NET 8 SDK`.

- [x] 2. Уточнити реальний формат папок та імен файлів архіву GeoVision 8.9.1 — зафіксувати точний шаблон у `docs/` і реалізувати `ArchiveSegment` + `ArchiveIndexer` + юніт-тести парсингу/сортування.
  - Погоджено: 2026-11-28
  - Перевірка: `docs/archive-format.md`, `GeoVisionFileNameParserTests`, `ArchiveIndexerTests`.

- [x] 3. Реалізувати `TimelineService` та юніт-тести навігації по таймлайну — пошук сегмента за міткою часу, обчислення зміщення всередині фрагмента, логіка стиків і прогалин.
  - Погоджено: 2026-11-28
  - Перевірка: `TimelinePosition`, `TimelineService`, `TimelineServiceTests`.

- [x] 4. Реалізувати WPF-інтерфейс (`MainWindow`) — вибір папки архіву, дерево «Камера → Дата → Записи з тривалістю», сітка `1 / 4 / 8`, легкий Metro UI, теми День/Ніч, локалізація `EN / UK`, нижня панель відтворення (`Пуск/Пауза`, `Стоп`, повзунок, `1x–8x`).
  - Погоджено: 2026-11-28 / оновлено 2026-11-29
  - Перевірка: `ArchiveSessionControllerTests`, запуск `gv-rv.exe`.

- [x] 5. Оптимізація, стабілізація та інсталятор — `AviHeaderValidator`, `PreloadPlayer`, гарячі клавіші, `build.ps1` + Inno Setup (`gv-rv.iss`), версіонування (`Directory.Build.props`) і GitHub sync.
  - Погоджено: 2026-11-28 / оновлено 2026-11-29
  - Перевірка: 23/23 юніт-тести та компіляція `gv-rv-setup-v1.0.2-win-x86.exe`.

## Етап 6: діагностика та пошук файлів інших камер
- [x] 55. **Зручна діагностика: `.env` для `Probe`, журнал `gv-rv.exe`, текст помилки на плитці** — щоб не вводити облікові дані в командному рядку й передавати діагностику файлом журналу.
  - Погоджено: 2026-12-08 (модель `opus` / `medium`); запит користувача: «зроби в проекті .env … і зроби щоб програма сама писала логи gv-rv.exe … Бо дебаг ще буде».
  - План: (1) `Probe` читає адресу, порт, логін і пароль із `.env` (корінь проекту), команди приймають скорочений запис без них або `-`; `.env` у `.gitignore`, у репозиторії `.env.example` без значень; `.env` користувач створює на Windows; (2) журнал `%LOCALAPPDATA%\gv-rv\logs\gv-rv-РРРРММДД.log` (7 днів): старт і версія, підключення, індекс, пошук і відкриття файлу фрагмента, стани сесії, помилки з текстом, без паролів; (3) текст останньої помилки на плитці замість загального повідомлення.
  - Перевірка (2026-12-08, Windows): `dotnet test` 135/135; `find5552` бере сервер і облікові дані з `.env`; журнал `gv-rv-20261208.log` записав підключення, індекс, пошук файлу й зупинку плитки після 20 збоїв, без логіна й пароля — за ним знайдено причину пункту 56. Реліз `v1.0.37` (2026-12-07) зібрано до цього етапу; версія `1.0.37` у `Directory.Build.props`.
  - Документація: README (журнал, `.env`, `Probe`).
  - Коміти: fc11586.
- [x] 56. **Пошук файлу для камер, крім 1** — запит `0x05/0x08` повертає `ok=0` для камер 5 і 9 (камера 1 працює); старе повне завантаження використовує той самий запит.
  - Погоджено: 2026-12-08 (модель `opus` / `high`).
  - План: (1) `find5552` у `Probe` — варіанти запиту (зсув часу, значення поля режиму замість `4`, номер камери замість дескриптора) і сирі відповіді; (2) за потреби — запис трафіку штатного клієнта через `proxy`; (3) виправлення в `RemoteViewLogClient`, тести на зразках відповідей, перевірка камер 1, 5, 9 у застосунку.
  - Причина (`find5552`, 2026-12-08): сервер шукає файл за точним часом із мілісекундами; ім'я `Event20261207222303001.Avi` закінчується номером камери, і саме він стоїть у полі мілісекунд (камера 1 — `.001`, камера 9 — `.009`). Клієнт завжди додавав 1 мс, тому знаходилась лише камера 1. Виправлення: `FindFileCandidateTimes` — спершу мілісекунди = номер камери; тест на камери 1, 5, 9, 16; рядок цього варіанта в `find5552`.
  - Перевірка (2026-12-08, Windows): `dotnet test` 139/139; `find5552 9` знаходить `...\cam09\1207\Event20261207214857009.Avi` першим варіантом; у застосунку камери 1, 5, 9 відтворюються («все працює!»).
  - Документація: `docs/remote-viewlog-protocol.md` §3.6 (точний час), README (команди `Probe`).
  - Коміти: 6f1e83d, c96b355.
  - Реліз `v1.0.38` (2026-12-08) з виправленням; версія `1.0.38` у `Directory.Build.props`.
- [x] 57. **Облікові дані сервера в історії Git** — пароль і логін були в тестах ранніх комітів (з `ee20b00`). На прямий запит користувача («витирай історію», 2026-12-08) історію переписано `git filter-repo --replace-text` (пароль → `test-password`, логін → `test-user`), `main` і тег `v1.0.38` відправлено з `--force`. Хеші всіх комітів змінились, тому хеші в цьому файлі до цього пункту відповідають старій історії.

## Етап 7: перенесення `gv-rv` і `gv-live` на Linux/macOS
Погоджено: 2026-12-08 (запит користувача: «досліди - рішення на якому стеку буде оптимальне … для linux/macos»; структура — «Так, вноси»).
- Стек: `.NET 10` + Avalonia + FFmpeg (`FFmpeg.AutoGen`). Ядро `gv-rv.Core` і тести спільні; WPF-версії для Windows і їхні релізи не змінюються.
- Організація Git: один репозиторій і гілка `main`; нові підпроекти поруч із наявними — `gv-rv.Media.FFmpeg/`, `gv-live.Avalonia/`, `gv-rv.Avalonia/` і фільтр рішення `gv-rv.xplat.slnf` без WPF. До готовності нові проекти не входять у `build.ps1`. Довгоживучої гілки й окремого репозиторію немає, бо ядро продовжує змінюватись.
- Зразок відео: `Event20261204121516001.avi` (`GMP4`, 704x576, 25 к/с, 398 кадрів, ключовий кадр кожні 270) у Git не додається; шлях задається в `.env` змінною `GVRV_SAMPLE_AVI`, тест на реальному файлі виконується лише за наявності шляху.
- Дослідження (2026-12-08, Linux, системний `libavcodec-free` 9.0.2): без обробки FFmpeg `mpeg4` декодує 0 із 398 кадрів («header damaged»); після зняття маркера `5f 60 61 62 63` і XOR `0xA7` для наступних 16 байтів — 398 із 398 без помилок, зображення чисте до наступного ключового кадру. У P-кадрах стартовий код `00 00 01 B6` закритий XOR, тому раніше здавалося, що його немає. У `libavcodec-free` немає вбудованого декодера H.264 (є лише `openh264`), тому FFmpeg доведеться постачати разом із застосунком.

- [x] 58. **Формат кадру `GMP4` і нормалізатор у `gv-rv.Core`** — перетворення кадру архіву GeoVision у стандартний MPEG-4 Part 2 перед декодером.
  - План: (1) клас нормалізатора: розпізнати маркер `5f 60 61 62 63`, прибрати його, зняти XOR `0xA7` з 16 байтів; кадр без маркера повертати без змін; (2) `VideoKeyFrameDetector` визначає тип P-кадрів після нормалізації; (3) юніт-тести на синтетичних байтах і на 24 байтах заголовка VO/VOL зразка, тест на реальному файлі через `GVRV_SAMPLE_AVI`; (4) опис формату в `docs/archive-format.md`, змінна в `.env.example`.
  - Модель: `sonnet` / `medium` (пропозиція); погоджено 2026-12-08 («Так, починай»).
  - Перевірка (2026-12-08, Linux, SDK 10.0.115, `DOTNET_ROLL_FORWARD=Major`): збірка `gv-rv.Core` і `gv-rv.Tests` без попереджень; `dotnet test` 147/147; тест на зразку через `GVRV_SAMPLE_AVI` пройшов, а на копії з одним зіпсованим маркером — падає. WPF-проекти на Linux не збирались. Зміна торкається `IsKeyFrame` у `RemoteViewLogClient` (порт 5552): P-кадри з маркером тепер `Predicted`, ключові — як раніше; на живому сервері не перевірено.
  - Документація: `docs/archive-format.md` розд. 4, `docs/remote-viewlog-protocol.md`, `.env.example`, README (структура).
  - Коміти: 51cd61e.
  - Рішення 2026-12-08: стек залишається .NET + Avalonia (порівняння з Go/Rust — переписування ~13,5 тис. рядків ядра й тестів без виграшу в декодуванні, яке однаково робить FFmpeg).
- [x] 59. **Перевірка формату інших потоків** — `G264` (H.264), кадри порту `5552` і живого потоку `4550/5550`: чи мають вони той самий маркер і XOR. Потрібні зразки або дамп кадрів через `gv-rv.Probe`.
  - Погоджено: 2026-12-08 («.env зробив - пробуй»); сервер доступний з Linux-машини, `.env` заповнено на ній.
  - План: нові команди `Probe` без декодування — `get5552` (перші кадри фрагмента кожної камери, `middle`/`last`/`HH:mm:ss`) і `live5550` (живі кадри `Stream 1/2`); аналіз маркера, XOR і декодування FFmpeg.
  - Результат (2026-12-08): порт `5552` — 8 активних камер, `GMP4` 704x576, формат архіву, FFmpeg декодує 2330/2330 після нормалізації. Живий потік — `GAVC` (H.264 Baseline) 320x240 і в `Stream 1`, і в `Stream 2`; маркер `14 15 16 17 18`, 384 байти XOR `0xA7`, хвіст 12 байтів у кінці кадру, зображення перевернуте по вертикалі; після нормалізації й зрізання хвоста декодується 1320/1320 (`libopenh264`). Архівний запис `G264` не трапився: останній завершений фрагмент камери 1 (08:24:38) — `GMP4`. Камера 8 неактивна.
  - Відкриті питання: чому живий `Stream 1` має 320x240 (README описує повну роздільність); `G264` в архіві — перевірити пізніше `get5552 1 - 300 <тека> last`.
  - Документація: `docs/remote-live-protocol.md` розд. 3.1 і 4, `docs/remote-viewlog-protocol.md` розд. 3.7 і 4, `docs/archive-format.md` розд. 4, README (команди `Probe`).
  - Коміти: 8be9fe5.
- [x] 59а. **Нормалізатор для живого H.264 (`GAVC`)** — розширити `GeoVisionFrameNormalizer` другим варіантом кадру.
  - Погоджено: 2026-12-08 («Так, приймаю» на пропозицію пункту 59а).
  - План: (1) варіант за маркером: `5F 60 61 62 63` → 16 байтів XOR (архів, 5552), `14 15 16 17 18` → 384 байти XOR і зрізання 12-байтового хвоста `00 00 00 01 xx xx xx 00 xx xx xx 00` (живий потік); (2) `GAVC` у списку FourCC H.264 у `VideoKeyFrameDetector`; (3) тести на синтетичних кадрах і на заголовках захоплених кадрів (без даних зображення). Перевертання зображення — у декодері (пункт 61).
  - Перевірка (2026-12-08, Linux): `dotnet test` 155/155; тест на живому записі (`GVRV_SAMPLE_LIVE_AVI`) пройшов на 10 захопленнях (8 камер `Stream 1`, 2 камери `Stream 2`), архівний — на кадрах камери 5 з порту 5552; на архівному файлі замість живого тест падає. Публічні `Marker`/`MaskedLength` замінено окремими значеннями для варіантів (інших користувачів не було). Нормалізатор ще ніде не викликається — з пункту 61.
  - Документація: `docs/archive-format.md` розд. 4, `docs/remote-live-protocol.md` розд. 3.1, README (структура), `.env.example`.
- [x] 59б. **Архівний H.264 (`GAVC`)** — третій варіант кадру в `GeoVisionFrameNormalizer`.
  - Погоджено: 2026-12-08 («Погоджую»; модель `opus` / `medium`).
  - Перевірка (2026-12-08, `Probe get5552`): з 09:09 H.264 пише камера 2, з 09:27 — камера 1 (`GAVC` 704x576), решта — `GMP4`; після нормалізації `libopenh264` декодує 300/300 кадрів.
  - Зроблено: варіанти `Mpeg4`, `H264Live`, `H264Archive`; для обох H.264 кадр обрізається після єдиного зрізу; `MaxNormalizedLength` — верхня межа, точну довжину повертає `Normalize`. Тести: синтетичні кадри обох H.264-варіантів, ключовий кадр із SEI/SPS/PPS, кадр без зрізу; тест на файлі через `GVRV_SAMPLE_H264_AVI`. `dotnet test` 162/162. Прийнято 2026-12-08 («59б приймаю»).
  - Документація: `docs/archive-format.md` розд. 4.1, `docs/remote-live-protocol.md`, `docs/remote-viewlog-protocol.md`, `.env.example`.
- [x] 60. **Перехід рішення на .NET 10 LTS** — усі проекти, зокрема Windows-збірки та інсталятор (.NET 8 без підтримки з 10.11.2026).
  - Погоджено: 2026-12-08 (модель `sonnet` / `medium`, пропозиція).
  - План: (1) `net8.0` → `net10.0`, `net8.0-windows` → `net10.0-windows` у 5 проектах, `global.json` із SDK 10.0 (`rollForward: latestFeature`), за потреби оновити тестові пакети й прибрати нові попередження; (2) `build.ps1`: runtime `aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x86.exe`, назва кешу й тексти; (3) `gv-rv.iss`: перевірка `Microsoft.WindowsDesktop.App\10.*`, тексти EN/UK; (4) легкий інсталятор без .NET 10 не встановлюється й просить повний пакет, перший реліз на .NET 10 — без легкого пакета (вбудоване оновлення візьме повний); (5) Linux: збірка `gv-rv.sln` і `dotnet test` без `DOTNET_ROLL_FORWARD`; (6) Windows (користувач): `build.ps1`, повний інсталятор на ПК з .NET 8 доставляє .NET 10, обидва застосунки запускаються, легкий пакет без .NET 10 відмовляє; (7) README, TODO. Реліз — окремо після перевірки на Windows.
  - Перевірка: Linux (SDK 10.0.115) — збірка `gv-rv.sln` разом із WPF без попереджень, `dotnet test` 155/155 без `DOTNET_ROLL_FORWARD`, `Probe get5552` на .NET 10 працює. Windows (користувач, 2026-12-08, SDK 10 через `winget --source winget`) — `build.ps1` зібрав обидва інсталятори з `windowsdesktop-runtime-10-win-x86.exe` (повний 68,98 МБ, легкий 2,55 МБ); легкий пакет без .NET 10 показав повідомлення й не встановився, повний встановив .NET 10, `gv-rv` (архів, сервер, пошук руху) і `gv-live` працюють, легкий після цього встановився («Усе пройшло»).
  - Перевірялось у короткій гілці `item-60-net10` (злито в `main` перемотуванням, гілку видалено). Тестові пакети оновлювати не довелося.
  - Документація: README (платформа, структура, `global.json`, захист легкого пакета, `-FullOnlyRelease`).
  - Коміти: d0e7d05.
  - Реліз ще не випущено: перший реліз на .NET 10 — `.\build.ps1 -Bump Minor -PublishRelease -FullOnlyRelease` на Windows.
- [x] 61. **`gv-rv.Media.FFmpeg`** — `FfmpegFrameDecoder : IVideoFrameDecoder` (нормалізація кадру → FFmpeg → BGR24), тест на зразку. Нова залежність `FFmpeg.AutoGen`.
  - Погоджено: 2026-12-08 (модель `opus` / `medium`); виконується після 59б.
  - План: (1) проект `gv-rv.Media.FFmpeg` (`net10.0`) з `FFmpeg.AutoGen` 9.0.x (FFmpeg 9; FFmpeg постачається з програмою в пункті 65); (2) `FfmpegFrameDecoder`: кодек за FourCC (`GMP4`/`XVID` → `mpeg4`; `GAVC`/`G264`/`H264` → `h264`, інакше `libopenh264`), нормалізація кадру в повторно використовуваному буфері, BGR24 зверху донизу розміру з заголовка (з масштабуванням), вертикальне перевертання лише для живого варіанта (`14 15 16 17 18`); (3) пошук бібліотек: `GVRV_FFMPEG_PATH`, тека `ffmpeg` поруч із програмою, системні шляхи; без бібліотек `TryCreate` → `null` із причиною в журналі; (4) `Probe decode <файл.avi> <тека> [N]` — кадри в BMP; (5) тести: створення за FourCC, некоректний заголовок, декодування зразків (`GVRV_SAMPLE_AVI`, `GVRV_SAMPLE_LIVE_AVI`, `GVRV_SAMPLE_H264_AVI`) без помилок і не однотонне; без FFmpeg тести нічого не перевіряють; (6) README (проект, команда, сторонні компоненти: FFmpeg і FFmpeg.AutoGen під LGPL), `docs/`, TODO.
  - Перевірка (2026-12-08, Linux, системний FFmpeg 9): `Probe decode` — архівний MPEG-4 398/398 (`mpeg4`), живий потік 8 камер `Stream 1` по 150/150 і 2 камери `Stream 2` по 60/60, архівний H.264 камер 1 і 2 по 100/100 (`libopenh264`); зображення переглянуто, орієнтація правильна. `dotnet test` 175/175 (13 нових); на файлі з неправильним FourCC тест на зразку падає. `gv-rv.sln` збирається без попереджень. Прийнято 2026-12-08 («Приймаю»).
  - Не перевірено: Windows і macOS; вбудований декодер `h264` (у Fedora його немає). Застосунки декодер ще не використовують (пункти 63–64), постачання FFmpeg — пункт 65.
  - Додатково: `AviVideoReader` у `gv-rv.Core` (заголовок і кадри AVI для `Probe decode` і тестів).
  - Документація: README (структура, команда `decode`, `GVRV_FFMPEG_PATH`, FFmpeg і FFmpeg.AutoGen під LGPL), `.env.example`.
- [x] 62. **Платформні абстракції в ядрі** — `ISecretStore` (DPAPI / Keychain / libsecret, резерв — файл з правами `0600`), налаштування в теці користувача, `AviMotionAnalyzer` через `IVideoFrameDecoder`.
  - Погоджено: 2026-12-08 («Погоджую запиши»; модель `opus` / `medium`).
  - План: (1) `ISecretStore` замість статичного `SecretProtector`: Windows — DPAPI (наявні паролі читаються без змін), macOS — Keychain (`security`), Linux — libsecret (`secret-tool`), резерв — файл у теці користувача з правами `0600`; тести на заглушці та файловому варіанті; (2) `AppSettingsStore`: Linux — `$XDG_CONFIG_HOME/gv-rv` або `~/.config/gv-rv`, macOS — `~/Library/Application Support/gv-rv`, Windows — без змін; тести на вибір шляху; (3) `AviMotionAnalyzer`: сесія ключових кадрів поверх будь-якого `IVideoFrameDecoder` (VFW за замовчуванням на Windows, FFmpeg на Linux/macOS), тест на зразку через FFmpeg; (4) `dotnet test` і збірка `gv-rv.sln` на Linux, перевірка паролів і налаштувань на Windows — користувач; (5) README, TODO.
  - Перевірка (2026-12-08, Linux): `dotnet test` 182/182 (7 нових: тека налаштувань для кожної ОС, keyring і резервний файл `0600`, старі значення Base64, команда Keychain, аналіз руху на зразку через FFmpeg); справжній Secret Service — тест із `GVRV_TEST_KEYRING=1` (запис створено, прочитано й видалено). `gv-rv.sln` збирається без попереджень. Прийнято 2026-12-08 («Приймаю»).
  - Не перевірено: Windows (збережений пароль у `gv-rv` і `gv-live` після оновлення — користувач), macOS. `SharedTaskRunnerTests.AllCallersCancel…` один раз упав за тайм-аутом під паралельним навантаженням, повторні запуски проходять; код тесту не змінювався.
  - Документація: README (структура: `AppPaths`, `SecretStores`, `AviMotionAnalyzer`).
- [x] 63. **Пілот `gv-live.Avalonia`** — живий перегляд на Linux/macOS (сітка, OSD, теми, EN/UK).
  - Погоджено: 2026-12-08 («Погоджую»; модель `opus` / `medium`; `ui-ux-pro-max` не застосовується — пілот повторює наявний інтерфейс).
  - План: (1) проект `gv-live.Avalonia` (`net10.0`, Avalonia 12.2.1, Fluent) з посиланнями на `gv-rv.Core` і `gv-rv.Media.FFmpeg`, у `gv-rv.sln` і новому `gv-rv.xplat.slnf` без WPF; (2) діалог підключення як у WPF (адреса, 4550/5550, користувач, пароль через `SecretStores`, Stream 1/2), `gv-live.settings.json` у `AppPaths`; (3) сітка Auto/1/4/6/8, плитка з `FfmpegFrameDecoder` і `WriteableBitmap`, OSD (назва, роздільність, FPS, час кадру, статус), подвійний клік — розгорнути, закриття плитки, перепідключення як у WPF; (4) теми День/Ніч, EN/UK з тих самих `Strings.resx` (посиланням); (5) тести: сітка, перетворення кадру, налаштування; (6) запуск на Linux із живим сервером (8 камер), скриншоти, `apple-design-review`; `design-review` — лише за окремим погодженням; macOS не перевіряється; (7) README, TODO.
  - Зміна 2026-12-08 (користувач після першого показу): «Заміни все на іконки! І через випадаючі меню. Принцип — кнопок управління на головному екрані мінімум! Іконки бери зі шрифтів». Текстові кнопки панелі замінюються іконками зі шрифту іконок, рідше вживані дії переходять у випадаючі меню; у кожної іконки — підказка й назва для екранного диктора. Перша версія (текстові кнопки як у WPF) не прийнята; конкретний склад панелі й шрифт — за окремим погодженням.
  - Погоджено 2026-12-08 («Погоджую»): іконки — Material Symbols Rounded з Google Fonts (лише потрібні іконки, Apache 2.0), текст — Noto Sans з Google Fonts (OFL), обидва вбудовуються в `gv-live.Avalonia/Assets/Fonts` з ліцензіями. Головний екран: `[≡]` список камер, статус підключення з меню (підключитися/відключитися), `[▦ ▾]` меню сітки (Авто/1/4/6/8) і потоку (Stream 1/2), `[⋮]` меню (зупинити все, тема Системна/День/Ніч, мова EN/UK); нижній рядок стану прибирається; ✕ на плитці лише під курсором; `F11`/`Esc` — розгорнути/повернути плитку; тема «Системна» за замовчуванням. Перевірка: знімки з живим сервером, 820 px, обидві теми, EN/UK, `apple-design-review`.
  - Зміна 2026-12-08 (користувач): «Прибирай слово Camera залишай лише номер і так само лише дату і час в короткому форматі і розд здатність». На плитці — номер камери (назва в підказці), роздільність, `дд.ММ ГГ:хх:сс` (на плитці вужчій за 260 px — лише час); FPS прибрано; слово статусу під час показу не виводиться. Смуги OSD мають сталу висоту 24 px, щоб поява ✕ не зсувала їх.
  - Перевірка: Linux (Fedora, FFmpeg 9) — живий сервер, 8 камер, близько 21–24 кадрів/с на камеру, зображення без перевертання; знімки світлої й темної тем, EN/UK, 1280 і 640 px, стан під курсором; `apple-design-review` (контраст другорядного тексту виправлено до 5,35:1, видимість індикатора підключення, примітки в меню). Збірка `gv-rv.sln` без попереджень, `dotnet test` 206/206. macOS не перевірялася (пункт 67).
  - Документація: README (опис пілоту, структура, запуск на Linux/macOS, шрифти й ліцензії).
  - Прийнято: 2026-12-08 («63 приймаю»).
- [ ] 64. **`gv-rv.Avalonia`** — архів: дерево, таймлайн, єдиний конвеєр відтворення локальних і віддалених фрагментів без `MediaElement`, теми.
  - Погоджено: 2026-12-08 («Погоджую»; модель `opus` / `high`). Виконується частинами, кожна — зі звітом і прийманням.
  - План:
    - [ ] 64а. Каркас і джерела: проєкт `gv-rv.Avalonia` (`net10.0`, Avalonia 12) у `gv-rv.sln` і `gv-rv.xplat.slnf`; панель з іконками й меню як у `gv-live.Avalonia`; теми Системна/День/Ніч, EN/UK зі `Strings.resx` архівного застосунку; відкриття локальної теки й сервера (порт 5552); дерево дат і фрагментів.
    - [ ] 64б. Відтворення: єдиний конвеєр (AVI за індексом або `RemoteFrameSource` → `FfmpegFrameDecoder` → `WriteableBitmap`), пауза, перемотування ±10/60 с, швидкості 1/2x–8x, `PlaybackClock`; для оригінальних файлів час кадру з потоку міток часу, для 5552 — середній fps.
    - [ ] 64в. Таймлайн і сітка: добовий таймлайн із масштабуванням колесом, сітка 1/4/8, OSD як у `gv-live.Avalonia` (номер, роздільність, дата й час).
    - [ ] 64г. Решта: пошук руху (`AviMotionAnalyzer` з FFmpeg), відновлення пошкоджених AVI, довідка; тести конвеєра й часу кадрів; перевірка на Linux з архівом і сервером, знімки, `apple-design-review`; README, TODO.
  - Поза пунктом: оновлення з GitHub (`UpdateDialog`) — у пункті 65; класична тема ViewLog не переноситься.
  - Нотатка (2026-12-08): в оригінальних файлах архіву є текстовий потік із часом кожного кадру (мс); кадри йдуть нерівно (40 і 120 мс), тож рівномірний fps розходиться з реальним часом до 0,36 с на 16-секундному зразку. Для оригінальних файлів брати час кадру з цього потоку; порт 5552 його не віддає (перевірено), там лишається середній fps.
- [ ] 65. **Пакування й оновлення** — AppImage для Linux, `.app`/`.dmg` для macOS, окремі файли релізу для кожної платформи в `GitHubUpdateService`.
  - Детальний план пунктів 59–65 складається перед початком кожного.
- [ ] 66. **Підтримка GNOME (Linux)** — застосунки Avalonia виглядають і поводяться як рідні в GNOME: світла й темна тема за системним налаштуванням, системний акцентний колір, вигляд заголовка й панелі у дусі GNOME HIG, `.desktop`-файл та іконка, перевірка на Wayland і X11. Виконується перед пакуванням (пункт 65).
- [ ] 67. **macOS: дизайн-рев'ю й теми** — підтримка системних тем macOS (світла, темна, автоматична, акцентний колір), меню у верхній панелі macOS із командами застосунку, перевірка за Apple HIG (`apple-design-review`) на реальному Mac. Виконується перед пакуванням (пункт 65).
