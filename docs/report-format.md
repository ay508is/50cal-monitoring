# Формат отчётов 50cal для ИИ (v2)

Как 50cal-monitoring упаковывает данные о сбое, чтобы человек мог нажать «Скопировать для ИИ»,
вставить отчёт в чат с любой моделью и сразу получить разбор причины и план действий.

Этот документ сводит черновик формата v0.1 и то, что реально пишет программа. Всё описанное
ниже уже пишет код; то, чего пока нет, собрано в разделе 10. Пометка **[ПРЕДПОЛОЖЕНИЕ]** стоит там, где
решение не проверено на реальных сбоях и может поменяться.

Файлы:

- [`report-format/incident.schema.json`](report-format/incident.schema.json): JSON Schema для `report.json` отчёта о сбое.
- [`report-format/examples/bsod-in-game/`](report-format/examples/bsod-in-game/): BSOD 0x116 в nvlddmkm.sys во время игры,
  перед ним предупреждения о температуре GPU, стресс-тест за 3 дня до сбоя.
- [`report-format/examples/app-crash/`](report-format/examples/app-crash/): игра вылетела с ошибкой в драйвере NVIDIA.

Примеры генерирует сам код (данные выдуманы), тест `ReportFormatTests` проверяет, что они совпадают с тем, что
программа пишет сейчас, и что `report.json` проходит схему. После изменения формата:
`FIFTYCAL_WRITE_EXAMPLES=1 dotnet test tests/FiftyCal.BlackBox.Tests --filter ReportFormatTests`.

---

## 1. Принципы

1. **Сначала вывод, потом данные.** Первые строки отвечают на «что случилось», «когда», «что, скорее всего,
   виновато». И ИИ, и человек читают сверху вниз.
2. **Гипотезы отдельно от фактов.** Факты записали Windows, дамп или датчики. Гипотезы предлагает локальный
   движок правил, с оценкой и ссылками на улики (`E1`, `E2`…), чтобы ИИ мог проверить вывод и не согласиться с ним.
3. **Только относящееся к делу.** Окно вокруг сбоя, отклонения от нормы, связанные события. Постоянные,
   нулевые и поядерные датчики выкидываются (их число пишется).
4. **Бюджет по размеру.** `report.md` должен влезать в одно сообщение чата: по умолчанию 24 000 байт
   (`BlackBox:MarkdownBudgetBytes`, около 6 000 токенов) **[ПРЕДПОЛОЖЕНИЕ]**. Что режется, см. раздел 7.
5. **Время относительно сбоя.** Все времена в таблицах `report.md` и поля `*t_s` в `report.json` это секунды
   от T0 (`T-41s`, `T+0s`, `T+95s`). Абсолютное время (ISO 8601 со смещением) только в шапке, в `incident.t0`,
   `generated_at` и в текстах фактов.
6. **Единицы явно.** В `report.json` числа без форматирования, единица в отдельном поле (`unit`) или в имени
   (`size_kb`, `ram_gb`, `duration_s`). Дробная часть всегда через точку, в любой локали Windows.
7. **Нет данных ≠ ноль.** Нет показания, значит поля нет (или `null` в рядах) и запись в Data gaps.
   Ноль означает реальный ноль.
8. **Приватность.** Имя компьютера не пишется, `C:\Users\Имя\...` заменяется на `C:\Users\<user>\...`
   во всех текстах, путях и данных событий. Процессы только по имени exe, без аргументов.
9. **Одни правила для всех отчётов.** Отчёты игровой сессии и стресс-теста пишутся по тем же правилам
   (раздел 9), а отчёт о сбое подтягивает из них то, что относится к сбою.

## 2. Где лежат отчёты

```
%ProgramData%\FiftyCal\blackbox\reports\            (служба; без прав админа: %LocalAppData%\FiftyCal\blackbox\reports)
  2026-12-13_23-01-59_bsod\                         локальное время T0 + incident.type
    report.json                                     источник истины
    report.md                                       генерируется из report.json
```

`report.md` строится из того же объекта, что и `report.json`, поэтому они не расходятся. Bullet Monitor
показывает список по `report.json` и копирует `report.md` в буфер кнопкой «Скопировать для ИИ».
Отправки в ИИ прямо из программы нет и не планируется: пользователь видит отчёт целиком и сам решает, куда его отдать.

Как отчёт переживает BSOD и выключение питания: чёрный ящик пишет журнал метрик на диск (сброс каждые 2 с,
последние 5–10 минут), отчёт собирается при следующем запуске, если прошлый сеанс не закрылся штатно.
Minidump и событие BugCheck Windows пишет уже после перезагрузки, поэтому чёрный ящик ещё 5 минут ждёт их и
переписывает отчёт, когда они появились.

