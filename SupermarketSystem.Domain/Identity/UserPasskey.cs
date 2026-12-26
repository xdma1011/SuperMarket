using SupermarketSystem.Domain.Common;

namespace SupermarketSystem.Domain.Identity;

/// <summary>
/// دخول بالبصمة/الوجه (WebAuthn، 23/12/2026). البصمة نفسها بتضل بالجهاز وما بتوصلنا أبدًا - المخزَّن هون المفتاح العام بس،
/// والجهاز بيوقّع تحدّي عشوائي بمفتاحه الخاص بعد ما يتأكد من البصمة.
/// </summary>
public class UserPasskey : Entity
{
    public const int MaxCredentialIdLength = 800;
    public const int MaxPublicKeyLength = 1024;

    public Guid UserId { get; private set; }

    /// <summary>معرّف المفتاح عند الجهاز (base64url).</summary>
    public string CredentialId { get; private set; } = null!;

    /// <summary>المفتاح العام بصيغة SubjectPublicKeyInfo.</summary>
    public byte[] PublicKey { get; private set; } = null!;

    /// <summary>COSE: ‎-7 = ES256، ‎-257 = RS256.</summary>
    public int Algorithm { get; private set; }

    /// <summary>عنوان الموقع اللي انربط فيه المفتاح.</summary>
    public string RpId { get; private set; } = null!;

    /// <summary>عدّاد التوقيع: رجوعه لورا = نسخة من المفتاح. صفر دايمًا بأجهزة بتزامن مفاتيحها.</summary>
    public long SignCount { get; private set; }
    public string? DeviceName { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? LastUsedAtUtc { get; private set; }

    private UserPasskey() { } // EF Core

    public UserPasskey(
        Guid userId, string credentialId, byte[] publicKey, int algorithm, string rpId, long signCount, string? deviceName, DateTime createdAtUtc)
    {
        if (string.IsNullOrWhiteSpace(credentialId) || credentialId.Length > MaxCredentialIdLength
            || publicKey.Length is 0 or > MaxPublicKeyLength)
        {
            throw new DomainException("بيانات البصمة مش صحيحة.");
        }

        UserId = userId;
        CredentialId = credentialId;
        PublicKey = publicKey;
        Algorithm = algorithm;
        RpId = rpId;
        SignCount = signCount;
        DeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim()[..Math.Min(deviceName.Trim().Length, 100)];
        CreatedAtUtc = createdAtUtc;
    }

    public bool TryRegisterUse(long signCount, DateTime usedAtUtc)
    {
        if ((signCount != 0 || SignCount != 0) && signCount <= SignCount)
        {
            return false;
        }

        SignCount = signCount;
        LastUsedAtUtc = usedAtUtc;
        return true;
    }
}
