using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SupermarketSystem.CashierApp.Local;

namespace SupermarketSystem.CashierApp.Services;

/// <summary>DTOs مطابقة حرفيًا لشكل الرد الفعلي من الباك إند (راجع GetCatalogSyncPageQuery.cs وGetCatalogVersionQuery.cs).</summary>
public sealed record CatalogVersionDto(long Version);

public sealed record CatalogSyncUnitDto(
    Guid UnitId, string UnitName, decimal ConversionFactorToBase, bool IsBaseUnit, List<string> Barcodes);

public sealed record CatalogSyncBatchDto(
    Guid BatchId, string BatchNumber, DateOnly? ExpiryDate, decimal QuantityAvailable);

public sealed record CatalogSyncProductDto(
    Guid ProductId, string Name, Guid CategoryId, string CategoryName,
    decimal SellingPrice, bool IsAvailableForSale, bool IsBatchTracked,
    List<CatalogSyncUnitDto> Units, List<CatalogSyncBatchDto> Batches)
{
    /// <summary>عروض الكمية المفعّلة بالفرع اللي لسه ما خلصت (الشغّالة والمجدولة) - 29/9/2026.</summary>
    public List<CatalogSyncPromotionDto>? Promotions { get; init; }
}

/// <summary>مطابق لـCatalogSyncPromotionDto بالباك إند.</summary>
public sealed record CatalogSyncPromotionDto(
    Guid PromotionId, string Title, int BundleQuantity, decimal BundlePrice, decimal? MaxQuantityPerInvoice,
    DateTime StartAtUtc, DateTime EndAtUtc, DateTime CreatedAtUtc);

public sealed record PagedResultDto<T>(List<T> Items, int TotalCount, int PageNumber, int PageSize);

public sealed record StoreBrandingDto(string? StoreName);

public sealed record PaymentSettingsDto(decimal UsdToJodExchangeRate);

/// <summary>مطابق حرفيًا لـReportDiscardedPendingSaleCommand بالباك إند.</summary>
public sealed record ReportDiscardedPendingSaleRequestDto(
    Guid ClientRequestId, Guid BranchId, DateTime CreatedAtLocal, int AttemptCount, string? LastErrorMessage);

public sealed record LogoutRequestDto(string RefreshToken);

/// <summary>مطابق حرفيًا لـCompleteCashClosingCommand بالباك إند.</summary>
public sealed record CompleteCashClosingCountedDetailDto(Guid PaymentMethodId, decimal CountedAmount);

public sealed record CompleteCashClosingRequestDto(
    Guid BranchId, DateOnly BusinessDate, decimal CountedCash, List<CompleteCashClosingCountedDetailDto> CountedDetails,
    // بيعات لسه بالطابور المحلي لحظة التقفيل (بند 23) - معلومة للتفسير بس، بتنذكر بتنبيه الفرق عند الإدارة.
    int PendingSalesCount = 0, decimal PendingSalesAmount = 0m, Guid? ClientRequestId = null);

/// <summary>بس الحقول اللي شاشة الكاشير فعليًا بتعرضها - التفاصيل حسب طريقة الدفع (Details) موجودة بالرد الفعلي بس غير مستخدَمة هون.</summary>
public sealed record CompleteCashClosingResponseDto(Guid CashClosingId, decimal ExpectedCash, decimal CountedCash, decimal Variance);

public sealed record CashClosingResult(bool Success, CompleteCashClosingResponseDto? Response, string? ErrorMessage);

/// <summary>يطابق ClientAppType بالباك إند حرفيًا (Cashier = 1, Admin = 2) - قيمة الـenum لازم تبقى مطابقة، لأنها بتُسلسَل كرقم بالـJSON.</summary>
public enum ClientAppType
{
    Cashier = 1,
    Admin = 2
}

/// <summary>مطابق حرفيًا لـLoginCommand بالباك إند.</summary>
public sealed record LoginRequestDto(
    string Username, string Password, ClientAppType AppType, Guid? BranchId, string? IpAddress, string? DeviceInfo);

/// <summary>مطابق حرفيًا لـLoginResponse بالباك إند.</summary>
public sealed record LoginResponseDto(
    string AccessToken, DateTime AccessTokenExpiresAtUtc, string RefreshToken, DateTime RefreshTokenExpiresAtUtc,
    Guid UserId, string FullName, Guid? BranchId, bool PreviousSessionRevoked);

public sealed record LoginResult(bool Success, LoginResponseDto? Response, string? ErrorMessage);

/// <summary>مطابق حرفيًا لـRefreshTokenResponse بالباك إند.</summary>
public sealed record RefreshTokenResponseDto(
    string AccessToken, DateTime AccessTokenExpiresAtUtc, string RefreshToken, DateTime RefreshTokenExpiresAtUtc);

/// <summary>مطابق حرفيًا لـPaymentMethodDto بالباك إند.</summary>
public sealed record PaymentMethodDto(Guid Id, string Name, bool RequiresExternalReference);

// ══════════════════════════════════════════════════════════════════════
// إرجاع (Returns) وإلغاء بيع (Void) — كانت الشاشتان مفقودتين كليًا من
// تطبيق الكاشير رغم جهوزية الـendpoints بالباك إند (POST /api/v1/returns،
// POST /api/v1/sales/{id}/void) وشمول صلاحيات دور "كاشير" الافتراضي
// لهما (Returns.Process، Sales.Void) — أخطر فجوة وظيفية بالتطبيق قبل هذا
// التعديل: زبون يرجّع صنف، والكاشير ما عنده أي طريقة يسجّلها بالنظام.
//
// عملية عمدية: الإرجاع والإلغاء أونلاين فقط (بخلاف البيع)، بلا طابور
// PendingSale محلي — عمليات أقل تكرارًا وأكثر حساسية، وربطها بنفس آلية
// إعادة المحاولة التلقائية للبيع يعقّد المعالجة بلا فائدة حقيقية هون
// (لو فشل الاتصال، الرسالة توضح ذلك والكاشير يعيد المحاولة يدويًا لما
// يرجع الاتصال - راجع ReturnWindow/VoidSaleWindow).
// ══════════════════════════════════════════════════════════════════════

