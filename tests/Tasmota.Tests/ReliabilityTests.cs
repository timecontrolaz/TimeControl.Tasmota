using System.Net;
using System.Net.Sockets;
using Xunit;

namespace TimeControl.Tasmota.Tests;

public class ReliabilityTests
{
    [Fact]
    public async Task UnreachableDeviceDoesNotLookOff()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        await using var client = new TasmotaClient(new Uri($"http://{reserved.LocalEndPoint}"),
            options: new() { Timeout = TimeSpan.FromMilliseconds(500) });
        await foreach (var change in client.WatchAsync(1, TimeSpan.FromSeconds(1)))
        {
            Assert.Equal(RelayState.Unknown, change.State);
            Assert.True(change.Reason is Failure.Transport or Failure.Timeout);
            return;
        }
        Assert.Fail("Expected an observation.");
    }

    [Theory]
    [InlineData("drop", Failure.Transport)]
    [InlineData("slow", Failure.Timeout)]
    [InlineData("body", Failure.Timeout)]
    [InlineData("invalid", Failure.InvalidResponse)]
    [InlineData("different", Failure.NotConfirmed)]
    [InlineData("wrongChannel", Failure.NotConfirmed)]
    [InlineData("denied", Failure.Authentication)]
    public async Task AmbiguousWriteIsNeverReplayed(string fault, Failure reason)
    {
        await using var server = new Loopback(r => r.Command == "Status 0" ? Loopback.Status() : fault switch
        {
            "drop" => new Reply("", Drop: true),
            "slow" => new Reply("", DelayMs: 5000),
            "body" => new Reply("{}", StallBody: true),
            "invalid" => new Reply("{"),
            "different" => new Reply("""{"POWER":"OFF"}"""),
            "denied" => new Reply("", 401),
            _ => new Reply("""{"POWER2":"ON"}""")
        });
        await using var client = server.Client(retries: 3, timeout: 500);
        var result = await client.SetAsync(1, RelayState.On);
        Assert.Equal(new WriteResult(WriteOutcome.Indeterminate, reason), result);
        Assert.Equal(1, server.Writes);
    }

    [Fact]
    public async Task ExplicitReadReconcilesLostAcknowledgement()
    {
        bool applied = false;
        await using var server = new Loopback(r =>
        {
            if (r.Command == "Status 0")
                return applied ? Loopback.Status("\"POWER\":\"ON\"") : Loopback.Status();
            applied = true;
            return new Reply("", Drop: true);
        });
        await using var client = server.Client();
        Assert.Equal(WriteOutcome.Indeterminate, (await client.SetAsync(1, RelayState.On)).Outcome);
        Assert.Equal(RelayState.On, (await client.ReadAsync()).Relay(1));
        Assert.Equal(WriteOutcome.Unchanged, (await client.SetAsync(1, RelayState.On)).Outcome);
        Assert.Equal(1, server.Writes);
    }

    [Fact]
    public async Task ConcurrentCallersSharePreflightAndDispatchBoundary()
    {
        bool on = false;
        await using var server = new Loopback(r =>
        {
            if (r.Command == "Status 0")
                return Loopback.Status(on ? "\"POWER\":\"ON\"" : "\"POWER\":\"OFF\"");
            on = r.Command == "Power1 ON";
            return new Reply(on ? """{"POWER":"ON"}""" : """{"POWER":"OFF"}""", DelayMs: 25);
        });
        await using var client = server.Client();
        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => client.SetAsync(1, RelayState.On)));
        Assert.Single(results, r => r.Outcome == WriteOutcome.Confirmed);
        Assert.Equal(29, results.Count(r => r.Outcome == WriteOutcome.Unchanged));
        Assert.Equal(1, server.Writes);
        Assert.Equal(WriteOutcome.Confirmed, (await client.SetAsync(1, RelayState.Off)).Outcome);
        Assert.Equal("Power1 OFF", server.Received.Last().Command);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(33)]
    public async Task InvalidArgumentsNeverReachDevice(int channel)
    {
        await using var server = new Loopback();
        await using var client = server.Client();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetAsync(channel, RelayState.On));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetAsync(1, RelayState.Unknown));
        Assert.Empty(server.Received);
    }

    [Fact]
    public async Task BoundedRetryRecoversTransientRead()
    {
        int count = 0;
        await using var server = new Loopback(_ => ++count == 1 ? new Reply("", Drop: true) : Loopback.Status());
        await using var client = server.Client(retries: 1);
        Assert.Equal(RelayState.Off, (await client.ReadAsync()).Relay(1));
        Assert.Equal(2, count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task TransportCannotExceedReadBudget(int retries)
    {
        await using var server = new Loopback(_ => new Reply("", Drop: true));
        await using var client = server.Client(retries);
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.ReadAsync());
        Assert.Equal(Failure.Transport, error.Reason);
        Assert.Equal(retries + 1, server.Received.Count);
    }

    [Fact]
    public async Task SlowReadStopsAtRetryLimit()
    {
        await using var server = new Loopback(_ => new Reply("{}", StallBody: true));
        await using var client = server.Client(retries: 1, timeout: 400);
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.SetAsync(1, RelayState.On));
        Assert.Equal(Failure.Timeout, error.Reason);
        Assert.Equal(2, server.Received.Count);
        Assert.Equal(0, server.Writes);
    }

    [Fact]
    public async Task CancellationBeforeDispatchAndWhileQueuedPreventsWrites()
    {
        await using var server = new Loopback(_ => new Reply("{}", StallBody: true));
        await using var client = server.Client(timeout: 10000);
        using var stop = new CancellationTokenSource();
        var first = client.SetAsync(1, RelayState.On, stop.Token);
        await server.UntilAsync(() => !server.Received.IsEmpty);
        var queued = client.SetAsync(1, RelayState.Off, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadAsync(stop.Token));
        Assert.Equal(0, server.Writes);
    }

    [Fact]
    public async Task CancellationDuringDispatchIsIndeterminate()
    {
        await using var server = new Loopback(r => r.Command == "Status 0" ? Loopback.Status() : new Reply("{}", StallBody: true));
        await using var client = server.Client(timeout: 10000);
        using var stop = new CancellationTokenSource();
        var write = client.SetAsync(1, RelayState.On, stop.Token);
        await server.UntilAsync(() => server.Writes == 1);
        stop.Cancel();
        Assert.Equal(new WriteResult(WriteOutcome.Indeterminate, Failure.Cancelled), await write);
        Assert.Equal(1, server.Writes);
    }

    [Fact]
    public async Task MonitorEmitsOnlyChangesAndRecovers()
    {
        int count = 0;
        await using var server = new Loopback(_ => ++count switch
        {
            1 or 2 => Loopback.Status(),
            3 or 4 => new Reply("", Drop: true),
            5 => Loopback.Status(mac: "020000000002"),
            _ => Loopback.Status("\"POWER\":\"ON\"")
        });
        await using var client = server.Client();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<RelayObservation>();
        await foreach (var change in client.WatchAsync(1, TimeSpan.FromMilliseconds(20), stop.Token))
        {
            events.Add(change);
            if (events.Count == 4) break;
        }
        Assert.Equal([new(RelayState.Off), new(RelayState.Unknown, Failure.Transport),
            new(RelayState.Unknown, Failure.IdentityMismatch), new(RelayState.On)], events);
        Assert.Equal(6, count);
        await Task.Delay(70, stop.Token);
        Assert.Equal(6, count);
    }

    [Fact]
    public async Task DisposalInterruptsPollingAndInflightRead()
    {
        int count = 0;
        await using var server = new Loopback(_ => ++count == 1 ? Loopback.Status() : new Reply("{}", StallBody: true));
        var client = server.Client(timeout: 10000);
        await using var monitor = client.WatchAsync(1, TimeSpan.FromMinutes(1)).GetAsyncEnumerator();
        Assert.True(await monitor.MoveNextAsync());
        var next = monitor.MoveNextAsync().AsTask();
        var read = client.ReadAsync();
        await server.UntilAsync(() => server.Received.Count == 2);
        await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await client.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ReadAsync());
    }

    [Fact]
    [Trait("Category", "Polling")]
    public async Task RepeatedPollingHasBackpressureAndCanStop()
    {
        int cycles = int.TryParse(Environment.GetEnvironmentVariable("TASMOTA_TEST_CYCLES"), out var n) ? n : 100;
        Assert.InRange(cycles, 2, 50000);
        int count = 0;
        await using var server = new Loopback(_ => ++count % 2 == 0 ? Loopback.Status() : Loopback.Status("\"POWER\":\"ON\""));
        await using var client = server.Client();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10 + cycles * 0.1));
        await using var monitor = client.WatchAsync(1, TimeSpan.FromMilliseconds(10), stop.Token).GetAsyncEnumerator();
        for (var i = 1; i <= cycles; i++)
        {
            Assert.True(await monitor.MoveNextAsync());
            Assert.Equal(i % 2 == 0 ? RelayState.Off : RelayState.On, monitor.Current.State);
            Assert.Equal(i, server.Received.Count);
        }
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.MoveNextAsync().AsTask());
        Assert.Equal(cycles, server.Received.Count);
    }
}
