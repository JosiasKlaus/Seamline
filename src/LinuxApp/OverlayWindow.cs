using Seamline.Core;

namespace Seamline.LinuxApp;

/// <summary>
/// One fullscreen overlay per monitor. Wayland forbids clients from positioning
/// windows, so instead of setting bounds (as on Windows) the window is fullscreened
/// ON its monitor — the compositor then covers that output exactly. The drawing
/// surface works in the compositor's layout units, the same units as the model's
/// positions (physical pixels at scale 1).
///
/// Window GEOMETRY therefore never follows keypresses at all; line REPAINTS follow
/// monitor/settings changes (MonitorLayout event contract).
/// </summary>
internal sealed class OverlayWindow
{
    // GDK keyvals.
    private const uint KeyEscape = 0xff1b;
    private const uint KeyLeft = 0xff51;
    private const uint KeyUp = 0xff52;
    private const uint KeyRight = 0xff53;
    private const uint KeyDown = 0xff54;
    private const uint KeyPageUp = 0xff55;
    private const uint KeyPageDown = 0xff56;

    private readonly SessionCoordinator _coordinator;
    private readonly MonitorInfo _monitor;
    private readonly AlignSettings _settings;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly Gtk.DrawingArea _canvas;
    private readonly Gtk.Fixed _boxLayer;
    private readonly Gtk.Box _infoBox;
    private readonly Gtk.Label _infoTitle;
    private readonly Gtk.Box? _controlBox;
    private readonly Gtk.Label _badge;
    private readonly Gtk.Label _hint;
    private readonly Gtk.Label _cursorLabel;
    private bool _boxesPlaced;
    private bool _closed;

    public OverlayWindow(SessionCoordinator coordinator, MonitorInfo monitor, AlignSettings settings,
        Gtk.Application application)
    {
        _coordinator = coordinator;
        _monitor = monitor;
        _settings = settings;

        Window = Gtk.Window.New();
        Window.SetApplication(application);
        Window.SetTitle($"Seamline {monitor.DeviceName}");
        Window.SetDecorated(false);
        Window.AddCssClass("seamline-overlay");

        _canvas = Gtk.DrawingArea.New();
        _canvas.SetHexpand(true);
        _canvas.SetVexpand(true);
        _canvas.SetDrawFunc(Draw);
        _canvas.OnResize += (_, _) => PlaceBoxes();

        _boxLayer = Gtk.Fixed.New();
        _infoBox = OverlayBoxes.InfoBox(monitor, _subscriptions, out _infoTitle);
        // Control box added last so it stays on top when dragged over the info box.
        _boxLayer.Put(_infoBox, 0, 0);
        if (monitor.IsPrimary)
        {
            _controlBox = OverlayBoxes.ControlBox(coordinator, settings, _subscriptions);
            _boxLayer.Put(_controlBox, 0, 0);
        }

        // Selection = OS focus. A badge at top-center instead of an edge frame:
        // the frame would sit exactly where line continuity is judged.
        _badge = Gtk.Label.New("Selected");
        _badge.AddCssClass("seamline-badge");
        _badge.SetHalign(Gtk.Align.Center);
        _badge.SetValign(Gtk.Align.Start);
        _badge.SetCanTarget(false);
        _badge.SetVisible(false);

        _hint = Gtk.Label.New("");
        _hint.AddCssClass("seamline-hint");
        _hint.SetJustify(Gtk.Justification.Center);
        _hint.SetHalign(Gtk.Align.Center);
        _hint.SetValign(Gtk.Align.End);
        _hint.SetMarginBottom(Math.Max(0, (int)(monitor.ScreenHeight * 0.25)));
        _hint.SetCanTarget(false);
        _hint.SetVisible(false);

        _cursorLabel = Gtk.Label.New("");
        _cursorLabel.AddCssClass("seamline-cursor");
        _cursorLabel.SetHalign(Gtk.Align.Start);
        _cursorLabel.SetValign(Gtk.Align.Start);
        _cursorLabel.SetCanTarget(false);
        _cursorLabel.SetVisible(false);

        var overlay = Gtk.Overlay.New();
        overlay.SetChild(_canvas);
        overlay.AddOverlay(_hint);
        overlay.AddOverlay(_badge);
        overlay.AddOverlay(_cursorLabel);
        overlay.AddOverlay(_boxLayer);
        Window.SetChild(overlay);

        InstallInput();
        InstallDragging();

        Window.OnNotify += (_, args) =>
        {
            if (args.Pspec.GetName() == "is-active")
                OnActiveChanged();
        };
        Window.OnCloseRequest += (_, _) =>
        {
            // A user-closed overlay (Alt+F4) must not orphan the session: route it
            // through the abort path, which then closes every overlay properly.
            if (_coordinator.IsClosingOverlays)
                return false;
            _coordinator.RequestClose();
            return true;
        };
        Window.OnDestroy += (_, _) => OnClosed();

        _settings.PropertyChanged += OnSettingsChanged;
        _monitor.PropertyChanged += OnMonitorChanged;
        _subscriptions.Add(_settings.WhenChanged(nameof(AlignSettings.ShowInfoBox), UpdateInfoBoxVisibility));
        UpdateInfoBoxVisibility();
        UpdateHint();
    }

