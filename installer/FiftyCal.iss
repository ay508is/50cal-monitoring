; Установщик 50cal monitoring (Inno Setup 6).
; Собирается скриптом installer/build.ps1, который заранее кладёт файлы в installer/out/:
;   out/Agent/      self-contained публикация FiftyCal.Agent (служба)
;   out/Overlay/    self-contained публикация FiftyCal.Overlay (если проект есть)
;   out/Dashboard/  self-contained публикация FiftyCal.Dashboard, главное окно Bullet Monitor (если проект есть)
;   out/redist/PawnIO_setup.exe   официальный установщик драйвера PawnIO (без изменений)
;
; Что делает установка:
;   1. Ставит драйвер PawnIO, если его нет (нужен LibreHardwareMonitor для температуры и частот CPU).
;   2. Копирует программу в Program Files\FiftyCal (папка доступна обычным пользователям только на чтение).
;   3. Создаёт папку %ProgramData%\FiftyCal с правами: SYSTEM и Администраторы пишут, Пользователи читают.
;   4. Регистрирует и запускает службу "FiftyCal Monitor" (автозапуск, перезапуск при падении).
;   5. Если есть оверлей: автозапуск при входе в Windows и ярлык в меню «Пуск».
;   6. Если есть главное окно: ярлык «Bullet Monitor» в меню «Пуск» (и на рабочем столе по желанию).
; Автообновление: служба сама скачивает новый FiftyCal-Setup из релиза GitHub, проверяет подпись и запускает его с
;   /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /SP- /UPDATE=1. Выбранные при первой установке задачи
;   (автозапуск оверлея, значок) Inno Setup запоминает сам. Закрытые оверлей и Bullet Monitor открывает снова новая служба.
; Удаление останавливает и удаляет службу, оверлей и автозапуск. Логи и отчёты удаляются только по согласию.
; PawnIO при удалении не трогаем: им пользуются и другие программы (FanControl, LibreHardwareMonitor и т.п.).

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef OutDir
  #define OutDir "out"
#endif

#define AppName "50cal monitoring"
#define ServiceName "FiftyCal Monitor"
#define AgentExe "FiftyCal.Agent.exe"
#define OverlayExe "FiftyCal.Overlay.exe"
#define DashboardExe "FiftyCal.Dashboard.exe"
#define DashboardName "Bullet Monitor"

#if FileExists(AddBackslash(SourcePath) + OutDir + "\Overlay\" + OverlayExe)
  #define HasOverlay
#endif
#if FileExists(AddBackslash(SourcePath) + OutDir + "\Dashboard\" + DashboardExe)
  #define HasDashboard
#endif

