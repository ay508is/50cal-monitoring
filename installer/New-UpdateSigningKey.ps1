<#
.SYNOPSIS
  Один раз: создаёт пару ключей для подписи обновлений.

.DESCRIPTION
  Закрытый ключ сохраняется в файл ВНЕ репозитория (по умолчанию %USERPROFILE%\.50cal\update-signing-key.pem)
  и копируется в буфер обмена: вставьте его в секрет репозитория UPDATE_SIGNING_KEY
  (GitHub → Settings → Secrets and variables → Actions → New repository secret).
  Открытый ключ печатается: он вписывается в src/FiftyCal.Core/Update/UpdateOptions.cs (UpdateKeys.ReleasePublicKey).

  Кто получит закрытый ключ, сможет выпускать обновления, которые программа поставит сама. Храните его только в секрете
  GitHub и в резервной копии у себя; в репозиторий, чаты и облачные папки не кладите.
  Нужен PowerShell 7 (pwsh).
#>
param(
    [string]$OutFile = (Join-Path $env:USERPROFILE ".50cal\update-signing-key.pem")
)

$ErrorActionPreference = "Stop"
if (Test-Path $OutFile) { throw "Ключ уже есть: $OutFile. Новый ключ сделает старые сборки неспособными обновиться, удалите файл вручную, если это точно нужно." }

$ec = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $pem = $ec.ExportPkcs8PrivateKeyPem()
    $public = [Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo())
}
finally {
    $ec.Dispose()
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutFile) | Out-Null
[IO.File]::WriteAllText($OutFile, $pem)
# Файл читает только текущий пользователь.
icacls $OutFile /inheritance:r /grant:r "$($env:USERNAME):(R,W)" | Out-Null

try { Set-Clipboard -Value $pem; $clip = $true } catch { $clip = $false }

Write-Host ""
Write-Host "Закрытый ключ: $OutFile" -ForegroundColor Green
if ($clip) { Write-Host "Он уже в буфере обмена: вставьте его в секрет UPDATE_SIGNING_KEY." }
Write-Host "Страница секретов: https://github.com/ay508is/50cal-monitoring/settings/secrets/actions/new"
Write-Host ""
Write-Host "Открытый ключ (вписать в UpdateKeys.ReleasePublicKey):" -ForegroundColor Green
Write-Host $public
