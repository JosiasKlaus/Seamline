using Seamline.Core;
using Seamline.Linux;

namespace Seamline.LinuxApp;

internal enum AppMode
{
    /// <summary>The normal GUI launch.</summary>
    Normal,

    /// <summary>An alignment session without the main window.</summary>
    Align,

    /// <summary>Start a session, verify every overlay covers its monitor, abort, exit 0/4.</summary>
    OverlayCheck,

    /// <summary>Normal launch that closes itself once the main window has been mapped.</summary>
    SmokeTest,
}

/// <summary>The GTK/libadwaita application: one GLib main loop drives everything.</summary>
internal static class App
{
    public const string ApplicationId = "io.github.JosiasKlaus.Seamline";

    public static int Run(AppMode mode)
    {
        Adw.Module.Initialize();
        // Only the normal launch is single-instance (a second launch raises the
        // running window); test modes must never hand off to a running instance.
        var app = Adw.Application.New(ApplicationId,
            mode == AppMode.Normal ? Gio.ApplicationFlags.DefaultFlags : Gio.ApplicationFlags.NonUnique);
        using var backend = new MutterDisplayBackend();
        var layout = new MonitorLayout();
        MainWindow? mainWindow = null;
        int exitCode = 0;

        app.OnActivate += (_, _) =>
        {
            if (mainWindow is not null)
            {
                mainWindow.Window.Present();
                return;
            }

            Styles.Install();
            try
            {
                layout.ResetTo(backend.EnumerateMonitors());
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Cannot read the monitor configuration from GNOME/Mutter: {e.Message}");
                Console.Error.WriteLine("Seamline on Linux requires a GNOME (Mutter) session.");
                exitCode = 3;
                return;
            }
            if (layout.Count == 0)
            {
                Console.Error.WriteLine("no monitors found");
                exitCode = 3;
                return;
            }

            var controller = new AlignController(backend, layout);
            // Test modes must not touch ~/.config as a side effect.
            var coordinator = new SessionCoordinator(controller, layout, app,
                persistSettings: mode is AppMode.Normal or AppMode.Align);

            switch (mode)
            {
                case AppMode.Align:
                    coordinator.SessionClosed += app.Quit;
                    if (!coordinator.StartSession(out string? error))
                    {
                        Console.Error.WriteLine(error);
                        exitCode = 4;
                    }
                    break;

                case AppMode.OverlayCheck:
                    if (!coordinator.StartSession(out string? checkError))
                    {
                        Console.WriteLine(checkError);
                        exitCode = 4;
                        break;
                    }
                    app.Hold();
                    RunOverlayCheck(coordinator, controller, layout, code =>
                    {
                        exitCode = code;
                        app.Release();
                        app.Quit();
                    });
                    break;

                default:
                    mainWindow = new MainWindow(app, backend, layout, controller, coordinator);
                    if (mode == AppMode.SmokeTest)
                    {
                        mainWindow.Window.OnMap += (_, _) =>
                            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, () =>
                            {
                                mainWindow.Window.Close();
                                return false;
                            });
                        // Never hang a pipeline: a window that does not map is a failure.
                        GLib.Functions.TimeoutAddSeconds(GLib.Constants.PRIORITY_DEFAULT, 30, () =>
                        {
                            exitCode = 5;
                            app.Quit();
                            return false;
                        });
                    }
                    mainWindow.Window.Present();
                    break;
            }
        };

        int status = app.Run([]);
        return status != 0 ? status : exitCode;
    }

    /// <summary>
    /// Self-asserting overlay check: every overlay must end up fullscreen, on the
    /// monitor with its connector, exactly the monitor's size in layout units. Polls
    /// until the compositor has settled (fullscreen is asynchronous on Wayland), then
    /// aborts the session.
    /// </summary>
    private static void RunOverlayCheck(SessionCoordinator coordinator, AlignController controller,
        MonitorLayout layout, Action<int> done)
    {
        int attempts = 0;
        GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT, 100, () =>
        {
            attempts++;
            var results = coordinator.Overlays.Select(o => CheckOverlay(o, layout)).ToList();
            if (results.Any(r => !r.Ok) && attempts < 50)
                return true; // not settled yet — retry for up to 5 s

            foreach ((bool ok, string line) in results)
                Console.WriteLine(line);
            int failures = results.Count(r => !r.Ok);
            if (results.Count != layout.Count)
            {
                Console.WriteLine($"expected {layout.Count} overlays, found {results.Count}");
                failures++;
            }
            controller.AbortSession();
            done(failures == 0 ? 0 : 4);
            return false;
        });
    }

    private static (bool Ok, string Line) CheckOverlay(OverlayWindow overlay, MonitorLayout layout)
    {
        layout.TryGet(overlay.DeviceName, out MonitorInfo? monitor);
        Gtk.Window window = overlay.Window;
        Gdk.Surface? surface = window.GetSurface();
        Gdk.Monitor? onMonitor = surface is null ? null : Gdk.Display.GetDefault()!.GetMonitorAtSurface(surface);
        string connector = onMonitor?.GetConnector() ?? "?";
        double scale = surface?.GetScale() ?? 0;
        int width = window.GetWidth();
        int height = window.GetHeight();
        bool ok = monitor is not null
            && window.IsFullscreen()
            && connector == overlay.DeviceName
            && width == monitor.ScreenWidth
            && height == monitor.ScreenHeight;
        string expected = monitor is null ? "?" : $"{monitor.ScreenWidth}x{monitor.ScreenHeight}";
        return (ok, $"overlay {overlay.DeviceName} on={connector} size={width}x{height} expected={expected} "
            + $"fullscreen={window.IsFullscreen()} scale={scale:0.###} {(ok ? "OK" : "MISMATCH")}");
    }
}
