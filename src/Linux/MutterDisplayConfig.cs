using Tmds.DBus.Protocol;

namespace Seamline.Linux;

/// <summary>How ApplyMonitorsConfig applies a layout (Mutter's 'method' argument).</summary>
public enum MutterApplyMethod : uint
{
    /// <summary>Validate only; nothing changes.</summary>
    Verify = 0,

    /// <summary>Apply now, do not store; lost on the next hot-plug or login.</summary>
    Temporary = 1,

    /// <summary>Apply and store in ~/.config/monitors.xml. GNOME Shell asks the user to
    /// keep or revert the change (auto-revert on timeout).</summary>
    Persistent = 2,
}

/// <summary>
/// Thin synchronous client for org.gnome.Mutter.DisplayConfig on the session bus.
/// Calls block the calling thread (the GTK main thread in the app — each call is one
/// short local round-trip). No SynchronizationContext is captured, so blocking the
/// caller cannot deadlock the reply.
/// </summary>
internal sealed class MutterDisplayConfig : IDisposable
{
    private const string BusName = "org.gnome.Mutter.DisplayConfig";
    private const string ObjectPath = "/org/gnome/Mutter/DisplayConfig";
    private const string Interface = "org.gnome.Mutter.DisplayConfig";

    private DBusConnection? _connection;

    public MutterState GetCurrentState()
    {
        DBusConnection connection = Connect();
        MessageBuffer message;
        using (MessageWriter writer = connection.GetMessageWriter())
        {
            writer.WriteMethodCallHeader(
                destination: BusName, path: ObjectPath, @interface: Interface,
                member: "GetCurrentState", signature: null, flags: MessageFlags.None);
            message = writer.CreateMessage();
        }
        return connection.CallMethodAsync(message, static (Message m, object? _) => ReadState(m), null)
            .GetAwaiter().GetResult();
    }

