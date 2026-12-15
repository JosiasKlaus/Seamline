using Seamline.Linux;

namespace Seamline.Linux.Tests;

public class DrmAdapterNamesTests
{
    private static readonly string[] PciIds =
    [
        "# comment",
        "10de  NVIDIA Corporation",
        "\t2204  GA102 [GeForce RTX 3090]",
        "\t2208  GA102 [GeForce RTX 3080 Ti]",
        "\t\t1043 87b5  some subsystem",
        "8086  Intel Corporation",
        "\tb080  Panther Lake [Arc B390]",
    ];

    [Fact]
    public void LooksUpVendorAndDevice()
    {
        Assert.Equal("NVIDIA Corporation GA102 [GeForce RTX 3080 Ti]",
            DrmAdapterNames.LookupPciIds("10de", "2208", PciIds));
        Assert.Equal("Intel Corporation Panther Lake [Arc B390]",
            DrmAdapterNames.LookupPciIds("8086", "b080", PciIds));
    }

    [Fact]
    public void UnknownDeviceFallsBackToVendor()
        => Assert.Equal("NVIDIA Corporation", DrmAdapterNames.LookupPciIds("10de", "ffff", PciIds));

    [Fact]
    public void UnknownVendorYieldsNull()
        => Assert.Null(DrmAdapterNames.LookupPciIds("1234", "5678", PciIds));
}
