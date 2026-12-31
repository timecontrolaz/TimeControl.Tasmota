# TimeControl.Tasmota

[![CI](https://github.com/timecontrolaz/TimeControl.Tasmota/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/timecontrolaz/TimeControl.Tasmota/actions/workflows/ci.yml)

Read and control Tasmota relays from .NET 8 and .NET 10 over local HTTP. A dropped connection leaves the relay state **unknown**. A lost write reply leaves the outcome **indeterminate**.

[Русский](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/docs/ru.md) · [Azərbaycanca](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/docs/az.md) · [API and integration](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/docs/api.md) · [Release notes](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/CHANGELOG.md) · [Roadmap](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/ROADMAP.md)

## What if a relay switches but the reply never arrives?

A desktop dashboard sends ON to a smart plug. The plug switches on, then Wi-Fi drops. Showing OFF would mislead the operator. Sending ON again could restart the device's timer.

For developers building .NET dashboards and automation services, the client reports the uncertainty and lets the application check the current state when the connection returns. The [loopback tests](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/tests/Tasmota.Tests/ReliabilityTests.cs) reproduce this failure and count the commands received.

The [first preview](https://github.com/timecontrolaz/TimeControl.Tasmota/releases/tag/v0.1.0-preview.1) includes 59 automated test cases and [Windows and Linux CI](https://github.com/timecontrolaz/TimeControl.Tasmota/actions/runs/53041692910). Physical device validation is still pending.

## Try a read first

Install the .NET 10 SDK and the .NET 8 runtime to build and test both targets. Use the source project or a local package feed. This preview has no runtime package dependencies.

```sh
git clone https://github.com/timecontrolaz/TimeControl.Tasmota.git
cd TimeControl.Tasmota
dotnet build TimeControl.Tasmota.slnx -c Release
dotnet test tests/Tasmota.Tests -c Release --no-build
dotnet pack src/TimeControl.Tasmota -c Release --no-build -o artifacts
```

In a separate .NET 8 or .NET 10 project, replace the path with the absolute directory containing the package.

```sh
dotnet add package TimeControl.Tasmota --version 0.1.0-preview.1 --source /path/to/artifacts
```

Use an authorized device on an isolated LAN. Set `TASMOTA_ORIGIN` to its private IPv4 origin, including the scheme. Supply `TASMOTA_PASSWORD` through your secret store if required. This example sends only `Status 0`.

```csharp
using TimeControl.Tasmota;

var endpoint = new Uri(Environment.GetEnvironmentVariable("TASMOTA_ORIGIN")
    ?? throw new InvalidOperationException("Set TASMOTA_ORIGIN."));
var options = new TasmotaOptions
{
    Timeout = TimeSpan.FromSeconds(3),
    ReadRetries = 1,
    Password = Environment.GetEnvironmentVariable("TASMOTA_PASSWORD")
};

await using var reader = new TasmotaClient(endpoint, options: options);
var snapshot = await reader.ReadAsync();
foreach (var relay in snapshot.Relays)
    Console.WriteLine($"Channel {relay.Key} = {relay.Value}");
if (snapshot.Energy?.Watts is decimal watts)
    Console.WriteLine($"Active power = {watts} W");
```

## When a write loses its reply

Verify the MAC independently during provisioning. Keep one client per device. The following **live write** example uses the variables above and requires a separately configured trusted MAC. Use it only on a safe test load.

```csharp
var trustedMac = Environment.GetEnvironmentVariable("TASMOTA_MAC")
    ?? throw new InvalidOperationException("Configure a trusted MAC.");
await using var device = new TasmotaClient(endpoint, trustedMac, options);
try
{
    var result = await device.SetAsync(1, RelayState.On);
    if (result.Outcome == WriteOutcome.Indeterminate)
    {
        Console.WriteLine($"Unconfirmed ({result.Reason}). Checking current state...");
        var current = await device.ReadAsync();
        Console.WriteLine(current.Relay(1));
    }
    else
        Console.WriteLine(result.Outcome);
}
catch (TasmotaException error)
{
    Console.WriteLine($"Observation unavailable ({error.Reason}).");
}
```

Each set reads a fresh snapshot. A missing or mismatched MAC, missing channel or unrecognized state blocks dispatch. A matching state skips the write. A matching reply confirms what the firmware reported. After an ambiguous outcome, a new read establishes only the current state. Never infer that an earlier command failed or resend it blindly.

## Observe changes

```csharp
await foreach (var change in reader.WatchAsync(1, TimeSpan.FromSeconds(5)))
    Console.WriteLine($"{change.State} {change.Reason}");
```

The stream emits the initial sample, changes and recovery. Pass a cancellation token for shutdown. See the [console monitor](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/samples/Monitor/Program.cs) and [WPF monitor](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/samples/WpfMonitor/Program.cs). Both examples are read-only.

## Design

```mermaid
flowchart TD
    App[Application] --> Client[ITasmotaClient]
    Client --> Gate[One operation per client]
    Gate --> Read[Status 0]
    Read --> Check{MAC and relay valid?}
    Check -->|No| Block[Block write]
    Check -->|Yes| Same{Already at target?}
    Same -->|Yes| Skip[Unchanged]
    Same -->|No| Write[One Power command]
    Write --> Ack{Matching reply?}
    Ack -->|Yes| Confirmed
    Ack -->|No or lost| Indeterminate
```

## Compatibility and limits

- Requires a combined `Status 0` reply with `StatusNET.Mac` and `StatusSTS`. Recognizes `POWER`, `POWER1` through `POWER32` and ON/OFF text. The channel range is a parser limit. Actual devices expose a subset.
- Optional firmware, uptime, Wi-Fi and scalar energy readings depend on the device. Missing values remain null.
- HTTP Basic is optional. Plain HTTP exposes credentials to anyone who can observe the traffic. No password query strings, redirects, proxies, discovery, MQTT or arbitrary commands. See [security limits](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/SECURITY.md).
- A MAC check helps detect accidental IP reassignment. It cannot authenticate a hostile device or make two HTTP requests atomic.
- Tested with a loopback simulator. Physical compatibility is still unverified. See the [upstream commands](https://tasmota.github.io/docs/Commands/) and [Tasmota firmware](https://github.com/arendst/Tasmota).

## Contributing

Start with [a reproducible fixture](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/CONTRIBUTING.md) or [report a problem](https://github.com/timecontrolaz/TimeControl.Tasmota/issues). Please keep credentials, network identifiers and raw device dumps private.

An independent project by Fahmin Cavadov, developer of [Time Control](https://timecontrol.az). Released under the [MIT license](https://github.com/timecontrolaz/TimeControl.Tasmota/blob/main/LICENSE).
