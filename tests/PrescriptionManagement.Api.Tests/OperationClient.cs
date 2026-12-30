using System.Net.Http.Json;

namespace PrescriptionManagement.Api.Tests;

internal static class OperationClient
{
    internal static async Task<string> VersionFor(this HttpClient client, string resource)
    {
        using var status = await client.GetAsync(resource);
        // For negative access and contention probes, still send a well-formed version.
        return status.Headers.TryGetValues("X-Operation-Version", out var values) ? values.Single() : "0-draft";
    }

    internal static Task<HttpResponseMessage> PostOperation(this HttpClient client, string url, object body,
        Guid? id = null, string? version = null) =>
        client.SendOperation(HttpMethod.Post, url, body, id, version);

    internal static async Task<HttpResponseMessage> SendOperation(this HttpClient client, HttpMethod method,
        string url, object body, Guid? id = null, string? version = null)
    {
        var resource = method == HttpMethod.Patch ? url : url[..url.LastIndexOf('/')];
        version ??= await client.VersionFor(resource);
        using var message = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        message.Headers.Add("X-Operation-Id", (id ?? Guid.NewGuid()).ToString("N"));
        message.Headers.Add("X-Operation-Version", version);
        return await client.SendAsync(message);
    }
}
