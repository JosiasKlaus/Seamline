using System.Reflection;
using Seamline.Core;
using Seamline.Linux;

namespace Seamline.LinuxApp;

/// <summary>
/// The main window: libadwaita shell (system dark/light + accent, live) with the
/// overview on top (absorbs extra height), one live card per monitor in (x, y) order,
/// and About / Adjust / Close below. Re-enumerates on Mutter's MonitorsChanged while
/// no session is active; changes arriving mid-session are caught up afterwards.
/// </summary>
internal sealed class MainWindow
{
    private readonly MutterDisplayBackend _backend;
    private readonly MonitorLayout _layout;
    private readonly AlignController _controller;
    private readonly SessionCoordinator _coordinator;
    private readonly Gtk.FlowBox _cards;
    private readonly Gtk.Button _adjustButton;
    private readonly List<IDisposable> _cardSubscriptions = [];
    private IDisposable? _monitorWatch;
    private bool _displayChangedDuringSession;

    public MainWindow(Adw.Application application, MutterDisplayBackend backend, MonitorLayout layout,
        AlignController controller, SessionCoordinator coordinator)
    {
        _backend = backend;
        _layout = layout;
        _controller = controller;
        _coordinator = coordinator;

        Window = Adw.ApplicationWindow.New(application);
        Window.SetTitle("Seamline");
        int columns = Math.Clamp(layout.Count, 1, 3);
        Window.SetDefaultSize(40 + columns * 290, 640);
        Window.SetSizeRequest(560, 480);

        var overview = new OverviewArea(layout);

        var sectionLabel = Gtk.Label.New("Monitors");
        sectionLabel.AddCssClass("heading");
        sectionLabel.SetXalign(0);
        sectionLabel.SetMarginTop(18);
        sectionLabel.SetMarginBottom(8);

        _cards = Gtk.FlowBox.New();
        _cards.SetSelectionMode(Gtk.SelectionMode.None);
        _cards.SetHomogeneous(true);
        _cards.SetMinChildrenPerLine(1);
        _cards.SetMaxChildrenPerLine(6);
        _cards.SetRowSpacing(10);
        _cards.SetColumnSpacing(10);
        _cards.SetValign(Gtk.Align.Start);

        var aboutButton = Gtk.Button.NewWithLabel("About");
        aboutButton.OnClicked += (_, _) => ShowAbout();
        _adjustButton = Gtk.Button.NewWithLabel("Adjust");
        _adjustButton.AddCssClass("suggested-action");
        _adjustButton.OnClicked += (_, _) => StartSession();
        var closeButton = Gtk.Button.NewWithLabel("Close");
        closeButton.OnClicked += (_, _) => Window.Close();

        var spacer = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        spacer.SetHexpand(true);
        var buttons = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        buttons.SetMarginTop(16);
        buttons.Append(aboutButton);
        buttons.Append(spacer);
        buttons.Append(_adjustButton);
        buttons.Append(closeButton);
        foreach (Gtk.Button b in new[] { aboutButton, _adjustButton, closeButton })
            b.SetSizeRequest(96, -1);

        var content = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        content.SetMarginTop(12);
        content.SetMarginBottom(20);
        content.SetMarginStart(20);
        content.SetMarginEnd(20);
        content.Append(overview.Widget);
        content.Append(sectionLabel);
        content.Append(_cards);
        content.Append(buttons);

        var toolbar = Adw.ToolbarView.New();
        toolbar.AddTopBar(Adw.HeaderBar.New());
        toolbar.SetContent(content);
        Window.SetContent(toolbar);

        RebuildCards();

        // One session at a time: Adjust re-enables on every end path.
        controller.SessionStarted += () => _adjustButton.SetSensitive(false);
        controller.SessionEnded += _ =>
        {
            _adjustButton.SetSensitive(true);
            if (_displayChangedDuringSession)
                GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, () =>
                {
                    RefreshFromSystem(); // after teardown fully unwinds
                    return false;
                });
        };

        // Membership changes replace MonitorInfo instances — rebuild the cards.
        layout.Reset += RebuildCards;
        layout.MonitorAdded += _ => RebuildCards();
        layout.MonitorRemoved += _ => RebuildCards();

