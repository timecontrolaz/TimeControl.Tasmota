namespace TimeControl.Tasmota;

/// <summary>Observed state. Unknown means no reliable observation is available.</summary>
public enum RelayState
{
    /// <summary>Unavailable or unrecognized.</summary>
    Unknown,
    /// <summary>Reported OFF.</summary>
    Off,
    /// <summary>Reported ON.</summary>
    On
}

/// <summary>Evidence available to the caller after requesting a state.</summary>
public enum WriteOutcome
{
    /// <summary>The state already matched. No write was sent.</summary>
    Unchanged,
    /// <summary>The command reply matched the requested channel and state.</summary>
    Confirmed,
    /// <summary>The write may have taken effect. Read again before deciding what to do.</summary>
    Indeterminate
}

/// <summary>Stable failure categories. No raw response or request details are included.</summary>
public enum Failure
{
    /// <summary>Connection or transport failure.</summary>
    Transport,
    /// <summary>The deadline for one HTTP exchange expired.</summary>
    Timeout,
    /// <summary>Device rejected credentials or access.</summary>
    Authentication,
    /// <summary>Unexpected HTTP status, including a redirect.</summary>
    HttpStatus,
    /// <summary>Missing, malformed or conflicting protocol data.</summary>
    InvalidResponse,
    /// <summary>Response exceeded the configured limit.</summary>
    TooLarge,
    /// <summary>No trusted MAC was configured or a valid MAC was absent.</summary>
    MissingIdentity,
    /// <summary>The reported MAC did not match.</summary>
    IdentityMismatch,
    /// <summary>No such relay was reported.</summary>
    ChannelUnavailable,
    /// <summary>Unsupported state text.</summary>
    UnknownState,
    /// <summary>The command reply did not confirm the target.</summary>
    NotConfirmed,
    /// <summary>Operation cancelled during dispatch.</summary>
    Cancelled
}

/// <summary>Sanitized read or preflight failure.</summary>
public sealed class TasmotaException : Exception
{
    internal TasmotaException(Failure reason) : base($"Tasmota request failed ({reason}).") => Reason = reason;

    /// <summary>Machine-readable reason.</summary>
    public Failure Reason { get; }
}

/// <summary>Write evidence and optional cause of an indeterminate outcome.</summary>
public sealed record WriteResult(WriteOutcome Outcome, Failure? Reason = null);

/// <summary>A change in observed state or failure. Missing observations never imply Off.</summary>
public sealed record RelayObservation(RelayState State, Failure? Reason = null);

/// <summary>Scalar readings. Unsupported or array-valued fields are null.</summary>
public sealed record EnergyReading(decimal? Watts, decimal? Volts, decimal? Amps, decimal? TotalKwh, decimal? TodayKwh);

/// <summary>A single Status 0 response. Optional fields are null when unavailable.</summary>
public sealed record DeviceSnapshot(
    string Mac, string? Hostname, string? Firmware, long? UptimeSeconds,
    int? WifiRssiPercent, int? WifiSignalDbm, EnergyReading? Energy,
    IReadOnlyDictionary<int, RelayState> Relays)
{
    /// <summary>Returns a reported channel or throws ChannelUnavailable. Channels start at one.</summary>
    public RelayState Relay(int channel)
    {
        ValidateChannel(channel);
        return Relays.TryGetValue(channel, out var state)
            ? state : throw new TasmotaException(Failure.ChannelUnavailable);
    }

    internal static void ValidateChannel(int channel)
    {
        if (channel is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(channel));
    }
}

/// <summary>Per-client options. Credentials are sent only in a Basic authorization header.</summary>
public sealed class TasmotaOptions
{
    /// <summary>Per-attempt deadline including the response body. Maximum one minute.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Additional attempts for transient read errors only, zero through three.</summary>
    public int ReadRetries { get; init; }

    /// <summary>Maximum response size from 256 bytes to 1 MiB.</summary>
    public int MaxResponseBytes { get; init; } = 64 * 1024;

    /// <summary>HTTP Basic username.</summary>
    public string Username { get; init; } = "admin";

    /// <summary>HTTP Basic password. Leave null to omit authentication.</summary>
    public string? Password { get; init; }
}

/// <summary>One device. Share the same instance across callers and dispose it at shutdown.</summary>
public interface ITasmotaClient : IAsyncDisposable
{
    /// <summary>Read device information and relay states. Throws TasmotaException on failure.</summary>
    Task<DeviceSnapshot> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Check identity and state, then request ON or OFF at most once.</summary>
    Task<WriteResult> SetAsync(int channel, RelayState target, CancellationToken cancellationToken = default);

    /// <summary>Yield the first observation and subsequent changes until cancelled or disposed.</summary>
    IAsyncEnumerable<RelayObservation> WatchAsync(int channel, TimeSpan interval, CancellationToken cancellationToken = default);
}
