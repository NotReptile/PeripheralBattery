using System.Drawing.Drawing2D;
using System.Drawing.Text;

internal sealed record BatteryPalette(Color Surface, Color Card, Color Border, Color Text, Color Muted,
    Color Accent, Color Low, Color Track, Color Selected)
{
    internal static BatteryPalette Dark { get; } = new(
        Color.FromArgb(25, 30, 39), Color.FromArgb(33, 41, 52), Color.FromArgb(68, 80, 97),
        Color.FromArgb(240, 244, 250), Color.FromArgb(168, 182, 198), Color.FromArgb(112, 220, 199),
        Color.FromArgb(255, 145, 130), Color.FromArgb(62, 76, 91), Color.FromArgb(46, 59, 72));

    internal static BatteryPalette Light { get; } = new(
        Color.FromArgb(246, 249, 253), Color.FromArgb(231, 238, 246), Color.FromArgb(174, 188, 205),
        Color.FromArgb(24, 35, 49), Color.FromArgb(80, 96, 116), Color.FromArgb(0, 110, 96),
        Color.FromArgb(167, 49, 37), Color.FromArgb(195, 207, 220), Color.FromArgb(212, 225, 238));

    internal static BatteryPalette HighContrast => new(SystemColors.Menu, SystemColors.Menu, SystemColors.MenuText,
        SystemColors.MenuText, SystemColors.MenuText, SystemColors.MenuText, SystemColors.MenuText,
        SystemColors.GrayText, SystemColors.Highlight);

    internal static bool IsLow(int? level) => level is <= 20;
    internal Color ChargeColor(int? level) => IsLow(level) ? Low : Accent;
}

internal static class BatteryVisual
{
    internal static string LevelText(int? level) => level is int value ? $"{value}%" : "…";

    internal static void Prepare(Graphics graphics)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    internal static void DrawDevice(Graphics graphics, bool mouse, float x, float y, Color color)
    {
        using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (mouse)
        {
            using var body = RoundedRectangle(new RectangleF(x + 2.8f, y + 0.9f, 10.4f, 14.2f), 4.8f);
            graphics.DrawPath(pen, body);
            graphics.DrawLine(pen, x + 8, y + 3.2f, x + 8, y + 6.2f);
            return;
        }

        graphics.DrawArc(pen, x + 1.9f, y + 2, 12.2f, 11.6f, 180, 180);
        graphics.DrawLine(pen, x + 1.9f, y + 7.8f, x + 1.9f, y + 11.7f);
        graphics.DrawLine(pen, x + 14.1f, y + 7.8f, x + 14.1f, y + 11.7f);
        using var brush = new SolidBrush(color);
        graphics.FillRoundedRectangle(brush, new RectangleF(x + 2.7f, y + 8.6f, 3.3f, 5.3f), 1.25f);
        graphics.FillRoundedRectangle(brush, new RectangleF(x + 10, y + 8.6f, 3.3f, 5.3f), 1.25f);
    }

    internal static void DrawDisconnected(Graphics graphics, float x, float y, Color color)
    {
        using var pen = new Pen(color, 1.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawEllipse(pen, x + 1, y + 1, 10, 10);
        graphics.DrawLine(pen, x + 2.5f, y + 9.5f, x + 9.5f, y + 2.5f);
    }

    internal static void FillRoundedRectangle(this Graphics graphics, Brush brush, RectangleF area, float radius)
    {
        using var path = RoundedRectangle(area, radius);
        graphics.FillPath(brush, path);
    }

    private static GraphicsPath RoundedRectangle(RectangleF area, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(area.Width, area.Height));
        path.AddArc(area.Left, area.Top, diameter, diameter, 180, 90);
        path.AddArc(area.Right - diameter, area.Top, diameter, diameter, 270, 90);
        path.AddArc(area.Right - diameter, area.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(area.Left, area.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
