using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace TimeControl.Tasmota;

internal sealed class LocalHttp : IDisposable
{
    private readonly Uri _endpoint;
    private readonly AuthenticationHeaderValue? _auth;
    private readonly TasmotaOptions _options;
    private readonly HttpClient _client;

    internal LocalHttp(Uri endpoint, TasmotaOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") ||
            endpoint.UserInfo != "" || endpoint.PathAndQuery != "/" || endpoint.Fragment != "" ||
            endpoint.Port < 1 || !IPAddress.TryParse(endpoint.Host, out var address) ||
            address.GetAddressBytes() is not ([10, _, _, _] or [172, >= 16 and <= 31, _, _] or
                [192, 168, _, _] or [127, _, _, _]))
            throw new ArgumentException("Expected a private IPv4 or loopback HTTP(S) origin.", nameof(endpoint));

        if (options.Timeout < TimeSpan.FromMilliseconds(1) || options.Timeout > TimeSpan.FromMinutes(1) ||
            options.ReadRetries is < 0 or > 3 || options.MaxResponseBytes is < 256 or > 1048576)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (options.Password is { } password)
        {
            if (string.IsNullOrWhiteSpace(options.Username) || options.Username.Contains(':') ||
                options.Username.Any(char.IsControl) || password.Any(char.IsControl))
                throw new ArgumentException("Invalid Basic credentials.", nameof(options));
            _auth = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.Username}:{password}")));
        }
        _endpoint = endpoint;
        _options = options;
        _client = CreateClient();
    }

    private static readonly HttpRequestOptionsKey<ConnectionBudget> Budget = new("Tasmota.ConnectionBudget");

    private sealed class ConnectionBudget
    {
        public int Opened;
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            MaxResponseHeadersLength = 16,
            MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.Zero,
            ActivityHeadersPropagator = null
        };
        // A GET can be replayed by the transport even on a fresh connection.
        // Give each explicit attempt one TCP connection, including reads.
        handler.ConnectCallback = async (context, token) =>
        {
            if (!context.InitialRequestMessage.Options.TryGetValue(Budget, out var budget) ||
                Interlocked.Exchange(ref budget.Opened, 1) != 0)
                throw new IOException("Replay prevented.");
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Parse(context.DnsEndPoint.Host),
                    context.DnsEndPoint.Port, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal async Task<JsonElement> SendAsync(string command, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_options.Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_endpoint, "/cm?cmnd=" + Uri.EscapeDataString(command)))
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Options.Set(Budget, new ConnectionBudget());
        request.Headers.Authorization = _auth;
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new TasmotaException(Failure.Authentication);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new TasmotaException(Failure.HttpStatus);
            if (response.Content.Headers.ContentLength > _options.MaxResponseBytes)
                throw new TasmotaException(Failure.TooLarge);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var payload = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) != 0)
            {
                if (payload.Length + read > _options.MaxResponseBytes)
                    throw new TasmotaException(Failure.TooLarge);
                payload.Write(buffer, 0, read);
            }
            return Protocol.Decode(payload.GetBuffer().AsMemory(0, (int)payload.Length));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or SocketException)
        {
            token.ThrowIfCancellationRequested();
            throw new TasmotaException(deadline.IsCancellationRequested ? Failure.Timeout : Failure.Transport);
        }
    }

    public void Dispose() => _client.Dispose();
}
