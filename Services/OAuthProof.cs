using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AIUsageMonitor.Services;

internal static class OAuthProof
{
    internal static string CreateVerifier() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    internal static string Challenge(string verifier) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
}
