using Seamline.Core;
using Seamline.Linux;

namespace Seamline.LinuxApp;

internal static class Program
{
    private static int Main(string[] args)
    {
        // Headless dev/test modes: no GTK involved, D-Bus only.
        if (args.Contains("--dump"))
        {
            using var backend = new MutterDisplayBackend();
            return CliHarness.Dump(backend);
        }
        if (args.Length == 4 && args[0] is "--move" or "--verify"
            && int.TryParse(args[2], out int dx) && int.TryParse(args[3], out int dy))
        {
            // --move applies temporarily (never stored, no GNOME prompt) and reverts;
            // --verify only asks Mutter whether the moved layout would be accepted.
            using var backend = new MutterDisplayBackend
            {
                ApplyMethod = args[0] == "--verify" ? MutterApplyMethod.Verify : MutterApplyMethod.Temporary,
            };
            return CliHarness.Move(backend, args[1], dx, dy);
        }
        if (args.Contains("--version"))
        {
            Console.WriteLine($"Seamline {MainWindow.ProductVersion()}");
            return 0;
        }

        AppMode mode = args.Contains("--align") ? AppMode.Align
            : args.Contains("--overlaycheck") ? AppMode.OverlayCheck
            : args.Contains("--smoketest") ? AppMode.SmokeTest
            : AppMode.Normal;
        return App.Run(mode);
    }
}
