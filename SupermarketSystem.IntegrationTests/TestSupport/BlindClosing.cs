using System.Text.Json;
using Xunit;

namespace SupermarketSystem.IntegrationTests;

/// <summary>تقفيل أعمى (27/12/2026): رد الكاشير بلا المتوقع والفرق، والأرقام نفسها بتنقرأ من قائمة الأدمن.</summary>
internal static class BlindClosing
{
    public static async Task<JsonElement> AsAdminAsync(HttpClient admin, JsonElement receipt)
    {
        AssertHidden(receipt);
        var id = receipt.GetProperty("cashClosingId").GetGuid();
        var response = await admin.GetAsync("/api/v1/cash-closings?pageSize=500&sortDirection=desc");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("items").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id);
    }

    public static void AssertHidden(JsonElement closing)
    {
        foreach (var name in new[] { "expectedCash", "variance", "details", "explainedVariance", "unexplainedVariance" })
        {
            Assert.False(closing.TryGetProperty(name, out _), $"{name} وصل للكاشير");
        }
    }
}
