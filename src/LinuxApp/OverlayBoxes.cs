using Seamline.Core;

namespace Seamline.LinuxApp;

/// <summary>
/// The pinned-dark cards floating on the overlays: "Display Information" on every
/// overlay, the "Control Box" (session settings + Apply/Close/Reset) on the primary.
/// Each card's title row is its drag handle (see OverlayWindow).
/// </summary>
internal static class OverlayBoxes
{
    public const string DragHandleClass = "seamline-title";

    public static Gtk.Box Card(string title, out Gtk.Label titleLabel)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        card.AddCssClass("seamline-card");
        card.SetHalign(Gtk.Align.Start);
        card.SetValign(Gtk.Align.Start);
        titleLabel = Gtk.Label.New(title);
        titleLabel.AddCssClass(DragHandleClass);
        titleLabel.SetXalign(0);
        titleLabel.SetHalign(Gtk.Align.Start);
        card.Append(titleLabel);
        return card;
    }

    /// <summary>Label-above-bold-value rows, live-updating with the monitor.</summary>
    public static Gtk.Box InfoBox(MonitorInfo monitor, List<IDisposable> subscriptions, out Gtk.Label titleLabel)
    {
        Gtk.Box card = Card("Display Information", out titleLabel);

        Gtk.Label AddRow(string caption, string value)
        {
            var captionLabel = Gtk.Label.New(caption);
            captionLabel.AddCssClass("seamline-caption");
            captionLabel.SetXalign(0);
            var valueLabel = Gtk.Label.New(value);
            valueLabel.AddCssClass("seamline-value");
            valueLabel.SetXalign(0);
            valueLabel.SetSelectable(false);
            card.Append(captionLabel);
            card.Append(valueLabel);
            return valueLabel;
        }

        AddRow("DEVICE NAME", monitor.DeviceName);
        AddRow("MONITOR NAME", monitor.MonitorName);
        AddRow("FRIENDLY MONITOR NAME", monitor.FriendlyMonitorName);
        AddRow("DISPLAY ADAPTER", monitor.DisplayAdapter);
        Gtk.Label resolution = AddRow("SCREEN RESOLUTION", MonitorText.Resolution(monitor));
        Gtk.Label position = AddRow("VIRTUAL SCREEN POSITION", MonitorText.Position(monitor));
        Gtk.Label orientation = AddRow("ORIENTATION", MonitorText.Orientation(monitor.Orientation));
        Gtk.Label primary = AddRow("IS PRIMARY", monitor.IsPrimary ? "True" : "False");

        void Refresh()
        {
            resolution.SetText(MonitorText.Resolution(monitor));
            position.SetText(MonitorText.Position(monitor));
            orientation.SetText(MonitorText.Orientation(monitor.Orientation));
            primary.SetText(monitor.IsPrimary ? "True" : "False");
        }
        monitor.PropertyChanged += OnChanged;
        subscriptions.Add(new Subscription(() => monitor.PropertyChanged -= OnChanged));
        return card;

        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();
    }

    /// <summary>Session settings, two-way bound, plus the session buttons.</summary>
    public static Gtk.Box ControlBox(SessionCoordinator coordinator, AlignSettings settings,
        List<IDisposable> subscriptions)
    {
        Gtk.Box card = Card("Control Box", out _);
        var grid = Gtk.Grid.New();
        grid.SetRowSpacing(6);
        grid.SetColumnSpacing(16);
        int row = 0;

        void AddCheck(string caption, Func<bool> get, Action<bool> set, string property)
        {
            var check = Gtk.CheckButton.NewWithLabel(caption);
            check.SetActive(get());
            check.OnToggled += (_, _) => set(check.GetActive());
            subscriptions.Add(settings.WhenChanged(property, () =>
            {
                if (check.GetActive() != get())
                    check.SetActive(get());
            }));
            grid.Attach(check, 0, row++, 2, 1);
        }

        void AddSpin(string caption, double min, double max, Func<double> get, Action<double> set, string property)
        {
            var label = Gtk.Label.New(caption);
            label.SetXalign(0);
            label.SetHexpand(true);
            var spin = Gtk.SpinButton.NewWithRange(min, max, 1);
            spin.SetDigits(0);
            spin.SetValue(Math.Clamp(get(), min, max));
            spin.OnValueChanged += (_, _) => set(spin.GetValue());
            subscriptions.Add(settings.WhenChanged(property, () =>
            {
                double clamped = Math.Clamp(get(), min, max);
                if (Math.Abs(spin.GetValue() - clamped) > 0.001)
                    spin.SetValue(clamped);
            }));
            grid.Attach(label, 0, row, 1, 1);
            grid.Attach(spin, 1, row++, 1, 1);
        }

        AddCheck("Show cursor position", () => settings.ShowCursorPosition,
            v => settings.ShowCursorPosition = v, nameof(AlignSettings.ShowCursorPosition));
        AddCheck("Show diagonal lines", () => settings.ShowDiagonalLines,
            v => settings.ShowDiagonalLines = v, nameof(AlignSettings.ShowDiagonalLines));
        AddCheck("Show horizontal lines", () => settings.ShowHorizontalLines,
            v => settings.ShowHorizontalLines = v, nameof(AlignSettings.ShowHorizontalLines));
        AddCheck("Show vertical lines", () => settings.ShowVerticalLines,
            v => settings.ShowVerticalLines = v, nameof(AlignSettings.ShowVerticalLines));
        AddCheck("Antialiasing", () => settings.Antialiasing,
            v => settings.Antialiasing = v, nameof(AlignSettings.Antialiasing));
        AddSpin("Line spacing", 50, 960, () => settings.LineSpacing,
            v => settings.LineSpacing = (int)v, nameof(AlignSettings.LineSpacing));
        AddSpin("Line thickness", 0, 100, () => settings.LineThickness,
            v => settings.LineThickness = (float)v, nameof(AlignSettings.LineThickness));
        AddCheck("Show info box", () => settings.ShowInfoBox,
            v => settings.ShowInfoBox = v, nameof(AlignSettings.ShowInfoBox));
        card.Append(grid);

        var buttons = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        buttons.SetMarginTop(12);
        Gtk.Button AddButton(string caption, Action onClick)
        {
            var button = Gtk.Button.NewWithLabel(caption);
            button.OnClicked += (_, _) => onClick();
            buttons.Append(button);
            return button;
        }
        AddButton("Apply", coordinator.RequestApply).AddCssClass("suggested-action");
        AddButton("Close", coordinator.RequestClose);
        AddButton("Reset", coordinator.RequestReset);
        card.Append(buttons);
        return card;
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
