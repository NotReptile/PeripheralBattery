using System.IO;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--diagnostic")
        {
            var mouse = BatteryReader.ReadMouse();
            var headset = BatteryReader.ReadHeadset();
            File.WriteAllLines(args[1], [$"mouse={mouse.ToDiagnosticString()}", $"headset={headset.ToDiagnosticString()}"]);
            return;
        }

        ApplicationConfiguration.Initialize();
        if (args.Length == 2 && args[0] == "--placement")
        {
            File.WriteAllText(args[1], Task.Run(TaskbarStrip.PlacementDiagnostic).GetAwaiter().GetResult());
            return;
        }

        using var mutex = new Mutex(true, "Local\\PeripheralBattery", out bool first);
        if (!first) return;

        if (args.Length == 2 && args[0] == "--stripcheck")
        {
            using var context = new ApplicationContext();
            using var menu = new BatteryFlyout();
            using var strip = new TaskbarStrip(menu);
            using var timer = new System.Windows.Forms.Timer { Interval = 5000 };
            timer.Tick += (_, _) =>
            {
                File.WriteAllText(args[1], strip.DebugStatus);
                timer.Stop();
                context.ExitThread();
            };
            timer.Start();
            Application.Run(context);
            return;
        }

        using var app = new BatteryApp();
        Application.Run(app);
    }
}

internal sealed class BatteryApp : ApplicationContext
{
    private const int NormalPollMs = 120_000;
    private const int RetryPollMs = 10_000;
    private readonly BatteryFlyout menu = new();
    private readonly System.Windows.Forms.Timer timer = new();
    private readonly TaskbarStrip strip;
    private BatterySample mouse, headset;
    private bool busy, disposed;

    public BatteryApp()
    {
        menu.RefreshRequested += async (_, _) => await RefreshStatus(force: true);
        menu.ExitRequested += (_, _) => ExitThread();
        timer.Tick += async (_, _) => await RefreshStatus();
        strip = new TaskbarStrip(menu);
        timer.Interval = 1;
        timer.Start();
    }

    private async Task RefreshStatus(bool force = false)
    {
        if (busy || disposed) return;
        busy = true;
        timer.Stop();
        try
        {
            var mousePoll = PollDevice(BatteryReader.ReadMouse, mouse, force);
            var headsetPoll = PollDevice(BatteryReader.ReadHeadset, headset, force);
            await Task.WhenAll(mousePoll, headsetPoll);
            if (disposed) return;

            mouse = await mousePoll;
            headset = await headsetPoll;
            strip.SetReadings(mouse.Reading, headset.Reading);
        }
        finally
        {
            busy = false;
            if (!disposed)
            {
                long nextPoll = Math.Min(mouse.NextPoll, headset.NextPoll);
                timer.Interval = (int)Math.Max(1, nextPoll - Environment.TickCount64);
                timer.Start();
            }
        }
    }

    private static async Task<BatterySample> PollDevice(Func<BatteryReading> read, BatterySample last, bool force)
    {
        if (!force && last.NextPoll > Environment.TickCount64) return last;
        var sample = await Task.Run(read).ConfigureAwait(false);
        int interval = sample.Status == BatteryStatus.Current ? NormalPollMs : RetryPollMs;
        return new BatterySample(last.Reading.Apply(sample), Environment.TickCount64 + interval);
    }

    protected override void ExitThreadCore()
    {
        Dispose();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            timer.Dispose();
            strip.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }

    private readonly record struct BatterySample(BatteryReading Reading, long NextPoll);
}