## 3. Типы сбоев (`incident.type`)

| Значение | Что это | Как определяется |
|---|---|---|
| `bsod` | Синий экран | BugCheck 1001, Kernel-Power 41 с BugcheckCode, minidump |
| `unexpected_shutdown` | Выключение или перезагрузка без BSOD (питание, аппаратный сброс) | Kernel-Power 41 с кодом 0, журнал оборвался |
| `system_freeze` | Зависание, выключение кнопкой питания | Kernel-Power 41 с PowerButtonTimestamp |
| `hw_error` | Неисправимая аппаратная ошибка | WHEA-Logger Error/Critical |
| `gpu_tdr` | Сброс видеодрайвера, Windows восстановилась | Display 4101, ошибки nvlddmkm/amdkmdag, LiveKernelEvent |
| `app_crash` | Игра или программа вылетела | Application Error 1000, .NET Runtime 1025/1026 |
| `app_hang` | Программа зависла и закрыта | Application Hang 1002 |
| `monitor_stopped` | Остановился только монитор, система в порядке | сеанс не закрыт, Windows не перезагружалась, сбоев в журнале нет |
| `planned_shutdown` | Обычное выключение (например, Windows Update), не дождавшееся монитора | User32 1074, Kernel-General 13 |
| `user_marked` | Снимок по запросу пользователя | вызов `DumpAsync` вручную |
| `unknown` | Сеанс оборвался, причин в журнале нет | |

Отчёты 1.x хранили тип в PascalCase (`Bsod`, `PowerLossOrHardReset`…). Bullet Monitor понимает оба варианта.

## 4. Структура `report.md`

Разделы идут строго в этом порядке, заголовки фиксированные и на английском, чтобы ИИ и наши скрипты
находили их одинаково. Разделы с пометкой «если есть» пропускаются, когда данных нет.

```markdown
# 50cal incident report: <type> — <title>

<!-- 50cal-report incident v2.2 | id <report_id> | generated <ISO> -->

## Summary              что случилось, T0, триггер, перезагрузка, программа, игра, число предупреждений,
                        сбои того же типа за 30 дней, вердикт последнего стресс-теста
## Suspected causes     гипотезы по убыванию: confidence high|medium|low, score, category, Evidence: E1, E3; Check: ...
## Key metrics at failure  таблица датчиков за окно (2 мин до T0), отклонения первыми с ⚠; ### Key series: ряды ключевых датчиков
## Timeline             | T | Source | Event |: события Windows, предупреждения, старт игры, дампы, загрузка, T0
## Evidence             E1… факты (Windows, дамп, датчики, монитор), потом наблюдения движка правил
## Relevant events      события журналов, одинаковые сгруппированы, с числом повторов
## Crash dumps          разбор minidump: код остановки, параметры, драйвер по адресу, драйверы на стеке
## Game crash reports   (если есть) отчёт движка игры (Unreal): тип сбоя, ошибка, драйвер, батарея, дамп Aftermath, строки ошибок лога
## Alerts               (если есть) предупреждения, которые монитор показал до сбоя
## Game session         (если есть) игра, запущенная в момент сбоя: FPS, 1% low, статтеры, находки
## Last stress test     (если есть) последний стресс-тест за 30 дней: вердикт и находки
## System snapshot      ОС, CPU, GPU, RAM, версия монитора
## History              сколько таких же и вообще отчётов за 30 дней
## Data gaps            чего монитор не видел (нет PawnIO, нет прав, датчик не отвечал) и что вырезано из md
## For the AI           пояснения к данным + фиксированная инструкция модели (раздел 8)
```

Тексты внутри разделов на английском (так надёжнее для разных моделей), кроме того, что пришло от
других функций на русском: заголовки и тексты предупреждений. Ответ модели просим на языке пользователя.

## 5. Структура `report.json`

Полная схема: [`incident.schema.json`](report-format/incident.schema.json). Ключи в `snake_case`, перечисления
строчными буквами (кроме вердикта стресс-теста, который берётся из его отчёта как есть).

