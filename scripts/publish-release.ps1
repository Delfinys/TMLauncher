#Requires -Version 5.1
<#
.SYNOPSIS
    Собирает релиз лаунчера: публикует Tmlauncher.exe (self-contained, win-x64),
    считает SHA-256, генерирует манифест updates.json и его подпись updates.json.sig.

.DESCRIPTION
    Результат складывается в -OutDir (по умолчанию bin\release\<version>):
      Tmlauncher.exe             — self-contained single-file лаунчер
      Tmlauncher.Updater.exe     — отдельный апдейтер (из манифеста обновлений)
      launcher.json              — дефолтный конфиг (не перезаписывает пользовательский)
      launcher.schema.json
      updates.json               — манифест для https://тихомирье.рф/updates/launcher.json
      updates.json.sig           — RSA-SHA256 подпись манифеста (base64)
      <version>\...             — версионная копия Tmlauncher.exe для /downloads/Tmlauncher-<version>.exe

    Приватный ключ подписи берётся из -PrivateKeyPath или из переменной окружения
    UPDATES_SIGNING_KEY (PEM PKCS#8). Публичный ключ из того же ключа нужно
    положить в launcher.json → updates.publicKey (или в секрет CI).

.PARAMETER Version
    Версия релиза, например 1.1.0. По умолчанию берётся из Tmlauncher.App.csproj.

.PARAMETER OutDir
    Папка результата. По умолчанию bin\release\<version>.

.PARAMETER PrivateKeyPath
    Путь к PEM-файлу приватного ключа RSA (2048+). Если не указан, используется
    переменная окружения UPDATES_SIGNING_KEY.

.PARAMETER Notes
    Текст «Что нового» для манифеста.

.PARAMETER PublicKeyOut
    Куда вывести публичный ключ (PEM) — например, чтобы вставить в launcher.json.
#>
param(
    [string]$Version = '',
    [string]$OutDir = '',
    [string]$PrivateKeyPath = '',
    [string]$Notes = '',
    [string]$PublicKeyOut = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appProj = Join-Path $repoRoot 'src\Tmlauncher.App\Tmlauncher.App.csproj'
$updaterProj = Join-Path $repoRoot 'src\Tmlauncher.Updater\Tmlauncher.Updater.csproj'

if (-not $Version) {
    [xml]$csproj = Get-Content $appProj -Raw -Encoding UTF8
    $Version = $csproj.Project.PropertyGroup.Version | Select-Object -First 1
}
if (-not $Version) { throw 'Не удалось определить версию: укажите -Version.' }
if ($Version -notmatch '^\d+\.\d+\.\d+([.-][0-9A-Za-z.-]+)?$') { throw "Некорректная версия: $Version" }

if (-not $OutDir) { $OutDir = Join-Path $repoRoot "bin\release\$Version" }
$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$publishDir = Join-Path $OutDir 'publish'
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

Write-Host "Публикация Tmlauncher $Version (win-x64, self-contained)…"
& dotnet publish $appProj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:DebugSymbols=false -p:Version=$Version `
    -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }

$exe = Join-Path $publishDir 'Tmlauncher.exe'
if (-not (Test-Path $exe)) { throw "Не найден $exe после публикации." }

# Отдельный апдейтер (не входит в single-file publish основного exe).
$updaterOut = Join-Path $OutDir 'updater'
if (Test-Path $updaterOut) { Remove-Item $updaterOut -Recurse -Force }
& dotnet publish $updaterProj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:DebugSymbols=false -p:Version=$Version `
    -o $updaterOut --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (updater) завершился с кодом $LASTEXITCODE" }

$updaterExe = Join-Path $updaterOut 'Tmlauncher.Updater.exe'
if (-not (Test-Path $updaterExe)) { throw "Не найден $updaterExe после публикации." }

# Раскладка на сайте: /downloads/Tmlauncher-<version>.exe + /downloads/Tmlauncher.exe
$downloads = Join-Path $OutDir 'downloads'
New-Item -ItemType Directory -Force -Path $downloads | Out-Null
$versionedExe = Join-Path $downloads "Tmlauncher-$Version.exe"
Copy-Item $exe $versionedExe -Force
Copy-Item $exe (Join-Path $downloads 'Tmlauncher.exe') -Force
Copy-Item $updaterExe (Join-Path $downloads 'Tmlauncher.Updater.exe') -Force
Copy-Item (Join-Path $repoRoot 'launcher.json') (Join-Path $OutDir 'launcher.json') -Force
Copy-Item (Join-Path $repoRoot 'launcher.schema.json') (Join-Path $OutDir 'launcher.schema.json') -Force

function Get-Sha256([string]$path) {
    (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

$baseUrl = 'https://xn--e1afapjojz1e.xn--p1ai'
$files = @(
    @{ path = 'Tmlauncher.exe';       file = $versionedExe; url = "$baseUrl/downloads/Tmlauncher-$Version.exe" },
    @{ path = 'Tmlauncher.Updater.exe'; file = $updaterExe;  url = "$baseUrl/downloads/Tmlauncher.Updater.exe" }
)

$manifest = [ordered]@{
    version = $Version
    notes   = $Notes
    channel = 'stable'
    format  = 1
    files   = @()
}
foreach ($f in $files) {
    $manifest.files += [ordered]@{
        path   = $f.path
        url    = $f.url
        sha256 = (Get-Sha256 $f.file)
        size   = (Get-Item $f.file).Length
    }
}

$manifestPath = Join-Path $OutDir 'updates.json'
$json = $manifest | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($manifestPath, $json + "`n", (New-Object Text.UTF8Encoding($false)))

# Подпись: точные байты updates.json, RSA-SHA256 (PKCS#1 v1.5) — отдельный скрипт.
$signScript = Join-Path $PSScriptRoot 'sign-update-manifest.ps1'
$sigPath = Join-Path $OutDir 'updates.json.sig'
if (Test-Path $sigPath) { Remove-Item $sigPath -Force }
if ($PublicKeyOut) {
    & $signScript -ManifestPath $manifestPath -PrivateKeyPath $PrivateKeyPath -OutPath $sigPath -PublicKeyOut $PublicKeyOut
}
else {
    & $signScript -ManifestPath $manifestPath -PrivateKeyPath $PrivateKeyPath -OutPath $sigPath
}
if (-not (Test-Path $sigPath)) {
    Write-Warning 'updates.json.sig не создан — такой релиз лаунчер не примет.'
}

Write-Host ''
Write-Host "Готово: $OutDir"
Write-Host "  updates.json      $(Get-Sha256 $manifestPath)"
Write-Host "  updates.json.sig  (RSA-SHA256)"
Write-Host "  Tmlauncher.exe    $(Get-Sha256 $versionedExe)"
Write-Host "  Updater.exe       $(Get-Sha256 $updaterExe)"
