using System.Runtime.InteropServices;

internal sealed class BatteryFlyout : ContextMenuStrip
{
    private const int PanelWidth = 304;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WH_MOUSE_LL = 14;
    private const int DismissMessage = 0x8001; // WM_APP + 1
    private readonly Font headingFont = new("Segoe UI Semibold", 10.5f);
    private readonly ToolStripLabel heading;
    private readonly DeviceRow headset = new(false, "Гарнитура");
    private readonly DeviceRow mouse = new(true, "Мышь");
    private readonly ToolStripMenuItem refresh = new("Обновить показания");
    private readonly ToolStripMenuItem exit = new("Выход");
    private readonly MouseHookProc mouseHookProc;
    private nint mouseHook;
    private nint stripWindow;
    private bool dismissPending;

    internal BatteryPalette Palette { get; private set; } = BatteryPalette.Dark;
    internal float DpiScale { get; private set; } = 1;
    internal event EventHandler? RefreshRequested;
    internal event EventHandler? ExitRequested;

    public BatteryFlyout()
    {
        mouseHookProc = OnMouseInput;
        AccessibleName = "Заряд устройств";
        ShowImageMargin = false;
        ShowCheckMargin = false;
        heading = new ToolStripLabel("Заряд устройств") { Font = headingFont, TextAlign = ContentAlignment.MiddleLeft };
        refresh.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        exit.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        Items.AddRange([heading, headset, mouse, refresh, exit]);
        Renderer = new PanelRenderer();
        SetReadings(default, default);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            // A flyout must stay out of the taskbar even while WinForms changes its owner.
            parameters.ExStyle = (parameters.ExStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            return parameters;
        }
    }

    internal void SetReadings(BatteryReading mouseReading, BatteryReading headsetReading)
    {
        mouse.SetReading(mouseReading);
        headset.SetReading(headsetReading);
    }

    internal void ShowAt(nint anchorWindow, Rectangle anchor, uint dpi, bool light)
    {
        if (Visible)
        {
            Close();
            return;
        }

        stripWindow = anchorWindow;
        DpiScale = dpi / 96f;
        Palette = SystemInformation.HighContrast ? BatteryPalette.HighContrast : light ? BatteryPalette.Light : BatteryPalette.Dark;
        SuspendLayout();
        MaximumSize = new Size(Pixels(PanelWidth), 0);
        Padding = new Padding(Pixels(8));
        SetSize(heading, 33, topMargin: 0);
        SetSize(headset, 48, topMargin: 3);
        SetSize(mouse, 48, topMargin: 4);
        SetSize(refresh, 29, topMargin: 7);
        SetSize(exit, 27, topMargin: 0);
        ResumeLayout(true);

        var screen = Screen.FromRectangle(anchor);
        if (anchor.Top - screen.WorkingArea.Top >= GetPreferredSize(Size.Empty).Height + Pixels(6))
            Show(new Point(anchor.Right, anchor.Top - Pixels(6)), ToolStripDropDownDirection.AboveLeft);
        else
            Show(new Point(anchor.Right, anchor.Bottom + Pixels(6)), ToolStripDropDownDirection.BelowLeft);
    }

