using Serilog;
using System.Collections.Concurrent;
using System.Net;
using System.Reactive;
using System.Reactive.Linq;
using System.Text;
using System.Text.Json;


namespace NYTimesRxSentiment.Server;


public sealed class SimpleHttpServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<object> _results = new();
    private CancellationTokenSource? _cts;


    public SimpleHttpServer(int port)
    {
        _listener.Prefixes.Add($"http://localhost:{port}/");
    }


    public void Start()
    {
        _cts = new CancellationTokenSource();
        _listener.Start();
        Log.Information("HTTP server startovan na {Url}", _listener.Prefixes.First());
        _ = Task.Run(() => AcceptLoop(_cts.Token));
    }


    public void AddResult(object result) => _results.Enqueue(result);


    private async Task AcceptLoop(CancellationToken ct)
    {
        // Reaktivno: svaki request projektujemo u observable (kvazi) uz Task->Observable
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch when (ct.IsCancellationRequested) { break; }


            _ = Observable.FromAsync(async () => await Handle(ctx))
            .Catch<Unit, Exception>(ex =>
            {
                Log.Error(ex, "Greška pri obradi zahteva");
                return Observable.Return(Unit.Default);
            })
            .Subscribe();
        }
    }


    private async Task Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath?.Trim('/') ?? string.Empty;
        Log.Information("HTTP {Method} {Path}", ctx.Request.HttpMethod, path);


        if (path.Equals("results", StringComparison.OrdinalIgnoreCase))
        {
            var arr = _results.ToArray();
            var json = JsonSerializer.Serialize(arr, new JsonSerializerOptions { WriteIndented = true });
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.ContentType = "application/json";
            ctx.Response.StatusCode = 200;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        else
        {
            var msg = Encoding.UTF8.GetBytes("Use GET /results");
            ctx.Response.StatusCode = 404;
            await ctx.Response.OutputStream.WriteAsync(msg);
            ctx.Response.Close();
        }
    }


    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _listener.Close();
        }
        catch { }
    }
}