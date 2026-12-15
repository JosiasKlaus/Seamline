namespace Seamline.Linux;

/// <summary>One mode of a physical monitor, as reported by Mutter's GetCurrentState.</summary>
internal sealed record MutterMode(string Id, int Width, int Height, double RefreshRate, bool IsCurrent);

/// <summary>
/// A physical monitor (connector) as reported by Mutter. <see cref="Properties"/> keeps
/// the raw per-monitor properties that ApplyMonitorsConfig must be handed back
/// (color mode, RGB range, underscanning) so an apply never resets them.
/// </summary>
internal sealed record MutterMonitor(
    string Connector,
    string Vendor,
    string Product,
    string Serial,
    IReadOnlyList<MutterMode> Modes,
    string DisplayName,
    MutterMonitorProperties Properties)
{
    public MutterMode? CurrentMode => Modes.FirstOrDefault(m => m.IsCurrent);
}

/// <summary>The per-monitor properties Seamline round-trips through an apply.
/// Null means "not reported by this Mutter version" — then it is not sent back either.</summary>
internal sealed record MutterMonitorProperties(uint? ColorMode, uint? RgbRange, bool? IsUnderscanning);

/// <summary>
/// A logical monitor: a positioned region of the layout, backed by one connector (or
/// several in mirror mode). Transform is the Wayland output transform 0–7
/// (0–3: rotation by 90° steps, 4–7: the same, mirrored).
/// </summary>
internal sealed record MutterLogicalMonitor(
    int X,
    int Y,
    double Scale,
    uint Transform,
    bool IsPrimary,
    IReadOnlyList<string> Connectors);

/// <summary>Mutter's layout modes (the 'layout-mode' state property).</summary>
internal enum MutterLayoutMode : uint
{
    /// <summary>Positions and sizes in logical (scaled) units — GNOME's default on Wayland.</summary>
    Logical = 1,

    /// <summary>Positions and sizes in physical pixels.</summary>
    Physical = 2,
}

/// <summary>
/// Snapshot of org.gnome.Mutter.DisplayConfig.GetCurrentState. The serial must be
/// echoed by ApplyMonitorsConfig; a stale serial is rejected by Mutter.
/// </summary>
internal sealed record MutterState(
    uint Serial,
    IReadOnlyList<MutterMonitor> Monitors,
    IReadOnlyList<MutterLogicalMonitor> LogicalMonitors,
    MutterLayoutMode LayoutMode,
    bool SupportsChangingLayoutMode)
{
    public MutterMonitor? FindMonitor(string connector)
        => Monitors.FirstOrDefault(m => m.Connector == connector);
}
