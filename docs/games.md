# Игры и настройки графики

Страница **«Игры»** в Bullet Monitor (этапы 1 и 2 плана автонастройки графики).

![Страница «Игры»](img/bullet-monitor-games.png)

## Что делает

1. **Находит установленные игры** (`src/FiftyCal.Games/Library`):
   - Steam: `libraryfolders.vdf` + `appmanifest_*.acf` во всех библиотеках (служебные Steamworks/Proton пропускаются);
   - Epic Games: `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` (только категория `games`);
   - GOG: `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games` (DLC пропускаются);
   - Ubisoft Connect: `HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs`;
   - Xbox / Game Pass: `<диск>:\XboxGames\*\Content\MicrosoftGame.config`;
   - EA app, Battle.net, HoYoPlay, Riot, Rockstar: записи Windows «Установленные программы» по издателю.
   Одна папка = одна игра; главный exe и движок определяются по файлам (Unreal `*-Shipping.exe`, Unity `UnityPlayer.dll`, Godot, CryEngine, RE Engine, Source).
2. **Читает настройки графики самой игры** (только чтение, `src/FiftyCal.Games/Settings`):
   - Unreal Engine 4/5: `GameUserSettings.ini` (разрешение, режим окна, V-Sync, лимит FPS, `sg.*` пресеты) и `Engine.ini [SystemSettings]` (скрытые cvar);
   - Unity: PlayerPrefs в реестре (`HKCU\Software\<Company>\<Product>`, имя берётся из `<Game>_Data\app.info`).
3. **Меняет профиль драйвера NVIDIA** для exe игры через NVAPI DRS — тот же API, что у NVIDIA App и Profile Inspector.
   Список настроек (`DriverSettingCatalog`): лимит FPS, режим низкой задержки (включая скрытые 2–4 кадра), V-Sync (включая «Быструю»),
   режим питания (включая скрытый «Стабильная производительность»), фильтрация текстур, отрицательный LOD bias (скрыто),
   G-SYNC для игры, DLSS: модель/пресет (буквы скрыты в App), режим (DLAA…Ultra Performance), Multi Frame Generation.
   Id и значения взяты из публичного `NvApiDriverSettings.h` (MIT).
4. **Пишет настройки в отчёты**: в начале каждой игровой сессии служба записывает конфиг игры и профиль драйвера
   (раздел `Graphics settings at session start`), чёрный ящик добавляет их в отчёт о сбое (`game_session.graphics`),
   а если с прошлого запуска что-то поменялось, в выводах сессии появляется `graphics-settings-changed`
   («Тени: 3 (Epic) → 1 (Medium)»), чтобы сравнить FPS до и после.

## Безопасность

- Никаких инъекций в процесс игры и правок в папке установки: анти-читы это не задевает. Файлы настроек игры только читаются.
- Сохранять профили драйвера NVAPI разрешает только администратору, поэтому запись идёт через службу по каналу
  `\\.\pipe\FiftyCal.Tuning` (доступ: SYSTEM, администраторы, интерактивные пользователи). Служба принимает только настройки и значения из каталога.
- Каждое изменение пишется в журнал `%ProgramData%\FiftyCal\tuning\journal.json` со старым значением.
  Кнопка «Откатить» возвращает всё, что менял 50cal для этой игры (включая предустановленные значения NVIDIA),
  и удаляет профиль «50cal - …», если его создал 50cal.
- Пока игра запущена, драйвер не перечитывает профиль: изменения вступают в силу при следующем запуске.

## Что дальше (этапы 3–4)

Запись `GameUserSettings.ini`/`Engine.ini` для Unreal, советник по данным сессий (упор в GPU/CPU/VRAM/температуру) и
сравнение до/после, рецепты для игр на других движках, глобальные настройки AMD (ADLX).
