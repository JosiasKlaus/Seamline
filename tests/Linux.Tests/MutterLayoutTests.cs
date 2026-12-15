using Seamline.Core;
using Seamline.Linux;

namespace Seamline.Linux.Tests;

public class MutterLayoutTests
{
    private static readonly MutterMonitorProperties NoProps = new(null, null, null);

    private static MutterMonitor Monitor(string connector, int width, int height, string product = "P",
        MutterMonitorProperties? props = null)
        => new(connector, "VEN", product, "SN",
            [new MutterMode($"{width}x{height}@60.000", width, height, 60, IsCurrent: true),
             new MutterMode("640x480@60.000", 640, 480, 60, IsCurrent: false)],
            $"Display {connector}", props ?? NoProps);

    /// <summary>The development rig: two stacked 3440×1440 ultrawides (the top one rotated
    /// 180°) flanked by two portrait 2560×1440 panels; primary DP-7 is NOT at Mutter's origin.</summary>
    private static MutterState Rig(MutterLayoutMode mode = MutterLayoutMode.Logical, double scale = 1.0) => new(
        Serial: 7,
        Monitors:
        [
            Monitor("DP-8", 3440, 1440), Monitor("DP-5", 2560, 1440),
            Monitor("DP-7", 3440, 1440), Monitor("DP-6", 2560, 1440),
        ],
        LogicalMonitors:
        [
            new(1440, 0, scale, 2, false, ["DP-8"]),
            new(4880, 320, scale, 3, false, ["DP-5"]),
            new(1440, 1440, scale, 0, true, ["DP-7"]),
            new(0, 320, scale, 1, false, ["DP-6"]),
        ],
        LayoutMode: mode,
        SupportsChangingLayoutMode: true);

    [Fact]
    public void ToMonitors_IsPrimaryRelative()
    {
        var monitors = MutterLayout.ToMonitors(Rig());

        Assert.Equal(["DP-8", "DP-5", "DP-7", "DP-6"], monitors.Select(m => m.DeviceName));
        MonitorInfo primary = monitors.Single(m => m.IsPrimary);
        Assert.Equal(("DP-7", 0, 0), (primary.DeviceName, primary.PositionX, primary.PositionY));
        MonitorInfo left = monitors.Single(m => m.DeviceName == "DP-6");
        Assert.Equal((-1440, -1120), (left.PositionX, left.PositionY));
        MonitorInfo top = monitors.Single(m => m.DeviceName == "DP-8");
        Assert.Equal((0, -1440), (top.PositionX, top.PositionY));
    }

    [Fact]
    public void ToMonitors_SwapsSizeForQuarterTurns_AndMapsRotation()
    {
        var monitors = MutterLayout.ToMonitors(Rig()).ToDictionary(m => m.DeviceName);

        Assert.Equal((1440, 2560), (monitors["DP-6"].ScreenWidth, monitors["DP-6"].ScreenHeight));
        Assert.Equal(MonitorOrientation.Portrait, monitors["DP-6"].Orientation);
        Assert.Equal(MonitorOrientation.FlippedPortrait, monitors["DP-5"].Orientation);
        Assert.Equal((3440, 1440), (monitors["DP-8"].ScreenWidth, monitors["DP-8"].ScreenHeight));
        Assert.Equal(MonitorOrientation.FlippedLandscape, monitors["DP-8"].Orientation);
    }

    [Fact]
    public void ToMonitors_MirroredTransformsMapToTheirRotation()
    {
        MutterState state = Rig() with
        {
            LogicalMonitors = [new(0, 0, 1, 5, true, ["DP-6"])], // flipped-90
        };

        MonitorInfo monitor = Assert.Single(MutterLayout.ToMonitors(state));
        Assert.Equal(MonitorOrientation.Portrait, monitor.Orientation);
        Assert.Equal((1440, 2560), (monitor.ScreenWidth, monitor.ScreenHeight));
    }

    [Fact]
    public void LayoutSize_DividesByScaleOnlyInLogicalMode()
    {
        MutterLogicalMonitor scaled = new(0, 0, 1.25, 0, true, ["DP-7"]);

        Assert.Equal((2752, 1152), MutterLayout.LayoutSize(Rig(MutterLayoutMode.Logical), scaled));
        Assert.Equal((3440, 1440), MutterLayout.LayoutSize(Rig(MutterLayoutMode.Physical), scaled));
    }

    [Fact]
    public void ToMonitors_UsesProductAsFriendlyName_AndAdapterLookup()
    {
        MutterState state = Rig() with
        {
            Monitors = [Monitor("DP-7", 3440, 1440, product: "PL3493WQ"), Monitor("DP-6", 2560, 1440, product: "")],
            LogicalMonitors = [new(1440, 0, 1, 0, true, ["DP-7"]), new(0, 0, 1, 1, false, ["DP-6"])],
        };

        var monitors = MutterLayout.ToMonitors(state, c => $"GPU for {c}").ToDictionary(m => m.DeviceName);

        Assert.Equal("PL3493WQ", monitors["DP-7"].FriendlyMonitorName);
        Assert.Equal("Display DP-6", monitors["DP-6"].FriendlyMonitorName); // empty product: display name
        Assert.Equal("Display DP-7", monitors["DP-7"].MonitorName);
        Assert.Equal("GPU for DP-7", monitors["DP-7"].DisplayAdapter);
    }