/// <summary>مطابق حرفيًا لـReturnReason بالـDomain (SupermarketSystem.Domain.Sales.ReturnInvoice) - محلي هون لأن CashierApp ما بيرجع Domain مباشرة.</summary>
public enum ReturnReasonDto
{
    Defective = 1,
    CustomerChangedMind = 2,
    WrongItem = 3,
    Expired = 4,
    Other = 5
}

/// <summary>مطابق حرفيًا لـVoidReason بالـDomain (SupermarketSystem.Domain.Sales.SaleInvoice).</summary>
public enum VoidReasonDto
{
    CashierError = 1,
    CustomerCancelled = 2,
    SystemError = 3,
    Other = 4
}

/// <summary>مطابق حرفيًا لـSaleInvoiceListItemDto (GetSaleInvoicesQuery بالباك إند) - أساس بحث الكاشير عن فاتورة أصلية.</summary>
public sealed record SaleInvoiceListItemDto(
    Guid Id, string InvoiceNumber, int StatusCode, string StatusTitle,
    decimal TotalAmount, decimal TotalReturnedAmount, DateTime CreatedAtUtc,
    string? CustomerName, string? CustomerPhone, string? CashierName = null)
{
    /// <summary>وقت الفاتورة بتوقيت الجهاز - لشاشة بحث الفواتير بالوقت (مقارنة مع تسجيل الكاميرا).</summary>
    public DateTime CreatedAtLocal => DateTime.SpecifyKind(CreatedAtUtc, DateTimeKind.Utc).ToLocalTime();
}

/// <summary>مطابق لـPreparedOrderItemDto بالباك إند (طلبات مساعد الكاشير).</summary>
public sealed record PreparedOrderItemDto(
    Guid ProductId, Guid ProductUnitId, string ProductName, string UnitName, decimal Quantity, decimal UnitPriceSnapshot);

/// <summary>مطابق لـPreparedOrderDto بالباك إند - طلب جاهز جهّزه المساعد من تلفونه، الكاشير بيحاسب عليه.</summary>
public sealed record PreparedOrderDto(
    Guid Id, int TicketNumber, string? Note, string PreparedByName, DateTime CreatedAtUtc,
    decimal EstimatedTotal, List<PreparedOrderItemDto> Items)
{
    public DateTime CreatedAtLocal => DateTime.SpecifyKind(CreatedAtUtc, DateTimeKind.Utc).ToLocalTime();
    public int ItemCount => Items.Count;
    public string Summary => string.Join("، ", Items.Select(i => $"{i.ProductName} × {i.Quantity:0.###}"));
}

public sealed record PreparedOrdersResult(bool Success, List<PreparedOrderDto> Orders, string? ErrorMessage);

/// <summary>مطابق حرفيًا لـSaleInvoiceItemDetailDto (GetSaleInvoiceByIdQuery) - Quantity - QuantityReturned هي الكمية القابلة للإرجاع.</summary>
public sealed record SaleInvoiceItemDetailDto(
    Guid SaleInvoiceItemId, Guid ProductId, string ProductName,
    decimal Quantity, decimal QuantityReturned, decimal UnitPriceSnapshot, decimal LineTotal, decimal NetLineTotal);

/// <summary>مطابق حرفيًا لـSaleInvoiceDetailDto.</summary>
public sealed record SaleInvoiceDetailDto(
    Guid Id, string InvoiceNumber, int StatusCode, string StatusTitle,
    decimal TotalAmount, decimal TotalReturnedAmount, DateTime CreatedAtUtc,
    List<SaleInvoiceItemDetailDto> Items,
    List<RefundableMethodDto>? RefundableByMethod = null,
    decimal RemainingDebt = 0m);

/// <summary>أقصى مبلغ بيترجّع بكل طريقة دفع على الفاتورة.</summary>
public sealed record RefundableMethodDto(Guid PaymentMethodId, string PaymentMethodName, decimal Amount);

public sealed record SaleInvoiceSearchResult(bool Success, PagedResultDto<SaleInvoiceListItemDto>? Response, string? ErrorMessage);

public sealed record SaleInvoiceDetailResult(bool Success, SaleInvoiceDetailDto? Response, string? ErrorMessage);

/// <summary>مطابق حرفيًا لـProcessReturnItemDto بالباك إند.</summary>
public sealed record ProcessReturnItemRequestDto(Guid SaleInvoiceItemId, decimal Quantity);

/// <summary>مطابق حرفيًا لـProcessReturnPaymentDto بالباك إند.</summary>
public sealed record ProcessReturnRefundRequestDto(Guid PaymentMethodId, decimal Amount, string? ExternalReference, Guid ClientRequestId);

/// <summary>مطابق حرفيًا لـProcessReturnCommand بالباك إند.</summary>
public sealed record ProcessReturnRequestDto(
    Guid OriginalSaleInvoiceId, Guid ClientRequestId, ReturnReasonDto Reason, string? Notes,
    List<ProcessReturnItemRequestDto> Items, List<ProcessReturnRefundRequestDto> Refunds);

