using System.Net;
using System.Text;

namespace Foundry.Core.Tests;

/// <summary>
/// Shared test doubles for the Discord/Slack notification HTTP clients: a recording
/// <see cref="HttpMessageHandler"/> (per-call scripted responses) and a single-client
/// <see cref="IHttpClientFactory"/>. Mirrors the hand-rolled stub style used elsewhere (no Moq).
/// </summary>
internal sealed class RecordingHttpHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string? Body, string? Auth)> Requests { get; } = [];
    public int CallCount => Requests.Count;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var auth = request.Headers.Authorization?.ToString();
        var idx = Requests.Count;
        Requests.Add((request.Method, request.RequestUri!.ToString(), body, auth));
        return responder(request, idx);
    }
}

internal sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

internal static class TestHttp
{
    public static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Empty(HttpStatusCode status) => new(status);
}
