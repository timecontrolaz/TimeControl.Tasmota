# API and integration

[Overview](../README.md) · [Security](../SECURITY.md) · [Test procedure](../CONTRIBUTING.md)

## Lifetime

Create a `TasmotaClient` for one private IPv4 or loopback HTTP(S) origin. No paths, userinfo, query strings, fragments or DNS names. Omitting `expectedMac` enables reads only. A supplied MAC is checked on every snapshot. Provide 12 hexadecimal digits or six bytes separated consistently by colons or hyphens. All-zero and multicast addresses are refused.

Share the client across callers. Its semaphore covers a complete read or read-check-write sequence. Different instances and other controllers operate independently. The gate offers no FIFO guarantee. Use an application queue if command order matters. On address change, stop and dispose the old client, then construct one with the new trusted origin and the **same** pinned MAC. Never learn a replacement MAC automatically.

| Member | Contract |
| --- | --- |
| `ReadAsync(token)` | One combined snapshot. `TasmotaException.Reason` describes failure. |
| `snapshot.Relay(n)` | One-based index 1–32. Absent keys throw `ChannelUnavailable`. Unrecognized state text returns `Unknown`. |
| `SetAsync(n, target, token)` | Accepts only `On` or `Off`. Throws before dispatch on validation or preflight failure. Returns `Unchanged`, `Confirmed` or `Indeterminate`. |
| `WatchAsync(n, interval, token)` | A cold async stream. Initial sample followed by changed state or failure only. Interval 10 ms to 1 day. Use seconds in normal operation. |
| `DisposeAsync()` | Cancels work and waits for the current exchange. Await or dispose your own enumerators. Later operations throw `ObjectDisposedException`. |

Each enumeration polls independently and waits until the consumer asks for another sample. No background queue accumulates. Cancellation before dispatch propagates `OperationCanceledException`. Cancellation while a write is in flight yields `Indeterminate` with `Cancelled` if the reply was lost. Stop monitors with a cancellation token and await their exit before disposing the client.

## Wire format

The client issues HTTP/1.1 GET requests to `/cm?cmnd=Status%200` and `/cm?cmnd=PowerN%20ON` or `OFF`. It accepts a top-level matching power key for acknowledgement. Channel 1 accepts either spelling. Conflicting aliases and duplicate JSON keys are rejected. It ignores `Status.Power` bit masks and unrelated sensor fields. A command can affect other channels via firmware rules or interlocks. Verify the actual outputs independently.

| JSON path | Snapshot property |
| --- | --- |
| `StatusNET.Mac`, `StatusNET.Hostname` | `Mac` (normalized), `Hostname` |
| `StatusFWR.Version` | `Firmware` |
| `StatusSTS.UptimeSec` | `UptimeSeconds` |
| `StatusSTS.Wifi.RSSI`, `Signal` | `WifiRssiPercent`, `WifiSignalDbm` |
| `StatusSNS.ENERGY` | `Energy` with nullable `Watts`, `Volts`, `Amps`, `TotalKwh`, `TodayKwh` |

Unsupported metrics and arrays remain null. A missing `StatusSTS` is an invalid response. Read failures carry no relay value. A failed monitor poll yields `Unknown` with a reason. Polling resumes at the same endpoint.

## Time and failure budgets

`Timeout` defaults to 3 seconds per attempt (1 ms–60 s), including reading the body. `MaxResponseBytes` defaults to 65,536 (256–1,048,576). `ReadRetries` defaults to zero (0–3). Only `Timeout` and `Transport` qualify for extra reads with delays of 100, 200 and 400 ms. A set may retry the preflight read. The write has one fresh connection and no retry. The same connection budget applies to each read attempt. This favors bounded requests over connection reuse. Include queue wait and backoff when setting a caller deadline.

Other reasons include `Authentication` (401, 403 or a device warning), `HttpStatus`, `TooLarge`, `InvalidResponse`, `MissingIdentity`, `IdentityMismatch`, `UnknownState` and `NotConfirmed`. Preserve the distinction between an ambiguous write and a failed read in your UI.

## Dependency injection and samples

For an ASP.NET Core host with `Microsoft.Extensions.DependencyInjection`, register one device in the composition root. The container owns asynchronous disposal. Use keyed registrations or separate owners for several devices.

```csharp
builder.Services.AddSingleton<ITasmotaClient>(_ =>
    new TasmotaClient(endpoint, trustedMac, options));
```

In WPF or WinForms, consume the stream on the UI synchronization context and cancel on close. Avoid blocking with `.Result`. Run from the checkout with an authorized origin and optional MAC. Set `TASMOTA_PASSWORD` outside the command line if necessary.

```sh
dotnet run --project samples/Monitor -f net10.0 -- <origin> [trusted-mac]
dotnet run --project samples/WpfMonitor -f net10.0-windows -- <origin> [trusted-mac]
```

Replace placeholders before running. The desktop sample requires Windows. The console sample exits on Ctrl+C.
