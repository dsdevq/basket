using System.Security.Cryptography;
using System.Text;

namespace Basket.Api.Auth;

/// <summary>Random opaque tokens: shown once, stored only as their SHA-256 hash, so a database read never yields a usable one.</summary>
public static class OpaqueTokens
{
    /// <summary>256 random bits, base64url: safe to put in a URL.</summary>
    public static string Generate() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>Lower-case hex SHA-256 of the token's UTF-8 bytes.</summary>
    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
