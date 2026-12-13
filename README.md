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

## Установка как служба Windows

```powershell
dotnet publish src/FiftyCal.Agent -c Release -r win-x64 --self-contained false -o C:\FiftyCal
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
