using System.Collections.Generic;
using System.Linq;
using Xunit;

// USB drives in the Inputs menu, read from the TV's mount table as Vetro's dock does (app/UsbSources.cs).
public class UsbSourcesTests
{
    const string Mounts = "/dev/mmcblk0p20 /opt ext4 rw 0 0\n"
        + "/dev/sdb1 /opt/media/USBDriveB1 vfat rw,nosuid 0 0\n"
        + "/dev/sda1 /opt/media/USBDriveA1 exfat rw,nosuid 0 0\n"
        + "/dev/sda1 /opt/media/USBDriveA1 exfat rw,nosuid 0 0\n"
        + "/dev/sdc1 /opt/media/USBDrivea1 vfat rw 0 0\n"
        + "tmpfs /tmp tmpfs rw 0 0\n";

    [Fact]
    public void ParseMounts_OnlyUsbDrives_ByMountPoint_EachOnce()
    {
        var d = UsbSources.ParseMounts(Mounts);
        Assert.Equal(new[] { "/opt/media/USBDriveA1", "/opt/media/USBDriveB1" }, d.Select(x => x.MountPath).ToArray());
        Assert.Equal("/dev/sda1", d[0].Device);
        Assert.Empty(UsbSources.ParseMounts(null));
    }

    [Theory]
    [InlineData("/opt/media/USBDriveA1", true)]
    [InlineData("/opt/media/USBDriveC123", true)]
    [InlineData("/opt/media/USBDriveA", false)]
    [InlineData("/opt/media/USBDrivea1", false)]
    [InlineData("/opt/media/USBDriveA1/../x", false)]
    [InlineData("/opt/media/USBDriveA1234", false)]
    public void IsMountPath_AsTheTvNamesThem(string path, bool ok) => Assert.Equal(ok, UsbSources.IsMountPath(path));

    [Fact]
    public void Mounted_ChecksTheTableAgain()
    {
        Assert.True(UsbSources.Mounted(Mounts, "/opt/media/USBDriveB1"));
        Assert.False(UsbSources.Mounted(Mounts, "/opt/media/USBDriveC1"));
        Assert.False(UsbSources.Mounted(Mounts, "/opt"));
    }

    [Theory]
    [InlineData("/dev/sda1", "sda")]
    [InlineData("/dev/sdab2", "sdab")]
    [InlineData("/dev/mmcblk0p20", null)]
    [InlineData("/dev/sda1x", null)]
    [InlineData(null, null)]
    public void BlockName_TheDiskBehindAPartition(string device, string disk) => Assert.Equal(disk, UsbSources.BlockName(device));

    [Theory]
    [InlineData("SanDisk ", "Ultra Fit       \n", "SanDisk Ultra Fit")]
    [InlineData("<b>", "x&y", "b x y")]
    [InlineData("", "  ", null)]
    public void CleanName_PlainVendorAndModel(string vendor, string model, string name) => Assert.Equal(name, UsbSources.CleanName(vendor, model));

    [Fact]
    public void Labels_NameEachDrive_NumberTheSameName_UsbWithoutOne()
    {
        var drives = UsbSources.ParseMounts(Mounts + "/dev/sdd1 /opt/media/USBDriveD1 vfat rw 0 0\n");
        var names = new Dictionary<string, string> { ["/dev/sda1"] = "SanDisk Ultra", ["/dev/sdb1"] = "SanDisk Ultra" };
        var l = UsbSources.Labels(drives, dev => names.TryGetValue(dev, out var n) ? n : null);
        Assert.Equal(new[] { ("SanDisk Ultra", "/opt/media/USBDriveA1"), ("SanDisk Ultra 2", "/opt/media/USBDriveB1"), ("USB", "/opt/media/USBDriveD1") }, l.ToArray());
    }

    [Fact]
    public void UsbApp_OnlyWhenVetroListsIt()
    {
        var inputs = new List<VetroInput> { new VetroInput { Label = "HDMI 2", AppId = "source:14", Source = 14 }, new VetroInput { Label = "USB", AppId = "usb:com.samsung.tv.mycontents" } };
        Assert.Equal("com.samsung.tv.mycontents", VetroParse.UsbApp(inputs));
        Assert.Null(VetroParse.UsbApp(inputs.Take(1).ToList()));
        Assert.Null(VetroParse.UsbApp(new List<VetroInput> { new VetroInput { Label = "USB", AppId = "usb:bad id" } }));
        Assert.Null(VetroParse.UsbApp(null));
    }
}
