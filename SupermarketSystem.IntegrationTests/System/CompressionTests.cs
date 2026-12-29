using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SupermarketSystem.IntegrationTests.Compression;

/// <summary>ضغط الردود (29/12/2026): نفس البيانات بالزبط، وبس للي بيطلبه.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class CompressionTests : IntegrationTestBase
{
    public CompressionTests(DatabaseFixture fixture) : base(fixture) { }

    private static async Task<(string? Encoding, string Text, int Bytes)> GetAsync(HttpClient client, string url, string? accept)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", accept);
        }

        var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var encoding = response.Content.Headers.ContentEncoding.SingleOrDefault();
        await using var raw = new MemoryStream(bytes);
        await using Stream body = encoding switch
        {
            "gzip" => new GZipStream(raw, CompressionMode.Decompress),
            "br" => new BrotliStream(raw, CompressionMode.Decompress),
            _ => raw
        };
        using var reader = new StreamReader(body, Encoding.UTF8);
        return (encoding, await reader.ReadToEndAsync(), bytes.Length);
    }

    [Fact]
    public async Task الرد_المضغوط_نفس_العادي_وأصغر_واللي_ما_بيطلبه_بياخده_عادي()
    {
        var admin = await CreateAuthenticatedClientAsync();
        const string url = "/api/v1/users/roles";
        var plain = await GetAsync(admin, url, accept: null);
        Assert.Null(plain.Encoding);
        Assert.NotEqual(0, JsonDocument.Parse(plain.Text).RootElement.GetArrayLength());

        foreach (var accept in new[] { "gzip", "br" })
        {
            var packed = await GetAsync(admin, url, accept);
            Assert.Equal(accept, packed.Encoding);
            Assert.Equal(plain.Text, packed.Text);
        }

        var swagger = await GetAsync(admin, "/swagger/v1/swagger.json", "gzip");
        Assert.True(swagger.Bytes * 4 < Encoding.UTF8.GetByteCount(swagger.Text), $"{swagger.Bytes}");
    }

    [Fact]
    public async Task رسالة_الخطأ_بتوصل_مقروءة_وهي_مضغوطة()
    {
        var admin = await CreateAuthenticatedClientAsync();
        var error = await GetAsync(admin, $"/api/v1/sales/{Guid.NewGuid()}", "gzip");
        Assert.Equal("gzip", error.Encoding);
        Assert.Equal((int)HttpStatusCode.NotFound, JsonDocument.Parse(error.Text).RootElement.GetProperty("status").GetInt32());
    }
}
