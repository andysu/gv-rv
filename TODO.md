# TODO — gv-rv

## Відкриті завдання
- [x] 1. Створити базову структуру рішення (`gv-rv.sln`, `gv-rv.Core`, `gv-rv` WPF `x86`, `gv-rv.Tests`).
- [x] 2. Уточнити формат папок/файлів GeoVision 8.9.1, зафіксувати в `docs/` і реалізувати `ArchiveSegment` + `ArchiveIndexer` + юніт-тести.
- [x] 3. Реалізувати `TimelineService` та юніт-тести навігації по таймлайну.
- [x] 4. Реалізувати базовий WPF-інтерфейс (`MainWindow`: календар, камери, сітка 1/4/8, відтворення `.avi`, автоперехід).
- [x] 5. Оптимізація та стабілізація (попереднє завантаження сегмента, пошкоджені файли, гарячі клавіші, оновлення `README.md`).

---

## Деталі завдань

- [x] 1. Створити базову структуру рішення (`gv-rv.sln`, `gv-rv.Core`, `gv-rv` WPF `x86`, `gv-rv.Tests`) — підготувати каркас .NET 8 із примусовим таргетом `x86` для роботи з 32-бітними кодеками GeoVision та окремим тестовим проєктом.
  - Погоджено: 2026-11-28
  - План: (1) створити `.gitignore` для .NET; (2) створити `gv-rv.sln`, `gv-rv.Core` (`net8.0`), `gv-rv` (`net8.0-windows`, WPF, `PlatformTarget=x86`), `gv-rv.Tests` (`net8.0`, xUnit); (3) перевірити конфігурацію файлів рішення та проєктів.
  - Перевірка: XML-валідність усіх `.csproj` та `.xaml` (5/5 OK), `git status` чистий; `dotnet build`/`dotnet test` не запускалися через відсутність `.NET SDK` у поточному macOS-середовищі.
  - Коміти: (поточний коміт item 1)

- [x] 2. Уточнити реальний формат папок та імен файлів архіву GeoVision 8.9.1 — зафіксувати точний шаблон у `docs/` і реалізувати `ArchiveSegment` + `ArchiveIndexer` + юніт-тести парсингу/сортування.
  - Погоджено: 2026-11-28
  - План: (1) отримати зразок реального дерева каталогів/імен файлів GeoVision 8.9.1 і задокументувати в `docs/`; (2) реалізувати `ArchiveSegment` та `ArchiveIndexer`; (3) написати юніт-тести парсингу, сортування та пропуску некоректних файлів.
  - Перевірка: створено `docs/archive-format.md`, реалізовано `ArchiveSegment`, `ArchiveIndexResult`, `GeoVisionFileNameParser`, `ArchiveIndexer` та тести (`GeoVisionFileNameParserTests`, `ArchiveIndexerTests`); `dotnet test` не запускався через відсутність `.NET SDK` на Mac.
  - Коміти: (поточний коміт item 2)

- [x] 3. Реалізувати `TimelineService` та юніт-тести навігації по таймлайну — пошук сегмента за міткою часу, обчислення зміщення всередині фрагмента, логіка стиків і прогалин.
  - Погоджено: 2026-11-28
  - План: (1) реалізувати `TimelineService`; (2) покрити юніт-тестами пошук, boundary-випадки на стиках, відсутні інтервали та перехід до наступного сегмента.
  - Перевірка: створено `TimelinePosition`, `TimelineService`, `TimelineServiceTests` (4 тести); `dotnet test` не запускався через відсутність `.NET SDK` на Mac.
  - Коміти: (поточний коміт item 3)

- [x] 4. Реалізувати базовий WPF-інтерфейс (`MainWindow`) — вибір папки архіву, фільтр камер/дат, сітка `1 / 4 / 8` камер, відтворення `.avi`, `Play/Pause/Seek/SpeedRatio`, автоперехід на наступний фрагмент.
  - Погоджено: 2026-11-28
  - План: (1) реалізувати ViewModel/команди керування та тести станів; (2) створити `MainWindow.xaml` і `MainWindow.xaml.cs` з таймлайном і сіткою камер.
  - Перевірка: створено `GridLayoutMode`, `ArchiveSessionController`, `ArchiveSessionControllerTests`, `CameraTileControl.xaml(.cs)`, `MainWindow.xaml(.cs)`; XML усіх `.csproj`/`.xaml` валідний (6/6 OK); `dotnet build`/`dotnet test` не запускалися через відсутність `.NET SDK` та Windows WPF на Mac.
  - Коміти: (поточний коміт item 4)

- [x] 5. Оптимізація та стабілізація — попереднє завантаження наступного сегмента, обробка пошкоджених/незавершених файлів, гарячі клавіші, актуалізація `README.md`.
  - Погоджено: 2026-11-28
  - План: (1) додати pre-buffering/обробку помилок відкриття `.avi`; (2) додати гарячі клавіші; (3) оновити `README.md` за фактичною реалізацією.
  - Перевірка: створено `AviHeaderValidator`, `AviHeaderValidatorTests`, `PreloadPlayer` у `CameraTileControl`, гарячі клавіші в `MainWindow`, оновлено `README.md`; XML усіх `.csproj`/`.xaml` валідний (6/6 OK); `dotnet build`/`dotnet test` та замір CPU/RAM на 8 камерах потребують запуску на Windows.
  - Коміти: (поточний коміт item 5)