    [Fact]
    public void VirtualBounds_IsPrimaryRelative()
    {
        Assert.Equal(new System.Drawing.Rectangle(-1440, -1440, 6320, 2880), MutterLayout.VirtualBounds(Rig()));
    }

    [Fact]
    public void BuildApply_RoundTripsUnchangedLayout()
    {
        MutterState state = Rig();
        var staged = MutterLayout.ToMonitors(state).ToDictionary(m => m.DeviceName, m => (m.PositionX, m.PositionY));

        MutterApplyRequest request = MutterLayout.BuildApply(state, staged);

        Assert.Equal(7u, request.Serial);
        Assert.Equal(
            state.LogicalMonitors.Select(l => (l.X, l.Y, l.Scale, l.Transform, l.IsPrimary)),
            request.LogicalMonitors.Select(l => (l.X, l.Y, l.Scale, l.Transform, l.IsPrimary)));
        Assert.True(MutterLayout.IsNoOp(state, request));
    }

    [Fact]
    public void BuildApply_TranslatesBackToMutterCoordinates()
    {
        MutterState state = Rig();

        // DP-5 slides 10 px down along the primary's right edge (primary-relative y −1120 → −1110).
        MutterApplyRequest request = MutterLayout.BuildApply(state,
            new Dictionary<string, (int, int)> { ["DP-5"] = (3440, -1110) });

        MutterLogicalMonitorConfig moved = request.LogicalMonitors[1];
        Assert.Equal("DP-5", moved.Monitors[0].Connector);
        Assert.Equal((4880, 330), (moved.X, moved.Y));
        Assert.False(MutterLayout.IsNoOp(state, request));
    }

    [Fact]
    public void BuildApply_RenormalizesToOrigin_WhenAMonitorMovesAboveIt()
    {
        MutterState state = Rig();

        // DP-6 moves up past the top edge (primary-relative y −1120 → −1450): Mutter
        // requires the top-most monitor at y = 0, so everything shifts down by 10.
        MutterApplyRequest request = MutterLayout.BuildApply(state,
            new Dictionary<string, (int, int)> { ["DP-6"] = (-1440, -1450) });

        Assert.Equal(
            [(1440, 10), (4880, 330), (1440, 1450), (0, 0)],
            request.LogicalMonitors.Select(l => (l.X, l.Y)));
    }

    [Fact]
    public void BuildApply_KeepsCurrentModeAndMonitorProperties()
    {
        var props = new MutterMonitorProperties(ColorMode: 1, RgbRange: 2, IsUnderscanning: false);
        MutterState state = Rig() with
        {
            Monitors = [Monitor("DP-7", 3440, 1440, props: props)],
            LogicalMonitors = [new(0, 0, 1, 0, true, ["DP-7"])],
        };

        MutterMonitorConfig config = MutterLayout.BuildApply(state, new Dictionary<string, (int, int)>())
            .LogicalMonitors.Single().Monitors.Single();

        Assert.Equal(("DP-7", "3440x1440@60.000", props), (config.Connector, config.ModeId, config.Properties));
    }

    [Fact]
    public void BuildApply_SendsLayoutModeOnlyWhenChangeable()
    {
        Assert.Equal(MutterLayoutMode.Logical,
            MutterLayout.BuildApply(Rig(), new Dictionary<string, (int, int)>()).LayoutMode);
        Assert.Null(MutterLayout.BuildApply(Rig() with { SupportsChangingLayoutMode = false },
            new Dictionary<string, (int, int)>()).LayoutMode);
    }

    [Fact]
    public void BuildApply_MirroredLogicalMonitorKeepsAllConnectors()
    {
        MutterState state = Rig() with
        {
            Monitors = [Monitor("DP-7", 3440, 1440), Monitor("HDMI-1", 3440, 1440)],
            LogicalMonitors = [new(0, 0, 1, 0, true, ["DP-7", "HDMI-1"])],
        };

        var config = MutterLayout.BuildApply(state, new Dictionary<string, (int, int)>()).LogicalMonitors.Single();

        Assert.Equal(["DP-7", "HDMI-1"], config.Monitors.Select(m => m.Connector));
        Assert.Equal("DP-7", Assert.Single(MutterLayout.ToMonitors(state)).DeviceName);
    }

    [Fact]
    public void BuildApply_RejectsUnknownStagedDevice()
    {
        Assert.Throws<KeyNotFoundException>(() => MutterLayout.BuildApply(Rig(),
            new Dictionary<string, (int, int)> { ["HDMI-9"] = (0, 0) }));
    }
}