    public Gtk.Window Window { get; }

    public string DeviceName => _monitor.DeviceName;

    public bool IsActive => Window.GetIsActive();

    /// <summary>Fullscreens the window on its monitor and shows it.</summary>
    public void Show(Gdk.Monitor gdkMonitor)
    {
        Window.FullscreenOnMonitor(gdkMonitor);
        Window.Present();
    }

    public void Activate() => Window.Present();

    public void Close() => Window.Destroy();

    public void Invalidate()
    {
        if (_closed)
            return;
        UpdateHint();
        _canvas.QueueDraw();
    }

    private void Draw(Gtk.DrawingArea area, Cairo.Context cr, int width, int height)
    {
        cr.SetSourceRgb(1, 1, 1);
        cr.Paint();
        cr.SetSourceRgb(0, 0, 0);
        // Axis-aligned lines are filled pixel rectangles — crisp regardless of the
        // antialiasing setting, which only affects the diagonals.
        cr.Antialias = _settings.Antialiasing ? Cairo.Antialias.Default : Cairo.Antialias.None;

        if (_settings.ShowDiagonalLines)
        {
            cr.LineWidth = 1;
            foreach (LineSegment s in LineGeometry.DiagonalSegments(_monitor.ScreenWidth, _monitor.ScreenHeight))
            {
                cr.MoveTo(s.X1, s.Y1);
                cr.LineTo(s.X2, s.Y2);
            }
            cr.Stroke();
        }

        // A 0 px pen still draws a 1 px line, as GDI+ does on Windows.
        int thickness = Math.Max(1, (int)Math.Round(_settings.LineThickness));
        if (_settings.ShowHorizontalLines)
        {
            int referenceCenterY = _coordinator.ReferenceCenterY;
            foreach (LineSegment s in LineGeometry.HorizontalSegments(
                         referenceCenterY, _settings.LineSpacing, _monitor.PositionY, _monitor.ScreenWidth))
                cr.Rectangle(s.X1, s.Y1 - thickness / 2, s.X2 - s.X1, thickness);
            cr.Fill();
        }

        if (_settings.ShowVerticalLines)
        {
            int referenceCenterX = _coordinator.ReferenceCenterX;
            foreach (LineSegment s in LineGeometry.VerticalSegments(
                         referenceCenterX, _settings.LineSpacing, _monitor.PositionX, _monitor.ScreenHeight))
                cr.Rectangle(s.X1 - thickness / 2, s.Y1, thickness, s.Y2 - s.Y1);
            cr.Fill();
        }

    }

