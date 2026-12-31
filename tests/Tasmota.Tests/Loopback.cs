using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TimeControl.Tasmota.Tests;

internal sealed record Request(string Command, string Target, string? Auth);

internal sealed record Reply(string Body, int Code = 200, int DelayMs = 0, bool Drop = false,
    bool OmitLength = false, bool StallBody = false);

internal sealed class Loopback : IAsyncDisposable
{
    public const string Mac = "02:00:00:00:00:01";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accept;
    private readonly List<Task> _handlers = [];
    private readonly Func<Request, Reply> _reply;
    public readonly ConcurrentQueue<Request> Received = new();
    public Uri Endpoint { get; }
    public int Writes => Received.Count(r => r.Command.StartsWith("Power", StringComparison.Ordinal));

    public Loopback(Func<Request, Reply>? reply = null)
    {
        _reply = reply ?? (_ => Status());
        _listener.Start();
        Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        _accept = AcceptAsync(_stop.Token);
    }

    public TasmotaClient Client(int retries = 0, int timeout = 2000, string? mac = Mac) =>
        new(Endpoint, mac, new TasmotaOptions { ReadRetries = retries, Timeout = TimeSpan.FromMilliseconds(timeout) });

    public static Reply Status(string fields = "\"POWER\":\"OFF\"", string mac = Mac) =>
        new("{\"StatusNET\":{\"Mac\":\"" + mac + "\"},\"StatusSTS\":{" + fields + "}}");

    public async Task UntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(5, limit.Token);
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(token);
                _handlers.RemoveAll(t => t.IsCompletedSuccessfully);
                _handlers.Add(HandleAsync(client, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var line = await reader.ReadLineAsync(token);
            if (line == null) return;
            var target = line.Split(' ')[1];
            string? auth = null;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
                if (header.StartsWith("Authorization: ", StringComparison.OrdinalIgnoreCase))
                    auth = header[15..];
            var request = new Request(Uri.UnescapeDataString(target.Split('=').Last()), target, auth);
            Received.Enqueue(request);
            var response = _reply(request);
            if (response.Drop) return;
            await Task.Delay(response.DelayMs, token);
            var body = Encoding.UTF8.GetBytes(response.Body);
            var length = response.OmitLength ? "" : $"Content-Length: {body.Length}\r\n";
            var redirect = response.Code == 302 ? $"Location: {Endpoint}redirected\r\n" : "";
            var headers = $"HTTP/1.1 {response.Code} Test\r\nConnection: close\r\n{redirect}{length}\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), token);
            if (response.StallBody) await Task.Delay(Timeout.Infinite, token);
            await stream.WriteAsync(body, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) { /* Caller timed out or rejected a response early. */ }
        catch (SocketException) { /* Client disconnected. */ }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _accept;
        _listener.Stop();
        await Task.WhenAll(_handlers);
        _stop.Dispose();
    }
}
