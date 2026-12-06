# Протокол GeoHttpServer (HTTP + WebSocket, порт 80)

Специфікація зафіксована за результатами дослідження веб-інтерфейсу GeoVision WebCam Server (`Server: GeoHttpServer`, порти `80` і `5552`).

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

### 1.3. Отримання облікових даних для WebSocket (`POST /CommandData.cgi`)
- **URL:** `http://<host>:<port>/CommandData.cgi`
- **Тіло (`application/x-www-form-urlencoded`):** `method=get_login_info&IDKey=<uuid>`
- **Відповідь (JSON):**
  ```json
  {"success":true, "id":"<user>", "pwd":"<password>"}
  ```

---

## 2. Запит списку записів архіву (`WebSocket/PlayBack.htm`)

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
- **URL:** `ws://<host>:<port>/rpb` (або `wss://` при HTTPS; порт береться з HTTP URL, за замовчуванням `80`; для live-перегляду використовується шлях `/live`).
- **WebSocket Subprotocol:** `"binary"`
- **Тип даних:** бінарний (`ArrayBuffer`).

### 3.2. Внутрішній клієнт і фреймінг
Веб-плеєр (`WebSocket/js/gvplayer.min.js` → `WebSocket/lib/rpb.worker.js` → `WebSocket/lib/GvClientModule.wasm`) використовує Emscripten `SOCKFS` поверх WebSocket як прозорий TCP-тунель до протоколу `VLSvr`.

Підтверджений реальний перший пакет сервера при підключенні до `ws://<host>:80/rpb` (`85` байтів):
- **Байти `0..4` (5-байтний заголовок `IOCPLink`):**
  - `byte[0] = 0x00`
  - `bytes[1..4]` (little-endian `uint32`) = `0x00000050` (`80` байтів тіла)
- **Байти `5..84` (`80` байтів, `INIT_IDENTIFY` / `GVNet_Header`):**
  - `50 04 07 00 D4 19 00 00 50 00 00 00 ...`
  - Останні 16 байтів (`bytes[69..84]`): `SYSTEMTIME` (little-endian `WORD` поля: рік, місяць, день тижня, день, година, хвилина, секунда, мілісекунда — поточний час сервера).

### 3.3. Послідовність команд `VLSvr` у `rpb.worker.js` / `GvClientModule.wasm`
1. `gvconn_vlsvr_create(ip, port, useTLS, path)` — встановлення з'єднання і прийом `INIT_IDENTIFY`.
2. `gvconn_vlsvr_cmd_check_user(client, username, password, outServerName)` — перевірка логіна/пароля.
3. `gvconn_vlsvr_cmd_seek(client, camIdx + 1, startSec, startMsec, seekOffsetMs, endOffsetMs, ...)` — вибір 1-базної камери та часового інтервалу.
4. `gvconn_vlsvr_cmd_play(client, 0)` — запуск передачі кадрів; `gvconn_vlsvr_cmd_pause(client)` — пауза; `gvconn_vlsvr_cmd_frame_by_frame(client, nextFrame)` — покадровий перехід.
5. Вхідні пакети:
   - `gvconn_vlsvr_on_cmd_avi` — відеокадр (`codec`, `width`, `height`, `is_key`, `is_last_frame`, `sec`, `msec`, сирий буфер кадру);
   - `gvconn_vlsvr_on_cmd_wave` — аудіокадр (`FormatTag`, `Codec`, `Channels`, `BitsPerSample`, `SamplesPerSec`, сирий буфер).
