using System.IO;
using HidSharp;

internal enum BatteryStatus
{
    Waiting,
    Current,
    Disconnected
}

internal readonly record struct BatteryReading(BatteryStatus Status, int? Level = null, string? DeviceName = null)
{
    internal BatteryReading Apply(BatteryReading sample)
    {
        // Silence preserves the last reading and cannot undo a confirmed disconnect.
        string? name = sample.DeviceName ?? DeviceName;
        if (sample.Status == BatteryStatus.Waiting && Status == BatteryStatus.Disconnected)
            return this with { DeviceName = name };
        return sample with { Level = sample.Level ?? Level, DeviceName = name };
    }

    internal string ToDiagnosticString() => Status == BatteryStatus.Disconnected
        ? "disconnected"
        : Level?.ToString() ?? "unknown";
}

internal static class BatteryReader
{
    private const int TimeoutMs = 1_500;

    internal static BatteryReading ReadMouse()
    {
        var request = new byte[17];
        request[0] = 8;
        request[1] = 4;
        request[16] = 73;
        return Read(0x3554, 0xfb49, "mi_01&col05", request, DecodeMouse);
    }

    internal static BatteryReading ReadHeadset()
    {
        var request = new byte[64];
        request[0] = 0x51;
        request[1] = 8;
        request[3] = 3;
        request[4] = 0x1a;
        request[6] = 3;
        request[8] = 4;
        request[9] = 0x0a;
        return Read(0x046d, 0x0af7, "mi_03&col03", request, DecodeHeadset);
    }

    private delegate BatteryReading? Decode(ReadOnlySpan<byte> report);

    private static BatteryReading Read(int vid, int pid, string collection, byte[] request, Decode decode)
    {
        string? name = null;
        try
        {
            using var stream = Open(vid, pid, collection, out bool attached, out name);
            if (stream == null)
                return new BatteryReading(attached ? BatteryStatus.Waiting : BatteryStatus.Disconnected, DeviceName: name);
            stream.WriteTimeout = TimeoutMs;
            stream.Write(request);

            var reply = new byte[request.Length];
            long deadline = Environment.TickCount64 + TimeoutMs;
            while (true)
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) break;
                stream.ReadTimeout = (int)remaining;
                int count = stream.Read(reply, 0, reply.Length);
                if (decode(reply.AsSpan(0, count)) is { } reading) return reading with { DeviceName = name };
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return new BatteryReading(BatteryStatus.Waiting, DeviceName: name);
        }
        return new BatteryReading(BatteryStatus.Waiting, DeviceName: name);
    }

    private static HidStream? Open(int vid, int pid, string collection, out bool attached, out string? name)
    {
        attached = false;
        name = null;
        foreach (var device in DeviceList.Local.GetHidDevices(vid, pid))
        {
            attached = true;
            if (!device.DevicePath.Contains(collection, StringComparison.OrdinalIgnoreCase)) continue;
            string? product = ReadProductName(device);
            if (device.TryOpen(out var stream))
            {
                name = product;
                return stream;
            }
            name ??= product;
        }
        return null;
    }

    private static string? ReadProductName(HidDevice device)
    {
        try
        {
            string? name = device.GetProductName()?.Trim();
            return !string.IsNullOrEmpty(name) && !name.Any(char.IsControl) ? name : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static BatteryReading? DecodeMouse(ReadOnlySpan<byte> report) =>
        report.Length >= 8 && report[0] == 8 && report[1] == 4 && report[2] == 0 && report[6] <= 100
            ? new BatteryReading(BatteryStatus.Current, report[6]) : null;

    private static BatteryReading? DecodeHeadset(ReadOnlySpan<byte> report)
    {
        if (report.Length < 7 || report[0] != 0x51) return null;
        // The receiver can explicitly report a power-off event.
        if (report[1] == 0x05 && report[6] == 0)
            return new BatteryReading(BatteryStatus.Disconnected);
        if (report.Length >= 13 && report[1] == 0x0b && report[8] == 4 && report[10] <= 100)
            return new BatteryReading(BatteryStatus.Current, report[10]);
        return null;
    }
}
