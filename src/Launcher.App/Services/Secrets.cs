using System.Security.Cryptography;
using System.Text;

namespace Launcher.App.Services;

/// <summary>API 密钥用 Windows 自带的 DPAPI 加密保存，只有当前 Windows 用户能解开，不写进 config.json。</summary>
public static class Secrets
{
    private static string PathOf(string dataDirectory, string name) =>
        Path.Combine(dataDirectory, "secrets", string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) + ".bin");

    public static bool Exists(string dataDirectory, string name) => File.Exists(PathOf(dataDirectory, name));

    public static string? Load(string dataDirectory, string name)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathOf(dataDirectory, name)), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }

    public static void Save(string dataDirectory, string name, string value) =>
        ConfigService.WriteAtomicBytes(PathOf(dataDirectory, name), ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
}
