using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;

// The placement approach follows Jelling (MIT), copyright 2026 Sebastian Koschel.
// The strip is a non-activating layered child of the taskbar, never a topmost desktop window.
internal sealed class TaskbarStrip : NativeWindow, IDisposable
{
    private const int PreferredWidth = 145;
    private const int MinimumWidth = 124;
    private const string StripClass = "PeripheralBatteryStrip";
    private const uint NoResizeMoveOrActivate = 0x0001 | 0x0002 | 0x0010;
    private static readonly WindowProc windowProc = DefWindowProc;
    private static readonly PropertyCondition taskButton = new(
        AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer");
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2_000 };
    private readonly BatteryFlyout menu;
    private BatteryReading mouse, headset;
    private bool measuring, disposed, lightTheme, highContrast;
    private int missedMeasurements;
    private TaskbarLayout? appliedLayout;
    private RECT lastArea;
    internal string DebugStatus { get; private set; } = "initial";

    public TaskbarStrip(BatteryFlyout menu)
    {
        this.menu = menu;
        timer.Tick += async (_, _) => await Recheck();
        timer.Start();
        _ = Recheck();
    }

    public void SetReadings(BatteryReading mouse, BatteryReading headset)
    {
        if (this.mouse == mouse && this.headset == headset) return;
        this.mouse = mouse;
        this.headset = headset;
        menu.SetReadings(mouse, headset);
        if (appliedLayout is not { } layout || Handle == IntPtr.Zero) return;
        try
        {
            Draw(lastArea, layout.Dpi, lightTheme, highContrast);
        }
        catch (Win32Exception ex)
        {
            HideStrip(ex.Message);
        }
    }

