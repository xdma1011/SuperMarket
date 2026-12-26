using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using SupermarketSystem.Application.Common.Interfaces;

namespace SupermarketSystem.Infrastructure.Services;

/// <summary>بذاكرة السيرفر (سيرفر واحد). إعادة تشغيله بنص الدخول = المستخدم بيعيد المحاولة.</summary>
public sealed class PasskeyChallengeStore : IPasskeyChallengeStore
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    // سقف: طلب التحدّي مفتوح بلا دخول، فما بينفع يعبّي الذاكرة.
    private const int MaxPending = 10_000;

    private readonly ConcurrentDictionary<string, (Guid? UserId, DateTime ExpiresAtUtc)> _pending = new(StringComparer.Ordinal);

    public string Create(Guid? userId)
    {
        if (_pending.Count >= MaxPending / 2)
        {
            var now = DateTime.UtcNow;
            foreach (var expired in _pending.Where(p => p.Value.ExpiresAtUtc <= now).Select(p => p.Key).ToList())
            {
                _pending.TryRemove(expired, out _);
            }

            if (_pending.Count >= MaxPending)
            {
                foreach (var oldest in _pending.OrderBy(p => p.Value.ExpiresAtUtc).Take(MaxPending / 10).Select(p => p.Key).ToList())
                {
                    _pending.TryRemove(oldest, out _);
                }
            }
        }

        var challenge = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _pending[challenge] = (userId, DateTime.UtcNow + Lifetime);
        return challenge;
    }

    public bool TryConsume(string challenge, Guid? userId) =>
        _pending.TryRemove(challenge, out var entry) && entry.ExpiresAtUtc > DateTime.UtcNow && entry.UserId == userId;
}
