using TimeControl.Tasmota;

if (args.Length is < 1 or > 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var uri))
{
    Console.Error.WriteLine("Usage: Monitor <origin> [trusted-mac]");
    return 2;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

try
{
    await using var device = new TasmotaClient(uri, args.ElementAtOrDefault(1),
        new TasmotaOptions { Password = Environment.GetEnvironmentVariable("TASMOTA_PASSWORD") });
    await foreach (var observation in device.WatchAsync(1, TimeSpan.FromSeconds(5), stop.Token))
        Console.WriteLine($"{DateTimeOffset.Now:O} {observation.State} {observation.Reason}");
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
catch (ArgumentException)
{
    Console.Error.WriteLine("Check origin, MAC and credential format.");
    return 2;
}
return 0;
