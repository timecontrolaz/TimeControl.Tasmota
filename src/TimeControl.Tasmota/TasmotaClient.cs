using System.Runtime.CompilerServices;

namespace TimeControl.Tasmota;

/// <summary>Local HTTP client for one fixed device endpoint. Thread-safe per instance.</summary>
public sealed class TasmotaClient : ITasmotaClient
{
    private readonly LocalHttp _http;
    private readonly string? _expectedMac;
    private readonly int _retries;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _stopping;
    private Task? _disposal;

    /// <summary>Create a client for a private IPv4 origin. Omitting the trusted MAC makes it read-only.</summary>
    public TasmotaClient(Uri endpoint, string? expectedMac = null, TasmotaOptions? options = null)
    {
        if (expectedMac != null)
            _expectedMac = Protocol.NormalizeMac(expectedMac)
                ?? throw new ArgumentException("Expected a full unicast MAC address.", nameof(expectedMac));
        options ??= new TasmotaOptions();
        _retries = options.ReadRetries;
        _http = new LocalHttp(endpoint, options);
        _stopping = _lifetime.Token;
    }

    /// <inheritdoc/>
    public async Task<DeviceSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        using var operation = Link(cancellationToken);
        await _gate.WaitAsync(operation.Token).ConfigureAwait(false);
        try
        {
            return await ReadCoreAsync(operation.Token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<DeviceSnapshot> ReadCoreAsync(CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var response = await _http.SendAsync("Status 0", token).ConfigureAwait(false);
                return Protocol.Snapshot(response, _expectedMac);
            }
            catch (TasmotaException ex) when (attempt < _retries && ex.Reason is Failure.Transport or Failure.Timeout)
            {
                await Task.Delay(100 << attempt, token).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public async Task<WriteResult> SetAsync(int channel, RelayState target, CancellationToken cancellationToken = default)
    {
        DeviceSnapshot.ValidateChannel(channel);
        if (target is not (RelayState.On or RelayState.Off))
            throw new ArgumentOutOfRangeException(nameof(target));
        if (_expectedMac == null)
            throw new TasmotaException(Failure.MissingIdentity);

        using var operation = Link(cancellationToken);
        var token = operation.Token;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = await ReadCoreAsync(token).ConfigureAwait(false);
            var current = snapshot.Relay(channel);
            if (current == RelayState.Unknown)
                throw new TasmotaException(Failure.UnknownState);
            if (current == target)
                return new(WriteOutcome.Unchanged);

            var command = FormattableString.Invariant($"Power{channel} {(target == RelayState.On ? "ON" : "OFF")}");
            token.ThrowIfCancellationRequested();
            try
            {
                var response = await _http.SendAsync(command, token).ConfigureAwait(false);
                return Protocol.Relays(response).GetValueOrDefault(channel) == target
                    ? new(WriteOutcome.Confirmed)
                    : new(WriteOutcome.Indeterminate, Failure.NotConfirmed);
            }
            catch (TasmotaException ex)
            {
                return new(WriteOutcome.Indeterminate, ex.Reason);
            }
            catch (OperationCanceledException)
            {
                return new(WriteOutcome.Indeterminate, Failure.Cancelled);
            }
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<RelayObservation> WatchAsync(int channel, TimeSpan interval,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        DeviceSnapshot.ValidateChannel(channel);
        if (interval < TimeSpan.FromMilliseconds(10) || interval > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(interval));
        using var operation = Link(cancellationToken);
        var token = operation.Token;
        RelayObservation? previous = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            RelayObservation sample;
            try
            {
                var state = (await ReadAsync(token).ConfigureAwait(false)).Relay(channel);
                sample = new(state, state == RelayState.Unknown ? Failure.UnknownState : null);
            }
            catch (TasmotaException ex)
            {
                sample = new(RelayState.Unknown, ex.Reason);
            }
            if (sample != previous)
            {
                previous = sample;
                yield return sample;
            }
            await Task.Delay(interval, token).ConfigureAwait(false);
        }
    }

    private CancellationTokenSource Link(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_stopping.IsCancellationRequested, this);
        return CancellationTokenSource.CreateLinkedTokenSource(token, _stopping);
    }

    /// <summary>Cancel polling and pending requests, then drain the current exchange.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_lifetime)
            return new ValueTask(_disposal ??= StopAsync());
    }

    private async Task StopAsync()
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _http.Dispose();
            _lifetime.Dispose();
        }
        finally { _gate.Release(); }
    }
}