    /// <summary>Never a silent white overlay: a hint whenever lines are enabled but
    /// none of them reach this monitor. Runs before a redraw is queued — widget
    /// visibility must not change from inside the draw function (mid-snapshot).</summary>
    private void UpdateHint()
    {
        bool horizontalVisible = _settings.ShowHorizontalLines && LineGeometry.AnyHorizontalSegmentVisible(
            _coordinator.ReferenceCenterY, _settings.LineSpacing, _monitor.PositionY,
            _monitor.ScreenWidth, _monitor.ScreenHeight);
        bool verticalVisible = _settings.ShowVerticalLines && LineGeometry.AnyVerticalSegmentVisible(
            _coordinator.ReferenceCenterX, _settings.LineSpacing, _monitor.PositionX,
            _monitor.ScreenHeight, _monitor.ScreenWidth);
        bool showHint = (_settings.ShowHorizontalLines || _settings.ShowVerticalLines)
            && !horizontalVisible && !verticalVisible;
        if (showHint)
        {
            string hint = "The alignment lines lie outside this monitor's visible area.\n"
                + "Lines follow the selected screen's row and column — click the screen you want to align.";
            if (!_settings.ShowVerticalLines)
                hint += "\nFor screens stacked above/below each other, enable vertical lines in the Control Box.";
            if (_hint.GetLabel() != hint)
                _hint.SetLabel(hint);
        }
        if (_hint.GetVisible() != showHint)
            _hint.SetVisible(showHint);
    }

