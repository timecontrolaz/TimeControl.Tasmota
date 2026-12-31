using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;

namespace TimeControl.Tasmota;

internal static class Protocol
{
    internal static string? NormalizeMac(string? value)
    {
        if (value is { Length: 17 } && value[2] is ':' or '-')
        {
            char separator = value[2];
            if (value.Split(separator) is not { Length: 6 } parts || parts.Any(p => p.Length != 2))
                return null;
            value = string.Concat(parts);
        }

        if (value is not { Length: 12 } || !value.All(Uri.IsHexDigit) ||
            value == "000000000000" || (Convert.ToByte(value[..2], 16) & 1) != 0)
            return null;
        return value.ToUpperInvariant();
    }

    internal static JsonElement Decode(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new TasmotaException(Failure.InvalidResponse);
            Validate(root);
            if (Field(root, "WARNING").ValueKind != JsonValueKind.Undefined)
                throw new TasmotaException(Failure.Authentication);
            return root.Clone();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new TasmotaException(Failure.InvalidResponse);
        }
    }

    // Reject duplicate fields and invalid UTF-8 before selecting identity or confirmation data.
    private static void Validate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in element.EnumerateObject())
            {
                if (!seen.Add(field.Name))
                    throw new TasmotaException(Failure.InvalidResponse);
                Validate(field.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                Validate(item);
        }
        else if (element.ValueKind == JsonValueKind.String)
            _ = element.GetString();
    }

    internal static DeviceSnapshot Snapshot(JsonElement root, string? expectedMac)
    {
        var network = Field(root, "StatusNET");
        var mac = NormalizeMac(Text(network, "Mac")) ?? throw new TasmotaException(Failure.MissingIdentity);
        if (expectedMac != null && mac != expectedMac)
            throw new TasmotaException(Failure.IdentityMismatch);

        var status = Field(root, "StatusSTS");
        if (status.ValueKind != JsonValueKind.Object)
            throw new TasmotaException(Failure.InvalidResponse);
        var wifi = Field(status, "Wifi");
        var meter = Field(Field(root, "StatusSNS"), "ENERGY");
        var energy = new EnergyReading(Number(meter, "Power"), Number(meter, "Voltage"),
            Number(meter, "Current"), Number(meter, "Total"), Number(meter, "Today"));
        var uptime = Field(status, "UptimeSec");
        var rssi = Integer(wifi, "RSSI");
        return new DeviceSnapshot(mac, Text(network, "Hostname"), Text(Field(root, "StatusFWR"), "Version"),
            uptime.ValueKind == JsonValueKind.Number && uptime.TryGetInt64(out var seconds) && seconds >= 0 ? seconds : null,
            rssi is >= 0 and <= 100 ? rssi : null, Integer(wifi, "Signal"),
            energy is (null, null, null, null, null) ? null : energy,
            new ReadOnlyDictionary<int, RelayState>(Relays(status)));
    }

    internal static Dictionary<int, RelayState> Relays(JsonElement element)
    {
        var relays = new Dictionary<int, RelayState>();
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.StartsWith("POWER", StringComparison.OrdinalIgnoreCase))
                continue;
            var suffix = property.Name.AsSpan(5);
            int channel = 1;
            if (!suffix.IsEmpty && (suffix[0] == '0' ||
                !int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out channel) ||
                channel is < 1 or > 32 || !suffix.SequenceEqual(channel.ToString(CultureInfo.InvariantCulture))))
                continue;

            var state = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()?.ToUpperInvariant() switch
                {
                    "ON" => RelayState.On,
                    "OFF" => RelayState.Off,
                    _ => RelayState.Unknown
                }
                : RelayState.Unknown;
            if (relays.TryGetValue(channel, out var prior) && prior != state)
                throw new TasmotaException(Failure.InvalidResponse);
            relays[channel] = state;
        }
        return relays;
    }

    private static JsonElement Field(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return property.Value;
        return default;
    }

    private static string? Text(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;

    private static decimal? Number(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } field && field.TryGetDecimal(out var value) ? value : null;

    private static int? Integer(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.Number } field && field.TryGetInt32(out var value) ? value : null;
}