| Поле | Что внутри |
|---|---|
| `schema_version` | `"2.2"` |
| `report_kind` | `"incident"` |
| `report_id` | `ГГГГММДД-ччммсс_<type>` по UTC времени T0 |
| `generated_at` | когда написан отчёт |
| `tool` | `name`, `component` ("black box"), `version` |
| `incident` | `type`, `title`, `t0`, `trigger` (`previous_session_ended_unexpectedly` / `live_event` / `manual`), `reason`, `summary`, `system_rebooted`, `boot_t_s`, `process` |
| `suspected_causes[]` | `id`, `cause`, `category` (gpu, driver, memory, storage, cpu_or_platform, power, thermal, software, unknown), `confidence` (high ≥ 0.7, medium ≥ 0.4, low), `score` 0..1, `evidence_ids`, `checks` |
| `key_metrics[]` | `id`, `hardware`, `sensor`, `type`, `unit`, `min`, `avg`, `max`, `last`, `abnormal`, `flag`, `unreliable` |
| `timeline[]` | `t_s`, `source` (windows, alert, game, dump, monitor), `event` |
| `evidence[]` | `id` (E1…), `kind` (`fact` или `observation`), `source`, `summary` |
| `events[]` | `log`, `provider`, `event_id`, `level`, `kind`, `count`, `first_t_s`, `last_t_s`, `message` (нейтральный английский текст из данных события), `message_localized` (текст Windows, до 300 символов), `data` |
| `dumps[]` | `path`, `kind` (kernel_minidump, kernel_full_dump, live_kernel_report, app_crash_dump), `created_t_s`, `size_kb`, `analysis` (код и имя остановки, параметры строками `0x…`, `faulting_module`, `stack_drivers`, `limitations`) |
| `game_crashes[]` | с 2.1. Отчёты движка игры о собственном падении: `t_s`, `engine`, `game`, `executable`, `engine_version`, `crash_type` (GPUCrash, Crash, Assert…), `gpu_crash`, `error_message`, `seconds_since_start`, `on_battery`, `out_of_memory`, `thread_stuck`, `rhi`, `gpu`, `gpu_driver_version`, `gpu_driver_date`, `aftermath`, `call_stack[]`, `gpu_dumps[]` (*.nv-gpudmp), `log_lines[]` (строки ошибок из лога игры), `folder` |
| `alerts[]` | `t_s`, `rule`, `level`, `title`, `message`, `game` |
| `game_session` | `game`, `id`, `start_t_s`, `end_t_s`, `duration_s`, `end_reason`, `avg_fps`, `low1_fps`, `stutters`, `freeze_seconds`, `findings[]`, `report` |
| `last_stress_test` | `started_at`, `days_before`, `plan`, `verdict`, `verdict_title`, `stop_reason`, `findings[]`, `report` |
| `system` | `os`, `cpu`, `gpus[]`, `ram_gb` |
| `recent_changes[]` | с 2.2. Изменения системы за 30 дней до T0, новые сверху (история инвентаризации агента, проверка при старте и раз в 30 минут): `noticed_at`, `days_before`, `kind` (windows, gpu-driver, gpu, bios, power-plan, display, ram, cpu), `item`, `before`, `after`. Если драйвер видеокарты сменился за 7 дней до TDR/BSOD/падения игры/зависания, добавляется слабая гипотеза `recent-gpu-driver-change` |
| `history` | `same_type_last30_days`, `all_last30_days`, `previous_same_type` |
| `data_gaps[]` | `what`, `reason` |
| `metrics_window` | `from_t_s`, `samples`, `step_s`, `omitted_sensors`, `t_s[]` (общая ось), `series[]` (`id`, `label`, `unit`, `values[]`, выровнены по концу, `null` = нет показания) |
| `notes[]` | пояснения к данным для читателя |
| `for_ai` | `answer_language`, `instruction` |

`findings[]` в сессии и стресс-тесте: `level` (info, warning, critical), `code`, `text` (английский текст из их отчётов).

## 6. Откуда берутся разделы

| Раздел | Источник |
|---|---|
| События, дампы, гипотезы, метрики | чёрный ящик: журнал метрик, журналы Windows за окно (10 мин до T0, 15 мин после), minidump |
| BSOD | `KernelDumpReader` читает minidump без отладчика: код остановки, параметры, драйвер по адресу из параметров, драйверы на стеке; `DriverCatalog` подсказывает, чей это драйвер |
| Game crash reports | `C:\Users\*\AppData\Local\<проект>\Saved\Crashes\<папка>\CrashContext.runtime-xml` (Unreal Engine 4/5), лог игры из той же папки, дампы NVIDIA Aftermath `*.nv-gpudmp` (там же и в `Saved\Logs`). Состояние GPU в дампе зашифровано, расшифровать его может только разработчик игры (Nsight Graphics + отладочные данные шейдеров), но Unreal дописывает в конец дампа открытый XML с контекстом: тип сбоя, драйвер, работа от батареи. Служба проверяет эти папки раз в минуту: такие игры ловят своё падение сами, и Windows не пишет Application Error 1000, так что без этого отчёта не было бы вовсе |
| Alerts | `%ProgramData%\FiftyCal\logs\alerts-ГГГГ-ММ-ДД.jsonl` (пишет служба, папка = `Monitoring:LogDirectory`), окно 30 мин до T0 и 1 мин после |
| Game session | `%ProgramData%\FiftyCal\sessions\<игра>\<id>.json` и `_active\<id>.json` (контрольная точка идущей игры): сессия, которая шла в момент T0 |
| Last stress test | `C:\Users\*\AppData\Local\FiftyCal\stress\stress-*\report.json` (Bullet Monitor пишет их в профиль пользователя, служба работает от SYSTEM), за 30 дней |
| History | `report.json` в папке отчётов, понимает и 1.x, и v2 |

