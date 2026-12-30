using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BDM.Services
{
    public class ExternalDownloadRequest
    {
        public string Url { get; set; } = "";
        public string? FileName { get; set; }
        public string? Referrer { get; set; }
        public string? Cookies { get; set; }
        public string? UserAgent { get; set; }
    }

    public class ExternalBatchDownloadRequest
    {
        public List<string> Urls { get; set; } = new();
        public string? Referrer { get; set; }
        public string? Cookies { get; set; }
        public string? UserAgent { get; set; }
    }

    public class LocalBridgeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly int _port;

        public bool IsRunning { get; private set; }
        public event Action<ExternalDownloadRequest>? DownloadRequested;
        public event Action<ExternalBatchDownloadRequest>? BatchDownloadRequested;
        public event Action? FocusRequested;

        public LocalBridgeServer(int port = 47892)
        {
            _port = port;
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        }

        public void Start()
        {
            try
            {
                _listener.Start();
                IsRunning = true;
                Task.Run(ListenLoopAsync);
            }
            catch { IsRunning = false; }
        }

        private async Task ListenLoopAsync()
        {
            while (!_cts.IsCancellationRequested && _listener.IsListening)
            {
                try
                {
                    var ctx = await _listener.GetContextAsync();
                    _ = Task.Run(() => HandleContextAsync(ctx));
                }
                catch { break; }
            }
        }

        private static bool IsAllowedOrigin(string? origin)
        {
            if (string.IsNullOrEmpty(origin)) return true; // Local native/CLI calls have no Origin header
            return origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                   origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase) ||
                   origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase);
        }

        private async Task HandleContextAsync(HttpListenerContext ctx)
        {
            try
            {
                var origin = ctx.Request.Headers["Origin"];
                if (!IsAllowedOrigin(origin))
                {
                    await WriteJsonAsync(ctx.Response, 403, new { ok = false, error = "Forbidden origin" });
                    return;
                }

                if (!string.IsNullOrEmpty(origin))
                    ctx.Response.AddHeader("Access-Control-Allow-Origin", origin);
                ctx.Response.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
                ctx.Response.AddHeader("Access-Control-Allow-Headers", "Content-Type");

                if (ctx.Request.HttpMethod == "OPTIONS")
                {
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Close();
                    return;
                }

                string path = ctx.Request.Url?.AbsolutePath ?? "/";
                if (path == "/api/ping")
                {
                    await WriteJsonAsync(ctx.Response, 200, new { ok = true, app = "BDM", version = "3.4.0" });
                }
                else if (path == "/api/focus")
                {
                    FocusRequested?.Invoke();
                    await WriteJsonAsync(ctx.Response, 200, new { ok = true });
                }
                else if (path == "/api/download" && ctx.Request.HttpMethod == "POST")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var body = await reader.ReadToEndAsync();
                    var req = JsonSerializer.Deserialize<ExternalDownloadRequest>(body,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (req != null &&
                        Uri.TryCreate(req.Url, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        DownloadRequested?.Invoke(req);
                        await WriteJsonAsync(ctx.Response, 200, new { ok = true });
                    }
                    else
                    {
                        await WriteJsonAsync(ctx.Response, 400, new { ok = false, error = "Invalid HTTP/HTTPS URL" });
                    }
                }
                else if (path == "/api/batch" && ctx.Request.HttpMethod == "POST")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var body = await reader.ReadToEndAsync();
                    var req = JsonSerializer.Deserialize<ExternalBatchDownloadRequest>(body,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    var validUrls = (req?.Urls ?? new List<string>())
                        .Select(u => u?.Trim() ?? "")
                        .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) &&
                                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(500)
                        .ToList();

                    if (req != null && validUrls.Count > 0)
                    {
                        req.Urls = validUrls;
                        BatchDownloadRequested?.Invoke(req);
                        await WriteJsonAsync(ctx.Response, 200, new { ok = true, count = validUrls.Count });
                    }
                    else
                    {
                        await WriteJsonAsync(ctx.Response, 400, new { ok = false, error = "No valid HTTP/HTTPS URLs provided" });
                    }
                }
                else
                {
                    await WriteJsonAsync(ctx.Response, 404, new { ok = false });
                }
            }
            catch
            {
                try { ctx.Response.Close(); } catch { }
            }
        }

        private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object payload)
        {
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            await resp.OutputStream.WriteAsync(bytes);
            resp.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            IsRunning = false;
        }
    }
}
