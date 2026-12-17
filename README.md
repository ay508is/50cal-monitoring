# 50cal monitoring 0.3.1

🇬🇧 **English** · 🇷🇺 [Русский](#-русский)

Lightweight background monitoring for gaming PCs and laptops. A Windows service watches the hardware, keeps a "black box" of the last minutes before a crash and writes reports that an AI assistant can read to tell you the exact cause. Includes an in-game overlay and the **Bullet Monitor** window.

## What's new in 0.3.1

- **CPU clock on any processor.** Intel 12th–14th gen and Core Ultra (P-cores / E-cores) now report clock speed. There is also a Windows fallback that works on every CPU, even without the PawnIO driver.
- **Honest FPS.** Live wallpapers (Wallpaper Engine, Lively), Lossless Scaling and Steam, NVIDIA, Medal and Overwolf overlays are no longer counted as games, so there are no more false "frozen, FPS 0" entries. With frame generation the overlay shows two numbers, the game's own FPS and the FPS on screen: `FPS 72  FG 287`.
- **More accurate CPU temperature.** Intel uses CPU Package, the same value as HWiNFO and Afterburner. AMD prefers Tdie over the offset Tctl. Bad readings are dropped.
- **Game engine crashes.** Unreal Engine crash reports (`Saved\Crashes`) and NVIDIA Aftermath GPU dumps (`*.nv-gpudmp`) now produce a crash report, with the error text, the driver version and steps to fix it. These crashes leave no trace in the Windows logs, so before 0.3.1 they were missed.
- **Battery vs. charger.** "Running on battery" is only reported when Windows confirms it.
- **Game sessions.** CPU overheat time is counted even when the clock speed is unknown. The report also points out overheating at a light load, which usually means cooling or boost settings.
- **Tray.** Left-click the tray icon to open Bullet Monitor.
- **English and Ukrainian interface.** Go to Settings → Window → Language. By default the program follows the Windows language. Reports for AI and logs stay in English.

## Everything the program does

| | |
|---|---|
| **Black box** | Keeps the last minutes of sensor data on disk. After a BSOD, a power loss, a game crash or a GPU driver reset (TDR), it writes `report.md` and `report.json`: facts first, then hypotheses, then a ready-made "For the AI" block. |
| **BSOD analysis** | Reads minidumps and names the stop code and the faulting driver. |
| **Early warnings** | CPU/GPU overheating, throttling, RAM/VRAM running out, WHEA hardware errors, disk problems. Shown as a Windows notification, a line over the game and a banner in Bullet Monitor. |
| **Game sessions** | One report per game run: average FPS, 1% / 0.1% low, stutters, freezes, temperatures, throttling, and a comparison with previous runs. |
| **Games** | Finds installed games (Steam, Epic, GOG, Ubisoft, EA, Battle.net, HoYoPlay, Xbox), shows their graphics settings (Unreal, Unity) and changes the NVIDIA driver profile of a game, including settings hidden in NVIDIA App. Every change can be rolled back. See [docs/games.md](docs/games.md). |
| **Stress test** | CPU, RAM and GPU stability check with every result verified, auto-stop on overheating, and a verdict for AI. |
| **Overlay** | FPS, frame time and CPU/GPU/RAM load and temperatures over the game. Ctrl+Shift+O shows or hides it. |
| **Auto-update** | Installs new releases silently when no game is running. Each release is signed and checked before install. |

## Install

1. Download **`FiftyCal-Setup-0.3.1.exe`** below and run it. Administrator rights are needed because it installs a Windows service.
2. Windows SmartScreen may warn that the app is unrecognized, because the installer is not code-signed yet. Click **More info → Run anyway**.
3. The installer does everything in one go:
   - installs the [PawnIO](https://pawnio.eu) driver if it's missing (needed for CPU temperature and clocks);
   - copies the program to `C:\Program Files\FiftyCal` (.NET is included, nothing else to install);
   - starts the **FiftyCal Monitor** service (starts with Windows, restarts itself if it crashes);
   - adds the overlay to startup and **Bullet Monitor** to the Start menu.
4. If you already have 0.3.0, you don't need to download anything. See *Updating* below.

## First run

- Open **Bullet Monitor** from the Start menu. The status in the lower-left corner should say *Service: online*.
- Start a game. The overlay appears in the corner. **Ctrl+Shift+O** shows or hides it. Layout, metrics and colours are in Bullet Monitor → Settings.
- If CPU temperature is empty, PawnIO isn't installed. Install it from [pawnio.eu](https://pawnio.eu) and restart the *FiftyCal Monitor* service.
- Logs and reports are in `%ProgramData%\FiftyCal`. Bullet Monitor → Settings has a button that opens this folder.

## When something crashes

1. After a BSOD, a game crash or a driver reset, open Bullet Monitor → **Crashes**. A new report appears there within a few minutes after reboot.
2. Click **Copy for AI** and paste it into a chat with Claude, ChatGPT or another assistant. The report already ends with instructions for the AI.
3. Game session and stress test reports have the same button.

## Updating

- **From 0.3.0 and later:** updates install themselves. The service checks GitHub every 6 hours and installs a new version when no game has been running for 10 minutes. The service, overlay and Bullet Monitor restart on their own. To update right away, go to Bullet Monitor → Settings → **Updates → Check → Install**.
- **From 0.2.0 or older:** those builds can't verify signed updates. Install 0.3.1 once by hand over the old version. Your settings and logs are kept.
- You can turn off automatic installation with the toggle in the same Updates card.

## Uninstall

Go to Windows Settings → Apps → **50cal monitoring** → Uninstall. The service and overlay are removed. Logs and reports are deleted only if you agree. PawnIO stays, because other programs (FanControl, LibreHardwareMonitor) use it too.

## Requirements

Windows 10 1809+ or Windows 11, 64-bit.

---

# 🇷🇺 Русский

Лёгкий фоновый мониторинг для игровых ПК и ноутбуков. Служба Windows следит за железом и хранит «чёрный ящик» с последними минутами перед сбоем. По этим данным она пишет отчёты, из которых ИИ-ассистент сразу видит точную причину. В комплекте оверлей в игре и окно **Bullet Monitor**.

## Что нового в 0.3.1

- **Частота CPU на любых процессорах.** Теперь она видна и на Intel 12–14 поколений и Core Ultra (P- и E-ядра). Есть и запасной источник от Windows: он работает на любом CPU, даже без драйвера PawnIO.
- **Честный FPS.** Живые обои (Wallpaper Engine, Lively), Lossless Scaling и оверлеи Steam, NVIDIA, Medal и Overwolf больше не считаются играми, поэтому ложных записей «завис, FPS 0» больше нет. С генерацией кадров оверлей показывает два числа, родной FPS игры и FPS на экране: `FPS 72  FG 287`.
- **Точнее температура CPU.** На Intel берётся CPU Package, то же значение, что в HWiNFO и Afterburner. На AMD берётся Tdie вместо завышенного Tctl. Сбойные показания отбрасываются.
- **Краши движка игры.** Отчёты Unreal Engine (`Saved\Crashes`) и GPU-дампы NVIDIA Aftermath (`*.nv-gpudmp`) теперь превращаются в отчёт о сбое: с текстом ошибки, версией драйвера и шагами по исправлению. Такие краши не оставляют следов в журналах Windows, поэтому раньше программа их пропускала.
- **Батарея или зарядка.** «Работа от батареи» пишется только тогда, когда это подтверждает Windows.
- **Игровые сессии.** Время перегрева CPU считается, даже когда частота неизвестна. Отчёт также отмечает перегрев при малой нагрузке: обычно это охлаждение или настройки буста.
- **Трей.** Клик левой кнопкой по значку открывает Bullet Monitor.
- **Английский и украинский интерфейс.** Язык меняется в Настройках → Окно → Язык. По умолчанию программа берёт язык Windows. Отчёты для ИИ и логи остаются на английском.

## Что умеет программа

| | |
|---|---|
| **Чёрный ящик** | Хранит последние минуты показаний датчиков на диске. После BSOD, отключения питания, краша игры или сброса видеодрайвера (TDR) пишет `report.md` и `report.json`: сначала факты, потом гипотезы, в конце готовый блок «For the AI». |
| **Разбор BSOD** | Читает minidump и называет stop-код и виновный драйвер. |
| **Предупреждения до сбоя** | Перегрев CPU/GPU, троттлинг, нехватка RAM/VRAM, аппаратные ошибки WHEA, проблемы с диском. Приходят уведомлением Windows, строкой поверх игры и плашкой в Bullet Monitor. |
| **Игровые сессии** | Отчёт на каждый запуск игры: средний FPS, 1% / 0.1% low, статтеры, зависания, температуры, троттлинг и сравнение с прошлыми запусками. |
| **Игры** | Находит установленные игры (Steam, Epic, GOG, Ubisoft, EA, Battle.net, HoYoPlay, Xbox), показывает их настройки графики (Unreal, Unity) и меняет профиль драйвера NVIDIA для игры, включая скрытые в NVIDIA App параметры. Любое изменение можно откатить. Подробнее: [docs/games.md](docs/games.md). |
| **Стресс-тест** | Проверка стабильности CPU, RAM и GPU с проверкой каждого результата, авто-стопом при перегреве и заключением для ИИ. |
| **Оверлей** | FPS, время кадра, загрузка и температуры CPU/GPU/RAM поверх игры. Ctrl+Shift+O показывает или скрывает его. |
| **Автообновление** | Тихо ставит новые релизы, когда не идёт игра. Каждый релиз подписан и проверяется перед установкой. |

## Установка

1. Скачайте **`FiftyCal-Setup-0.3.1.exe`** ниже и запустите. Нужны права администратора, потому что ставится служба Windows.
2. SmartScreen может предупредить о неизвестном приложении, потому что установщик пока без цифровой подписи. Нажмите **Подробнее → Выполнить в любом случае**.
3. Установщик всё делает сам:
   - ставит драйвер [PawnIO](https://pawnio.eu), если его нет (без него не видно температуру и частоты CPU);
   - копирует программу в `C:\Program Files\FiftyCal` (.NET уже внутри, больше ничего ставить не нужно);
   - запускает службу **FiftyCal Monitor** (стартует вместе с Windows и перезапускается при падении);
   - добавляет оверлей в автозагрузку, а **Bullet Monitor** в меню «Пуск».
4. Если у вас уже стоит 0.3.0, ничего скачивать не нужно. Смотрите раздел «Обновление» ниже.

## Первый запуск

- Откройте **Bullet Monitor** из меню «Пуск». Внизу слева должно быть *Служба: онлайн*.
- Запустите игру. В углу появится оверлей. **Ctrl+Shift+O** показывает или скрывает его. Вид, метрики и цвета настраиваются в Bullet Monitor → Настройки.
- Если температура CPU пустая, не установлен PawnIO. Поставьте его с [pawnio.eu](https://pawnio.eu) и перезапустите службу *FiftyCal Monitor*.
- Логи и отчёты лежат в `%ProgramData%\FiftyCal`. В Bullet Monitor → Настройки есть кнопка, которая открывает эту папку.

## Если что-то упало

1. После BSOD, краша игры или сброса драйвера откройте Bullet Monitor → **Сбои**. Через несколько минут после перезагрузки там появится новый отчёт.
2. Нажмите **Скопировать для ИИ** и вставьте отчёт в чат с Claude, ChatGPT или другим ассистентом. В конце отчёта уже есть инструкция для ИИ.
3. Такая же кнопка есть у отчётов игровых сессий и стресс-теста.

## Обновление

- **С 0.3.0 и новее** обновления ставятся сами. Служба раз в 6 часов проверяет GitHub и ставит новую версию, когда игры не было 10 минут. Служба, оверлей и Bullet Monitor перезапускаются сами. Чтобы обновиться сразу, откройте Bullet Monitor → Настройки → **Обновления → Проверить → Установить**.
- **С 0.2.0 и старше** сборки не умеют проверять подписанные обновления. Поставьте 0.3.1 один раз вручную поверх старой версии. Настройки и логи сохранятся.
- Автоустановку можно выключить переключателем в той же карточке «Обновления».

## Удаление

Параметры Windows → Приложения → **50cal monitoring** → Удалить. Служба и оверлей удаляются. Логи и отчёты удаляются только с вашего согласия. PawnIO остаётся, потому что им пользуются и другие программы (FanControl, LibreHardwareMonitor).

## Требования

Windows 10 1809+ или Windows 11, 64-бит.

---

**Full Changelog**: https://github.com/ay508is/50cal-monitoring/compare/v0.3.0...v0.3.1
