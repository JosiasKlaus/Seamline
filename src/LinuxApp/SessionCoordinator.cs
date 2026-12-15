using Seamline.Core;

namespace Seamline.LinuxApp;

/// <summary>
/// UI glue for one alignment session: an overlay per monitor on start, input routed
/// to the controller, the apply flow, and every overlay closed when the session ends
/// (however it ends). Lifetime: one coordinator per controller/layout, app-lifetime.
///
/// Apply on GNOME: the layout is applied persistently and GNOME Shell itself shows
/// its "Keep these display settings?" prompt with an automatic revert on timeout —
/// the compositor-side equivalent of the Windows rollback dialog. The session ends
/// right after a successful apply (the controller confirms immediately) so the
/// overlays get out of the way of the shell's prompt.
/// </summary>
internal sealed class SessionCoordinator
{
    private readonly AlignController _controller;
    private readonly MonitorLayout _layout;
    private readonly Gtk.Application _application;
    private readonly List<OverlayWindow> _overlays = [];
    private MonitorInfo? _referenceMonitor;
    private MonitorInfo? _columnReferenceMonitor;
    private bool _closingOverlays;

    public SessionCoordinator(AlignController controller, MonitorLayout layout, Gtk.Application application,
        bool persistSettings = true)
    {
        _controller = controller;
        _layout = layout;
        _application = application;
        if (persistSettings)
        {
            // Applied before SessionStarted is observable, saved on every end path.
            controller.SettingsInitializer = SettingsStore.ApplyTo;
            controller.SessionEnded += SettingsStore.Save;
        }
        controller.SessionEnded += _ => CloseOverlays();
        // Pending in-memory edits move lines everywhere (any monitor may be the
        // reference), so every overlay repaints on any member change. Overlay
        // geometry is owned by the compositor (fullscreen-on-monitor), so there is
        // nothing to do on LayoutChanged.
        layout.MonitorChanged += _ => InvalidateOverlays();
    }

    /// <summary>Raised after the session ended and every overlay is closed.</summary>
    public event Action? SessionClosed;

    public IReadOnlyList<OverlayWindow> Overlays => _overlays;

    internal bool IsClosingOverlays => _closingOverlays;

    /// <summary>Virtual-screen center of the current row reference (horizontal lines).</summary>
    internal int ReferenceCenterY => AlignmentReference.CenterY(
        _referenceMonitor ?? _layout.PrimaryMonitor ?? _layout.Monitors[0]);

    /// <summary>Virtual-screen center of the current column reference (vertical lines).</summary>
    internal int ReferenceCenterX => AlignmentReference.CenterX(
        _columnReferenceMonitor ?? _layout.PrimaryMonitor ?? _layout.Monitors[0]);

    /// <summary>An overlay became active: re-resolve both line references for it.</summary>
    internal void NotifyOverlaySelected(MonitorInfo monitor)
    {
        if (_controller.State == AlignSessionState.Idle || !_layout.TryGet(monitor.DeviceName, out _))
            return;
        MonitorInfo row = AlignmentReference.Resolve(monitor, _layout.Monitors);
        MonitorInfo column = AlignmentReference.ResolveColumn(monitor, _layout.Monitors);
        if (!ReferenceEquals(row, _referenceMonitor) || !ReferenceEquals(column, _columnReferenceMonitor))
        {
            _referenceMonitor = row;
            _columnReferenceMonitor = column;
            InvalidateOverlays();
        }
    }

    /// <summary>Starts a session. Returns false (and starts nothing) when a model
    /// monitor has no matching GDK monitor — the overlays could not cover it.</summary>
    public bool StartSession(out string? error)
    {
        if (_overlays.Count > 0)
            CloseOverlays(); // defensive: no session may start over leftover windows

        Dictionary<string, Gdk.Monitor> gdkMonitors = GdkMonitorsByConnector();
        string[] missing = _layout.Monitors.Select(m => m.DeviceName).Where(d => !gdkMonitors.ContainsKey(d)).ToArray();
        if (missing.Length > 0)
        {
            error = $"No GTK monitor found for {string.Join(", ", missing)}.";
            return false;
        }

        _controller.StartSession();
        _referenceMonitor = _layout.PrimaryMonitor;
        _columnReferenceMonitor = _layout.PrimaryMonitor;
        foreach (MonitorInfo monitor in _layout.Monitors)
        {
            var overlay = new OverlayWindow(this, monitor, _controller.Settings!, _application);
            _overlays.Add(overlay);
            overlay.Show(gdkMonitors[monitor.DeviceName]);
        }

        // Deterministic initial focus: the first secondary, so arrow keys work
        // immediately (the primary never moves anyway).
        OverlayWindow? firstSecondary = _overlays.FirstOrDefault(o =>
            _layout.TryGet(o.DeviceName, out MonitorInfo? m) && !m.IsPrimary);
        (firstSecondary ?? _overlays.FirstOrDefault())?.Activate();
        error = null;
        return true;
    }

