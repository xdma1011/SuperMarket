namespace SupermarketSystem.Application.Common.Interfaces;

/// <summary>تحدّيات الدخول بالبصمة: عشوائية، لمرة وحدة، وبتنتهي بعد دقايق. userId = null لتحدّي دخول، وإلا تسجيل بصمة لهالمستخدم.</summary>
public interface IPasskeyChallengeStore
{
    string Create(Guid? userId);

    /// <summary>بيستهلك التحدّي: استعمال تاني لنفسه (إعادة إرسال رد مسروق) = false.</summary>
    bool TryConsume(string challenge, Guid? userId);
}