    protected override void OnOpened(EventArgs e)
    {
        // The menu can open without taking focus from the desktop or the active app.
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseHookProc, GetModuleHandle(null), 0);
        base.OnOpened(e);
    }

    protected override void OnClosing(ToolStripDropDownClosingEventArgs e)
    {
        base.OnClosing(e);
        // Let the strip's mouse-up handler toggle the panel. WinForms sees its mouse-down first.
        if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked && !dismissPending &&
            WindowFromPoint(Cursor.Position) == stripWindow)
            e.Cancel = true;
    }

    protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
    {
        StopWatchingClicks();
        base.OnClosed(e);
    }

    private nint OnMouseInput(int code, nint message, nint data)
    {
        if (code == 0 && !dismissPending && message.ToInt32() is 0x0201 or 0x0204 or 0x0207 or 0x020B)
        {
            // MSLLHOOKSTRUCT starts with a POINT in screen coordinates.
            var point = Marshal.PtrToStructure<Point>(data);
            if (!Bounds.Contains(point) && WindowFromPoint(point) != stripWindow)
                dismissPending = PostMessage(Handle, DismissMessage, 0, 0);
        }

        return CallNextHookEx(0, code, message, data);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == DismissMessage)
        {
            if (dismissPending) Close(ToolStripDropDownCloseReason.AppClicked);
            return;
        }

        base.WndProc(ref m);
    }

    private void StopWatchingClicks()
    {
        dismissPending = false;
        if (mouseHook == 0) return;
        UnhookWindowsHookEx(mouseHook);
        mouseHook = 0;
    }

    private int Pixels(int value) => (int)Math.Round(value * DpiScale);

    private void SetSize(ToolStripItem item, int height, int topMargin)
    {
        item.AutoSize = false;
        item.Size = new Size(Pixels(PanelWidth - 16), Pixels(height));
        item.Margin = new Padding(0, Pixels(topMargin), 0, 0);
        item.Padding = new Padding(Pixels(8), 0, Pixels(8), 0);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) StopWatchingClicks();
        base.Dispose(disposing);
        if (disposing) headingFont.Dispose();
    }

    private delegate nint MouseHookProc(int code, nint message, nint data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookEx(int type, MouseHookProc callback, nint module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    private sealed class DeviceRow(bool isMouse, string kind) : ToolStripLabel
    {
        private BatteryReading reading;

        internal void SetReading(BatteryReading value)
        {
            reading = value;
            Text = value.DeviceName ?? kind;
            string description = value.Status == BatteryStatus.Disconnected || value.Level is null
                ? Caption
                : $"{Caption}, {BatteryVisual.LevelText(value.Level)}";
            AccessibleName = $"{Text}, {description}";
            Invalidate();
        }

        private string Caption => reading.Status switch
        {
            BatteryStatus.Disconnected => "Отключено",
            BatteryStatus.Current => "На связи",
            _ => reading.Level.HasValue ? "Последний заряд" : "Ждём данные"
        };

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Owner is not BatteryFlyout panel) return;
            var g = e.Graphics;
            var palette = panel.Palette;
            var state = g.Save();
            try
            {
                g.ScaleTransform(panel.DpiScale, panel.DpiScale);
                BatteryVisual.Prepare(g);
                float width = Width / panel.DpiScale;
                float height = Height / panel.DpiScale;
                bool disconnected = reading.Status == BatteryStatus.Disconnected;
                int? level = reading.Level;
                using var card = new SolidBrush(palette.Card);
                using var tile = new SolidBrush(palette.Surface);
                using var mainText = new SolidBrush(palette.Text);
                using var mutedText = new SolidBrush(palette.Muted);
                using var charge = new SolidBrush(palette.ChargeColor(level));
                using var track = new SolidBrush(palette.Track);
                using var nameFont = new Font("Segoe UI Semibold", 13, FontStyle.Regular, GraphicsUnit.Pixel);
                using var captionFont = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
                using var valueFont = new Font("Segoe UI Semibold", 14, FontStyle.Regular, GraphicsUnit.Pixel);
                using var alignment = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
                using var nameFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                const int trackWidth = 48;
                float trackX = width - trackWidth - 11;

                g.FillRoundedRectangle(card, new RectangleF(0, 0, width, height), 8);
                g.FillRoundedRectangle(tile, new RectangleF(8, 8, 32, 32), 7);
                BatteryVisual.DrawDevice(g, isMouse, 16, 16, disconnected ? palette.Muted : palette.Accent);
                g.DrawString(Text, nameFont, mainText, new RectangleF(47, 7, trackX - 56, 20), nameFormat);
                g.DrawString(Caption, captionFont, mutedText, 47, 25);

                if (disconnected)
                {
                    BatteryVisual.DrawDisconnected(g, width - 23, 18, palette.Muted);
                    return;
                }

                Brush valueBrush = BatteryPalette.IsLow(level) ? charge : level.HasValue ? mainText : mutedText;
                g.DrawString(BatteryVisual.LevelText(level), valueFont, valueBrush, new RectangleF(trackX, 7, trackWidth + 2, 20), alignment);
                g.FillRoundedRectangle(track, new RectangleF(trackX, 30, trackWidth, 4), 2);
                if (level is > 0)
                    g.FillRoundedRectangle(charge, new RectangleF(trackX, 30, trackWidth * level.Value / 100f, 4), 2);
            }
            finally { g.Restore(state); }
        }
    }

    private sealed class PanelRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is not BatteryFlyout panel) return;
            using var brush = new SolidBrush(panel.Palette.Surface);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is not BatteryFlyout panel) return;
            using var pen = new Pen(panel.Palette.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.ToolStrip is not BatteryFlyout panel || !e.Item.Selected) return;
            using var brush = new SolidBrush(panel.Palette.Selected);
            e.Graphics.FillRectangle(brush, new Rectangle(0, 0, e.Item.Width, e.Item.Height));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.ToolStrip is BatteryFlyout panel)
            {
                e.TextColor = SystemInformation.HighContrast && e.Item.Selected ? SystemColors.HighlightText
                    : e.Item == panel.refresh ? panel.Palette.Accent
                    : e.Item == panel.exit ? panel.Palette.Muted : panel.Palette.Text;
            }
            base.OnRenderItemText(e);
        }
    }
}
