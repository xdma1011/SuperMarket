namespace SupermarketSystem.Application.CustomerAuth;

/// <summary>
/// صيغة واحدة لرقم زبون التطبيق. تلغرام بيبعت الرقم دولي (96279...) والزبون بيكتبه محلي (079...) - بلا توحيد، الربط بينحفظ بصيغة
/// والدخول بيدوّر على صيغة تانية وما حدا بيقدر يدخل. المطابقة <b>كاملة</b> على الصيغ المعروفة لنفس الرقم، مش "آخر 9 أرقام"
/// (زي بحث الكاشير): هون بنثبت هوية، ورقم دولة تانية بنفس آخر 9 أرقام ممنوع يوصله كود غيره.
/// </summary>
public static class CustomerAppPhone
{
    private const string JordanCode = "962";

    /// <summary>"07XXXXXXXX" للموبايل الأردني بأي صيغة انكتب، والأرقام زي ما هي لغيره. null = مش رقم.</summary>
    public static string? Canonical(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        // char.GetNumericValue بيقرأ الأرقام العربية (٠-٩) كمان.
        var digits = new string(raw.Where(char.IsDigit).Select(c => (char)('0' + (int)char.GetNumericValue(c))).ToArray());
        if (digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }

        if (digits.StartsWith(JordanCode + "0", StringComparison.Ordinal) && digits.Length == 13)
        {
            digits = JordanCode + digits[4..];
        }

        if (digits.StartsWith(JordanCode + "7", StringComparison.Ordinal) && digits.Length == 12)
        {
            return "0" + digits[3..];
        }

        if (digits.StartsWith('7') && digits.Length == 9)
        {
            return "0" + digits;
        }

        return digits.Length is >= 7 and <= 15 ? digits : null;
    }

    /// <summary>كل الصيغ اللي ممكن يكون الرقم محفوظ فيها من قبل التوحيد.</summary>
    public static IReadOnlyList<string> StoredForms(string canonical) =>
        canonical.StartsWith("07", StringComparison.Ordinal) && canonical.Length == 10
            ? [canonical, JordanCode + canonical[1..], "+" + JordanCode + canonical[1..], canonical[1..]]
            : [canonical, "+" + canonical];
}
