using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SupermarketSystem.CashierApp.Local;
using SupermarketSystem.CashierApp.Services;

namespace SupermarketSystem.CashierHeadlessTests;

public sealed class SlowServerTests
{
    private static readonly PendingSale Sale = new() { ClientRequestId = Guid.NewGuid(), BranchId = Guid.NewGuid(), RequestPayloadJson = "{}" };

    [Fact]
    public async Task سيرفر_معلّق_ما_بيوقف_الدور_والبيعة_بتضل_بالطابور()
    {
        // بيقبل الاتصال وما بيرد أبدًا.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await AssertGivesUpAsync($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/api/v1");
    }

    // 192.0.2.1 محجوز للتوثيق (RFC 5737): ما حدا بيرد عليه، زي جهاز سيرفر مطفي.
    [Fact]
    public Task جهاز_السيرفر_مطفي_ما_بيوقف_الدور() => AssertGivesUpAsync("http://192.0.2.1:5000/api/v1");

    private static async Task AssertGivesUpAsync(string address)
    {
        var api = new ApiClient(new AppConfig { ApiBaseUrl = address });
        var watch = Stopwatch.StartNew();
        var result = await api.SendSaleNowAsync(Sale);
        Assert.True(watch.Elapsed < ApiClient.SaleSendWait + TimeSpan.FromSeconds(3), $"استنى {watch.Elapsed.TotalSeconds:0.0} ثانية");
        Assert.False(result.Success);
        Assert.True(result.IsConnectivityFailure);
    }
}
