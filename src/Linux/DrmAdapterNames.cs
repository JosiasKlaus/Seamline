namespace Seamline.Linux;

/// <summary>
/// Resolves a connector name (DP-5) to the name of the GPU driving it, for the
/// informational "display adapter" field: /sys/class/drm/card*-DP-5 → its card's PCI
/// device → vendor/device names from the system pci.ids database, falling back to the
/// kernel driver name. Best effort: any failure yields "".
/// </summary>
internal static class DrmAdapterNames
{
    private const string DrmRoot = "/sys/class/drm";
    private static readonly string[] PciIdsPaths = ["/usr/share/hwdata/pci.ids", "/usr/share/misc/pci.ids"];

    public static string Lookup(string connector)
    {
        try
        {
            string? connectorDir = Directory.EnumerateDirectories(DrmRoot, "card*-" + connector).FirstOrDefault();
            if (connectorDir is null)
                return "";
            // card1-DP-5/device → card1; card1/device → the PCI function.
            string pciDir = Path.Combine(connectorDir, "device", "device");
            string vendorId = ReadHexId(Path.Combine(pciDir, "vendor"));
            string deviceId = ReadHexId(Path.Combine(pciDir, "device"));
            string? fromIds = LookupPciIds(vendorId, deviceId);
            if (fromIds is not null)
                return fromIds;
            FileSystemInfo? driver = new FileInfo(Path.Combine(pciDir, "driver")).ResolveLinkTarget(true);
            return driver?.Name ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string ReadHexId(string path)
        => File.ReadAllText(path).Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

    /// <summary>pci.ids format: vendor lines "vvvv  Name", device lines "\tdddd  Name".</summary>
    internal static string? LookupPciIds(string vendorId, string deviceId, IEnumerable<string>? lines = null)
    {
        lines ??= PciIdsPaths.Where(File.Exists).Select(File.ReadLines).FirstOrDefault();
        if (lines is null)
            return null;
        string? vendorName = null;
        foreach (string line in lines)
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            if (line[0] != '\t')
            {
                if (vendorName is not null)
                    break; // left the vendor's block without finding the device
                if (line.StartsWith(vendorId + "  ", StringComparison.OrdinalIgnoreCase))
                    vendorName = line[(vendorId.Length + 2)..].Trim();
                continue;
            }
            if (vendorName is not null && line.Length > 1 && line[1] != '\t'
                && line[1..].StartsWith(deviceId + "  ", StringComparison.OrdinalIgnoreCase))
                return $"{vendorName} {line[(deviceId.Length + 3)..].Trim()}";
        }
        return vendorName;
    }
}