    public void ApplyMonitorsConfig(MutterApplyRequest request, MutterApplyMethod method)
    {
        DBusConnection connection = Connect();
        MessageBuffer message;
        MessageWriter writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(
                destination: BusName, path: ObjectPath, @interface: Interface,
                member: "ApplyMonitorsConfig", signature: "uua(iiduba(ssa{sv}))a{sv}",
                flags: MessageFlags.None);
            writer.WriteUInt32(request.Serial);
            writer.WriteUInt32((uint)method);

            ArrayStart logicalArray = writer.WriteArrayStart(DBusType.Struct);
            foreach (MutterLogicalMonitorConfig logical in request.LogicalMonitors)
            {
                writer.WriteStructureStart();
                writer.WriteInt32(logical.X);
                writer.WriteInt32(logical.Y);
                writer.WriteDouble(logical.Scale);
                writer.WriteUInt32(logical.Transform);
                writer.WriteBool(logical.IsPrimary);
                ArrayStart monitorArray = writer.WriteArrayStart(DBusType.Struct);
                foreach (MutterMonitorConfig monitor in logical.Monitors)
                {
                    writer.WriteStructureStart();
                    writer.WriteString(monitor.Connector);
                    writer.WriteString(monitor.ModeId);
                    WriteMonitorProperties(ref writer, monitor.Properties);
                }
                writer.WriteArrayEnd(monitorArray);
            }
            writer.WriteArrayEnd(logicalArray);

            ArrayStart properties = writer.WriteDictionaryStart();
            if (request.LayoutMode is { } layoutMode)
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("layout-mode");
                writer.WriteVariant(VariantValue.UInt32((uint)layoutMode));
            }
            writer.WriteDictionaryEnd(properties);
            message = writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
        connection.CallMethodAsync(message).GetAwaiter().GetResult();
    }

    /// <summary>Subscribes to Mutter's MonitorsChanged signal. The handler runs on a
    /// D-Bus worker thread — callers must marshal to their UI thread.</summary>
    public IDisposable WatchMonitorsChanged(Action handler)
    {
        DBusConnection connection = Connect();
        return connection.WatchSignalAsync(
                sender: BusName, path: ObjectPath, @interface: Interface, signal: "MonitorsChanged",
                handler: (Notification notification) =>
                {
                    if (notification.Type == NotificationType.Value)
                        handler();
                },
                flags: ObserverFlags.None, emitOnCapturedContext: false, state: null)
            .AsTask().GetAwaiter().GetResult();
    }

    public void Dispose() => _connection?.Dispose();

    private DBusConnection Connect()
    {
        if (_connection is not null)
            return _connection;
        string address = DBusAddress.Session
            ?? throw new InvalidOperationException("No D-Bus session bus (DBUS_SESSION_BUS_ADDRESS is not set).");
        var connection = new DBusConnection(address);
        connection.ConnectAsync().AsTask().GetAwaiter().GetResult();
        _connection = connection;
        return connection;
    }

    private static void WriteMonitorProperties(ref MessageWriter writer, MutterMonitorProperties properties)
    {
        ArrayStart dict = writer.WriteDictionaryStart();
        if (properties.ColorMode is { } colorMode)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString("color-mode");
            writer.WriteVariant(VariantValue.UInt32(colorMode));
        }
        if (properties.RgbRange is { } rgbRange)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString("rgb-range");
            writer.WriteVariant(VariantValue.UInt32(rgbRange));
        }
        if (properties.IsUnderscanning is { } underscanning)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString("underscanning");
            writer.WriteVariant(VariantValue.Bool(underscanning));
        }
        writer.WriteDictionaryEnd(dict);
    }

    // GetCurrentState: (u serial, a((ssss)a(siiddada{sv})a{sv}) monitors,
    //                   a(iiduba(ssss)a{sv}) logical_monitors, a{sv} properties)
    private static MutterState ReadState(Message message)
    {
        Reader reader = message.GetBodyReader();
        uint serial = reader.ReadUInt32();

        var monitors = new List<MutterMonitor>();
        ArrayEnd monitorsEnd = reader.ReadArrayStart(DBusType.Struct);
        while (reader.HasNext(monitorsEnd))
        {
            reader.AlignStruct();
            reader.AlignStruct();
            string connector = reader.ReadString();
            string vendor = reader.ReadString();
            string product = reader.ReadString();
            string serialNumber = reader.ReadString();

            var modes = new List<MutterMode>();
            ArrayEnd modesEnd = reader.ReadArrayStart(DBusType.Struct);
            while (reader.HasNext(modesEnd))
            {
                reader.AlignStruct();
                string id = reader.ReadString();
                int width = reader.ReadInt32();
                int height = reader.ReadInt32();
                double refresh = reader.ReadDouble();
                reader.ReadDouble(); // preferred scale
                reader.ReadArrayOfDouble(); // supported scales
                Dictionary<string, VariantValue> modeProperties = reader.ReadDictionaryOfStringToVariantValue();
                modes.Add(new MutterMode(id, width, height, refresh,
                    GetBool(modeProperties, "is-current") ?? false));
            }

            Dictionary<string, VariantValue> monitorProperties = reader.ReadDictionaryOfStringToVariantValue();
            monitors.Add(new MutterMonitor(
                connector, vendor, product, serialNumber, modes,
                GetString(monitorProperties, "display-name") ?? connector,
                new MutterMonitorProperties(
                    GetUInt32(monitorProperties, "color-mode"),
                    GetUInt32(monitorProperties, "rgb-range"),
                    GetBool(monitorProperties, "is-underscanning"))));
        }

        var logicalMonitors = new List<MutterLogicalMonitor>();
        ArrayEnd logicalEnd = reader.ReadArrayStart(DBusType.Struct);
        while (reader.HasNext(logicalEnd))
        {
            reader.AlignStruct();
            int x = reader.ReadInt32();
            int y = reader.ReadInt32();
            double scale = reader.ReadDouble();
            uint transform = reader.ReadUInt32();
            bool primary = reader.ReadBool();
            var connectors = new List<string>();
            ArrayEnd specsEnd = reader.ReadArrayStart(DBusType.Struct);
            while (reader.HasNext(specsEnd))
            {
                reader.AlignStruct();
                connectors.Add(reader.ReadString());
                reader.ReadString(); // vendor
                reader.ReadString(); // product
                reader.ReadString(); // serial
            }
            reader.ReadDictionaryOfStringToVariantValue(); // logical-monitor properties
            logicalMonitors.Add(new MutterLogicalMonitor(x, y, scale, transform, primary, connectors));
        }

        Dictionary<string, VariantValue> stateProperties = reader.ReadDictionaryOfStringToVariantValue();
        // Absent 'layout-mode' means positions and sizes are physical pixels.
        var layoutMode = (MutterLayoutMode)(GetUInt32(stateProperties, "layout-mode") ?? (uint)MutterLayoutMode.Physical);
        bool supportsChanging = GetBool(stateProperties, "supports-changing-layout-mode") ?? false;
        return new MutterState(serial, monitors, logicalMonitors, layoutMode, supportsChanging);
    }

    private static VariantValue? Lookup(Dictionary<string, VariantValue> dict, string key)
    {
        if (!dict.TryGetValue(key, out VariantValue value))
            return null;
        while (value.Type == VariantValueType.Variant)
            value = value.GetVariantValue();
        return value;
    }

    private static bool? GetBool(Dictionary<string, VariantValue> dict, string key)
        => Lookup(dict, key) is { Type: VariantValueType.Bool } v ? v.GetBool() : null;

    private static uint? GetUInt32(Dictionary<string, VariantValue> dict, string key)
        => Lookup(dict, key) is { Type: VariantValueType.UInt32 } v ? v.GetUInt32() : null;

    private static string? GetString(Dictionary<string, VariantValue> dict, string key)
        => Lookup(dict, key) is { Type: VariantValueType.String } v ? v.GetString() : null;
}