        try
        {
            // Arrives on a D-Bus worker thread: marshal to the GTK main loop before
            // touching the controller or any widget.
            _monitorWatch = backend.WatchMonitorsChanged(() =>
                GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT, () =>
                {
                    OnMonitorsChanged();
                    return false;
                }));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Cannot watch monitor changes: {e.Message}");
        }

        Window.OnCloseRequest += (_, _) =>
        {
            // App shutdown while a session is live: no-throw teardown.
            _controller.Shutdown();
            _monitorWatch?.Dispose();
            _monitorWatch = null;
            return false;
        };
    }

    public Adw.ApplicationWindow Window { get; }

    private void StartSession()
    {
        if (!_coordinator.StartSession(out string? error))
        {
            var dialog = Adw.AlertDialog.New("Cannot start the alignment session", error);
            dialog.AddResponse("ok", "OK");
            dialog.Present(Window);
        }
    }

    private void OnMonitorsChanged()
    {
        // Our own applies also raise this; sessions run on a frozen set, so only
        // refresh while Idle and catch up after the session ends.
        if (_controller.State == AlignSessionState.Idle)
            RefreshFromSystem();
        else
            _displayChangedDuringSession = true;
    }

    private void RefreshFromSystem()
    {
        _displayChangedDuringSession = false;
        try
        {
            _layout.ResetTo(_backend.EnumerateMonitors());
        }
        catch (Exception e)
        {
            // A transient enumeration failure must not take the window down;
            // the next MonitorsChanged retries.
            Console.Error.WriteLine($"Re-enumeration failed: {e.Message}");
        }
    }

    private void RebuildCards()
    {
        foreach (IDisposable s in _cardSubscriptions)
            s.Dispose();
        _cardSubscriptions.Clear();
        _cards.RemoveAll();
        foreach (MonitorInfo monitor in _layout.MonitorsInOrder)
            _cards.Append(BuildCard(monitor));
    }

    private Gtk.Widget BuildCard(MonitorInfo monitor)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        card.AddCssClass("card");
        card.AddCssClass("seamline-monitor-card");

        var chip = Gtk.Label.New(MonitorText.Index(_layout, monitor));
        chip.AddCssClass("seamline-chip");
        chip.SetValign(Gtk.Align.Start);
        var title = Gtk.Label.New(MonitorText.Title(monitor));
        title.AddCssClass("heading");
        title.SetXalign(0);
        title.SetWrap(true);
        title.SetHexpand(true);
        var header = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        header.SetMarginBottom(5);
        header.Append(chip);
        header.Append(title);
        card.Append(header);

        Gtk.Label Line(string text, params string[] classes)
        {
            var label = Gtk.Label.New(text);
            label.SetXalign(0);
            label.SetWrap(true);
            foreach (string c in classes)
                label.AddCssClass(c);
            card.Append(label);
            return label;
        }

        Gtk.Label monitorName = Line(monitor.MonitorName, "dim-label");
        Line(monitor.DisplayAdapter, "dim-label").SetVisible(monitor.DisplayAdapter.Length > 0);
        Gtk.Label geometry = Line("", "heading");
        geometry.SetMarginTop(4);
        Gtk.Label orientation = Line("", "dim-label");
        Line(monitor.DeviceName, "dim-label", "caption");

        void Refresh()
        {
            if (monitor.IsPrimary)
                chip.AddCssClass("primary");
            else
                chip.RemoveCssClass("primary");
            monitorName.SetVisible(monitor.MonitorName.Length > 0 && monitor.MonitorName != title.GetLabel());
            geometry.SetLabel($"{MonitorText.Resolution(monitor)}   {MonitorText.Position(monitor)}");
            orientation.SetLabel(MonitorText.Orientation(monitor.Orientation)
                + (monitor.IsPrimary ? " · Primary" : ""));
        }
        Refresh();
        System.ComponentModel.PropertyChangedEventHandler handler = (_, _) => Refresh();
        monitor.PropertyChanged += handler;
        _cardSubscriptions.Add(new Unsubscribe(() => monitor.PropertyChanged -= handler));
        return card;
    }

    private void ShowAbout()
    {
        var about = Adw.AboutDialog.New();
        about.SetApplicationName("Seamline");
        about.SetApplicationIcon(App.ApplicationId);
        about.SetVersion(ProductVersion());
        about.SetDeveloperName("Josias Klaus");
        about.SetCopyright("© 2026 Josias Klaus");
        about.SetLicenseType(Gtk.License.MitX11);
        about.SetComments("Align your physical multi-monitor setup with the desktop's virtual screen layout — pixel by pixel.");
        about.SetWebsite("https://github.com/JosiasKlaus/Seamline");
        about.SetIssueUrl("https://github.com/JosiasKlaus/Seamline/issues");
        about.AddLegalSection("Third-party components",
            "© Microsoft", Gtk.License.MitX11, ".NET Runtime");
        about.AddLegalSection("Gir.Core", "© The Gir.Core contributors", Gtk.License.MitX11, null);
        about.AddLegalSection("Tmds.DBus", "© Tom Deseyn", Gtk.License.MitX11, null);
        about.Present(Window);
    }

    /// <summary>"1.0.1 (3df9238)" from the informational version's "+sha" suffix.</summary>
    internal static string ProductVersion()
    {
        string version = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        int plus = version.IndexOf('+');
        if (plus < 0)
            return version;
        string sha = version[(plus + 1)..];
        return $"{version[..plus]} ({sha[..Math.Min(7, sha.Length)]})";
    }

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
