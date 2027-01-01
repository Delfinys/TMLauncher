using System.Security.Cryptography;
using Tmlauncher.Core.Json;

namespace Tmlauncher.Core.Updates;

/// <summary>
/// Подпись манифеста обновлений.
///
/// Подписываются точные байты файла updates.json (RSA-SHA256, PKCS#1 v1.5),
/// подпись хранится рядом — updates.json.sig в base64. JSON не пересобирается,
/// поэтому форматирование и порядок полей не ломают проверку.
/// </summary>
public static class UpdateSignature
{
    public const string SignatureFileSuffix = ".sig";

    public static bool Verify(ReadOnlySpan<byte> manifestBytes, string base64Signature, string publicKeyPem)
    {
        if (manifestBytes.IsEmpty || string.IsNullOrWhiteSpace(base64Signature) || string.IsNullOrWhiteSpace(publicKeyPem))
            return false;

        try
        {
            var signature = Convert.FromBase64String(base64Signature.Trim());
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            return rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Подписывает байты манифеста и возвращает base64-подпись.</summary>
    public static string Sign(ReadOnlySpan<byte> manifestBytes, string privateKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        var signature = rsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return Convert.ToBase64String(signature);
    }
}
