using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SupermarketSystem.Application.Authentication.Passkeys;

/// <summary>
/// فحوصات WebAuthn بلا حزمة خارجية. التسجيل بلا attestation ("none") عمدًا: المستخدم مسجّل دخول وأكّد كلمة سره، فما بيهمنا نوع الجهاز.
/// </summary>
public static class PasskeyVerifier
{
    public const int Es256 = -7;
    public const int Rs256 = -257;

    private const byte UserPresent = 0x01;
    private const byte UserVerified = 0x04;
    private const byte AttestedCredentialData = 0x40;

    public static byte[]? Decode(string? value)
    {
        try
        {
            return string.IsNullOrEmpty(value) || value.Length > 8192 ? null : Base64Url.DecodeFromChars(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>الرد فعلًا لهالعملية وهالتحدّي ومن موقعنا. بيرجّع عنوان الموقع (rpId)، أو null.</summary>
    public static string? MatchClientData(byte[] clientDataJson, string type, string challenge, IReadOnlyCollection<string> allowedOrigins)
    {
        try
        {
            using var document = JsonDocument.Parse(clientDataJson);
            var root = document.RootElement;
            if (root.GetProperty("type").GetString() != type
                || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(root.GetProperty("challenge").GetString() ?? ""), Encoding.UTF8.GetBytes(challenge))
                || (root.TryGetProperty("crossOrigin", out var cross) && cross.ValueKind == JsonValueKind.True))
            {
                return null;
            }

            var origin = root.GetProperty("origin").GetString();
            return origin is not null && allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)
                && Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                ? uri.Host
                : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>الموقع صحيح والجهاز تأكد من صاحبه (بصمة/وجه/رمز الجهاز) - مش مجرد لمسة. بيرجّع عدّاد التوقيع.</summary>
    public static bool TryReadAuthenticatorData(byte[] data, string rpId, out long signCount)
    {
        signCount = 0;
        if (data.Length < 37
            || !CryptographicOperations.FixedTimeEquals(data.AsSpan(0, 32), SHA256.HashData(Encoding.UTF8.GetBytes(rpId)))
            || (data[32] & (UserPresent | UserVerified)) != (UserPresent | UserVerified))
        {
            return false;
        }

        signCount = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(33, 4));
        return true;
    }

    /// <summary>بالتسجيل: المفتاح اللي بيانات الجهاز بتحكي عنه هو نفس المعرّف المبعوت.</summary>
    public static bool HasCredential(byte[] data, byte[] credentialId)
    {
        const int idOffset = 32 + 1 + 4 + 16 + 2;
        if (data.Length < idOffset || (data[32] & AttestedCredentialData) == 0)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(idOffset - 2, 2));
        return length == credentialId.Length && data.Length >= idOffset + length && data.AsSpan(idOffset, length).SequenceEqual(credentialId);
    }

    public static bool IsSupportedKey(byte[] publicKey, int algorithm)
    {
        try
        {
            switch (algorithm)
            {
                case Es256:
                    using (var ec = ECDsa.Create())
                    {
                        ec.ImportSubjectPublicKeyInfo(publicKey, out _);
                        return ec.KeySize == 256;
                    }

                case Rs256:
                    using (var rsa = RSA.Create())
                    {
                        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
                        return rsa.KeySize >= 2048;
                    }

                default:
                    return false;
            }
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static bool VerifySignature(byte[] publicKey, int algorithm, byte[] authenticatorData, byte[] clientDataJson, byte[] signature)
    {
        var signed = new byte[authenticatorData.Length + 32];
        authenticatorData.CopyTo(signed, 0);
        SHA256.HashData(clientDataJson, signed.AsSpan(authenticatorData.Length));

        try
        {
            if (algorithm == Es256)
            {
                using var ec = ECDsa.Create();
                ec.ImportSubjectPublicKeyInfo(publicKey, out _);
                return ec.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            }

            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
            return rsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
