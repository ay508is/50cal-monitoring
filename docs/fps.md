# FPS игры (FiftyCal.Fps)

Считает FPS, время кадра, 1% / 0.1% low и статтеры для запущенной игры. Данные идут в каждый снимок метрик
(долгий лог и чёрный ящик) и в оверлей.

## Откуда данные

[Intel PresentMon](https://github.com/GameTechDev/PresentMon) 2.6.1 (лицензия MIT) запускается дочерним процессом агента.
Он читает ETW-события, которые Windows и так генерирует при выводе кадров (DXGI, D3D9, DxgKrnl, Win32k).
Ничего не внедряется в игру, поэтому с античитами проблем нет. Работает с DirectX 9–12, Vulkan и OpenGL.

- Сборка агента сама скачивает `PresentMon-2.6.1-x64.exe` с официального релиза на GitHub в `.tools/` (не коммитится),
  проверяет SHA-256 и кладёт в `tools\PresentMon\PresentMon.exe` рядом с `FiftyCal.Agent.exe`.
  Отключить: `dotnet build -p:FetchPresentMon=false`.
- Нужны права администратора (или группа «Пользователи журналов производительности»). Служба работает от LocalSystem, там права есть.
  При запуске из консоли без админа PresentMon не стартует, а в отчёте о сбое будет строка о пробеле в данных.
- Своя ETW-сессия `FiftyCal_PresentMon`, так что ваш собственный PresentMon, CapFrameX или FrameView продолжают работать.
- Если PresentMon упал, агент перезапускает его через 5 с, 10 с, 20 с... (до 5 минут).

## Что считается

| Показатель | Окно | Как |
| --- | --- | --- |
| FPS | 1 с | кадров / суммарное время кадров (`MsBetweenPresents`, как в RTSS/Afterburner; с DLSS Frame Generation считаются и сгенерированные кадры) |
| Frame time, Frame time max | 1 с | среднее и максимум |
| 1% low / 0.1% low | 10 с | 1000 / 99-й (99.9-й) перцентиль времени кадра. 1% low нужно ≥ 20 кадров, 0.1% low ≥ 500 |
| Stutters | 1 с | кадры дольше 2× медианы **и** хотя бы на 8 мс дольше медианы (GUESS, настраивается) |

**Только игры.** FPS браузеров, IDE и чатов в логи, отчёты и оверлей не попадает. Процесс считается игрой, если:
1. он в `Fps:GameProcesses` (свой список плюс встроенные Genshin Impact, Honkai: Star Rail, ZZZ), или
2. его exe лежит в папке игровой библиотеки (`steamapps\common`, `Epic Games`, `GOG Galaxy\Games`, `XboxGames`, `Riot Games`, `HoYoPlay\games`... см. `GamePathHints`), или
3. рядом с exe лежат файлы игрового движка: Unity (`UnityPlayer.dll`, `GameAssembly.dll`, папка `<exe>_Data`), Unreal (`*-Shipping.exe`, `Binaries\Win64`), Godot (`.pck`), CryEngine, Steamworks (`steam_api64.dll`), или
4. он выводит кадры в полноэкранном / borderless режиме (`Hardware: ...` в PresentMode) и это не Electron/CEF-приложение (`resources\app.asar` или `libcef.dll` рядом с exe), или
5. он ровно выводит кадры `SteadyWindow` (10 с) подряд со средним FPS не ниже `SteadyMinFps` (15), кадры есть в 80% секунд. Так находятся игры в окне
   из любой папки и игры со старой моделью вывода: Genshin Impact даже в полноэкранном режиме выводит кадры как `Composed: Copy with GPU GDI`,
   и правило 4 его не видело. Обычные программы перерисовываются только при изменениях и сюда не попадают. Electron/CEF-приложения по правилу 5 не считаются.

Почему процесс признан или не признан игрой, агент пишет в свой лог одной строкой на процесс: `FPS: SilverPalace.exe (pid 1234) is a game: ...`
или `... ignored: windowed (Composed: Flip), not in a game folder ...`. Это первое, что смотреть, если игра не видна.

Никогда не игра: `ExcludeProcesses` (браузеры Chrome/Edge/Opera/Firefox/Brave/Yandex..., VS Code, Cursor, Claude, Discord, Slack, Telegram,
лаунчеры Steam/Epic/Battle.net, OBS, сам оверлей и т.п.). Этот список PresentMon получает как `--exclude`, так что их кадры даже не считаются.
Плееры и лаунчеры с анимированным фоном (HoYoPlay и т.п.) тоже в этом списке, иначе их поймало бы правило 5.
Кто однажды признан игрой, остаётся ею до выхода (свернули в окно, FPS не пропадает). `Fps:GamesOnly = false` возвращает FPS для всех приложений.

**Какая игра «текущая».** Из игр приоритет у полноэкранных, дальше по числу кадров.
Текущая игра меняется, только если другая явно активнее (в 1.5 раза), чтобы оверлей не прыгал.

**Игра перестала выводить кадры.** Если процесс жив, а кадры не приходят дольше 3 с, в метрики до 60 с пишется FPS 0 и растущее время кадра.
Исключение: окно игры свёрнуто или не в фокусе. Тогда ничего не пишется, это не сбой.
Окно видно только при запуске агента в сессии пользователя (консоль). Служба в session 0 окна не видит, и там FPS 0 тоже пишется.
Поэтому отчёт никогда не называет это зависанием сам по себе: флаг говорит «кадров не было», а вывод о зависании
делается только вместе с событием Application Hang. Оверлей в это время получает `null` (данные старше 3 с).

## Сенсоры в логе

`HardwareType = "Game"`, `HardwareName` = имя exe, id вида `/fps/cyberpunk2077.exe/fps`:

| SensorType | SensorName | id | Ед. |
| --- | --- | --- | --- |
| Fps | FPS / FPS 1% low / FPS 0.1% low | `fps`, `low1`, `low01` | FPS |
| FrameTime | Frame time / Frame time max / Frame time 99th percentile | `frametime`, `frametime-max`, `frametime-p99` | ms |
| Stutter | Stutters | `stutters` | count |

Пишутся две самые вероятные игры (`Fps:MaxReportedProcesses`).

## Чёрный ящик

`MetricsSummarizer` даёт ряды для `FPS`, `FPS 1% low`, `Frame time max` и флаги, которые становятся фактами отчёта:
- FPS 0 в конце окна при живом процессе: «кадров не было» (это не вывод о зависании, см. выше);
- FPS в конце окна меньше половины среднего (`Thresholds:FpsDropRatio`, только если среднее ≥ 20 FPS);
- ≥ 12 статтеров за окно (`Thresholds:StutterCount`).

## Для оверлея

`IFrameStatsSource.Current` (FiftyCal.Core) отдаёт `FrameStats` текущей игры: FPS, время кадра, 1% low, 0.1% low, статтеры, PresentMode.
Реализация: `FrameTracker`, зарегистрирован в агенте как синглтон.

## Настройки (`appsettings.json`, секция `Fps`)

`Enabled`, `GamesOnly`, `GameProcesses`, `GamePathHints`, `SteadyWindow`, `SteadyMinFps`, `PresentMonPath`, `StatsWindow`, `LowsWindow`, `StaleAfter`, `FreezeHold`, `StutterFactor`, `StutterMinExtraMs`,
`MaxReportedProcesses`, `ExcludeProcesses`, `TrackGpu` (время работы GPU на кадр для раскладки «упор в CPU или GPU» по каждому кадру, чуть больше нагрузки; включено с 0.5), `RestartDelay`.

## Не проверено на реальном железе

Код собран и покрыт тестами в облаке (Linux), PresentMon там не запускается. Проверить на Windows:
1. В выводе агента есть `FPS: PresentMon started` и `FPS: tracking <игра>.exe`.
2. FPS в логе совпадает с оверлеем игры / RTSS в пределах пары кадров.
3. Нагрузка PresentMon.exe в диспетчере задач < 1% CPU.
