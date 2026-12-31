using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PrescriptionManagement.Api.Tests;

public sealed class ReadinessTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ReadinessTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task ReadinessReturnsOnlyHostStatusAsync(string environment)
    {
        using var client = CreateClient(environment);
        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        var field = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("status", field.Name);
        Assert.Equal("ready", field.Value.GetString());
    }

    [Fact]
    public async Task DevelopmentDocumentDescribesReadinessAndSessionsAsync()
    {
        using var client = CreateClient("Development");
        using var document = JsonDocument.Parse(await client.GetStreamAsync("/openapi/v1.json"));

        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/health/ready").GetProperty("get").GetProperty("responses").TryGetProperty("200", out _));

        (string Path, string Method)[] expectedOperations =
        [
            ("/api/v1/session/csrf", "get"),
            ("/api/v1/session", "post"),
            ("/api/v1/session", "get"),
            ("/api/v1/session/workspace", "put"),
            ("/api/v1/session/logout", "post"),
            ("/api/v1/customers/{customerId}", "get"),
            ("/api/v1/customers/{customerId}/medication-history", "get"),
            ("/api/v1/stores/{storeId}/availability", "get"),
            ("/api/v1/stores/{storeId}/inventory", "get"),
            ("/api/v1/prescriptions", "post"),
            ("/api/v1/prescriptions/{requestId}", "get"),
            ("/api/v1/prescriptions/{requestId}", "patch"),
            ("/api/v1/prescriptions/{requestId}/verifications", "post"),
            ("/api/v1/prescriptions/{requestId}/reconcile", "post"),
            ("/api/v1/prescriptions/{requestId}/confirm", "post"),
            ("/api/v1/prescriptions/{requestId}/cancel", "post"),
            ("/api/v1/reports/prescriptions", "get"),
            ("/api/v1/audit-events", "get")
        ];

        foreach (var (path, method) in expectedOperations)
        {
            Assert.True(paths.TryGetProperty(path, out var item), $"Missing OpenAPI path {path}.");
            Assert.True(item.TryGetProperty(method, out _), $"Missing OpenAPI operation {method.ToUpperInvariant()} {path}.");
        }

        var logoutResponses = paths.GetProperty("/api/v1/session/logout").GetProperty("post").GetProperty("responses");
        Assert.True(logoutResponses.TryGetProperty("204", out _), "Logout OpenAPI metadata must declare 204 No Content.");
        Assert.False(logoutResponses.TryGetProperty("200", out _), "Logout OpenAPI metadata must not declare 200 OK.");
    }

    [Theory]
    [InlineData("GET", "/openapi/v1.json", 404)]
    [InlineData("GET", "/swagger/index.html", 404)]
    [InlineData("GET", "/missing", 404)]
    [InlineData("POST", "/health/ready", 405)]
    public async Task UnsupportedRequestsReturnProblemDetailsAsync(string method, string path, int status)
    {
        using var client = CreateClient("Production");
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        Assert.Equal(status, body.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task DevelopmentExposesSwaggerUiAsync()
    {
        using var client = CreateClient("Development");
        using var response = await client.GetAsync("/swagger/index.html");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("swagger-ui", html, StringComparison.OrdinalIgnoreCase);
    }

    private HttpClient CreateClient(string environment) =>
        _factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment))
            .CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
}
