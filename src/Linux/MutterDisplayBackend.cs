using System.Drawing;
using Seamline.Core;
using Tmds.DBus.Protocol;

namespace Seamline.Linux;

/// <summary>Result codes of the Mutter backend (DisplayChangeResult.Code). 0 is success.</summary>
public static class MutterResults
{
    public static readonly DisplayChangeResult Successful = new(0, "MUTTER_OK");

    /// <summary>The apply would not change anything and was skipped.</summary>
    public static readonly DisplayChangeResult NoChange = new(0, "MUTTER_OK_NO_CHANGE");

    public static DisplayChangeResult UnknownDevice(string device) => new(1, $"MUTTER_UNKNOWN_DEVICE: {device}");

    /// <summary>Mutter refused the layout (gaps, overlaps, stale serial, …) — nothing changed.</summary>
    public static DisplayChangeResult Rejected(string message) => new(2, $"MUTTER_REJECTED: {message}");

    public static DisplayChangeResult BusError(string message) => new(3, $"MUTTER_DBUS_ERROR: {message}");

    /// <summary>A staged monitor vanished between staging and commit.</summary>
    public static DisplayChangeResult TopologyChanged(string message) => new(4, $"MUTTER_TOPOLOGY_CHANGED: {message}");
}

/// <summary>
/// IDisplayBackend for GNOME (Mutter) on Wayland or X11, via
/// org.gnome.Mutter.DisplayConfig on the session bus.
///
/// Mutter's ApplyMonitorsConfig takes the WHOLE layout in one call, so the two-phase
/// protocol maps directly: StagePosition only records the target in memory, and
/// CommitStaged reads a fresh state, builds one complete layout from it and applies it
/// atomically. Unlike Windows, Mutter rejects invalid layouts (gaps, overlaps) with an
/// error instead of silently normalizing them — the error is surfaced as the commit
/// result and nothing changes. A commit that would not move anything is skipped
/// entirely, so no-op reverts never trigger GNOME's confirmation prompt.
/// </summary>
public sealed class MutterDisplayBackend : IDisplayBackend, IDisposable
{
    private readonly MutterDisplayConfig _config = new();
    private readonly Dictionary<string, (int X, int Y)> _staged = new();

    /// <summary>How CommitStaged applies. Persistent (the default) stores the layout and
    /// makes GNOME Shell show its keep/revert prompt; Temporary applies without storing.</summary>
    public MutterApplyMethod ApplyMethod { get; set; } = MutterApplyMethod.Persistent;

    public IReadOnlyList<MonitorInfo> EnumerateMonitors()
        => MutterLayout.ToMonitors(_config.GetCurrentState(), DrmAdapterNames.Lookup);

    public Rectangle GetVirtualScreenBounds() => MutterLayout.VirtualBounds(_config.GetCurrentState());

    public DisplayChangeResult StagePosition(string deviceName, int x, int y)
    {
        MutterState state;
        try
        {
            state = _config.GetCurrentState();
        }
        catch (Exception e) when (e is DBusExceptionBase or InvalidOperationException)
        {
            return MutterResults.BusError(e.Message);
        }
        if (!state.LogicalMonitors.Any(l => l.Connectors.Count > 0 && l.Connectors[0] == deviceName))
            return MutterResults.UnknownDevice(deviceName);
        _staged[deviceName] = (x, y);
        return MutterResults.Successful;
    }

    public DisplayChangeResult CommitStaged()
    {
        try
        {
            MutterState state = _config.GetCurrentState();
            MutterApplyRequest request;
            try
            {
                request = MutterLayout.BuildApply(state, _staged);
            }
            catch (KeyNotFoundException e)
            {
                return MutterResults.TopologyChanged(e.Message);
            }
            if (MutterLayout.IsNoOp(state, request) && ApplyMethod != MutterApplyMethod.Verify)
                return MutterResults.NoChange;
            _config.ApplyMonitorsConfig(request, ApplyMethod);
            return MutterResults.Successful;
        }
        catch (DBusErrorReplyException e)
        {
            return MutterResults.Rejected(e.ErrorMessage);
        }
        catch (Exception e) when (e is DBusExceptionBase or InvalidOperationException)
        {
            return MutterResults.BusError(e.Message);
        }
        finally
        {
            _staged.Clear();
        }
    }

    /// <summary>Raised on a D-Bus worker thread whenever Mutter's monitor configuration
    /// changes (hot-plug, applies — including our own). Marshal before touching UI.</summary>
    public IDisposable WatchMonitorsChanged(Action handler) => _config.WatchMonitorsChanged(handler);

    public void Dispose() => _config.Dispose();
}
