<#
.SYNOPSIS
  Создаёт подписанный update.json для автообновления.

.DESCRIPTION
  update.json = { manifest: base64(JSON манифеста), signature: base64(ECDSA P-256 / SHA-256) }.
  Служба скачивает его из последнего релиза, проверяет подпись открытым ключом из сборки
  (src/FiftyCal.Core/Update/UpdateOptions.cs, UpdateKeys.ReleasePublicKey), затем сверяет размер и SHA-256 установщика.
  Закрытый ключ передаётся через переменную окружения (секрет UPDATE_SIGNING_KEY), а не параметром.
  Нужен PowerShell 7 (pwsh).
#>
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutFile,
    [string]$KeyEnv = "UPDATE_SIGNING_KEY",
    [string]$Url,
    [string]$ReleaseUrl,
    [string]$Notes,
    # Открытый ключ (base64) для проверки, что закрытый ключ из секрета от той же пары. Пусто = ключ из исходников.
    [string]$ExpectedPublicKey
)

$ErrorActionPreference = "Stop"
$pem = [Environment]::GetEnvironmentVariable($KeyEnv)
if ([string]::IsNullOrWhiteSpace($pem)) { throw "Нет закрытого ключа в переменной окружения $KeyEnv (секрет репозитория UPDATE_SIGNING_KEY)" }

$file = Get-Item $Setup
$manifest = [ordered]@{
    schema       = 1
    version      = $Version
    file         = $file.Name
    size         = $file.Length
    sha256       = (Get-FileHash $file.FullName -Algorithm SHA256).Hash
    publishedUtc = [DateTimeOffset]::UtcNow.ToString("o")
}
if ($Url) { $manifest.url = $Url }
if ($ReleaseUrl) { $manifest.releaseUrl = $ReleaseUrl }
if ($Notes) { $manifest.notes = $Notes }
$bytes = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))

$ec = [Security.Cryptography.ECDsa]::Create()
try {
    $ec.ImportFromPem($pem)
    if ($ec.KeySize -ne 256) { throw "Ключ должен быть ECDSA P-256" }
    $public = [Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo())

    if (-not $ExpectedPublicKey) {
        $src = Get-Content (Join-Path (Split-Path -Parent $PSScriptRoot) "src/FiftyCal.Core/Update/UpdateOptions.cs") -Raw
        if ($src -match 'ReleasePublicKey\s*=\s*"([^"]*)"') { $ExpectedPublicKey = $Matches[1] }
    }
    if ([string]::IsNullOrWhiteSpace($ExpectedPublicKey)) {
        throw "В исходниках нет открытого ключа (UpdateKeys.ReleasePublicKey). Впишите туда: $public"
    }
    if ($public -ne $ExpectedPublicKey.Trim()) {
        throw "Секрет UPDATE_SIGNING_KEY не от той пары, что UpdateKeys.ReleasePublicKey: программа отвергнет такое обновление"
    }

    $sig = $ec.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256)
}
finally {
    $ec.Dispose()
}

$envelope = [ordered]@{ manifest = [Convert]::ToBase64String($bytes); signature = [Convert]::ToBase64String($sig) }
[IO.File]::WriteAllText($OutFile, ($envelope | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
Write-Host "update.json: версия $Version, $($file.Name), $($file.Length) байт, SHA-256 $($manifest.sha256)"
