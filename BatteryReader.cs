using System.IO;
using HidSharp;

internal enum BatteryStatus
{
    Waiting,
    Current,
    Disconnected
}

internal readonly record struct BatteryReading(BatteryStatus Status, int? Level = null)
{
    internal BatteryReading Apply(BatteryReading sample)
    {
        // Silence preserves the last reading and cannot undo a confirmed disconnect.
        if (sample.Status == BatteryStatus.Waiting && Status == BatteryStatus.Disconnected) return this;
        return sample with { Level = sample.Level ?? Level };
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
        try
        {
            using var stream = Open(vid, pid, collection, out bool attached);
            if (stream == null) return attached ? default : new BatteryReading(BatteryStatus.Disconnected);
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
                if (decode(reply.AsSpan(0, count)) is { } reading) return reading;
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return default;
        }
        return default;
    }

    private static HidStream? Open(int vid, int pid, string collection, out bool attached)
    {
        attached = false;
        foreach (var device in DeviceList.Local.GetHidDevices(vid, pid))
        {
            attached = true;
            if (device.DevicePath.Contains(collection, StringComparison.OrdinalIgnoreCase) &&
                device.TryOpen(out var stream)) return stream;
        }
        return null;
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
