using SupermarketSystem.Application.Search;

namespace SupermarketSystem.API.Endpoints;

public static class SearchEndpoints
{
    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        // بلا صلاحية واحدة: كل قسم جوّا بيتفحص بصلاحية صفحته.
        app.MapGet("/api/v1/search", async (string? q, bool? documents, GlobalSearchHandler handler, CancellationToken cancellationToken) =>
                Results.Ok(await handler.HandleAsync(new GlobalSearchQuery(q, documents ?? false), cancellationToken)))
            .WithName("GlobalSearch")
            .WithTags("Search")
            .WithSummary("بحث عام بكل النظام. documents=true للفواتير والمستندات. النتائج حسب صلاحيات المستخدم.")
            .Produces<GlobalSearchResponse>(StatusCodes.Status200OK);
        return app;
    }
}
