using System.Drawing;
using Seamline.Core;

namespace Seamline.Linux;

/// <summary>A logical monitor as sent to ApplyMonitorsConfig.</summary>
internal sealed record MutterLogicalMonitorConfig(
    int X,
    int Y,
    double Scale,
    uint Transform,
    bool IsPrimary,
    IReadOnlyList<MutterMonitorConfig> Monitors);

/// <summary>One connector inside a logical monitor config: the mode to keep plus the
/// round-tripped properties.</summary>
internal sealed record MutterMonitorConfig(string Connector, string ModeId, MutterMonitorProperties Properties);

/// <summary>A complete ApplyMonitorsConfig request (minus the method).</summary>
internal sealed record MutterApplyRequest(
    uint Serial,
    IReadOnlyList<MutterLogicalMonitorConfig> LogicalMonitors,
    MutterLayoutMode? LayoutMode);

/// <summary>
/// Pure translation between Mutter's layout and Seamline's model — no D-Bus here, so
/// every rule is unit-tested.
///
/// Coordinates: Seamline's model is primary-relative (primary at (0,0), negative values
/// valid), exactly like Windows' virtual screen. Mutter instead normalizes its layout so
/// the top-left-most monitor sits at (0,0) — the primary can be anywhere. Reading
/// subtracts the primary's Mutter position; writing adds it back and re-normalizes the
/// whole layout to a (0,0) origin, as Mutter requires. Both directions anchor on the
/// primary, which never moves, so the translation is stable across applies.
/// </summary>
internal static class MutterLayout
{
    /// <summary>Maps the current state to Seamline monitors, in Mutter's logical-monitor
    /// order. A mirrored logical monitor maps to one entry named after its first connector.</summary>
    public static IReadOnlyList<MonitorInfo> ToMonitors(MutterState state, Func<string, string>? adapterName = null)
    {
        (int originX, int originY) = PrimaryOrigin(state);
        var result = new List<MonitorInfo>();
        foreach (MutterLogicalMonitor logical in state.LogicalMonitors)
        {
            if (logical.Connectors.Count == 0)
                continue;
            string connector = logical.Connectors[0];
            MutterMonitor? monitor = state.FindMonitor(connector);
            (int width, int height) = LayoutSize(state, logical);
            result.Add(new MonitorInfo
            {
                DeviceName = connector,
                MonitorName = monitor?.DisplayName ?? "",
                FriendlyMonitorName = monitor is null ? "" : FriendlyName(monitor),
                DisplayAdapter = adapterName?.Invoke(connector) ?? "",
                ScreenWidth = width,
                ScreenHeight = height,
                PositionX = logical.X - originX,
                PositionY = logical.Y - originY,
                Orientation = (MonitorOrientation)(logical.Transform & 3),
                IsPrimary = logical.IsPrimary,
            });
        }
        return result;
    }

    /// <summary>Bounding box of all logical monitors, primary-relative.</summary>
    public static Rectangle VirtualBounds(MutterState state)
    {
        if (state.LogicalMonitors.Count == 0)
            return Rectangle.Empty;
        (int originX, int originY) = PrimaryOrigin(state);
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (MutterLogicalMonitor logical in state.LogicalMonitors)
        {
            (int width, int height) = LayoutSize(state, logical);
            left = Math.Min(left, logical.X);
            top = Math.Min(top, logical.Y);
            right = Math.Max(right, logical.X + width);
            bottom = Math.Max(bottom, logical.Y + height);
        }
        return new Rectangle(left - originX, top - originY, right - left, bottom - top);
    }

