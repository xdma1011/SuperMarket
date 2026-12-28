using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SupermarketSystem.Application.Common.Notifications;
using SupermarketSystem.Application.Ordering.UnansweredOrders;

namespace SupermarketSystem.Infrastructure.Services;

/// <summary>كل دقيقة: طلبات الزبائن اللي بلا رد (<see cref="UnansweredOrderAlert"/>) + ملخّص التنبيهات اللي بتستنى + التذكير بالخطير اللي ما انقرأ. المنطق كله بـ<see cref="AlertDigest"/>.</summary>
public sealed class AlertDigestBackgroundService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AlertDigestBackgroundService> _logger;

    public AlertDigestBackgroundService(IServiceScopeFactory scopeFactory, ILogger<AlertDigestBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunAsync(services => services.GetRequiredService<UnansweredOrderAlert>().RunAsync(stoppingToken), "فشل فحص طلبات الزبائن اللي بلا رد.");
            await RunAsync(services => services.GetRequiredService<AlertDigest>().RunAsync(stoppingToken), "فشل إرسال ملخّص التنبيهات.");
        }
    }

    /// <summary>كل شغلة بـscope لحالها: فشل وحدة ما بيوقف التانية ولا الدورات الجاية.</summary>
    private async Task RunAsync(Func<IServiceProvider, Task> work, string failure)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            await work(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "{Failure}", failure);
        }
    }
}