Чёрный ящик читает эти файлы как JSON, без ссылок на проекты Sessions и Stress. Если чего-то нет или файл
битый, раздел просто пропускается; отчёт о сбое из-за этого не теряется. Совместимость проверяет тест,
который пишет файлы настоящими `SessionStore` и `StressReportWriter`.

## 7. Что режется, если `report.md` не влезает в бюджет

По очереди, пока не влезет:

1. Key series (ряды остаются в `report.json`, `metrics_window`).
2. Строки Timeline раньше T-300s.
3. События уровня Information.
4. Нормальные датчики сверх 12 (отклонения остаются все).
5. Timeline до 40 строк, ближайших к T0.

Summary, Suspected causes, Evidence и отклонения в метриках не режутся никогда. Каждое сокращение
записывается в Data gaps. `report.json` не режется.

## 8. Блок «For the AI»

Пояснения (`notes`) и фиксированная инструкция:

> This report was generated by 50cal-monitoring, a background monitor on the user's PC. Evidence lists what Windows,
> crash dumps and sensors recorded. Suspected causes come from a simple local rule engine and may be wrong: verify them
> against the Evidence, Timeline and Key metrics, and say so if you disagree. Missing data (Data gaps) is unknown, not
> normal: do not rule out causes that depend on it. Answer with: (1) the most likely root cause and why, (2) concrete
> steps to fix it, ordered from safe and easy to risky, (3) what extra data would confirm it. Reply in Russian.

Язык ответа берётся из `BlackBox:AnswerLanguage` (по умолчанию Russian). **[ПРЕДПОЛОЖЕНИЕ]** Английская
инструкция надёжнее работает с разными моделями, а ответ всё равно приходит на нужном языке; стоит проверить на 2–3 моделях.

## 9. Другие отчёты по тем же правилам

| Отчёт | Файлы | Версия | Что общего |
|---|---|---|---|
| Сбой (этот документ) | `blackbox\reports\<время>_<type>\report.{json,md}` | `schema_version` `"2.2"`, `report_kind` `"incident"` | всё выше |
| Игровая сессия ([sessions.md](sessions.md)) | `sessions\<игра>\<id>.{json,md}` | `schema` `"fiftycal.game-session/1"` | json источник истины, md из него, английские заголовки, `null` вместо выдуманного нуля, время UTC |
| Стресс-тест ([stress-test.md](stress-test.md)) | `stress\stress-<время>\report.{json,md}` | `schema_version` `"1.0"` | json источник истины, md из него, английские заголовки, вердикт и находки сверху, блок «For the AI» |

Отчёты сессий и стресс-тестов отдельные: их можно скопировать в ИИ сами по себе. В отчёт о сбое попадает
только выжимка из них (`game_session`, `last_stress_test`) и путь к полному отчёту.

## 10. Чего пока нет

- `recent_changes` из черновика (новые драйверы, обновления Windows, BIOS за 14 дней). Нужно чтение журнала
  установки драйверов и обновлений, отдельная задача.
- `perf_drop` и `thermal_throttle` отдельными отчётами о сбое. Сейчас это предупреждения (Alerts) и находки
  игровой сессии; отдельный отчёт на каждое падение FPS засорил бы список.
- Папка `raw/` с полными метриками. Полный журнал и так лежит в `blackbox\journal` до следующего сбоя.
- Список запущенных оверлеев и инжекторов в System snapshot (сейчас их видно только по модулю в падении игры).

## 11. Версионирование

- `schema_version` = `MAJOR.MINOR`. MINOR: добавили необязательные поля, старые читатели работают.
  MAJOR: переименовали или удалили поле, поменяли смысл.
- Читатели (Bullet Monitor, будущие инструменты) принимают любую `2.x` и пропускают незнакомые поля.
- Схема строгая (`additionalProperties: false`) для нашего же кода: новое поле без правки схемы ломает тест,
  поэтому схема и код не расходятся.
- История: `1.0`/`1.1` (декабрь 2026, camelCase, факты и гипотезы списками строк) → `2.0` (этот формат).
  Bullet Monitor читает старые отчёты. `2.1`: добавлено `game_crashes[]` (отчёты движка игры, дампы NVIDIA Aftermath).
  `2.2`: добавлено `recent_changes[]` (что менялось в системе: сборка Windows, драйвер видеокарты, BIOS, план питания).