/// <summary>مطابق حرفيًا لـProcessReturnResponse بالباك إند - OriginalInvoiceNewStatus نص (JsonStringEnumConverter بالباك إند).</summary>
public sealed record ProcessReturnResponseDto(
    Guid ReturnInvoiceId, string InvoiceNumber, decimal TotalAmount, decimal TotalRefundedAmount,
    string OriginalInvoiceNewStatus, bool WasReplay, List<string> ReviewFlags);

public sealed record ProcessReturnResult(bool Success, ProcessReturnResponseDto? Response, string? ErrorMessage);

/// <summary>مطابق حرفيًا لـVoidSaleRequest (السجل الداخلي بـSalesEndpoints.cs) - SaleInvoiceId يجي من المسار لا من الجسم.</summary>
public sealed record VoidSaleRequestDto(VoidReasonDto Reason, string? Notes);

/// <summary>مطابق حرفيًا لـVoidSaleResponse بالباك إند.</summary>
public sealed record VoidSaleResponseDto(
    Guid SaleInvoiceId, string InvoiceNumber, int StockMovementsReversed, int PaymentsReversed, decimal CashReturnedToDrawer);

public sealed record VoidSaleResult(bool Success, VoidSaleResponseDto? Response, string? ErrorMessage);

/// <summary>طرق تحقق الشريك بالكاشير (يوزر وكلمة سر دايمًا؛ تلغرام والباركود حسب الإعدادات).</summary>
public sealed record PartnerVerificationOptionsDto(bool PasswordEnabled, bool TelegramOtpEnabled, bool BarcodeEnabled, List<OtpPartnerDto> OtpPartners);

public sealed record OtpPartnerDto(Guid PartnerId, string FullName);

/// <summary>GET /sales/credit-customer — الزبون المسجّل برقمه ودينه الحالي (قبل البيع بالدين).</summary>
public sealed record CreditCustomerDto(Guid CustomerId, string FullName, string? Phone, decimal CurrentDebt, int UnpaidInvoiceCount);

