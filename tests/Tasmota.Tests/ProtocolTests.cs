using System.Text;
using Xunit;

namespace TimeControl.Tasmota.Tests;

public class ProtocolTests
{
    [Theory]
    [InlineData("POWER", "POWER1", 1)]
    [InlineData("POWER1", "POWER", 1)]
    [InlineData("POWER2", "POWER2", 2)]
    [InlineData("POWER32", "POWER32", 32)]
    public async Task AddressesOnlyRequestedRelay(string input, string output, int channel)
    {
        await using var server = new Loopback(r => r.Command == "Status 0"
            ? Loopback.Status($"\"{input}\":\"OFF\",\"POWER3\":\"ON\"")
            : new Reply($"{{\"{output}\":\"ON\"}}"));
        await using var client = server.Client(mac: "02-00-00-00-00-01");
        Assert.Equal(WriteOutcome.Confirmed, (await client.SetAsync(channel, RelayState.On)).Outcome);
        Assert.Equal(["Status 0", $"Power{channel} ON"], server.Received.Select(q => q.Command));
    }

    [Fact]
    public async Task ReadsTypedTelemetryWithoutConfusingOtherPowerFields()
    {
        await using var server = new Loopback(_ => new Reply("""
            {"Status":{"Power":0},"StatusNET":{"Mac":"020000000001","Hostname":"lab"},
             "StatusFWR":{"Version":"test-build"},"StatusSTS":{"POWER":"ON","UptimeSec":98765,
             "Wifi":{"RSSI":81,"Signal":-58}},"StatusSNS":{"ENERGY":{"Power":35.5,"Voltage":230,
             "Current":0.18,"Total":2.3,"Today":0.02}}}
            """));
        await using var client = server.Client();
        var s = await client.ReadAsync();
        Assert.Equal(RelayState.On, s.Relay(1));
        Assert.Equal("lab", s.Hostname);
        Assert.Equal("test-build", s.Firmware);
        Assert.Equal(98765L, s.UptimeSeconds);
        Assert.Equal(81, s.WifiRssiPercent);
        Assert.Equal(-58, s.WifiSignalDbm);
        Assert.Equal(new EnergyReading(35.5m, 230, 0.18m, 2.3m, 0.02m), s.Energy);
    }

    [Fact]
    public async Task AbsentCapabilitiesAreNotZero()
    {
        await using var server = new Loopback(_ => Loopback.Status(""));
        await using var client = server.Client();
        var s = await client.ReadAsync();
        Assert.Null(s.Energy);
        Assert.Null(s.WifiRssiPercent);
        Assert.Null(s.UptimeSeconds);
        Assert.Empty(s.Relays);
    }

    [Theory]
    [InlineData("POWER2", "OFF", Failure.ChannelUnavailable)]
    [InlineData("POWER01", "OFF", Failure.ChannelUnavailable)]
    [InlineData("POWER", "UNSET", Failure.UnknownState)]
    [InlineData("POWER", "0", Failure.UnknownState)]
    public async Task UntrustedStateBlocksWrite(string key, string value, Failure failure)
    {
        await using var server = new Loopback(_ => Loopback.Status($"\"{key}\":\"{value}\""));
        await using var client = server.Client();
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.SetAsync(1, RelayState.On));
        Assert.Equal(failure, error.Reason);
        Assert.Equal(0, server.Writes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[{}]")]
    [InlineData("{\"POWER\":\"ON\",\"power\":\"OFF\"}")]
    [InlineData("{\"StatusNET\":{\"Mac\":\"020000000001\",\"Mac\":\"020000000002\"}}")]
    [InlineData("{\"StatusNET\":{\"Mac\":\"020000000001\"},\"StatusSTS\":{\"POWER\":\"ON\",\"POWER1\":\"OFF\"}}")]
    [InlineData("{\"StatusNET\":{\"Mac\":\"020000000001\"},\"StatusSTS\":{\"POWER\":\"\\uD800\"}}")]
    public async Task InvalidResponsesAreNeverReplayed(string body)
    {
        await using var server = new Loopback(_ => new Reply(body));
        await using var client = server.Client(retries: 3);
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.SetAsync(1, RelayState.On));
        Assert.Equal(Failure.InvalidResponse, error.Reason);
        Assert.Single(server.Received);
        Assert.Equal(0, server.Writes);
    }

