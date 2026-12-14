# 50cal-monitoring

Лёгкий фоновый мониторинг для игровых ПК и ноутбуков. Служба опрашивает сенсоры (загрузка, температуры, частоты, питание, вентиляторы) и пишет их в логи, по которым потом можно понять точную причину сбоя. Формат логов рассчитан на то, чтобы их было удобно отдать ИИ на разбор.

Статус: каркас (v0.1). Есть опрос сенсоров и запись метрик в JSON Lines. Чёрный ящик, отчёт для ИИ и оверлей в работе.

## Структура

| Проект | Что делает |
|---|---|
| `src/FiftyCal.Core` | Общие модели (`MetricSample`, `SensorReading`), контракты (`ISensorSource`, `IMetricSink`), настройки, запись JSONL, фейковый источник. Без зависимостей от Windows. |
| `src/FiftyCal.Sensors` | Чтение железа через [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor). Только Windows. |
| `src/FiftyCal.Agent` | Фоновая служба: консоль для разработки или Windows Service. |
| `src/FiftyCal.Overlay` | Оверлей поверх игры (FPS, CPU/GPU, RAM/VRAM, батарея). Данные берёт у службы по named pipe. См. [docs/overlay.md](docs/overlay.md). |
| `src/FiftyCal.Dashboard` | Главное окно **Bullet Monitor**: датчики, графики, FPS, события и отчёты о сбоях. Данные от службы по тому же named pipe. См. [docs/dashboard.md](docs/dashboard.md). |
| `src/FiftyCal.Core/Alerts` | Предупреждения до сбоя: перегрев, троттлинг, нехватка RAM/VRAM, WHEA, TDR, ошибки диска. Уведомления из трея, строка в оверлее, плашка в окне, лог `alerts-*.jsonl`. См. [docs/alerts.md](docs/alerts.md). |
| `src/FiftyCal.Sessions` | Отчёт на каждый запуск игры: средний FPS, 1% / 0.1% low, статтеры, пики температур, троттлинг, сравнение с прошлыми запусками. См. [docs/sessions.md](docs/sessions.md). |
| `tests/FiftyCal.Core.Tests` | Тесты xUnit. |

## Требования

- Windows 10/11 x64, [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
- Права администратора: без них LibreHardwareMonitor не видит температуры CPU, напряжения и часть других сенсоров.

## Сборка и запуск

```powershell
dotnet build
dotnet test

# Запуск в консоли (из терминала, открытого от имени администратора)
dotnet run --project src/FiftyCal.Agent

# Без настоящего железа, на синтетических данных
dotnet run --project src/FiftyCal.Agent --launch-profile "FiftyCal.Agent (Fake sensors)"
```

В режиме разработки логи пишутся в `logs/` рядом с exe, в обычном режиме в `%ProgramData%\FiftyCal\logs`.

## Установка

Готовый установщик `FiftyCal-Setup-<версия>.exe` собирается в GitHub Actions на каждый пуш (вкладка Actions → Build → артефакт `FiftyCal-Setup`). Один exe делает всё сам:

- ставит драйвер [PawnIO](https://pawnio.eu), если его нет (без него не видно температуру и частоты CPU);
- копирует программу в `C:\Program Files\FiftyCal`. .NET ставить не нужно, рантайм уже внутри;
- создаёт `%ProgramData%\FiftyCal` для логов и отчётов: пишут туда только служба (SYSTEM) и администраторы, обычные пользователи читают;
- регистрирует и запускает службу `FiftyCal Monitor` (автозапуск, перезапуск при падении);
- если в сборке есть оверлей, добавляет его в автозагрузку и в меню «Пуск»;
- добавляет в меню «Пуск» главное окно «Bullet Monitor».

Удаление через «Приложения» в параметрах Windows: служба и оверлей удаляются, логи и отчёты только по вашему согласию. PawnIO остаётся, потому что им пользуются и другие программы.

Дальше программа обновляется сама из [релизов](https://github.com/ay508is/50cal-monitoring/releases): служба проверяет подпись, скачивает новую версию и тихо ставит её, когда не идёт игра (или по кнопке в Bullet Monitor → Настройки → Обновления). Подробно, и как выпустить версию: [docs/updates.md](docs/updates.md).

Тихая установка: `FiftyCal-Setup-<версия>.exe /VERYSILENT /SUPPRESSMSGBOXES`. Лог установки: `/LOG="C:\temp\fiftycal-setup.log"`.

Собрать установщик локально (нужны .NET 8 SDK и Inno Setup 6.3+, `winget install JRSoftware.InnoSetup`):

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
# Результат: installer\out\FiftyCal-Setup-<версия>.exe
```

### Вручную, без установщика

```powershell
dotnet publish src/FiftyCal.Agent -c Release -r win-x64 --self-contained true -o C:\FiftyCal
sc.exe create "FiftyCal Monitor" binPath= "C:\FiftyCal\FiftyCal.Agent.exe" start= auto
sc.exe start "FiftyCal Monitor"
```

Удаление: `sc.exe stop "FiftyCal Monitor"` и `sc.exe delete "FiftyCal Monitor"`.

## Настройки

`src/FiftyCal.Agent/appsettings.json`, секция `Monitoring`:

- `SampleIntervalMs`: интервал опроса, по умолчанию 1000 мс (минимум 250).
- `SensorSource`: `LibreHardwareMonitor` или `Fake`.
- `LogDirectory`, `MaxLogFileSizeMb`, `RetentionDays`: куда писать, когда начинать новый файл, сколько дней хранить.
- `Hardware`: какие группы железа опрашивать.
- `SensorTypes`: какие типы сенсоров писать (пустой список = все).

Любую настройку можно переопределить переменной окружения, например `Monitoring__SampleIntervalMs=500`.

## Формат метрик (черновик)

Файлы `metrics-YYYYMMDD-HHMMSS.jsonl`, одна строка на тик:

```json
{"timestamp":"2026-12-13T20:26:50.42+03:00","readings":[{"hardwareType":"Cpu","hardwareName":"AMD Ryzen 7 5800X","sensorType":"Temperature","sensorName":"Core (Tctl/Tdie)","identifier":"/amdcpu/0/temperature/2","value":63.5,"unit":"°C"}]}
```

Каждая строка сразу сбрасывается на диск, поэтому при BSOD или отключении питания теряется максимум последняя строка.