/// <summary>
/// أبسط عميل ممكن — ميثودان أصليان (SendPendingSaleAsync) + ميثودا
/// مزامنة الكتالوج المضافتان هون.
/// </summary>
public sealed class ApiClient
{
    /// <summary>
    /// رسالة الخطأ العربية من رد السيرفر (حقل "detail") بدل JSON خام - كانت الشاشة تعرض
    /// {"type":...,"title":...,"detail":...} كامل للكاشير.
    /// </summary>
    private static string ServerError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("detail", out var detail)
                && detail.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(detail.GetString()))
            {
                return detail.GetString()!;
            }
        }
        catch (JsonException)
        {
        }

        return string.IsNullOrWhiteSpace(body) ? "رفض السيرفر الطلب بلا تفاصيل." : body;
    }

    private readonly HttpClient _http;

    /// <summary>
    /// تُستخدم بس لطلبات الإرجاع/الإلغاء الصادرة (POST) - تحتاج تحويل
    /// الـenum لنص ("Defective" لا 1)، لأن الباك إند مسجِّل JsonStringEnumConverter
    /// عالميًا (راجع تعليق مطابق بـProgram.cs) وبيتوقع نفس اسم عضو
    /// الـenum بالـC# حرفيًا. camelCase لبقية الحقول - نفس نمط JsonOptions
    /// بـSaleWindow.xaml.cs.
    /// </summary>
    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Uri _baseAddress;

    public ApiClient(AppConfig config)
    {
        _baseAddress = new Uri(config.ApiBaseUrl.TrimEnd('/') + "/");
        _http = new HttpClient(new TokenRefreshHandler(this) { InnerHandler = new HttpClientHandler() }) { BaseAddress = _baseAddress };
        // نسخة التطبيق للسيرفر (2-أ بند 2): نسخة أقدم من Cashier.MinimumVersion = رد 426 "حدّث البرنامج" بدل رفض غامض.
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Client-App", "Cashier");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Client-Version", AppVersion);
        if (!string.IsNullOrWhiteSpace(config.AccessToken))
        {
            SetAccessToken(config.AccessToken);
        }
    }

    // ===== التوكن وتجديده (29/9/2026) =====
    // توكن الوصول عمره 15 دقيقة، والكاشير ما كان يجدّده أبدًا: بعد ربع ساعة من الدخول كل بيعة/مزامنة بتاخد 401
    // (البيعات بتضل بالطابور بس ما بتوصل). هلق: أي 401 على طلب عادي = تجديد بالـrefresh token وإعادة الطلب مرة؛
    // لو السيرفر رفض التجديد نفسه (الجلسة انلغت من الإدارة، المستخدم انوقف، أو الـrefresh خلص) = SessionEnded،
    // والتطبيق بيرجع لشاشة الدخول. انقطاع نت وقت التجديد ما بيطلّع حدا - بنرجّع الـ401 وبنجرّب المرة الجاية.

    public string? AccessToken { get; private set; }
    public string? RefreshToken { get; private set; }

    /// <summary>نسخة التطبيق (من الـcsproj) - بتنبعت بترويسة X-Client-Version.</summary>
    public static string AppVersion { get; } =
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// السيرفر رد 426 (نسخة هالكاشير أقدم من الحد الأدنى): الوسيط = رسالة السيرفر العربية. بيتطلّق مع كل رد 426 - المستقبِل مسؤول
    /// يعرضه مرة وحدة بس.
    /// </summary>
    public event EventHandler<string>? UpdateRequired;

    /// <summary>بعد كل تجديد ناجح - AuthSession بتتحدّث منها (عشان الخروج يبعت الـrefresh token الجديد).</summary>
    public event EventHandler<RefreshTokenResponseDto>? TokensRefreshed;

    /// <summary>السيرفر رفض تجديد الجلسة - مرة وحدة لكل جلسة.</summary>
    public event EventHandler? SessionEnded;

    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private bool _sessionEndedRaised;

    /// <summary>يُستدعى بعد نجاح تسجيل الدخول - كل طلب بعد هيك بيحمل التوكن تلقائيًا (بلا تجديد تلقائي).</summary>
    public void SetAccessToken(string accessToken) => SetTokens(accessToken, RefreshToken);

    /// <summary>بعد الدخول: التوكن + الـrefresh token (للتجديد التلقائي).</summary>
    public void SetTokens(string accessToken, string? refreshToken)
    {
        AccessToken = accessToken;
        RefreshToken = refreshToken;
        _sessionEndedRaised = false;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    public void ClearTokens()
    {
        AccessToken = null;
        RefreshToken = null;
        _http.DefaultRequestHeaders.Authorization = null;
    }

    internal enum RefreshOutcome { Refreshed, AlreadyRefreshed, Rejected, Unavailable }

    /// <summary>تجديد واحد بنفس اللحظة - طلبات متوازية أخدت 401 بنفس التوكن بتستنى نفس التجديد.</summary>
    internal async Task<RefreshOutcome> RefreshAfterUnauthorizedAsync(string? tokenUsed, CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            if (AccessToken is not null && tokenUsed is not null && AccessToken != tokenUsed)
            {
                return RefreshOutcome.AlreadyRefreshed;
            }

            if (RefreshToken is not { } refreshToken)
            {
                return RefreshOutcome.Unavailable;
            }

            HttpResponseMessage response;
            try
            {
                // HttpClient منفصل بلا معالج التجديد - ما بدنا تجديد جوّا تجديد.
                using var raw = new HttpClient { BaseAddress = _baseAddress };
                response = await raw.PostAsJsonAsync("auth/refresh", new LogoutRequestDto(refreshToken), cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return RefreshOutcome.Unavailable;
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    var tokens = await response.Content.ReadFromJsonAsync<RefreshTokenResponseDto>(cancellationToken: cancellationToken);
                    if (tokens is null)
                    {
                        return RefreshOutcome.Unavailable;
                    }

                    AccessToken = tokens.AccessToken;
                    RefreshToken = tokens.RefreshToken;
                    _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
                    TokensRefreshed?.Invoke(this, tokens);
                    return RefreshOutcome.Refreshed;
                }

                if ((int)response.StatusCode is 400 or 401 or 403)
                {
                    if (!_sessionEndedRaised)
                    {
                        _sessionEndedRaised = true;
                        SessionEnded?.Invoke(this, EventArgs.Empty);
                    }

                    return RefreshOutcome.Rejected;
                }

                return RefreshOutcome.Unavailable;
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>
    /// 401 على طلب عادي = تجديد وإعادة الطلب مرة وحدة بالتوكن الجديد. طلبات الدخول/التجديد/الخروج نفسها برّا.
    /// المحتوى بينحفظ بالذاكرة قبل الإرسال عشان يتبعت مرة تانية.
    /// </summary>
    private sealed class TokenRefreshHandler : DelegatingHandler
    {
        private readonly ApiClient _owner;

        public TokenRefreshHandler(ApiClient owner) => _owner = owner;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            var isAuthCall = path.Contains("/auth/login", StringComparison.OrdinalIgnoreCase)
                             || path.Contains("/auth/refresh", StringComparison.OrdinalIgnoreCase)
                             || path.Contains("/auth/logout", StringComparison.OrdinalIgnoreCase);

            if (request.Content is not null && !isAuthCall)
            {
                await request.Content.LoadIntoBufferAsync();
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == (HttpStatusCode)426)
            {
                await response.Content.LoadIntoBufferAsync();
                _owner.UpdateRequired?.Invoke(_owner, ServerError(await response.Content.ReadAsStringAsync(cancellationToken)));
                return response;
            }

            if (response.StatusCode != HttpStatusCode.Unauthorized || isAuthCall || _owner.RefreshToken is null)
            {
                return response;
            }

            var outcome = await _owner.RefreshAfterUnauthorizedAsync(request.Headers.Authorization?.Parameter, cancellationToken);
            if (outcome is not (RefreshOutcome.Refreshed or RefreshOutcome.AlreadyRefreshed) || _owner.AccessToken is null)
            {
                return response;
            }

            var retry = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };
            foreach (var header in request.Headers.Where(h => !h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
            {
                retry.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _owner.AccessToken);
            if (request.Content is not null)
            {
                var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                retry.Content = new ByteArrayContent(bytes);
                foreach (var header in request.Content.Headers)
                {
                    retry.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            response.Dispose();
            return await base.SendAsync(retry, cancellationToken);
        }
    }

    /// <summary>
    /// POST /auth/login مباشرة — بلا صلاحية مسبقة، هذا الـendpoint اللي
    /// يعطي التوكن نفسه. لا Idempotency هون (تسجيل الدخول عملية طبيعية
    /// تتكرر)، بخلاف عمليات البيع.
    /// </summary>
    public async Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken)
    {
        try
        {
            var request = new LoginRequestDto(username, password, ClientAppType.Cashier, BranchId: null, IpAddress: null, DeviceInfo: Environment.MachineName);
            var response = await _http.PostAsJsonAsync("auth/login", request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<LoginResponseDto>(cancellationToken: cancellationToken);
                return body is null
                    ? new LoginResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new LoginResult(true, body, null);
            }

            // نسخة قديمة (426): رسالة السيرفر "حدّث البرنامج" مش "كلمة السر غلط" (انمسك بالتست 8/10/2026 - كان الكاشير يشوف
            // الاثنين سوا: نافذة "حدّث" + "اسم المستخدم أو كلمة السر غير صحيحة" تحت).
            if (response.StatusCode == (HttpStatusCode)426)
            {
                return new LoginResult(false, null, ServerError(await response.Content.ReadAsStringAsync(cancellationToken)));
            }

            // رسالة فشل واحدة عامة بقصد (راجع تعليق LoginResponse بالباك إند:
            // "مبدأ حاكم: رسالة فشل واحدة لكل الأسباب") - لا نميّز هون بين
            // خطأ اسم مستخدم أو كلمة سر، نفس فلسفة الباك إند بالضبط.
            return new LoginResult(false, null, "اسم المستخدم أو كلمة السر غير صحيحة.");
        }
        catch (Exception ex)
        {
            return new LoginResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// خروج طوعي - POST /auth/logout (AllowAnonymous بالباك إند، بلا
    /// حاجة توكن). أفضل-محاولة عمدًا: فشلها (نت مقطوع مثلًا) ما يمنع
    /// الخروج المحلي - الجلسة بالذاكرة بتُمسح بكل الأحوال من الطرف
    /// اللي بينادي هالميثود (LoginWindow جديدة = جلسة نظيفة تلقائيًا).
    /// </summary>
    public async Task<bool> LogoutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("auth/logout", new LogoutRequestDto(refreshToken), cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// POST /cash-closings - يحتاج صلاحية CashClosing.Manage (كاشير عادي
    /// ما عنده هذه الصلاحية افتراضيًا، مقصود - الشاشة اللي بتنادي هالميثود
    /// محمية بباسوورد الأدمن المحلي، راجع CashClosingWindow).
    /// </summary>
    public async Task<CashClosingResult> CompleteCashClosingAsync(
        Guid branchId, DateOnly businessDate, decimal countedCash,
        List<CompleteCashClosingCountedDetailDto> countedDetails, CancellationToken cancellationToken,
        int pendingSalesCount = 0, decimal pendingSalesAmount = 0m, Guid? clientRequestId = null)
    {
        try
        {
            var request = new CompleteCashClosingRequestDto(
                branchId, businessDate, countedCash, countedDetails, pendingSalesCount, pendingSalesAmount, clientRequestId);
            var response = await _http.PostAsJsonAsync("cash-closings", request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<CompleteCashClosingResponseDto>(cancellationToken: cancellationToken);
                return body is null
                    ? new CashClosingResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new CashClosingResult(true, body, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new CashClosingResult(false, null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new CashClosingResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// زر "فتح الصندوق": بيسجّل فتح الدرج بلا بيع بالسيرفر (POST /cash-drawer/open-events). تسجيل بس -
    /// ما بيفتح درج حقيقي. أونلاين بس حاليًا: بلا اتصال بيرجع فشل والكاشير بيشوف السبب.
    /// </summary>
    /// <summary>clientRequestId/occurredAtUtc: فتحة محفوظة محليًا (DrawerOpenQueue) - إعادة الإرسال آمنة، والوقت وقت الفتح الفعلي.</summary>
    public async Task<(bool Success, string? ErrorMessage)> RecordDrawerOpenAsync(
        Guid branchId, string? reason, Guid? clientRequestId, DateTime? occurredAtUtc, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("cash-drawer/open-events",
                new { branchId, reason, clientRequestId, occurredAtUtc }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return (true, null);
            }

            return (false, ServerError(await response.Content.ReadAsStringAsync(cancellationToken)));
        }
        catch (Exception ex)
        {
            return (false, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// وقت السيرفر الحالي (UTC) لضبط الساعة الموثوقة (TrustedClock، بند 22). GET /system/time-settings (بلا دخول).
    /// بيصحّح بنصف زمن الرحلة (الرد وصل بعد نص الرحلة تقريبًا). null = السيرفر مش متاح أو رد غير متوقع.
    /// </summary>
    public async Task<DateTime?> GetServerUtcNowAsync(CancellationToken cancellationToken)
    {
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var response = await _http.GetAsync("system/time-settings", cancellationToken);
            stopwatch.Stop();
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (!doc.RootElement.TryGetProperty("serverUtcNow", out var element) || !element.TryGetDateTime(out var serverUtc))
            {
                return null;
            }

            return DateTime.SpecifyKind(serverUtc, DateTimeKind.Utc) + stopwatch.Elapsed / 2;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>طرق الدفع نادرًا ما تتغيّر - تُجلب مرة بالذاكرة بعد الدخول، بلا حاجة لآلية مزامنة كاملة.</summary>
    public async Task<List<PaymentMethodDto>> GetPaymentMethodsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _http.GetFromJsonAsync<List<PaymentMethodDto>>("payment-methods", cancellationToken);
            return result ?? new List<PaymentMethodDto>();
        }
        catch
        {
            return new List<PaymentMethodDto>();
        }
    }

    /// <summary>استعلام خفيف جدًا — يُستدعى بشكل متكرر (كل SyncIntervalSeconds) ليقرر هل يحتاج مزامنة فعلية.</summary>
    public async Task<long?> GetCatalogVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _http.GetFromJsonAsync<CatalogVersionDto>("cashier-sync/catalog-version", cancellationToken);
            return result?.Version;
        }
        catch
        {
            // فشل الاتصال (نت مقطوع) - يرجع null، الطالب (CatalogSyncService)
            // بيتعامل معها كـ"تخطَّ هالدورة"، لا خطأ يوقف التطبيق.
            return null;
        }
    }

    public async Task<StoreBrandingDto?> GetStoreBrandingAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _http.GetFromJsonAsync<StoreBrandingDto>("cashier-sync/store-branding", cancellationToken);
        }
        catch
        {
            // بلا اتصال - الطالب بيرجع للنسخة المخزَّنة محليًا (راجع StoreBrandingCache).
            return null;
        }
    }

    public async Task<PaymentSettingsDto?> GetPaymentSettingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _http.GetFromJsonAsync<PaymentSettingsDto>("cashier-sync/payment-settings", cancellationToken);
        }
        catch
        {
            // بلا اتصال - الطالب بيرجع للنسخة المخزَّنة محليًا (راجع PaymentSettingsCache).
            return null;
        }
    }

    public async Task<PagedResultDto<CatalogSyncProductDto>?> GetCatalogSyncPageAsync(
        Guid branchId, int pageNumber, int pageSize, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"cashier-sync/catalog-page?branchId={branchId}&pageNumber={pageNumber}&pageSize={pageSize}";
            return await _http.GetFromJsonAsync<PagedResultDto<CatalogSyncProductDto>>(url, cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// يبعت جسم البيع المخزَّن محليًا كما هو (JSON خام) لـPOST /sales.
    /// نفس ClientRequestId المخزَّن أصلًا بالـPayload — لو الطلب انبعت
    /// قبل ونجح فعليًا بس الرد ضاع، السيرفر بيرجّع WasReplay=true بدل
    /// ما يسجّل بيع مكرَّر.
    /// </summary>
    /// <summary>
    /// IsConnectivityFailure يفرّق بين حالتين مختلفتين تمامًا لازم يتعامل
    /// معهم PendingSaleSyncService بشكل مختلف:
    ///   - استثناء (نت مقطوع كليًا، السيرفر مو راد أصلًا) → true. باقي
    ///     الطابور غالبًا رح يفشل لنفس السبب، فمعنى تكمل تجرّب كل وحدة
    ///     صفر - وقف الدفعة كاملة أذكى.
    ///   - رد فعلي من السيرفر برفض (400/401/409...) → false. هاي مشكلة
    ///     خاصة بهاي الفاتورة بالذات (منتج انحذف، خطأ مصادقة، تعارض) -
    ///     باقي الطابور ممكن يكون سليم تمامًا، ما في مبرر يتعطّل بسببها.
    /// </summary>
    public async Task<PendingSaleSendResult> SendPendingSaleAsync(PendingSale pendingSale, CancellationToken cancellationToken)
    {
        try
        {
            var content = new StringContent(pendingSale.RequestPayloadJson, System.Text.Encoding.UTF8, "application/json");
            var response = await _http.PostAsync("sales", content, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new PendingSaleSendResult(Success: true, ErrorMessage: null, IsConnectivityFailure: false);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new PendingSaleSendResult(Success: false, ErrorMessage: ServerError(body), IsConnectivityFailure: false);
        }
        catch (Exception ex)
        {
            return new PendingSaleSendResult(Success: false, ErrorMessage: ex.Message, IsConnectivityFailure: true);
        }
    }

    /// <summary>أقصى انتظار لإرسال البيعة والزبون واقف.</summary>
    public static readonly TimeSpan SaleSendWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// إرسال البيعة لحظة البيع بلا ما يوقف الدور: جهاز السيرفر مطفي = ويندوز بيستنى ~21 ثانية، وسيرفر معلّق = 100 ثانية، وزر "إتمام
    /// البيع" كان يضل مقفول والإيصال ما بيطلع كل هالوقت (25/12/2026). بعد الحد البيعة بتنحسب "بالطابور" (محفوظة من قبل) والمزامنة بتبعتها
    /// بنفس المفتاح. عمدًا بلا إلغاء للطلب: إلغاء بنص تجديد التوكن بيضيّع الـrefresh token الجديد وبيطلّع الكاشير من الجلسة.
    /// </summary>
    public async Task<PendingSaleSendResult> SendSaleNowAsync(PendingSale pendingSale)
    {
        var sending = SendPendingSaleAsync(pendingSale, CancellationToken.None);
        return await Task.WhenAny(sending, Task.Delay(SaleSendWait)) == sending
            ? await sending
            : new PendingSaleSendResult(Success: false, ErrorMessage: "السيرفر تأخر بالرد - البيعة محفوظة وبتنبعت لحالها.", IsConnectivityFailure: true);
    }

    /// <summary>
    /// POST /cashier-sync/report-discarded-pending-sale — أفضل-محاولة صريحة
    /// (راجع PendingQueueWindow.DiscardButton_Click): تُستدعى *قبل* الحذف
    /// المحلي، بس فشلها (أوفلاين فعليًا) ما يمنع الحذف المحلي من الصير -
    /// هذا الميثود بيرجّع bool فقط، بلا استثناء يوصل للمستدعي إطلاقًا.
    /// </summary>
    public async Task<bool> ReportDiscardedPendingSaleAsync(PendingSale pendingSale, CancellationToken cancellationToken)
    {
        try
        {
            var request = new ReportDiscardedPendingSaleRequestDto(
                pendingSale.ClientRequestId, pendingSale.BranchId, pendingSale.CreatedAtLocal,
                pendingSale.AttemptCount, pendingSale.LastErrorMessage);

            var response = await _http.PostAsJsonAsync("cashier-sync/report-discarded-pending-sale", request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            // بلا اتصال أو رفض من السيرفر - الحذف المحلي بيصير بكل الأحوال
            // (راجع PendingQueueWindow)، هذا مجرد أفضل-محاولة للإشعار.
            return false;
        }
    }

    /// <summary>
    /// فحص اتصال فعلي بالسيرفر — GET /health (بلا توكن، مفعّلة AllowAnonymous
    /// بالباك إند). مهلة قصيرة عمدًا (3 ثواني): هدف هالفحص تفعيل/تعطيل زر
    /// "مزامنة الآن" بالواجهة، مو انتظار طويل. NetworkInterface.GetIsNetworkAvailable
    /// كان بيتحقق بس من وجود كرت شبكة فعّال، لا اتصال فعلي بالسيرفر - هيك
    /// أدق: بيتأكد فعلًا إنه ممكن نوصل للباك إند.
    /// </summary>
    public async Task<bool> IsServerReachableAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            // مسار مطلق من جذر الدومين (/health) عمدًا - لا health/ نسبي:
            // _http.BaseAddress منتهٍ بـ/api/v1/، بينما endpoint الصحة
            // بالباك إند مسجَّل على /health مباشرة (بلا بادئة api/v1، راجع
            // Program.cs) - نسبي كان بيطلب /api/v1/health (404) دائمًا،
            // ويعرض "بلا اتصال" حتى لو السيرفر شغّال فعليًا.
            var response = await _http.GetAsync("/health", linkedCts.Token);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// POST /purchase-invoices/drafts/from-image — يحتاج صلاحية
    /// Purchasing.CreateDraft بس (موجودة افتراضيًا لدور الكاشير بالباك
    /// إند)، لا Purchasing.Create. الرد نفسه (مسودة كاملة) ما بيهمّنا هون
    /// - الكاشير ما بيراجع، بس بيتأكد النجاح أو الفشل.
    /// </summary>
    public async Task<UploadInvoiceDraftResult> UploadPurchaseInvoiceDraftAsync(
        Guid branchId, byte[] imageBytes, string fileName, string contentType,
        decimal? paidNowAmount, Guid? paidNowPaymentMethodId, CancellationToken cancellationToken, Guid? clientRequestId = null)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            using var fileContent = new ByteArrayContent(imageBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "image/jpeg" : contentType);
            content.Add(fileContent, "file", fileName);

            var query = $"purchase-invoices/drafts/from-image?branchId={branchId}";
            if (paidNowAmount is { } amount && paidNowPaymentMethodId is { } methodId)
            {
                query += $"&paidNowAmount={amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}&paidNowPaymentMethodId={methodId}";
            }

            if (clientRequestId is { } requestId)
            {
                query += $"&clientRequestId={requestId}";
            }

            var response = await _http.PostAsync(query, content, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new UploadInvoiceDraftResult(true, null);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new UploadInvoiceDraftResult(false, ServerError(body));
        }
        catch (Exception ex)
        {
            return new UploadInvoiceDraftResult(false, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// GET /sales?search=... — أساس شاشتَي الإرجاع والإلغاء: البحث يغطّي
    /// رقم الفاتورة ورقم هاتف/اسم الزبون معًا (راجع GetSaleInvoicesHandler
    /// بالباك إند). branchId يُمرَّر لو الجلسة مربوطة بفرع - يقصر البحث
    /// على فواتير نفس الفرع فقط (كاشير فرع ما يقدر يرجّع/يلغي فاتورة فرع تاني).
    /// </summary>
    public async Task<SaleInvoiceSearchResult> SearchSaleInvoicesAsync(string searchTerm, Guid? branchId, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"sales?pageNumber=1&pageSize=20&search={Uri.EscapeDataString(searchTerm)}";
            if (branchId is { } b)
            {
                url += $"&branchId={b}";
            }

            var response = await _http.GetAsync(url, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<PagedResultDto<SaleInvoiceListItemDto>>(cancellationToken: cancellationToken);
                return body is null
                    ? new SaleInvoiceSearchResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new SaleInvoiceSearchResult(true, body, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new SaleInvoiceSearchResult(false, null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new SaleInvoiceSearchResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// GET /sales?fromUtc&amp;toUtc&amp;productSearch — بحث الفواتير بالتاريخ والساعة والدقيقة (28/9/2026): صاحب
    /// المحل بيرجع لتسجيل الكاميرا وبدو يتأكد هل صنف فات بالفاتورة. productSearch اختياري (اسم أو باركود).
    /// </summary>
    public async Task<SaleInvoiceSearchResult> SearchSaleInvoicesByTimeAsync(
        Guid? branchId, DateTime fromUtc, DateTime toUtc, string? productSearch, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"sales?pageNumber=1&pageSize=100" +
                      $"&fromUtc={Uri.EscapeDataString(fromUtc.ToString("o", CultureInfo.InvariantCulture))}" +
                      $"&toUtc={Uri.EscapeDataString(toUtc.ToString("o", CultureInfo.InvariantCulture))}";
            if (branchId is { } b)
            {
                url += $"&branchId={b}";
            }

            if (!string.IsNullOrWhiteSpace(productSearch))
            {
                url += $"&productSearch={Uri.EscapeDataString(productSearch.Trim())}";
            }

            var response = await _http.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<PagedResultDto<SaleInvoiceListItemDto>>(cancellationToken: cancellationToken);
                return body is null
                    ? new SaleInvoiceSearchResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new SaleInvoiceSearchResult(true, body, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new SaleInvoiceSearchResult(false, null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new SaleInvoiceSearchResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// POST /partner-withdrawals/verified — سحب شريك من الصندوق بتحقق هويته والكاشير داخل بحسابه: يوزره وكلمة سره،
    /// أو كود تلغرام (otpChallengeId + otpCode)، أو باركوده الشخصي. أونلاين بس. بيرجّع اسم الشريك ورصيده بعد السحب.
    /// </summary>
    public async Task<(bool Success, string? PartnerName, decimal? NewBalance, string? ErrorMessage)> RecordVerifiedPartnerWithdrawalAsync(
        Guid branchId, string? username, string? password, decimal amount, string? notes, Guid clientRequestId, CancellationToken cancellationToken,
        Guid? otpChallengeId = null, string? otpCode = null, string? barcode = null)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("partner-withdrawals/verified",
                new { branchId, username, password, amount, notes, clientRequestId, otpChallengeId, otpCode, barcode }, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (false, null, null, ServerError(body));
            }

            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return (true, root.GetProperty("partnerName").GetString(), root.GetProperty("newBalance").GetDecimal(), null);
        }
        catch (Exception ex)
        {
            return (false, null, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>GET /partner-withdrawals/verification-options — طرق تحقق الشريك المفعّلة من الإعدادات (null = ما في نت).</summary>
    public async Task<PartnerVerificationOptionsDto?> GetPartnerVerificationOptionsAsync(Guid branchId, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.GetAsync($"partner-withdrawals/verification-options?branchId={branchId}", cancellationToken);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<PartnerVerificationOptionsDto>(cancellationToken: cancellationToken)
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>POST /partner-withdrawals/otp — كود تلغرام للشريك لسحب مبلغ محدد (صالح 5 دقايق ولنفس المبلغ بس).</summary>
    public async Task<(Guid? ChallengeId, string? ErrorMessage)> RequestPartnerOtpAsync(
        Guid branchId, Guid partnerId, decimal amount, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("partner-withdrawals/otp", new { branchId, partnerId, amount }, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, ServerError(body));
            }

            using var document = JsonDocument.Parse(body);
            return (document.RootElement.GetProperty("challengeId").GetGuid(), null);
        }
        catch (Exception ex)
        {
            return (null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>GET /prepared-orders — الطلبات الجاهزة من مساعد الكاشير (أونلاين بس - بلا نت، الكاشير بيضرب الأصناف عادي).</summary>
    public async Task<PreparedOrdersResult> GetOpenPreparedOrdersAsync(Guid? branchId, CancellationToken cancellationToken)
    {
        try
        {
            var url = branchId is { } b ? $"prepared-orders?branchId={b}" : "prepared-orders";
            var response = await _http.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<List<PreparedOrderDto>>(cancellationToken: cancellationToken);
                return new PreparedOrdersResult(true, body ?? new List<PreparedOrderDto>(), null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new PreparedOrdersResult(false, new List<PreparedOrderDto>(), ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new PreparedOrdersResult(false, new List<PreparedOrderDto>(), $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>POST /prepared-orders/{id}/cancel — الزبون فلّ أو الطلب انضرب بالغلط.</summary>
    public async Task<(bool Success, string? ErrorMessage)> CancelPreparedOrderAsync(Guid preparedOrderId, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.PostAsync($"prepared-orders/{preparedOrderId}/cancel", content: null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return (true, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return (false, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return (false, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// GET /sales/credit-customer?phone= — البيع بالدين (29/9/2026): تأكيد الزبون المسجّل برقمه ودينه الحالي قبل البيع.
    /// أونلاين بس - البيع بالدين لازم زبون مسجّل بالسيرفر (مش مجرد رقم).
    /// </summary>
    public async Task<(CreditCustomerDto? Customer, string? ErrorMessage)> LookupCreditCustomerAsync(string phone, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.GetAsync($"sales/credit-customer?phone={Uri.EscapeDataString(phone)}", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var customer = await response.Content.ReadFromJsonAsync<CreditCustomerDto>(cancellationToken: cancellationToken);
                return customer is null ? (null, "رد غير متوقع من السيرفر.") : (customer, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return (null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return (null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>GET /sales/{id} — تفاصيل الفاتورة كاملة بأصنافها، أساس اختيار كمية الإرجاع لكل سطر.</summary>
    public async Task<SaleInvoiceDetailResult> GetSaleInvoiceByIdAsync(Guid saleInvoiceId, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.GetAsync($"sales/{saleInvoiceId}", cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<SaleInvoiceDetailDto>(cancellationToken: cancellationToken);
                return body is null
                    ? new SaleInvoiceDetailResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new SaleInvoiceDetailResult(true, body, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new SaleInvoiceDetailResult(false, null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new SaleInvoiceDetailResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// POST /api/v1/returns — يحرس الكمية ذريًا بالباك إند، يرجّع البضاعة
    /// للمخزون، ويسجّل الاسترجاع - كله بمعاملة واحدة (راجع ProcessReturnHandler).
    /// عملية أونلاين فقط، بلا طابور محلي (راجع تعليق أعلى الملف).
    /// </summary>
    public async Task<ProcessReturnResult> ProcessReturnAsync(ProcessReturnRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("returns", request, RequestJsonOptions, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<ProcessReturnResponseDto>(cancellationToken: cancellationToken);
                return body is null
                    ? new ProcessReturnResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new ProcessReturnResult(true, body, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new ProcessReturnResult(false, null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new ProcessReturnResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }

    /// <summary>
    /// POST /api/v1/sales/{id}/void — الفاتورة تبقى محفوظة بحالة Voided،
    /// ويُعكس المخزون والدفعات وحركات الدرج بمعاملة واحدة (راجع VoidSaleHandler).
    /// عملية أونلاين فقط، بلا طابور محلي.
    /// </summary>
    public async Task<VoidSaleResult> VoidSaleAsync(Guid saleInvoiceId, VoidSaleRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _http.PostAsJsonAsync($"sales/{saleInvoiceId}/void", request, RequestJsonOptions, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<VoidSaleResponseDto>(cancellationToken: cancellationToken);
                return body is null
                    ? new VoidSaleResult(false, null, "رد غير متوقَّع من السيرفر.")
                    : new VoidSaleResult(true, body, null);
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return new VoidSaleResult(false, null, ServerError(errorBody));
        }
        catch (Exception ex)
        {
            return new VoidSaleResult(false, null, $"تعذّر الاتصال بالسيرفر: {ex.Message}");
        }
    }
}

public sealed record PendingSaleSendResult(bool Success, string? ErrorMessage, bool IsConnectivityFailure);
public sealed record UploadInvoiceDraftResult(bool Success, string? ErrorMessage);
