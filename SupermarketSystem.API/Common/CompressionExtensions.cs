using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace SupermarketSystem.API.Common;

/// <summary>
/// ضغط الردود (29/12/2026) بمكتبة ASP.NET المدمجة (بلا حزمة جديدة، §1.2). كتالوج 4,000 صنف: 2.3 ميجا ← ثلث ميجا. المتصفح وFlutter
/// بيطلبوه وبيفكّوه لحالهم، واللي ما بيطلبه بياخد الرد عادي. نصوص بس (JSON وأخواته): النسخ الاحتياطية والصور مضغوطة أصلًا.
/// </summary>
public static class CompressionExtensions
{
    public static IServiceCollection AddAppCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            // على HTTPS كمان: خطر BREACH محتاج متصفح بيبعت هوية المستخدم لحاله (كوكيز)، وعنا التوكن بيتبعت بالـheader من التطبيق نفسه.
            options.EnableForHttps = true;
            options.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, "application/problem+json"];
        });
        // انقاسوا على الكتالوج الفعلي (2,369 كيلو): brotli بـFastest طلع 638 لأن الـJSON بينبعت قطع صغيرة، وبـOptimal 332 بنفس الوقت. gzip: 417.
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        return services;
    }
}
