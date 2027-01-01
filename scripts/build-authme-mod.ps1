#Requires -Version 5.1
<#
.SYNOPSIS
    Собирает клиентский мод Tihomirye AuthMe без Gradle/Loom.

.DESCRIPTION
    В сборке 26.2 нет intermediary/Yarn-маппингов: игра и Fabric API уже
    в официальных именах Mojang, поэтому мод компилируется напрямую против
    установленного клиента. Скрипт берёт MC jar, Fabric Loader и модули
    Fabric API из папки игры, компилирует javac и кладёт готовый jar в
    Assets/Mods лаунчера.

.PARAMETER GameDir
    Папка игры лаунчера. По умолчанию %APPDATA%\Tihomirye\game.

.PARAMETER JavaHome
    JDK 25. По умолчанию ищется в C:\Program Files\Java\jdk-25*.
#>
param(
    [string]$GameDir = (Join-Path $env:APPDATA 'Tihomirye\game'),
    [string]$JavaHome = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$modRoot = Join-Path $repoRoot 'mods-src\tihomirye-authme'
$outDir = Join-Path $repoRoot 'src\Tmlauncher.App\Assets\Mods'

if (-not $JavaHome) {
    $candidate = Get-ChildItem 'C:\Program Files\Java' -Directory -Filter 'jdk-25*' -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if ($candidate) { $JavaHome = $candidate.FullName }
}
if (-not $JavaHome -or -not (Test-Path (Join-Path $JavaHome 'bin\javac.exe'))) {
    throw 'Не найден JDK 25. Укажите -JavaHome.'
}

$config = Get-Content (Join-Path $repoRoot 'launcher.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$gameVersion = $config.game.version
$loaderVersion = $config.game.loaderVersion

$mcJar = Join-Path $GameDir "versions\$gameVersion\$gameVersion.jar"
if (-not (Test-Path $mcJar)) { throw "Не найден клиент: $mcJar" }

$loaderJar = Get-ChildItem (Join-Path $GameDir "libraries\net\fabricmc\fabric-loader\$loaderVersion") -Filter 'fabric-loader-*.jar' -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike '*-sources.jar' } | Select-Object -First 1
if (-not $loaderJar) { throw "Не найден Fabric Loader $loaderVersion" }

$fabricApi = Get-ChildItem (Join-Path $GameDir 'mods') -Filter 'fabric-api-*.jar' -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | Select-Object -First 1
if (-not $fabricApi) { throw 'Не найден fabric-api-*.jar в папке mods. Запустите лаунчер один раз.' }

$work = Join-Path ([IO.Path]::GetTempPath()) ('tihomirye-authme-' + [Guid]::NewGuid().ToString('N'))
$libsDir = Join-Path $work 'libs'
$classesDir = Join-Path $work 'classes'
New-Item -ItemType Directory -Force -Path $libsDir, $classesDir | Out-Null

try {
    # Fabric API — это бандл: нужные модули лежат в META-INF/jars.
    $zip = [IO.Compression.ZipFile]::OpenRead($fabricApi.FullName)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName -match '^META-INF/jars/(fabric-(?:api-base|lifecycle-events|message-api|networking-api).*\.jar)$') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $libsDir $Matches[1]), $true)
            }
        }
    }
    finally {
        $zip.Dispose()
    }

    $apiModules = Get-ChildItem $libsDir -Filter *.jar
    if (-not $apiModules) { throw 'Не удалось извлечь модули Fabric API из бандла.' }

    # javac нужны супертипы из библиотек клиента (brigadier, authlib и т.п.).
    $gameLibs = Get-ChildItem (Join-Path $GameDir 'libraries') -Recurse -Filter *.jar |
        Where-Object { $_.Name -notlike '*-sources.jar' -and $_.Name -notlike '*-natives-*' } |
        ForEach-Object FullName

    $classpath = (@($mcJar, $loaderJar.FullName) + ($apiModules | ForEach-Object FullName) + $gameLibs) -join ';'
    $sources = Get-ChildItem (Join-Path $modRoot 'src\main\java') -Recurse -Filter *.java | ForEach-Object FullName

    & (Join-Path $JavaHome 'bin\javac.exe') -encoding UTF-8 --release 25 -classpath $classpath -d $classesDir $sources
    if ($LASTEXITCODE -ne 0) { throw "javac завершился с кодом $LASTEXITCODE" }

    Copy-Item (Join-Path $modRoot 'src\main\resources\*') $classesDir -Recurse -Force

    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $outJar = Join-Path $outDir 'tihomirye-authme.jar'
    & (Join-Path $JavaHome 'bin\jar.exe') --create --file $outJar -C $classesDir .
    if ($LASTEXITCODE -ne 0) { throw "jar завершился с кодом $LASTEXITCODE" }

    $hash = (Get-FileHash $outJar -Algorithm SHA512).Hash.ToLowerInvariant()
    Write-Host "Готово: $outJar"
    Write-Host "SHA-512: $hash"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
