<#
.SYNOPSIS
  Собирает установщик FiftyCal-Setup-<версия>.exe.

.DESCRIPTION
  1. Публикует службу (а также оверлей и главное окно Bullet Monitor, если проекты есть) как self-contained win-x64: .NET на машине пользователя не нужен.
  2. Скачивает официальный установщик драйвера PawnIO и проверяет его цифровую подпись.
  3. Компилирует installer/FiftyCal.iss через Inno Setup 6 (ISCC.exe).

  Запуск из корня репозитория или откуда угодно:
    powershell -ExecutionPolicy Bypass -File installer\build.ps1
  Нужны: .NET 8 SDK, Inno Setup 6.3+ (winget install JRSoftware.InnoSetup).
#>
param(
    [string]$Version,
    [string]$Configuration = "Release",
    # Папка результата внутри installer/ (проверка автообновления в CI собирает вторую версию рядом, не затирая первую).
    [string]$OutName = "out",
    [string]$PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe",
    [switch]$SkipPawnIoSignatureCheck
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $PSScriptRoot $OutName

if (-not $Version) {
    [xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
    $Version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
}
Write-Host "Версия: $Version"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

function Publish-App([string]$project, [string]$dest) {
    Write-Host "Публикация $project -> $dest"
    dotnet publish $project -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=none -p:Version=$Version -o $dest
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $project завершился с кодом $LASTEXITCODE" }
}

Publish-App (Join-Path $root "src/FiftyCal.Agent/FiftyCal.Agent.csproj") (Join-Path $out "Agent")

$overlay = Join-Path $root "src/FiftyCal.Overlay/FiftyCal.Overlay.csproj"
if (Test-Path $overlay) {
    Publish-App $overlay (Join-Path $out "Overlay")
} else {
    Write-Host "Проекта оверлея нет, установщик соберётся без него"
}

# Главное окно Bullet Monitor (Avalonia): Skia и HarfBuzz для Windows попадают в публикацию сами.
$dashboard = Join-Path $root "src/FiftyCal.Dashboard/FiftyCal.Dashboard.csproj"
if (Test-Path $dashboard) {
    Publish-App $dashboard (Join-Path $out "Dashboard")
} else {
    Write-Host "Проекта главного окна нет, установщик соберётся без него"
}

# PawnIO: автор разрешает распространять установщик без изменений. Берём последнюю версию и проверяем подпись.
$redist = Join-Path $out "redist"
New-Item -ItemType Directory -Path $redist | Out-Null
$pawn = Join-Path $redist "PawnIO_setup.exe"
Write-Host "Скачивание PawnIO: $PawnIoUrl"
Invoke-WebRequest -Uri $PawnIoUrl -OutFile $pawn -UseBasicParsing
if (-not $SkipPawnIoSignatureCheck) {
    $sig = Get-AuthenticodeSignature $pawn
    if ($sig.Status -ne "Valid") { throw "Подпись PawnIO_setup.exe недействительна: $($sig.Status) $($sig.StatusMessage)" }
    Write-Host "Подпись PawnIO: $($sig.SignerCertificate.Subject)"
}

# Inno Setup: ищем ISCC.exe в PATH и в стандартных местах установки.
$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw "Не найден Inno Setup 6. Установите: winget install JRSoftware.InnoSetup" }
Write-Host "ISCC: $iscc"

& $iscc "/DAppVersion=$Version" "/DOutDir=$OutName" (Join-Path $PSScriptRoot "FiftyCal.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC завершился с кодом $LASTEXITCODE" }

$setup = Join-Path $out "FiftyCal-Setup-$Version.exe"
Write-Host "Готово: $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) МБ)"