    public void MoveMonitor(MonitorInfo monitor, int deltaX, int deltaY)
        => _controller.TryMove(monitor.DeviceName, deltaX, deltaY);

    /// <summary>Escape or the Close button: abort with in-memory rollback.</summary>
    public void RequestClose()
    {
        if (_controller.State == AlignSessionState.Aligning)
            _controller.AbortSession();
    }

    public void RequestReset()
    {
        if (_controller.State == AlignSessionState.Aligning)
            _controller.ResetPositions();
    }

    /// <summary>Apply → (GNOME's keep/revert prompt) → session ends. On failure the
    /// session stays open with the edits intact and a warning is shown.</summary>
    public void RequestApply()
    {
        if (_controller.State != AlignSessionState.Aligning)
            return;

        ApplyOutcome outcome = _controller.Apply();
        if (_controller.State == AlignSessionState.Confirming)
        {
            // The compositor owns the keep/revert decision (and its timeout) from here.
            _controller.ConfirmApplied();
            return;
        }
        ShowApplyNotConfirming(outcome);
    }

    /// <summary>An overlay was destroyed (coordinator-driven or external). Prunes the
    /// list; an externally closed overlay aborts the session so the remaining
    /// overlays never end up stranded.</summary>
    internal void HandleOverlayClosed(OverlayWindow overlay)
    {
        _overlays.Remove(overlay);
        if (!_closingOverlays && _controller.State == AlignSessionState.Aligning)
            _controller.AbortSession();
    }

    private static Dictionary<string, Gdk.Monitor> GdkMonitorsByConnector()
    {
        var result = new Dictionary<string, Gdk.Monitor>();
        Gio.ListModel monitors = Gdk.Display.GetDefault()!.GetMonitors();
        for (uint i = 0; i < monitors.GetNItems(); i++)
        {
            if (monitors.GetObject(i) is Gdk.Monitor monitor && monitor.GetConnector() is { } connector)
                result[connector] = monitor;
        }
        return result;
    }

    private void InvalidateOverlays()
    {
        foreach (OverlayWindow overlay in _overlays.ToArray())
            overlay.Invalidate();
    }

    private void CloseOverlays()
    {
        if (_closingOverlays)
            return;
        _closingOverlays = true;
        try
        {
            foreach (OverlayWindow overlay in _overlays.ToArray())
            {
                try
                {
                    overlay.Close();
                }
                catch
                {
                    // Best effort: one failing teardown must not strand the rest.
                }
            }
        }
        finally
        {
            _overlays.Clear();
            _closingOverlays = false;
            SessionClosed?.Invoke();
        }
    }

    private void ShowApplyNotConfirming(ApplyOutcome outcome)
    {
        // A mid-apply invalidation (topology changed while committing) is not a
        // failure: the commit may have been applied and kept.
        string message = outcome.Succeeded
            ? "The layout was applied, but the monitor configuration changed at the same time. Please check the result."
            : DescribeFailure(outcome);
        var dialog = Adw.AlertDialog.New("Seamline", message);
        dialog.AddResponse("ok", "OK");
        dialog.SetDefaultResponse("ok");
        dialog.SetCloseResponse("ok");
        // Parent on an overlay, or the dialog would open behind the fullscreen windows.
        Gtk.Widget? parent = _overlays.FirstOrDefault(o => o.IsActive)?.Window
            ?? _overlays.FirstOrDefault()?.Window;
        dialog.Present(parent);
    }

    private static string DescribeFailure(ApplyOutcome outcome)
    {
        var lines = new List<string> { "The new layout could not be applied." };
        foreach ((string device, DisplayChangeResult result) in outcome.Applied.StageResults)
        {
            if (!result.Succeeded)
                lines.Add($"{device}: {result}");
        }
        if (outcome.Applied.CommitResult is { Succeeded: false } commit)
        {
            lines.Add($"Apply: {commit}");
            if (commit.Name.Contains("not adjacent", StringComparison.OrdinalIgnoreCase))
                lines.Add("GNOME requires every monitor to touch a neighbor without gaps or overlaps — "
                    + "move screens only along the edge they share.");
        }
        if (outcome.AutoRevert is not null)
            lines.Add(outcome.AutoRevert.Succeeded
                ? "The previous configuration is still active."
                : "Warning: restoring the previous configuration did not fully succeed.");
        return string.Join(Environment.NewLine, lines);
    }
}