    /// <summary>
    /// Builds the apply request for the current state with the given monitors moved to
    /// new primary-relative positions; every other property (scale, transform, mode,
    /// primary flag, monitor properties) is kept exactly. Throws
    /// <see cref="KeyNotFoundException"/> when a staged device is not an active
    /// logical monitor of <paramref name="state"/> (topology changed since staging).
    /// </summary>
    public static MutterApplyRequest BuildApply(
        MutterState state, IReadOnlyDictionary<string, (int X, int Y)> stagedPositions)
    {
        foreach (string device in stagedPositions.Keys)
        {
            if (!state.LogicalMonitors.Any(l => l.Connectors.Count > 0 && l.Connectors[0] == device))
                throw new KeyNotFoundException($"'{device}' is not an active monitor.");
        }

        (int originX, int originY) = PrimaryOrigin(state);
        var positioned = new List<(MutterLogicalMonitor Logical, int X, int Y)>();
        foreach (MutterLogicalMonitor logical in state.LogicalMonitors)
        {
            if (logical.Connectors.Count == 0)
                continue;
            (int x, int y) = stagedPositions.TryGetValue(logical.Connectors[0], out (int X, int Y) staged)
                ? (staged.X + originX, staged.Y + originY)
                : (logical.X, logical.Y);
            positioned.Add((logical, x, y));
        }

        // Mutter rejects layouts whose top-left-most monitor is not at the origin.
        int minX = positioned.Count > 0 ? positioned.Min(p => p.X) : 0;
        int minY = positioned.Count > 0 ? positioned.Min(p => p.Y) : 0;

        var configs = positioned.Select(p => new MutterLogicalMonitorConfig(
            p.X - minX,
            p.Y - minY,
            p.Logical.Scale,
            p.Logical.Transform,
            p.Logical.IsPrimary,
            p.Logical.Connectors.Select(c => MonitorConfig(state, c)).ToList())).ToList();

        return new MutterApplyRequest(
            state.Serial,
            configs,
            state.SupportsChangingLayoutMode ? state.LayoutMode : null);
    }

    /// <summary>True when applying <paramref name="request"/> would not move anything
    /// relative to <paramref name="state"/> — such an apply is skipped entirely (no
    /// modeset, no GNOME confirmation prompt for a no-op).</summary>
    public static bool IsNoOp(MutterState state, MutterApplyRequest request)
    {
        var current = state.LogicalMonitors.Where(l => l.Connectors.Count > 0).ToList();
        if (current.Count != request.LogicalMonitors.Count)
            return false;
        for (int i = 0; i < current.Count; i++)
        {
            if (current[i].X != request.LogicalMonitors[i].X || current[i].Y != request.LogicalMonitors[i].Y)
                return false;
        }
        return true;
    }

    /// <summary>Size of a logical monitor in layout units: the current mode, swapped for
    /// 90°/270° transforms, divided by the scale in the logical layout mode.</summary>
    public static (int Width, int Height) LayoutSize(MutterState state, MutterLogicalMonitor logical)
    {
        MutterMode? mode = logical.Connectors.Count > 0
            ? state.FindMonitor(logical.Connectors[0])?.CurrentMode
            : null;
        if (mode is null)
            return (0, 0);
        bool rotated = (logical.Transform & 1) == 1;
        double width = rotated ? mode.Height : mode.Width;
        double height = rotated ? mode.Width : mode.Height;
        if (state.LayoutMode == MutterLayoutMode.Logical && logical.Scale > 0)
        {
            width /= logical.Scale;
            height /= logical.Scale;
        }
        return ((int)Math.Round(width), (int)Math.Round(height));
    }

    private static (int X, int Y) PrimaryOrigin(MutterState state)
    {
        MutterLogicalMonitor? primary = state.LogicalMonitors.FirstOrDefault(l => l.IsPrimary)
            ?? state.LogicalMonitors.FirstOrDefault();
        return primary is null ? (0, 0) : (primary.X, primary.Y);
    }

    private static MutterMonitorConfig MonitorConfig(MutterState state, string connector)
    {
        MutterMonitor monitor = state.FindMonitor(connector)
            ?? throw new KeyNotFoundException($"Mutter reported no monitor for connector '{connector}'.");
        MutterMode mode = monitor.CurrentMode
            ?? throw new KeyNotFoundException($"Connector '{connector}' has no current mode.");
        return new MutterMonitorConfig(connector, mode.Id, monitor.Properties);
    }

    private static string FriendlyName(MutterMonitor monitor)
    {
        // The EDID product string is what Windows shows as the friendly name
        // ("DELL U2719D"); some panels leave it empty.
        if (monitor.Product.Length > 0 && monitor.Product != "unknown")
            return monitor.Product;
        return monitor.DisplayName;
    }
}
