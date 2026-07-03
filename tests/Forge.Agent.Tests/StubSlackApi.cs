using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Forge.Agent.Tests;

/// <summary>
/// A tiny in-process stub of the Slack Web API, just enough for <see cref="SlackSink"/>'s channel resolution
/// and posting: <c>conversations.create</c> (always reports the name as taken, forcing the lookup path),
/// <c>conversations.list</c> (returns the known channels with their synthetic ids), and
/// <c>chat.postMessage</c> (records the (channel, text) and returns ok). Listens on a free loopback port.
/// </summary>
public sealed class StubSlackApi : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Dictionary<string, string> _known; // channel name -> id
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public StubSlackApi(Dictionary<string, string> knownChannels)
    {
        _known = knownChannels;
        int port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}/api/";
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/api/");
    }

    /// <summary>The API base URL to feed to <c>FORGE_SLACK_API_BASE</c> (trailing slash, with <c>/api/</c>).</summary>
    public string BaseUrl { get; }

    /// <summary>Every chat.postMessage the sink sent here.</summary>
    public ConcurrentBag<(string Channel, string Text)> PostedMessages { get; } = new();

    public Task StartAsync()
    {
        _listener.Start();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }

            try { await HandleAsync(ctx); }
            catch { /* test stub: ignore */ }
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        string path = ctx.Request.Url!.AbsolutePath;
        string body = ctx.Request.HasEntityBody
            ? await new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEndAsync()
            : string.Empty;

        string json;
        if (path.EndsWith("/conversations.create", StringComparison.Ordinal))
        {
            // Force the lookup path: report the name as already taken.
            json = "{\"ok\":false,\"error\":\"name_taken\"}";
        }
        else if (path.EndsWith("/conversations.list", StringComparison.Ordinal))
        {
            var sb = new StringBuilder("{\"ok\":true,\"channels\":[");
            sb.Append(string.Join(",", _known.Select(kv => $"{{\"id\":\"{kv.Value}\",\"name\":\"{kv.Key}\"}}")));
            sb.Append("],\"response_metadata\":{\"next_cursor\":\"\"}}");
            json = sb.ToString();
        }
        else if (path.EndsWith("/chat.postMessage", StringComparison.Ordinal))
        {
            using var doc = JsonDocument.Parse(body);
            string channel = doc.RootElement.GetProperty("channel").GetString() ?? "";
            string text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
            PostedMessages.Add((channel, text));
            json = "{\"ok\":true}";
        }
        else
        {
            json = "{\"ok\":false,\"error\":\"unknown_method\"}";
        }

        byte[] bytes = Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener.Close(); } catch { /* ignore */ }
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _cts?.Dispose();
    }
}
