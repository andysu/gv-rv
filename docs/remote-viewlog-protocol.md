# Протокол Remote ViewLog (`VLSvr`, TCP порт 5552)

Робоча документація дослідження протоколу віддаленого перегляду архіву GeoVision (`RemoteViewlog`).

---

## 1. Архітектура встановленого клієнта (`C:\Program Files (x86)\Geovision\RemoteViewlog\`)

Аналіз бінарних модулів клієнта `ViewLog.exe` (8.9.x):
- **`IOCPLink.dll`** — транспортний рівень (IOCP клієнт/сервер: `StartIocpClient`, `StartIocpClientEx`, `StopIocpClient`, `WsAsyncSend`, `WsAsyncSendRaw`, події `OnILSRecvAll`, `OnILSRecvPart`, `OnILSSent`, `OnILSCommand`).
  - Підтверджений фреймінг пакетів: 5-байтний заголовок `[0x00, uint32_le payloadLength]`.
- **`GVLVLServer.dll`** — файлово-орієнтований клієнт `VLSvr` поверх `IOCPLink`:
  - пошук файлів: `GeoFileFindCmd_FindFile`, `GeoFileFindCmd_FindNext`, `GeoFileFindCmd_Close`, `GeoFileFindCmd_FileIsExist`;
  - операції з файлами/AVI: `GeoNetFile_Seek`, `GeoNetFile_SeekToBegin`, `GeoNetFile_SeekToEnd`, `GeoNetAvi_Open`, `GeoNetAvi_Open2`, `GeoNetAvi_ReadFrame`, `GeoNetAvi_ReadFrame2`, `GeoNetAvi_KeepReadFrame`, `GeoNetAvi_StopKeepRead`, `GeoNetAvi_GetTime`, `GeoNetAvi_SearchTime`, `GeoNetAvi_Close`.
- **`RemoteLogDll.dll`** — керування підключенням і сесією (містить також HTTP-ендпоінти `/API/Web/Login`, `/API/Login/ChannelInfo/Get`, `/API/Login/DeviceInfo/Get`, `/API/Login/Heartbeat`).

---

## 2. Поведінка TCP-порту 5552

- При прямому TCP-підключенні до `<host>:5552` сервер **не** надсилає банер першим (на відміну від WebSocket-тунелю `ws://<host>:80/rpb`, де `GeoHttpServer` одразу віддає 85-байтний `INIT_IDENTIFY` із `SYSTEMTIME`).
- Клієнт `ViewLog.exe` ініціює обмін першим пакетом після встановлення TCP-з'єднання.

---

## 3. Інструмент дослідження (`gv-rv.Probe`)

Для перехоплення й перевірки пакетів без зміни основного застосунку `gv-rv` створено окремий консольний проєкт [gv-rv.Probe](../gv-rv.Probe/Program.cs):

```powershell
# Перевірка TCP-з'єднання на порт 5552
dotnet run --project gv-rv.Probe\gv-rv.Probe.csproj -- tcp 192.168.216.12 5552

# Перевірка WebSocket-тунелю /rpb на порту 80
dotnet run --project gv-rv.Probe\gv-rv.Probe.csproj -- ws 192.168.216.12 80 /rpb

# Локальний hex-проксі 127.0.0.1:5552 -> 192.168.216.12:5552 (для запису пакетів ViewLog.exe)
dotnet run --project gv-rv.Probe\gv-rv.Probe.csproj -- proxy 5552 192.168.216.12 5552
```

> Наступний крок: направити `Remote ViewLog` на `127.0.0.1:5552` через `gv-rv.Probe proxy` і зафіксувати hex-фікстури handshake, авторизації, списку камер/дат і читання AVI-фрагментів.
