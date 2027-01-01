using System.Security.Cryptography;
using System.Text;
using Tmlauncher.Core.Config;

namespace Tmlauncher.Core.Auth;

/// <summary>
/// Пароль AuthMe в DPAPI-защищённом файле (только текущий пользователь Windows).
/// В открытом виде на диск не пишется.
/// </summary>
public sealed class ServerPasswordStore
{
    private static readonly byte[] Entropy = "TihomiryeLauncher/AuthMe/v1"u8.ToArray();
    private readonly PathService _paths;

    public ServerPasswordStore(PathService paths) => _paths = paths;

    private string FilePath => Path.Combine(_paths.AppDataDirectory, "server-password.dat");

    public string? Load()
    {
        if (!File.Exists(FilePath))
            return null;

        try
        {
            var encrypted = File.ReadAllBytes(FilePath);
            var plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            TryDelete(FilePath);
            return null;
        }
    }

    public void Save(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            Clear();
            return;
        }

        Directory.CreateDirectory(_paths.AppDataDirectory);
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser);
        var tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
                TryDelete(tmp);
        }
    }

    public void Clear() => TryDelete(FilePath);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Файл занят или нет прав — не критично, попробуем в следующий раз.
        }
    }
}
