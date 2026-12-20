using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace ChurchLive.Shared;

/// <summary>
/// Encrypts secrets (stream keys) with Windows DPAPI, scoped to the local machine so that both
/// the UI and the engine process can read them, but a copied config file is useless elsewhere.
/// </summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = "ChurchLive.StreamKey.v1"u8.ToArray();

    [SupportedOSPlatform("windows")]
    public static string Protect(string plainText)
    {
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, DataProtectionScope.LocalMachine);
        return Convert.ToBase64String(data);
    }

    [SupportedOSPlatform("windows")]
    public static string Unprotect(string protectedBase64)
    {
        var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedBase64), Entropy, DataProtectionScope.LocalMachine);
        return Encoding.UTF8.GetString(data);
    }
}