[Setup]
; AppId не менять: по нему Windows узнаёт, что это обновление той же программы.
AppId={{6B0F3C1E-50CA-4E1D-9F6B-2D7A1C0FA150}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=50cal
AppPublisherURL=https://github.com/ay508is/50cal-monitoring
VersionInfoVersion={#AppVersion}
; Служба работает от SYSTEM, поэтому exe должен лежать там, куда обычный пользователь не может писать.
; Выбор папки отключён специально: в произвольной папке (например D:\Games) пользователь мог бы подменить exe.
DefaultDirName={commonpf64}\FiftyCal
DisableDirPage=yes
DefaultGroupName=50cal monitoring
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutDir}
OutputBaseFilename=FiftyCal-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName}
#ifdef HasDashboard
UninstallDisplayIcon={app}\Dashboard\{#DashboardExe}
#else
UninstallDisplayIcon={app}\Agent\{#AgentExe}
#endif
SetupLogging=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "pawnio"; Description: "Установить драйвер PawnIO (нужен для температуры и частот CPU)"; Check: not IsPawnIoInstalled
#ifdef HasOverlay
Name: "overlayautostart"; Description: "Запускать оверлей при входе в Windows"
#endif
#ifdef HasDashboard
Name: "desktopicon"; Description: "Значок «{#DashboardName}» на рабочем столе"; Flags: unchecked
#endif

[Files]
Source: "{#OutDir}\Agent\*"; DestDir: "{app}\Agent"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef HasOverlay
Source: "{#OutDir}\Overlay\*"; DestDir: "{app}\Overlay"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
#ifdef HasDashboard
Source: "{#OutDir}\Dashboard\*"; DestDir: "{app}\Dashboard"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
Source: "{#OutDir}\redist\PawnIO_setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Tasks: pawnio

[Icons]
#ifdef HasDashboard
Name: "{group}\{#DashboardName}"; Filename: "{app}\Dashboard\{#DashboardExe}"; WorkingDir: "{app}\Dashboard"; Comment: "Датчики, графики, FPS и отчёты о сбоях"
Name: "{autodesktop}\{#DashboardName}"; Filename: "{app}\Dashboard\{#DashboardExe}"; WorkingDir: "{app}\Dashboard"; Tasks: desktopicon
#endif
Name: "{group}\Папка с логами и отчётами о сбоях"; Filename: "{commonappdata}\FiftyCal"
#ifdef HasOverlay
Name: "{group}\Оверлей 50cal"; Filename: "{app}\Overlay\{#OverlayExe}"; WorkingDir: "{app}\Overlay"
#endif
Name: "{group}\Удалить 50cal monitoring"; Filename: "{uninstallexe}"

[Registry]
#ifdef HasOverlay
; Автозапуск оверлея для всех пользователей, с обычными правами.
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "FiftyCal Overlay"; ValueData: """{app}\Overlay\{#OverlayExe}"""; Flags: uninsdeletevalue; Tasks: overlayautostart
#endif
; Источник журнала событий Windows, который служба создаёт сама при первом запуске. Здесь только удаляем его при деинсталляции.
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\FiftyCal.Agent"; Flags: uninsdeletekey dontcreatekey
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\{#ServiceName}"; Flags: uninsdeletekey dontcreatekey

[Run]
#ifdef HasDashboard
Filename: "{app}\Dashboard\{#DashboardExe}"; WorkingDir: "{app}\Dashboard"; Description: "Открыть {#DashboardName}"; Flags: postinstall nowait skipifsilent runasoriginaluser
#endif
#ifdef HasOverlay
Filename: "{app}\Overlay\{#OverlayExe}"; WorkingDir: "{app}\Overlay"; Description: "Запустить оверлей"; Flags: postinstall nowait skipifsilent runasoriginaluser
#endif

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /T /IM {#OverlayExe}"; Flags: runhidden; RunOnceId: "KillOverlay"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /T /IM {#DashboardExe}"; Flags: runhidden; RunOnceId: "KillDashboard"
Filename: "{sys}\net.exe"; Parameters: "stop ""{#ServiceName}"""; Flags: runhidden; RunOnceId: "StopService"
Filename: "{sys}\sc.exe"; Parameters: "delete ""{#ServiceName}"""; Flags: runhidden; RunOnceId: "DeleteService"

[Code]
const
  ServiceName = '{#ServiceName}';
  // Well-known SID: не зависят от языка Windows (на русской системе группа называется «Пользователи»).
  SidSystem = '*S-1-5-18';
  SidAdmins = '*S-1-5-32-544';
  SidUsers = '*S-1-5-32-545';

var
  // Служба была остановлена этой установкой: если установка сорвётся, её нужно запустить обратно.
  ServiceStoppedBySetup: Boolean;

function IsPawnIoInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\PawnIO')
    or RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO')
    or RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO');
end;

function ServiceExists: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\' + ServiceName);
end;

{ Запуск программы со скрытым окном. Возвращает код выхода (или -1, если не удалось запустить) и пишет всё в лог установки. }
function RunHidden(const FileName, Params: String): Integer;
var
  Code: Integer;
begin
  Log('> ' + FileName + ' ' + Params);
  if Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := Code
  else
  begin
    Log('  не удалось запустить: ' + SysErrorMessage(Code));
    Result := -1;
  end;
  Log('  код выхода: ' + IntToStr(Result));
end;

function Sc(const Params: String): Integer;
begin
  Result := RunHidden(ExpandConstant('{sys}\sc.exe'), Params);
end;

function Icacls(const Params: String): Integer;
begin
  Result := RunHidden(ExpandConstant('{sys}\icacls.exe'), Params);
end;

procedure StopServiceAndOverlay;
begin
  RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM {#OverlayExe}');
  RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM {#DashboardExe}');
  if ServiceExists then
  begin
    // net stop ждёт, пока служба действительно остановится (sc stop возвращается сразу).
    RunHidden(ExpandConstant('{sys}\net.exe'), 'stop "' + ServiceName + '"');
    ServiceStoppedBySetup := True;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // При обновлении: файлы службы заняты, пока она работает.
  StopServiceAndOverlay;
end;

{ Если %ProgramData%\FiftyCal заранее подменили ссылкой (junction/symlink) на чужую папку, служба SYSTEM
  писала бы туда. Такую ссылку убираем в сторону и создаём настоящую папку. }
procedure EnsureRealDataDir(const Dir: String);
var
  FindRec: TFindRec;
  IsLink: Boolean;
begin
  IsLink := False;
  if FindFirst(Dir, FindRec) then
  begin
    IsLink := (FindRec.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0;
    FindClose(FindRec);
  end;
  if IsLink then
  begin
    Log('Папка данных является ссылкой, убираю её: ' + Dir);
    if not RemoveDir(Dir) then
      RenameFile(Dir, Dir + '.link-' + GetDateTimeString('yyyymmddhhnnss', #0, #0));
  end;
  ForceDirectories(Dir);
end;

{ Права на %ProgramData%\FiftyCal: служба (SYSTEM) пишет туда логи и отчёты, обычные пользователи только читают.
  По умолчанию ProgramData даёт Пользователям право создавать файлы, а это позволило бы подложить службе
  чужие файлы, поэтому наследование отключаем, а владельцем делаем Администраторов. }
procedure SecureDataDir;
var
  Dir: String;
begin
  Dir := ExpandConstant('{commonappdata}\FiftyCal');
  EnsureRealDataDir(Dir);
  Icacls('"' + Dir + '" /setowner ' + SidAdmins + ' /T /C /Q');
  Icacls('"' + Dir + '" /inheritance:r /grant:r '
    + SidSystem + ':(OI)(CI)F '
    + SidAdmins + ':(OI)(CI)F '
    + SidUsers + ':(OI)(CI)RX /Q');
  // Вложенные файлы и папки (например, от прежнего ручного запуска) переводим на унаследованные права.
  Icacls('"' + Dir + '\*" /reset /T /C /Q');
end;

{ Папка программы в Program Files и так защищена, но на всякий случай убираем любые лишние права,
  если её создали заранее. }
procedure SecureAppDir;
var
  Dir: String;
begin
  Dir := ExpandConstant('{app}');
  Icacls('"' + Dir + '" /setowner ' + SidAdmins + ' /T /C /Q');
  Icacls('"' + Dir + '" /reset /T /C /Q');
end;

procedure InstallPawnIo;
var
  Code: Integer;
begin
  if IsPawnIoInstalled then
  begin
    Log('PawnIO уже установлен');
    Exit;
  end;
  WizardForm.StatusLabel.Caption := 'Установка драйвера PawnIO...';
  Code := RunHidden(ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install -silent');
  if (Code <> 0) and not IsPawnIoInstalled then
    SuppressibleMsgBox('Драйвер PawnIO установить не удалось (код ' + IntToStr(Code) + ').' + #13#10#13#10
      + 'Мониторинг будет работать, но без температуры и частот CPU. Драйвер можно поставить вручную с https://pawnio.eu и перезапустить службу «' + ServiceName + '».',
      mbError, MB_OK, IDOK);
end;

procedure InstallService;
var
  BinPath: String;
begin
  WizardForm.StatusLabel.Caption := 'Регистрация службы мониторинга...';
  BinPath := ExpandConstant('{app}\Agent\{#AgentExe}');
  // В sc.exe после "ключ=" обязателен пробел. Путь в кавычках: в нём есть пробел (Program Files).
  if ServiceExists then
    Sc('config "' + ServiceName + '" binPath= "\"' + BinPath + '\"" start= auto obj= LocalSystem DisplayName= "50cal Monitor"')
  else
    Sc('create "' + ServiceName + '" binPath= "\"' + BinPath + '\"" start= auto obj= LocalSystem DisplayName= "50cal Monitor"');
  Sc('description "' + ServiceName + '" "50cal: фоновый мониторинг железа и чёрный ящик для разбора сбоев. Логи: %ProgramData%\FiftyCal"');
  // Если служба упала, перезапускаем: через 5 с, 5 с, потом раз в минуту. Счётчик сбрасывается раз в сутки.
  Sc('failure "' + ServiceName + '" reset= 86400 actions= restart/5000/restart/5000/restart/60000');
  Sc('failureflag "' + ServiceName + '" 1');

  WizardForm.StatusLabel.Caption := 'Запуск службы мониторинга...';
  // Код 1056 означает «уже запущена». Остальные ошибки видны в логе установки и в журнале событий Windows.
  Sc('start "' + ServiceName + '"');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // Порядок важен: драйвер должен быть на месте до старта службы, иначе LibreHardwareMonitor его не увидит.
    if WizardIsTaskSelected('pawnio') then
      InstallPawnIo;
    SecureAppDir;
    SecureDataDir;
    InstallService;
  end;
end;

{ Конец установки. При успехе служба уже запущена в InstallService (повторный sc start просто вернёт 1056).
  Если установка сорвалась или её отменили после остановки службы (например, автообновление, запущенное службой),
  запускаем прежнюю службу обратно, чтобы мониторинг не остался выключенным. }
procedure DeinitializeSetup;
begin
  if ServiceStoppedBySetup and ServiceExists then
    Sc('start "' + ServiceName + '"');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Dir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    Dir := ExpandConstant('{commonappdata}\FiftyCal');
    if DirExists(Dir) and not UninstallSilent then
      if MsgBox('Удалить также логи и отчёты о сбоях?' + #13#10 + Dir, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(Dir, True, True, True);
  end;
end;