    private async Task Recheck()
    {
        if (disposed) return;
        var layout = ReadLayout();
        if (layout is null)
        {
            HideStrip("taskbar windows unavailable");
            return;
        }
        ValidatePreviousArea(layout.Value);
        if (measuring) return;
        measuring = true;
        try
        {
            // UI Automation can wait for Explorer. Keep this off the shared taskbar/UI input queue.
            var result = await Task.Run(() => ReadButtonEdge(layout.Value));
            if (disposed) return;
            var currentLayout = ReadLayout();
            if (layout != currentLayout)
            {
                if (currentLayout is { } current)
                    ValidatePreviousArea(current);
                else
                    HideStrip("taskbar windows unavailable");
                return;
            }
            if (result.Edge is not { } edge)
            {
                // Explorer can briefly return an empty tree while rebuilding its buttons.
                missedMeasurements++;
                if (appliedLayout.HasValue && Handle != IntPtr.Zero && missedMeasurements == 1)
                    DebugStatus = $"using previous placement: {result.Failure}";
                else
                    HideStrip(result.Failure!);
                return;
            }

            missedMeasurements = 0;
            if (CalculateArea(layout.Value, edge) is not { } area)
            {
                HideStrip($"no clear space: tasks end at {edge}, tray starts at {layout.Value.Tray.Left}");
                return;
            }

            bool recreated = Handle == IntPtr.Zero || !IsWindow(Handle);
            if (recreated) CreateStrip(layout.Value.Parent);
            bool light = IsLightTheme();
            bool contrast = SystemInformation.HighContrast;
            if (recreated || !lastArea.Equals(area) || light != lightTheme || contrast != highContrast)
            {
                if (!SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, NoResizeMoveOrActivate))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                Draw(area, layout.Value.Dpi, light, contrast);
            }
            lastArea = area;
            lightTheme = light;
            highContrast = contrast;
            appliedLayout = layout;
            DebugStatus = $"visible: parent={layout.Value.Parent}, handle={Handle}, area={FormatArea(area)}, dpi={layout.Value.Dpi}, tasksEnd={edge}";
        }
        catch (Win32Exception ex) { HideStrip($"Win32 error {ex.NativeErrorCode}: {ex.Message}"); }
        finally { measuring = false; }
    }

    private void ValidatePreviousArea(TaskbarLayout layout)
    {
        if (appliedLayout is not { } previous || previous == layout) return;
        // Keep the existing strip during harmless changes, such as a tray icon disappearing.
        if (previous.Parent != layout.Parent || previous.Dpi != layout.Dpi ||
            Handle == IntPtr.Zero || !GetWindowRect(Handle, out var area) ||
            area.Left < Math.Max(layout.Bar.Left, layout.TaskList.Right) || area.Right > layout.Tray.Left ||
            area.Top < Math.Max(layout.Bar.Top, layout.Tray.Top) ||
            area.Bottom > Math.Min(layout.Bar.Bottom, layout.Tray.Bottom))
            HideStrip("previous placement no longer fits");
    }

    private void CreateStrip(IntPtr parent)
    {
        DestroyStrip();
        IntPtr previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(parent));
        if (previous == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var instance = GetModuleHandle(null);
            var wc = new WNDCLASS
            {
                Size = (uint)Marshal.SizeOf<WNDCLASS>(),
                Instance = instance,
                WndProc = Marshal.GetFunctionPointerForDelegate(windowProc),
                ClassName = StripClass
            };
            if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr child = CreateWindowEx(0x00080000 | 0x00000004, StripClass, "Заряд устройств",
                0x50000000, 0, 0, 0, 0, parent, IntPtr.Zero, instance, IntPtr.Zero);
            if (child == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            AssignHandle(child);
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    internal static string PlacementDiagnostic()
    {
        if (ReadLayout() is not { } layout) return "taskbar windows unavailable";
        var result = ReadButtonEdge(layout);
        if (result.Edge is not { } edge) return result.Failure!;
        string geometry = $"dpi={layout.Dpi}, taskbar={FormatArea(layout.Bar)}, tray={FormatArea(layout.Tray)}, taskList={FormatArea(layout.TaskList)}, tasksEnd={edge}";
        return CalculateArea(layout, edge) is { } area
            ? $"parent={layout.Parent}, area={FormatArea(area)}, {geometry}"
            : $"no clear space: {geometry}";
    }

    private static TaskbarLayout? ReadLayout()
    {
        var bar = FindWindow("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero) return null;
        var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
        var list = FindWindowEx(bar, IntPtr.Zero, "ReBarWindow32", null);
        uint dpi = GetDpiForWindow(bar);
        if (tray == IntPtr.Zero || list == IntPtr.Zero || dpi == 0 ||
            !GetWindowRect(bar, out var b) || !GetWindowRect(tray, out var t) ||
            !GetWindowRect(list, out var l) || b.Right - b.Left <= b.Bottom - b.Top ||
            t.Left <= b.Left || t.Left >= b.Right || t.Bottom <= t.Top) return null;
        return new TaskbarLayout(bar, tray, list, b, t, l, dpi);
    }

    private static (int? Edge, string? Failure) ReadButtonEdge(TaskbarLayout layout)
    {
        try
        {
            var root = AutomationElement.FromHandle(layout.Parent);
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            cache.Add(AutomationElement.BoundingRectangleProperty);
            AutomationElementCollection buttons;
            using (cache.Activate())
                buttons = root.FindAll(TreeScope.Descendants, taskButton);

            int? edge = null;
            foreach (AutomationElement button in buttons)
            {
                var rect = button.Cached.BoundingRectangle;
                if (rect.IsEmpty || !double.IsFinite(rect.Right) || rect.Width <= 0 || rect.Height <= 0 ||
                    rect.Right <= layout.Bar.Left || rect.Left >= layout.Bar.Right ||
                    rect.Bottom <= layout.Bar.Top || rect.Top >= layout.Bar.Bottom) continue;
                int right = (int)Math.Ceiling(Math.Min(rect.Right, layout.Bar.Right));
                edge = Math.Max(edge ?? right, right);
            }
            return edge.HasValue ? (edge, null) : (null, "no task button bounds from Explorer");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return (null, $"UI Automation: {ex.Message}");
        }
    }

    private static RECT? CalculateArea(TaskbarLayout layout, int edge)
    {
        double scale = layout.Dpi / 96.0;
        var bar = layout.Bar;
        var tray = layout.Tray;
        int availableFrom = Math.Max(Math.Max(bar.Left, layout.TaskList.Right), edge + (int)Math.Ceiling(24 * scale));
        int width = Math.Min(tray.Left - availableFrom, (int)Math.Ceiling(PreferredWidth * scale));
        int top = Math.Max(tray.Top, bar.Top), bottom = Math.Min(tray.Bottom, bar.Bottom);
        if (width < Math.Ceiling(MinimumWidth * scale) || bottom <= top) return null;
        return new RECT { Left = tray.Left - width - bar.Left, Top = top - bar.Top, Right = tray.Left - bar.Left, Bottom = bottom - bar.Top };
    }

    private static string FormatArea(RECT area) => $"{area.Left},{area.Top},{area.Right},{area.Bottom}";

    private static bool IsLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
    }

    private void Draw(RECT area, uint dpi, bool light, bool contrast)
    {
        int width = area.Right - area.Left, height = area.Bottom - area.Top;
        if (width <= 0 || height <= 0 || Handle == IntPtr.Zero) return;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            BatteryVisual.Prepare(g);
            float scale = dpi / 96f;
            g.ScaleTransform(scale, scale);
            DrawPanel(g, width / scale, height / scale, light, contrast);
        }
        IntPtr screen = GetDC(IntPtr.Zero), dc = IntPtr.Zero, image = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            dc = CreateCompatibleDC(screen);
            if (dc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            image = bitmap.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(dc, image);
            if (old == IntPtr.Zero || old == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var pos = new POINT { X = area.Left, Y = area.Top }; var size = new SIZE { Width = width, Height = height };
            var src = new POINT(); var blend = new BLEND { Alpha = 255, Format = 1 };
            if (!UpdateLayeredWindow(Handle, screen, ref pos, ref size, dc, ref src, 0, ref blend, 2))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateLayeredWindow failed");
        }
        finally
        {
            if (old != IntPtr.Zero && old != new IntPtr(-1)) SelectObject(dc, old);
            if (image != IntPtr.Zero) DeleteObject(image);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private void DrawPanel(Graphics g, float width, float height, bool light, bool contrast)
    {
        var palette = contrast ? BatteryPalette.HighContrast : light ? BatteryPalette.Light : BatteryPalette.Dark;
        float mid = height / 2;
        float panelHeight = Math.Min(30, height);
        using var surface = new SolidBrush(contrast ? palette.Surface : light
            ? Color.FromArgb(22, 38, 57, 78) : Color.FromArgb(27, 204, 222, 244));
        using var divider = new Pen(contrast ? palette.Border : Color.FromArgb(62, palette.Muted), 1);
        g.FillRoundedRectangle(surface, new RectangleF(3, mid - panelHeight / 2, width - 7, panelHeight), 8);
        g.DrawLine(divider, width / 2, mid - 7, width / 2, mid + 7);

        using var font = new Font("Segoe UI Semibold", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        DrawIndicator(false, headset, width / 4);
        DrawIndicator(true, mouse, width * 3 / 4);

        void DrawIndicator(bool isMouse, BatteryReading reading, float center)
        {
            bool disconnected = reading.Status == BatteryStatus.Disconnected;
            Color icon = reading.Level.HasValue && !disconnected ? palette.Text : palette.Muted;
            BatteryVisual.DrawDevice(g, isMouse, center - 23, mid - 8, icon);
            if (disconnected)
            {
                BatteryVisual.DrawDisconnected(g, center - 1, mid - 6, palette.Muted);
                return;
            }

            Color text = BatteryPalette.IsLow(reading.Level) ? palette.Low : icon;
            using var brush = new SolidBrush(text);
            g.DrawString(BatteryVisual.LevelText(reading.Level), font, brush, new RectangleF(center - 3, 0, 35, height), format);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = (IntPtr)3; return; } // no activation
        if (m.Msg is 0x0202 or 0x0205) // left or right button up
        {
            if (appliedLayout is { } layout && GetWindowRect(Handle, out var rect))
                menu.ShowAt(Handle, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), layout.Dpi, lightTheme);
            return;
        }
        if (m.Msg is 0x0201 or 0x0204 or 0x007B) return; // do not forward to Explorer
        base.WndProc(ref m);
    }
    private void HideStrip(string reason)
    {
        DebugStatus = reason;
        appliedLayout = null;
        missedMeasurements = 0;
        DestroyStrip();
    }

    private void DestroyStrip()
    {
        if (menu.Visible) menu.Close();
        if (Handle == IntPtr.Zero) return;
        var old = Handle;
        ReleaseHandle();
        if (IsWindow(old)) DestroyWindow(old);
    }

    public void Dispose()
    {
        disposed = true;
        timer.Dispose();
        DestroyStrip();
    }

    private readonly record struct TaskbarLayout(IntPtr Parent, IntPtr TrayWindow, IntPtr ListWindow,
        RECT Bar, RECT Tray, RECT TaskList, uint Dpi);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential, Pack=1)] private struct BLEND { public byte Operation, Flags, Alpha, Format; }
    private delegate IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, EntryPoint="DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] private struct WNDCLASS { public uint Size, Style; public IntPtr WndProc; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string? MenuName, ClassName; public IntPtr SmallIcon; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern ushort RegisterClassEx(ref WNDCLASS wc);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError=true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError=true)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr dc, ref POINT dst, ref SIZE size, IntPtr srcdc, ref POINT src, int color, ref BLEND blend, int flags);
}
