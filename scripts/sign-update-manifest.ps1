#Requires -Version 5.1
<#
.SYNOPSIS
    Подписывает updates.json (RSA-SHA256, PKCS#1 v1.5) и пишет updates.json.sig.

.DESCRIPTION
    Подписываются точные байты файла — так же их проверяет лаунчер
    (Tmlauncher.Core.Updates.UpdateSignature.Verify). Подпись — base64.
    Работает в Windows PowerShell 5.1 без внешних зависимостей:
    PEM → RSAParameters → RSACryptoServiceProvider.SignData.

.PARAMETER ManifestPath
    Путь к updates.json.

.PARAMETER PrivateKeyPath
    PEM PKCS#8 приватного ключа RSA. Если не указан — берётся из
    переменной окружения UPDATES_SIGNING_KEY.

.PARAMETER OutPath
    Куда писать подпись. По умолчанию — <ManifestPath>.sig.

.PARAMETER PublicKeyOut
    Опционально: путь для публичного ключа (PEM SPKI) того же ключа.

.PARAMETER SkipSign
    Не подписывать — только вывести публичный ключ (если задан PublicKeyOut).
#>
param(
    [Parameter(Mandatory = $true)][string]$ManifestPath,
    [string]$PrivateKeyPath = '',
    [string]$OutPath = '',
    [string]$PublicKeyOut = '',
    [switch]$SkipSign
)

$ErrorActionPreference = 'Stop'

if (-not $OutPath) { $OutPath = $ManifestPath + '.sig' }

$keyPem = ''
if ($PrivateKeyPath) {
    $keyPem = Get-Content $PrivateKeyPath -Raw -Encoding UTF8
}
elseif ($env:UPDATES_SIGNING_KEY) {
    $keyPem = $env:UPDATES_SIGNING_KEY
}

if (-not $keyPem) {
    Write-Warning 'Приватный ключ подписи не задан (-PrivateKeyPath / UPDATES_SIGNING_KEY). updates.json.sig НЕ создан — такой релиз лаунчер не примет.'
    return
}

function ConvertFrom-Pem([string]$pem) {
    $body = ($pem -replace '-----BEGIN [^-]+-----', '' -replace '-----END [^-]+-----', '' -replace '\s', '')
    return [Convert]::FromBase64String($body)
}

# Разбирает один DER TLV начиная с позиции $index; возвращает объект с Tag, Bytes и Next (новый offset).
function Read-DerTlv([byte[]]$data, [int]$index) {
    $tag = [int]$data[$index]
    $index++
    $len = [int]$data[$index]
    $index++
    if ($len -band 0x80) {
        $count = $len -band 0x7F
        $len = 0
        for ($i = 0; $i -lt $count; $i++) {
            $len = ($len -shl 8) -bor [int]$data[$index]
            $index++
        }
    }
    $bytes = New-Object byte[] $len
    for ($k = 0; $k -lt $len; $k++) { $bytes[$k] = $data[$index + $k] }
    return [pscustomobject]@{ Tag = $tag; Bytes = $bytes; Next = ($index + $len) }
}

function ConvertFrom-DerInteger([byte[]]$bytes) {
    $i = 0
    while ($i -lt $bytes.Length - 1 -and $bytes[$i] -eq 0) { $i++ }
    $len = $bytes.Length - $i
    $out = New-Object byte[] $len
    for ($k = 0; $k -lt $len; $k++) { $out[$k] = $bytes[$i + $k] }
    return $out
}

function ConvertTo-Der([byte]$tag, [byte[]]$content) {
    $lenBytes = @()
    if ($content.Length -lt 0x80) { $lenBytes = @([byte]$content.Length) }
    else {
        $n = $content.Length
        while ($n -gt 0) { $lenBytes = @([byte]($n -band 0xFF)) + $lenBytes; $n = $n -shr 8 }
        $lenBytes = @([byte](0x80 -bor $lenBytes.Count)) + $lenBytes
    }
    $all = New-Object byte[] (1 + $lenBytes.Count + $content.Length)
    $all[0] = $tag
    $p = 1
    foreach ($b in $lenBytes) { $all[$p] = $b; $p++ }
    for ($k = 0; $k -lt $content.Length; $k++) { $all[$p + $k] = $content[$k] }
    return , $all
}

function ConvertTo-Pem([string]$label, [byte[]]$bytes) {
    $b64 = [Convert]::ToBase64String($bytes)
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine("-----BEGIN $label-----")
    for ($i = 0; $i -lt $b64.Length; $i += 64) {
        [void]$sb.AppendLine($b64.Substring($i, [Math]::Min(64, $b64.Length - $i)))
    }
    [void]$sb.AppendLine("-----END $label-----")
    return $sb.ToString()
}

# PKCS#8 PrivateKeyInfo: SEQUENCE { version, AlgorithmIdentifier, OCTET STRING (RSAPrivateKey) }
$der = ConvertFrom-Pem $keyPem
$outer = Read-DerTlv $der 0
if ($outer.Tag -ne 0x30) { throw 'Ожидалась последовательность PKCS#8.' }

$seq = $outer.Bytes
$pos = 0
$version = Read-DerTlv $seq $pos; $pos = $version.Next
$algorithm = Read-DerTlv $seq $pos; $pos = $algorithm.Next
$octets = Read-DerTlv $seq $pos
if ($octets.Tag -ne 0x04) { throw 'Ожидался OCTET STRING с приватным ключом.' }

$rsaSeq = Read-DerTlv $octets.Bytes 0
if ($rsaSeq.Tag -ne 0x30) { throw 'Ожидалась последовательность RSAPrivateKey.' }
$r = $rsaSeq.Bytes
$pos = 0
$fields = New-Object System.Collections.ArrayList
for ($i = 0; $i -lt 9; $i++) {
    $tlv = Read-DerTlv $r $pos
    [void]$fields.Add($tlv)
    $pos = $tlv.Next
}
if ($fields.Count -ne 9) { throw 'Неожиданный формат RSAPrivateKey.' }

$parameters = [System.Security.Cryptography.RSAParameters]::new()
$parameters.Modulus = [byte[]](ConvertFrom-DerInteger $fields[1].Bytes)
$parameters.Exponent = [byte[]](ConvertFrom-DerInteger $fields[2].Bytes)
$parameters.D = [byte[]](ConvertFrom-DerInteger $fields[3].Bytes)
$parameters.P = [byte[]](ConvertFrom-DerInteger $fields[4].Bytes)
$parameters.Q = [byte[]](ConvertFrom-DerInteger $fields[5].Bytes)
$parameters.DP = [byte[]](ConvertFrom-DerInteger $fields[6].Bytes)
$parameters.DQ = [byte[]](ConvertFrom-DerInteger $fields[7].Bytes)
$parameters.InverseQ = [byte[]](ConvertFrom-DerInteger $fields[8].Bytes)

if ($PublicKeyOut) {
    # SubjectPublicKeyInfo: SEQUENCE { AlgorithmIdentifier, BIT STRING (RSAPublicKey) }
    $modulus = ConvertTo-Der 0x02 $parameters.Modulus
    if ($parameters.Modulus[0] -band 0x80) {
        $modulus = ConvertTo-Der 0x02 ([byte[]](@([byte]0) + $parameters.Modulus))
    }
    $exponent = ConvertTo-Der 0x02 $parameters.Exponent
    $rsaPub = ConvertTo-Der 0x30 ([byte[]]($modulus + $exponent))
    $bitString = ConvertTo-Der 0x03 ([byte[]](@([byte]0) + $rsaPub))
    $oidRsa = [byte[]]@(0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01)
    $algId = ConvertTo-Der 0x30 ([byte[]]($oidRsa + [byte[]]@(0x05, 0x00)))
    $spki = ConvertTo-Der 0x30 ([byte[]]($algId + $bitString))
    $pem = ConvertTo-Pem 'PUBLIC KEY' $spki
    [IO.File]::WriteAllText($PublicKeyOut, $pem, (New-Object Text.UTF8Encoding($false)))
    Write-Host "Публичный ключ: $PublicKeyOut"
}

if ($SkipSign) { return }

$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
try {
    $rsa.ImportParameters($parameters)
    $bytes = [IO.File]::ReadAllBytes($ManifestPath)
    $sig = $rsa.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllText($OutPath, [Convert]::ToBase64String($sig), (New-Object Text.UTF8Encoding($false)))
    Write-Host "Подписано: $OutPath"
}
finally {
    $rsa.Dispose()
}
