using Seamline.Core;

namespace Seamline.LinuxApp;

/// <summary>Display strings shared by the overlays and the main window.</summary>
internal static class MonitorText
{
    public static string Orientation(MonitorOrientation orientation) => orientation switch
    {
        MonitorOrientation.Landscape => "Landscape",
        MonitorOrientation.Portrait => "Portrait",
        MonitorOrientation.FlippedLandscape => "Landscape (flipped)",
        MonitorOrientation.FlippedPortrait => "Portrait (flipped)",
        _ => orientation.ToString(),
    };

    public static string Resolution(MonitorInfo monitor) => $"{monitor.ScreenWidth}×{monitor.ScreenHeight}";

    public static string Position(MonitorInfo monitor) => $"({monitor.PositionX}, {monitor.PositionY})";

    /// <summary>The 1-based number shown on overview tiles and card chips: the
    /// monitor's place in the compositor's order (Linux has no \\.\DISPLAYn numbering),
    /// so tile and chip always cross-reference.</summary>
    public static string Index(MonitorLayout layout, MonitorInfo monitor)
    {
        for (int i = 0; i < layout.Monitors.Count; i++)
        {
            if (ReferenceEquals(layout.Monitors[i], monitor))
                return (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return "?";
    }

    /// <summary>Card title: the EDID product name when present, else the display name.</summary>
    public static string Title(MonitorInfo monitor)
        => monitor.FriendlyMonitorName.Length > 0 ? monitor.FriendlyMonitorName
            : monitor.MonitorName.Length > 0 ? monitor.MonitorName
            : monitor.DeviceName;
}
