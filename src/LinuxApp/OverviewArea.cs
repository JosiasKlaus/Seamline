using Seamline.Core;

namespace Seamline.LinuxApp;

/// <summary>
/// Non-interactive miniature of the virtual layout, drawn like GNOME's display
/// settings: rounded tiles, the primary in the accent color, centered index numbers.
/// The fit transform is computed from scratch on every draw. Redraws on LayoutChanged
/// (post-apply/membership — never pending edits) and on theme/accent changes.
/// </summary>
internal sealed class OverviewArea
{
    private const double FitMargin = 24;
    private const double TileRadius = 6;

    private readonly MonitorLayout _layout;

    public OverviewArea(MonitorLayout layout)
    {
        _layout = layout;
        Widget = Gtk.DrawingArea.New();
        Widget.SetHexpand(true);
        Widget.SetVexpand(true);
        Widget.SetContentHeight(220);
        Widget.AddCssClass("card");
        Widget.SetDrawFunc(Draw);
        layout.LayoutChanged += () => Widget.QueueDraw();
        Adw.StyleManager styles = Adw.StyleManager.GetDefault();
        styles.OnNotify += (_, args) =>
        {
            if (args.Pspec.GetName() is "dark" or "accent-color" or "high-contrast")
                Widget.QueueDraw();
        };
    }

    public Gtk.DrawingArea Widget { get; }

    private void Draw(Gtk.DrawingArea area, Cairo.Context cr, int width, int height)
    {
        if (width <= 2 || height <= 2 || _layout.Count == 0)
            return;
        Adw.StyleManager styles = Adw.StyleManager.GetDefault();
        bool dark = styles.GetDark();
        Gdk.RGBA accent = styles.GetAccentColorRgba();

        // Bounding rectangle of all monitors; the mapping is purely proportional.
        int vLeft = _layout.Monitors.Min(m => m.PositionX);
        int vTop = _layout.Monitors.Min(m => m.PositionY);
        int vRight = _layout.Monitors.Max(m => m.PositionX + m.ScreenWidth);
        int vBottom = _layout.Monitors.Max(m => m.PositionY + m.ScreenHeight);
        double vWidth = Math.Max(1, vRight - vLeft);
        double vHeight = Math.Max(1, vBottom - vTop);
        double scale = Math.Min((width - 2 * FitMargin) / vWidth, (height - 2 * FitMargin) / vHeight);
        if (scale <= 0)
            return;
        double offsetX = (width - vWidth * scale) / 2 - vLeft * scale;
        double offsetY = (height - vHeight * scale) / 2 - vTop * scale;

        foreach (MonitorInfo monitor in _layout.Monitors)
        {
            double x = monitor.PositionX * scale + offsetX + 2;
            double y = monitor.PositionY * scale + offsetY + 2;
            double w = monitor.ScreenWidth * scale - 4;
            double h = monitor.ScreenHeight * scale - 4;
            if (w < 4 || h < 4)
                continue;
            RoundedRectangle(cr, x, y, w, h, TileRadius);
            if (monitor.IsPrimary)
                cr.SetSourceRgb(accent.Red, accent.Green, accent.Blue);
            else if (dark)
                cr.SetSourceRgb(0.30, 0.30, 0.32);
            else
                cr.SetSourceRgb(0.85, 0.85, 0.87);
            cr.Fill();

            string index = MonitorText.Index(_layout, monitor);
            if (monitor.IsPrimary || dark)
                cr.SetSourceRgb(1, 1, 1);
            else
                cr.SetSourceRgb(0.12, 0.12, 0.12);
            cr.SelectFontFace("Sans", Cairo.FontSlant.Normal, Cairo.FontWeight.Bold);
            double fontSize = Math.Min(h * 0.42, w * 0.6);
            cr.SetFontSize(Math.Max(6, fontSize));
            cr.TextExtents(index, out Cairo.TextExtents extents);
            cr.MoveTo(x + (w - extents.Width) / 2 - extents.XBearing, y + (h - extents.Height) / 2 - extents.YBearing);
            cr.ShowText(index);
        }
    }

    private static void RoundedRectangle(Cairo.Context cr, double x, double y, double w, double h, double r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        cr.NewPath();
        cr.Arc(x + w - r, y + r, r, -Math.PI / 2, 0);
        cr.Arc(x + w - r, y + h - r, r, 0, Math.PI / 2);
        cr.Arc(x + r, y + h - r, r, Math.PI / 2, Math.PI);
        cr.Arc(x + r, y + r, r, Math.PI, 3 * Math.PI / 2);
        cr.ClosePath();
    }
}
