#Requires -Version 5.1
<#
.SYNOPSIS
    Генерирует пару ключей RSA (3072) для подписи манифеста обновлений.

.DESCRIPTION
    Создаёт приватный ключ (PKCS#8 PEM) и публичный ключ (SubjectPublicKeyInfo PEM).
    Приватный ключ НИКОГДА не коммитится: положите его в секрет репозитория
    UPDATES_SIGNING_KEY или держите локально. Публичный ключ вставляется
    в launcher.json → updates.publicKey (он и так попадает в релиз).

    Работает без внешних зависимостей: DER-структуры PKCS#8 и SubjectPublicKeyInfo
    собираются вручную по RFC 5208/5280 (в .NET Framework нет Export*Pem()).

.PARAMETER OutDir
    Папка для ключей. По умолчанию — вне репозитория, во временной папке.

.PARAMETER Force
    Перезаписать существующие файлы.
#>
param(
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'tihomirye-update-keys'),
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$privatePath = Join-Path $OutDir 'updates-private.pem'
$publicPath = Join-Path $OutDir 'updates-public.pem'

if ((Test-Path $privatePath) -and -not $Force) {
    throw "Приватный ключ уже существует: $privatePath (используйте -Force, чтобы перезаписать)."
}

function ConvertTo-Pem([string]$label, [byte[]]$bytes) {
    $b64 = [Convert]::ToBase64String($bytes)
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine("-----BEGIN $label-----")
    for ($i = 0; $i -lt $b64.Length; $i += 64) {
        [void]$sb.AppendLine($b64.Substring($i, [Math]::Min(64, $b64.Length - $i)))
    }
    [void]$sb.AppendLine("-----END $label-----")
    $sb.ToString()
}

function Get-DerLength([int]$length) {
    if ($length -lt 0x80) { return [byte[]]@([byte]$length) }
    $bytes = @()
    $n = $length
    while ($n -gt 0) {
        $bytes = @([byte]($n -band 0xFF)) + $bytes
        $n = $n -shr 8
    }
    return [byte[]](@([byte](0x80 -bor $bytes.Count)) + $bytes)
}

function ConvertTo-Der([byte]$tag, [byte[]]$content) {
    return [byte[]](@($tag) + (Get-DerLength $content.Length) + $content)
}

function ConvertTo-DerInteger([byte[]]$bytes) {
    # Убираем ведущие нули; добавляем 0x00, если старший бит установлен (знак INTEGER).
    $i = 0
    while ($i -lt $bytes.Length - 1 -and $bytes[$i] -eq 0) { $i++ }
    $trimmed = [byte[]]$bytes[$i..($bytes.Length - 1)]
    if ($trimmed[0] -band 0x80) {
        $trimmed = [byte[]](@([byte]0) + $trimmed)
    }
    return ConvertTo-Der 0x02 $trimmed
}

function ConvertTo-DerBitString([byte[]]$bytes) {
    return ConvertTo-Der 0x03 ([byte[]](@([byte]0) + $bytes))
}

function ConvertTo-DerOctetString([byte[]]$bytes) {
    return ConvertTo-Der 0x04 $bytes
}

function ConvertTo-DerSequence([object[]]$items) {
    $ms = New-Object System.IO.MemoryStream
    foreach ($item in $items) {
        $bytes = [byte[]]$item
        $ms.Write($bytes, 0, $bytes.Length)
    }
    return , (ConvertTo-Der 0x30 $ms.ToArray())
}

# OID'ы в DER-кодировке.
$oidRsaEncryption = [byte[]]@(0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01)
$oidNull = [byte[]]@(0x05, 0x00)
$rsaAlgorithm = ConvertTo-DerSequence @($oidRsaEncryption, $oidNull)

$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider 3072
try {
    $p = $rsa.ExportParameters($true)
    $modulus = ConvertTo-DerInteger $p.Modulus
    $exponent = ConvertTo-DerInteger $p.Exponent
    $d = ConvertTo-DerInteger $p.D
    $q = ConvertTo-DerInteger $p.Q
    $pInt = ConvertTo-DerInteger $p.P
    $dp = ConvertTo-DerInteger $p.DP
    $dq = ConvertTo-DerInteger $p.DQ
    $qInv = ConvertTo-DerInteger $p.InverseQ

    # SubjectPublicKeyInfo: SEQUENCE { AlgorithmIdentifier, BIT STRING (RSAPublicKey) }
    $rsaPublicKey = ConvertTo-DerSequence @($modulus, $exponent)
    $spki = ConvertTo-DerSequence @($rsaAlgorithm, (ConvertTo-DerBitString $rsaPublicKey))
    $publicPem = ConvertTo-Pem 'PUBLIC KEY' $spki

    # PKCS#8 PrivateKeyInfo: SEQUENCE { version 0, AlgorithmIdentifier, OCTET STRING (RSAPrivateKey) }
    # RSAPrivateKey: SEQUENCE { 0, n, e, d, p, q, dP, dQ, qInv }
    $version0 = ConvertTo-DerInteger ([byte[]]@(0))
    $rsaPrivateKey = ConvertTo-DerSequence @($version0, $modulus, $exponent, $d, $pInt, $q, $dp, $dq, $qInv)
    $pkcs8 = ConvertTo-DerSequence @($version0, $rsaAlgorithm, (ConvertTo-DerOctetString $rsaPrivateKey))
    $privatePem = ConvertTo-Pem 'PRIVATE KEY' $pkcs8
}
finally {
    $rsa.Dispose()
}

[IO.File]::WriteAllText($privatePath, $privatePem, (New-Object Text.UTF8Encoding($false)))
[IO.File]::WriteAllText($publicPath, $publicPem, (New-Object Text.UTF8Encoding($false)))

Write-Host "Приватный ключ: $privatePath  (хранится только локально / в GitHub Secrets)"
Write-Host "Публичный ключ: $publicPath"
Write-Host ''
Write-Host 'Публичный ключ для launcher.json → updates.publicKey:'
Write-Host $publicPem
