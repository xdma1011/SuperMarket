using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SupermarketSystem.Application.Common.Notifications;

namespace SupermarketSystem.Infrastructure.Services;

/// <summary>كل دقيقة: ملخّص التنبيهات اللي بتستنى + التذكير بالخطير اللي ما انقرأ. المنطق كله بـ<see cref="AlertDigest"/>.</summary>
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
            try
            {
                using var scope = _scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<AlertDigest>().RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "فشل إرسال ملخّص التنبيهات.");
            }
        }
    }
}
