# Веб-інтерфейс GeoHttpServer (HTTP + WebSocket, порт 80)

HTTP- і WebSocket-інтерфейс сервера GeoVision WebCam Server (`Server: GeoHttpServer`). Реалізація — `RemoteHttpArchiveClient` (HTTP) і `RemoteWsPlaybackClient` (WebSocket).

---

## 1. HTTP-авторизація та сесія

### 1.1. Вхід (`POST /webcam_login`)
- **URL:** `http://<host>:<port>/webcam_login`
- **Метод:** `POST` (`application/x-www-form-urlencoded`)
- **Поля форми:**
  - `id` — логін користувача (або `guest`)
  - `pwd` — пароль користувача
  - `ViewType` — `2` (Common version) або `1` (Simple)
  - `Login` — `"Login"`
- **Відповідь:** HTML-сторінка з формою `form1`, яка містить приховане поле:
  ```html
  <input type="hidden" id="IDKey" name="IDKey" value="<uuid>" />
  <input type="hidden" id="viewType" name="viewType" value="2" />
  ```
  `IDKey` (UUID) використовується як токен поточної веб-сесії.

### 1.2. Головна сторінка та список камер (`POST /Webcam_ext.htm`)
- **URL:** `http://<host>:<port>/Webcam_ext.htm`
- **Поля форми:** `IDKey=<uuid>&viewType=2`
- **Відповідь:** HTML містить JS-функцію `GetCameraList()` із масивом доступних камер (0-базні індекси `cam_index`):
  ```javascript
  [{"cam_name":"Camera 1", "cam_index":0}, {"cam_name":"Camera 2", "cam_index":1}, ...]
  ```

### 1.3. Облікові дані для WebSocket (`POST /CommandData.cgi`)
- **URL:** `http://<host>:<port>/CommandData.cgi`
- **Тіло (`application/x-www-form-urlencoded`):** `method=get_login_info&IDKey=<uuid>`
- **Відповідь (JSON):**
  ```json
  {"success":true, "id":"<user>", "pwd":"<password>"}
  ```

---

## 2. Список записів архіву (`WebSocket/PlayBack.htm`)

- **URL:** `http://<host>:<port>/WebSocket/PlayBack.htm`
- **Початковий запит (`GET`):** `?IDKey=<uuid>` — повертає список за поточну добу для камери `0`.
- **Фільтрований запит (`POST`, `application/x-www-form-urlencoded`):**
  - `IDKey` — `<uuid>`
  - `camera_list` — 0-базний індекс камери (`0` = Camera 1, `1` = Camera 2, ...)
  - `txtDateFrom` — початок періоду у форматі `yyyy/MM/dd-HH:mm:ss`
  - `txtDateTo` — кінець періоду у форматі `yyyy/MM/dd-HH:mm:ss`
  - `cur_page` — номер сторінки (починаючи з `1`)
  - `per_page_count` — кількість записів на сторінку (наприклад `30`, `50`)
  - `dst` — прапорець літнього часу (`0` або `1`)
- **Формат даних у відповіді:**
  Сервер вставляє JSON у JS-рядок `var rpb_list_data = '...';`:
  ```json
  {
    "success": true,
    "total_count": 1014,
    "camera_list": 1,
    "txtDateFrom": "2026/12/05-00:00:00",
    "txtDateTo": "2026/12/06-23:59:59",
    "dst": 0,
    "cur_page": 1,
    "list": [
      {
        "camera_index": 1,
        "start_time": "20261205062019862",
        "filename": "20261205062019002",
        "end_time": "20261205062035662"
      }
    ]
  }
  ```
  - `start_time` / `end_time`: `yyyyMMddHHmmssfff` (17 цифр, із мілісекундами).
  - `filename`: `yyyyMMddHHmmssCCC` (збігається зі схемою іменування локального архіву GeoVision, де останні 3 цифри — 1-базний номер камери).

---

## 3. WebSocket-потік відтворення (`ws://<host>:<port>/rpb`)

### 3.1. Підключення
- **URL:** `ws://<host>:<port>/rpb` (або `wss://` при HTTPS; порт береться з HTTP URL, за замовчуванням `80`).
- **WebSocket Subprotocol:** `"binary"`
- **Тип даних:** бінарний (`ArrayBuffer`).

### 3.2. Пакети
WebSocket `/rpb` несе ті самі пакети, що й порт `5552` (`docs/remote-viewlog-protocol.md`, розд. 2). Після підключення сервер одразу надсилає пакет із поточним часом сервера (`SYSTEMTIME`).

### 3.3. Послідовність відтворення (`RemoteWsPlaybackClient`)
1. Підключення й прийом першого пакета з часом сервера.
2. Перевірка користувача (ім'я й пароль); відповідь містить ім'я сервера.
3. Перехід: номер камери (1-базний) і час початку, переходу й кінця в локальному часі сервера; відповідь містить `BITMAPINFOHEADER` (наприклад `704x576`, `GMP4`).
4. Запуск відтворення.
5. Відеокадри: заголовок (кодек, розмір, ознака ключового кадру, час) і кадр; перший кадр ключовий (~37 KB), далі залежні (~24 KB).

### 3.4. Потік у реальному часі
- `ws://<host>:80/live` на цьому сервері повертає `HTTP/1.0 404 Not Found` (`/mjpeg` неактивний без увімкненого MJPEG-сервера).
- Живе відео віддають порти `4550` і `5550`: `docs/remote-live-protocol.md`.
