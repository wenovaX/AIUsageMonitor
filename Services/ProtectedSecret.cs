using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
#if WINDOWS
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
#endif

namespace AIUsageMonitor.Services;

internal static class ProtectedSecret
{
    internal const string Prefix = "os2:";

    internal static string Seal(string value, string purpose)
    {
        if (string.IsNullOrEmpty(value)) return "";
#if WINDOWS
        // WinRT protection runs off the UI apartment, including synchronous settings writes.
        var plain = CryptographicBuffer.ConvertStringToBinary(purpose + "\0" + value, BinaryStringEncoding.Utf8);
        return Prefix + Task.Run(async () => CryptographicBuffer.EncodeToBase64String(
            await new DataProtectionProvider("LOCAL=user").ProtectAsync(plain))).GetAwaiter().GetResult();
#else
        var plain = Encoding.UTF8.GetBytes(value);
        var bytes = new byte[28 + plain.Length];
        RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
        using var aes = new AesGcm(GetKey(true), 16);
        aes.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16), Encoding.UTF8.GetBytes(purpose));
        return Prefix + Convert.ToBase64String(bytes);
#endif
    }

    internal static string Open(string value, string purpose)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) throw new CryptographicException();
        string payload = value[Prefix.Length..];
#if WINDOWS
        var text = Task.Run(async () => CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8,
            await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.DecodeFromBase64String(payload))))
            .GetAwaiter().GetResult();
        if (!text.StartsWith(purpose + "\0", StringComparison.Ordinal)) throw new CryptographicException();
        return text[(purpose.Length + 1)..];
#else
        var bytes = Convert.FromBase64String(payload);
        if (bytes.Length < 28) throw new CryptographicException();
        var plain = new byte[bytes.Length - 28];
        using var aes = new AesGcm(GetKey(false), 16);
        aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(purpose));
        return Encoding.UTF8.GetString(plain);
#endif
    }

#if !WINDOWS
    private const string KeyName = "AIUsageMonitor.Protection.v2";
    private static readonly object Gate = new();
    private static byte[]? _key;
    // Only after shutdown has drained all writers and userdata deletion succeeded.
    internal static void RemoveKeyAfterReset()
    {
        lock (Gate)
        {
            if (_key != null) CryptographicOperations.ZeroMemory(_key);
            _key = null;
            var vault = Microsoft.Maui.Storage.SecureStorage.Default;
            vault.Remove(KeyName);
            // Remove can also return false when this installation never stored a key.
            if (vault.GetAsync(KeyName).GetAwaiter().GetResult() != null)
                throw new IOException("Could not remove application protection key.");
        }
    }

    private static byte[] GetKey(bool create)
    {
        lock (Gate)
        {
            return _key ??= Task.Run(async () =>
            {
                var vault = Microsoft.Maui.Storage.SecureStorage.Default;
                var saved = await vault.GetAsync(KeyName);
                if (saved == null && create)
                {
                    var candidate = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    await vault.SetAsync(KeyName, candidate);
                    saved = await vault.GetAsync(KeyName);
                    if (candidate != saved) throw new CryptographicException();
                }
                return Convert.FromBase64String(saved ?? throw new CryptographicException());
            }).GetAwaiter().GetResult();
        }
    }
#endif
}

public sealed class SlackSecretConverter : JsonConverter<string>
{
    private const string Purpose = "AIUsageMonitor.Slack";
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        string value = reader.GetString() ?? "";
        return value.StartsWith(ProtectedSecret.Prefix, StringComparison.Ordinal)
            ? ProtectedSecret.Open(value, Purpose) : value;
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ProtectedSecret.Seal(value, Purpose));
}