    [Theory]
    [InlineData("02:00:00:00:00:02", Failure.IdentityMismatch)]
    [InlineData("", Failure.MissingIdentity)]
    [InlineData("unknown", Failure.MissingIdentity)]
    public async Task RejectsChangedOrMissingMac(string actual, Failure failure)
    {
        int count = 0;
        await using var server = new Loopback(_ => ++count == 1 ? Loopback.Status() : Loopback.Status(mac: actual));
        await using var client = server.Client(retries: 3);
        await client.ReadAsync();
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.SetAsync(1, RelayState.On));
        Assert.Equal(failure, error.Reason);
        Assert.Equal(0, server.Writes);
        Assert.Equal(2, server.Received.Count);
    }

    [Fact]
    public async Task UnboundClientsCanOnlyRead()
    {
        await using var server = new Loopback();
        await using var client = server.Client(mac: null);
        Assert.Equal("020000000001", (await client.ReadAsync()).Mac);
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.SetAsync(1, RelayState.On));
        Assert.Equal(Failure.MissingIdentity, error.Reason);
        Assert.Single(server.Received);
    }

    [Theory]
    [InlineData(401, "", Failure.Authentication)]
    [InlineData(403, "", Failure.Authentication)]
    [InlineData(200, "{\"WARNING\":\"Need user and password\"}", Failure.Authentication)]
    [InlineData(302, "", Failure.HttpStatus)]
    [InlineData(503, "", Failure.HttpStatus)]
    public async Task NoRedirectsOrCredentialLeak(int code, string body, Failure failure)
    {
        const string secret = "synthetic-only &?#";
        await using var server = new Loopback(_ => new Reply(body, code));
        var options = new TasmotaOptions { Password = secret, ReadRetries = 2 };
        await using var client = new TasmotaClient(server.Endpoint, Loopback.Mac, options);
        var error = await Assert.ThrowsAsync<TasmotaException>(() => client.ReadAsync());
        Assert.Equal(failure, error.Reason);
        var request = Assert.Single(server.Received);
        Assert.Equal("/cm?cmnd=Status%200", request.Target);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + secret));
        Assert.Equal("Basic " + encoded, request.Auth);
        Assert.DoesNotContain(secret, error.ToString() + options);
        Assert.DoesNotContain(encoded, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnforcesStreamingLimit(bool omitLength)
    {
        await using var server = new Loopback(_ => new Reply(new string('x', 5000), OmitLength: omitLength));
        await using var client = new TasmotaClient(server.Endpoint, options: new() { MaxResponseBytes = 256 });
        Assert.Equal(Failure.TooLarge, (await Assert.ThrowsAsync<TasmotaException>(() => client.ReadAsync())).Reason);
    }

    [Theory]
    [InlineData("file:///tmp/test")]
    [InlineData("http://127.0.0.1/?query")]
    [InlineData("http://user@127.0.0.1/")]
    [InlineData("http://example.invalid")]
    [InlineData("http://192.0.2.1")]
    public void RejectsInvalidOrigins(string uri) =>
        Assert.Throws<ArgumentException>(() => new TasmotaClient(new Uri(uri)));

    [Theory]
    [InlineData("00:00:00:00:00:00")]
    [InlineData("ff:ff:ff:ff:ff:ff")]
    [InlineData("02:00-00:00:00:01")]
    [InlineData("0200")]
    public void RejectsInvalidBinding(string mac) =>
        Assert.Throws<ArgumentException>(() => new TasmotaClient(new Uri("http://127.0.0.1"), mac));
}
