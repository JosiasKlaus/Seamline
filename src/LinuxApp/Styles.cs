namespace Seamline.LinuxApp;

/// <summary>
/// App-wide CSS. The main window follows libadwaita's theme (system dark/light and
/// accent color, live). The overlays are measurement surfaces: white in every theme,
/// with the info/control boxes as pinned-dark cards — they never follow the system
/// theme, so every color inside them is set explicitly here.
/// </summary>
internal static class Styles
{
    private const string Css = """
        window.seamline-overlay,
        window.seamline-overlay > * { background-color: #ffffff; }

        .seamline-card {
            background-color: #202020;
            color: #ebebeb;
            border-radius: 12px;
            padding: 12px 16px 14px 16px;
            box-shadow: 0 6px 24px rgba(0, 0, 0, 0.35);
            /* libadwaita derives control colors from these: pin them dark too. */
            --window-fg-color: #ebebeb;
            --view-fg-color: #ebebeb;
            --view-bg-color: #2b2b2b;
            --card-fg-color: #ebebeb;
            --border-color: rgba(255, 255, 255, 0.15);
        }
        .seamline-card label { color: #ebebeb; }
        .seamline-card .seamline-title { font-weight: 700; font-size: 11pt; margin-bottom: 8px; }
        .seamline-card .seamline-title.selected { color: #ffffff; background-color: @accent_bg_color;
            border-radius: 999px; padding: 1px 10px; margin-left: -10px; }
        .seamline-card .seamline-caption { color: #a0a0a0; font-size: 7.5pt; font-weight: 600; }
        .seamline-card .seamline-value { font-weight: 700; font-size: 9.5pt; margin-bottom: 6px; }
        .seamline-card spinbutton { background-color: #2b2b2b; color: #ebebeb; }
        .seamline-card spinbutton text { color: #ebebeb; }
        .seamline-card checkbutton check { background-color: #3a3a3a; color: #ffffff; }
        .seamline-card checkbutton check:checked { background-color: @accent_bg_color; }
        .seamline-card button:not(.suggested-action) { background-color: #3a3a3a; color: #ebebeb; }
        .seamline-card button:not(.suggested-action):hover { background-color: #474747; }

        .seamline-badge {
            background-color: @accent_bg_color;
            color: #ffffff;
            border-radius: 999px;
            padding: 4px 16px;
            margin-top: 10px;
            font-weight: 700;
        }
        .seamline-hint { color: #787878; font-size: 11pt; }
        .seamline-cursor {
            background-color: #202020;
            color: #ebebeb;
            border-radius: 6px;
            padding: 2px 8px;
            font-family: monospace;
        }

        .seamline-chip {
            background-color: alpha(currentColor, 0.12);
            border-radius: 6px;
            min-width: 24px;
            min-height: 24px;
            font-weight: 700;
        }
        .seamline-chip.primary { background-color: @accent_bg_color; color: @accent_fg_color; }
        .seamline-monitor-card { padding: 13px 16px 12px 16px; }
        """;

    public static void Install()
    {
        var provider = Gtk.CssProvider.New();
        provider.LoadFromString(Css);
        Gtk.StyleContext.AddProviderForDisplay(
            Gdk.Display.GetDefault()!, provider, Gtk.Constants.STYLE_PROVIDER_PRIORITY_APPLICATION);
    }
}