    private void InstallInput()
    {
        var keys = Gtk.EventControllerKey.New();
        // Capture phase on the secondaries: arrows must never move keyboard focus
        // first. The primary uses bubble phase so its control-box fields (spin
        // buttons) still receive the arrow keys — movement is refused there anyway.
        keys.SetPropagationPhase(_monitor.IsPrimary ? Gtk.PropagationPhase.Bubble : Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (_, args) => HandleKey(args.Keyval, args.State);
        Window.AddController(keys);

        // Swallowed, faithful to the original.
        var scroll = Gtk.EventControllerScroll.New(Gtk.EventControllerScrollFlags.BothAxes);
        scroll.OnScroll += (_, _) => true;
        Window.AddController(scroll);

        var motion = Gtk.EventControllerMotion.New();
        motion.OnMotion += (_, args) => OnPointerMotion(args.X, args.Y);
        motion.OnLeave += (_, _) => _cursorLabel.SetVisible(false);
        Window.AddController(motion);

        // Clicking a screen selects it (focus follows the click on Wayland anyway;
        // this also covers compositors with click-to-focus quirks).
        var click = Gtk.GestureClick.New();
        click.OnPressed += (_, _) =>
        {
            if (!Window.GetIsActive())
                Window.Present();
        };
        _canvas.AddController(click);
    }

    private bool HandleKey(uint keyval, Gdk.ModifierType state)
    {
        // Vertical keys are modifier-insensitive, like the original (Ctrl+Up still
        // moves). Horizontal keys use Shift for 10 px since PageUp/PageDown belong
        // to the vertical axis.
        int horizontalStep = (state & Gdk.ModifierType.ShiftMask) != 0 ? 10 : 1;
        switch (keyval)
        {
            case KeyEscape:
                _coordinator.RequestClose();
                return true;
            case KeyUp or KeyDown or KeyPageUp or KeyPageDown or KeyLeft or KeyRight when _monitor.IsPrimary:
                return false; // pass through: the primary never moves
            case KeyUp:
                _coordinator.MoveMonitor(_monitor, 0, +1);
                return true;
            case KeyDown:
                _coordinator.MoveMonitor(_monitor, 0, -1);
                return true;
            case KeyPageUp:
                _coordinator.MoveMonitor(_monitor, 0, +10);
                return true;
            case KeyPageDown:
                _coordinator.MoveMonitor(_monitor, 0, -10);
                return true;
            // The LINE follows the key (Left = +deltaX shrinks local x = ref − posX),
            // mirroring Up (+deltaY) moving the lines up. Do not "fix".
            case KeyLeft:
                _coordinator.MoveMonitor(_monitor, +horizontalStep, 0);
                return true;
            case KeyRight:
                _coordinator.MoveMonitor(_monitor, -horizontalStep, 0);
                return true;
            default:
                return false;
        }
    }

    private void OnPointerMotion(double x, double y)
    {
        if (!_settings.ShowCursorPosition)
        {
            _cursorLabel.SetVisible(false);
            return;
        }
        // Wayland exposes only surface-local pointer coordinates; the overlay covers
        // its monitor exactly, so global = monitor position + local.
        int globalX = _monitor.PositionX + (int)Math.Floor(x);
        int globalY = _monitor.PositionY + (int)Math.Floor(y);
        _cursorLabel.SetLabel($"{globalX}, {globalY}");
        _cursorLabel.SetMarginStart((int)x + 16);
        _cursorLabel.SetMarginTop((int)y + 16);
        _cursorLabel.SetVisible(true);
    }

    /// <summary>Cards are dragged by their title row. The gesture lives on the
    /// stationary box layer, so moving a card never shifts the gesture's own frame.</summary>
    private void InstallDragging()
    {
        var drag = Gtk.GestureDrag.New();
        Gtk.Widget? dragged = null;
        double startX = 0, startY = 0;
        drag.OnDragBegin += (_, args) =>
        {
            dragged = FindDraggableCard(_boxLayer.Pick(args.StartX, args.StartY, Gtk.PickFlags.Default));
            if (dragged is null)
            {
                drag.SetState(Gtk.EventSequenceState.Denied);
                return;
            }
            _boxLayer.GetChildPosition(dragged, out startX, out startY);
            drag.SetState(Gtk.EventSequenceState.Claimed);
        };
        drag.OnDragUpdate += (_, args) =>
        {
            if (dragged is not null)
                _boxLayer.Move(dragged, startX + args.OffsetX, startY + args.OffsetY);
        };
        drag.OnDragEnd += (_, _) => dragged = null;
        _boxLayer.AddController(drag);
    }

    private Gtk.Widget? FindDraggableCard(Gtk.Widget? picked)
    {
        bool onHandle = false;
        for (Gtk.Widget? w = picked; w is not null; w = w.GetParent())
        {
            if (w.HasCssClass(OverlayBoxes.DragHandleClass))
                onHandle = true;
            if (ReferenceEquals(w, _infoBox) || ReferenceEquals(w, _controlBox))
                return onHandle ? w : null;
        }
        return null;
    }

    /// <summary>Info box centered; on the primary, info box + control box are centered
    /// as a unit with the control box to the right, vertically centered. Done once,
    /// when the overlay first gets its size; dragged cards keep their place.</summary>
    private void PlaceBoxes()
    {
        int width = _canvas.GetWidth();
        int height = _canvas.GetHeight();
        if (_boxesPlaced || width <= 0 || height <= 0)
            return;
        _boxesPlaced = true;
        (int infoW, int infoH) = NaturalSize(_infoBox);
        if (_controlBox is null)
        {
            _boxLayer.Move(_infoBox, (width - infoW) / 2.0, (height - infoH) / 2.0);
            return;
        }
        const int gap = 24;
        (int controlW, int controlH) = NaturalSize(_controlBox);
        double left = (width - (infoW + gap + controlW)) / 2.0;
        _boxLayer.Move(_infoBox, left, (height - infoH) / 2.0);
        _boxLayer.Move(_controlBox, left + infoW + gap, (height - controlH) / 2.0);
    }

    private static (int Width, int Height) NaturalSize(Gtk.Widget widget)
    {
        widget.Measure(Gtk.Orientation.Horizontal, -1, out _, out int width, out _, out _);
        widget.Measure(Gtk.Orientation.Vertical, width, out _, out int height, out _, out _);
        return (width, height);
    }

    private void OnActiveChanged()
    {
        if (_closed)
            return;
        bool active = Window.GetIsActive();
        if (active)
            _coordinator.NotifyOverlaySelected(_monitor);
        _badge.SetVisible(active);
        if (active)
            _infoTitle.AddCssClass("selected");
        else
            _infoTitle.RemoveCssClass("selected");
        Invalidate();
    }

    private void UpdateInfoBoxVisibility() => _infoBox.SetVisible(_settings.ShowInfoBox);

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AlignSettings.ShowCursorPosition) && !_settings.ShowCursorPosition)
            _cursorLabel.SetVisible(false);
        Invalidate();
    }

    private void OnMonitorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Invalidate();

    private void OnClosed()
    {
        if (_closed)
            return;
        _closed = true;
        _settings.PropertyChanged -= OnSettingsChanged;
        _monitor.PropertyChanged -= OnMonitorChanged;
        foreach (IDisposable s in _subscriptions)
            s.Dispose();
        _subscriptions.Clear();
        _coordinator.HandleOverlayClosed(this);
    }
}
