<#
.SYNOPSIS
  Проверка автообновления на чистой Windows (CI): ставит текущую сборку, подсовывает службе локальный «релиз» 9.9.9,
  подписанный временным ключом, и ждёт, что служба сама скачает, проверит, тихо установит его и перезапустится.

.DESCRIPTION
  Запуск из корня репозитория после installer/build.ps1 (нужен готовый installer/out/FiftyCal-Setup-*.exe), с правами администратора.
  Собирает вторую версию в installer/out-update. Временный ключ живёт только в этом процессе.
#>
param(
    [string]$NewVersion = "9.9.9",
    [int]$TimeoutSec = 420
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$service = "FiftyCal Monitor"
$app = Join-Path $env:ProgramFiles "FiftyCal"
$agentExe = Join-Path $app "Agent\FiftyCal.Agent.exe"
$updates = Join-Path $env:ProgramData "FiftyCal\updates"
$feed = Join-Path $env:RUNNER_TEMP "fiftycal-feed"
if (-not $env:RUNNER_TEMP) { $feed = Join-Path $env:TEMP "fiftycal-feed" }

function Show-Diagnostics {
    Write-Host "--- status.json"; Get-Content (Join-Path $updates "status.json") -ErrorAction SilentlyContinue
    Get-ChildItem $updates -ErrorAction SilentlyContinue | Format-Table Name, Length, LastWriteTime -AutoSize
    Get-ChildItem $updates -Filter "install-*.log" -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName -Tail 60 }
    Get-WinEvent -LogName Application -MaxEvents 30 -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -like "*FiftyCal*" -or $_.ProviderName -like "*.NET*" } |
        Format-List TimeCreated, ProviderName, Message
}

function Send-Command([string]$cmd) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new(".", "FiftyCal.Update", [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(5000)
        $bytes = [Text.Encoding]::UTF8.GetBytes("$cmd`n")
        $pipe.Write($bytes, 0, $bytes.Length); $pipe.Flush()
        return [IO.StreamReader]::new($pipe, [Text.Encoding]::UTF8).ReadLine()
    } finally { $pipe.Dispose() }
}

$old = Get-ChildItem (Join-Path $PSScriptRoot "out") -Filter "FiftyCal-Setup-*.exe" | Select-Object -First 1
if (-not $old) { throw "Сначала соберите установщик: installer/build.ps1" }
$oldVersion = $old.BaseName.Substring("FiftyCal-Setup-".Length)
Write-Host "Старая версия: $oldVersion, новая: $NewVersion"

# 1. Вторая версия: те же исходники с другим номером версии.
& (Join-Path $PSScriptRoot "build.ps1") -Version $NewVersion -OutName "out-update"
$new = Get-Item (Join-Path $PSScriptRoot "out-update\FiftyCal-Setup-$NewVersion.exe")

# 2. Локальный «релиз», подписанный временным ключом.
New-Item -ItemType Directory -Force -Path $feed | Out-Null
Copy-Item $new.FullName $feed
$ec = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$env:FIFTYCAL_TEST_UPDATE_KEY = $ec.ExportPkcs8PrivateKeyPem()
$public = [Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo())
$ec.Dispose()
& (Join-Path $PSScriptRoot "New-UpdateManifest.ps1") -Setup (Join-Path $feed $new.Name) -Version $NewVersion `
    -OutFile (Join-Path $feed "update.json") -KeyEnv "FIFTYCAL_TEST_UPDATE_KEY" -ExpectedPublicKey $public -Notes "CI"
Remove-Item Env:FIFTYCAL_TEST_UPDATE_KEY

# 3. Ставим старую версию.
$p = Start-Process $old.FullName -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/LOG=install-old.log' -Wait -PassThru
if ($p.ExitCode -ne 0) { Get-Content install-old.log; throw "Установка $oldVersion завершилась с кодом $($p.ExitCode)" }
if ((Get-Service $service).Status -ne 'Running') { throw "Служба не запущена после установки" }

# 4. Направляем службу на локальный источник и наш ключ (файл в Program Files, писать туда может только администратор).
$override = @{ Update = @{ FeedUrl = $feed; PublicKey = $public; FirstCheckDelay = "00:00:03"; AutoInstallIdle = "00:00:00" } }
$override | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $app "Agent\appsettings.Production.json") -Encoding utf8
Restart-Service $service
Write-Host "Служба перезапущена, жду автообновления до $NewVersion"

# 5. Ждём: служба сама находит, скачивает, ставит и поднимается новой версией.
$deadline = (Get-Date).AddSeconds($TimeoutSec)
$done = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 5
    $ver = (Get-Item $agentExe -ErrorAction SilentlyContinue).VersionInfo.ProductVersion
    $svc = Get-Service $service -ErrorAction SilentlyContinue
    $status = Get-Content (Join-Path $updates "status.json") -Raw -ErrorAction SilentlyContinue | ConvertFrom-Json -ErrorAction SilentlyContinue
    Write-Host ("{0:HH:mm:ss} exe {1}, служба {2}, состояние {3} {4}" -f (Get-Date), $ver, $svc.Status, $status.state, $status.message)
    if ($ver -like "$NewVersion*" -and $svc.Status -eq 'Running' -and $status.state -eq 'Installed') { $done = $true; break }
    if ($status.state -eq 'Failed' -and $status.failedVersion) { break }
}
if (-not $done) { Show-Diagnostics; throw "Автообновление до $NewVersion не прошло" }
Write-Host "Автообновление $oldVersion -> $NewVersion прошло" -ForegroundColor Green

# 6. Канал команд Bullet Monitor: обычная проверка теперь говорит, что версия последняя.
Start-Sleep -Seconds 25 # пауза между ручными проверками
$reply = Send-Command "check"
Write-Host "Ответ службы на check: $reply"
if ($reply -notlike "*последняя версия*") { Show-Diagnostics; throw "Неожиданный ответ службы: $reply" }

# 7. Удаление.
$p = Start-Process (Join-Path $app "unins000.exe") -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Удаление завершилось с кодом $($p.ExitCode)" }
Write-Host "Проверка автообновления пройдена"
