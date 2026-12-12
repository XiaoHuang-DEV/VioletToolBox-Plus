using System.Text;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class DeviceEntryPolicyTests
{
    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("截图 2026-12-07.png")]
    [InlineData("目录-一_1")]
    [InlineData("报告 #final.txt")]
    public void IsValidEntryNameAcceptsAllowedNames(string name)
    {
        Assert.True(DeviceEntryPolicy.IsValidEntryName(name, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a;rm")]
    [InlineData("a&b")]
    [InlineData("a|b")]
    [InlineData("a$b")]
    [InlineData("a`b`")]
    [InlineData("a>b")]
    [InlineData("a<b")]
    [InlineData("a\"b")]
    [InlineData("a'b")]
    [InlineData("a{b}")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a(b)")]
    [InlineData("a)b")]
    [InlineData("a\u0001b")]
    [InlineData("a\nb")]
    public void IsValidEntryNameRejectsIllegalNames(string name)
    {
        Assert.False(DeviceEntryPolicy.IsValidEntryName(name, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void IsValidEntryNameRejectsOverlongUtf8Name()
    {
        // Each Chinese character is 3 UTF-8 bytes; 86 characters exceed the 255-byte cap.
        var overlong = new string('测', 86);
        Assert.False(DeviceEntryPolicy.IsValidEntryName(overlong, out _));
    }

    [Fact]
    public void CombineDevicePathJoinsParentAndName()
    {
        Assert.Equal("/sdcard/Download/a.jpg", DeviceEntryPolicy.CombineDevicePath("/sdcard/Download", "a.jpg"));
        Assert.Equal("/sdcard/Download/a.jpg", DeviceEntryPolicy.CombineDevicePath("/sdcard/Download/", "a.jpg"));
        Assert.Equal("/rootfile", DeviceEntryPolicy.CombineDevicePath("/", "rootfile"));
    }

    [Fact]
    public void CombineDevicePathRejectsRelativeParent()
    {
        Assert.Throws<ArgumentException>(() => DeviceEntryPolicy.CombineDevicePath("sdcard", "a"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/system")]
    [InlineData("/system/bin")]
    [InlineData("/data")]
    [InlineData("/data/adb")]
    [InlineData("/data/adb/keys")]
    [InlineData("/vendor")]
    [InlineData("/vendor/lib")]
    [InlineData("/product")]
    [InlineData("/odm")]
    [InlineData("/dev")]
    [InlineData("/proc")]
    [InlineData("/sys")]
    [InlineData("/sdcard")]
    [InlineData("/storage/emulated/0")]
    public void IsProtectedDevicePathBlocksSystemLocations(string path)
    {
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath(path));
    }

    [Theory]
    [InlineData("/sdcard/DCIM/Camera/photo.jpg")]
    [InlineData("/sdcard/Download/backup.zip")]
    [InlineData("/storage/emulated/0/Movies/clip.mp4")]
    public void IsProtectedDevicePathAllowsUserStorage(string path)
    {
        Assert.False(DeviceEntryPolicy.IsProtectedDevicePath(path));
    }

    // Android resolves these spellings to the protected location, so the guard must
    // reject them as well; otherwise the delete path could reach /system or /data/adb.
    [Theory]
    [InlineData("//system/bin")]
    [InlineData("//system")]
    [InlineData("/system//bin")]
    [InlineData("/data//adb/modules")]
    [InlineData("/system/bin/")]
    [InlineData("//data/adb/")]
    [InlineData("/System/Bin")]
    [InlineData("/sbin//su")]
    public void IsProtectedDevicePathRejectsSeparatorVariants(string path)
    {
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath(path));
    }

    [Fact]
    public void IsProtectedDevicePathKeepsRootAndUserPathsDistinct()
    {
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath("//"));
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath("/"));
        Assert.False(DeviceEntryPolicy.IsProtectedDevicePath("/sdcard//DCIM/Camera/a.jpg"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/system")]
    [InlineData("/system/bin")]
    [InlineData("/system_ext")]
    [InlineData("/vendor")]
    [InlineData("/vendor/lib")]
    [InlineData("/vendor_dlkm")]
    [InlineData("/product")]
    [InlineData("/odm")]
    [InlineData("/odm_dlkm")]
    [InlineData("/boot")]
    [InlineData("/bootloader")]
    [InlineData("/proc")]
    [InlineData("/sys")]
    [InlineData("/sbin")]
    [InlineData("/etc")]
    [InlineData("/apex")]
    [InlineData("/vbmeta")]
    [InlineData("/dtbo")]
    [InlineData("/dev")]
    public void IsReadOnlySystemPathBlocksReadOnlyPartitions(string path)
    {
        Assert.True(DeviceEntryPolicy.IsReadOnlySystemPath(path));
    }

    [Theory]
    [InlineData("/data/adb/modules")]
    [InlineData("/data/adb/keys")]
    [InlineData("/data")]
    [InlineData("/data/local/tmp")]
    [InlineData("/sdcard")]
    [InlineData("/sdcard/Download/backup.zip")]
    [InlineData("/storage/emulated/0")]
    [InlineData("/cache")]
    public void IsReadOnlySystemPathAllowsWritableDataDirectories(string path)
    {
        Assert.False(DeviceEntryPolicy.IsReadOnlySystemPath(path));
    }

    [Fact]
    public void IsProtectedDevicePathKeepsStrictDeleteTable()
    {
        // Delete remains strict even though create narrowed to read-only partitions.
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath("/data/adb/modules"));
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath("/data"));
        Assert.True(DeviceEntryPolicy.IsProtectedDevicePath("/sdcard"));
    }

    [Fact]
    public void TryParseStatLineParsesFileAndDirectory()
    {
        var dir = DeviceEntryPolicy.TryParseStatLine("/sdcard/Download|1733500000|41ed");
        Assert.NotNull(dir);
        Assert.Equal("Download", dir!.Name);
        Assert.True(dir.IsDir);
        Assert.False(dir.Previewable);

        var file = DeviceEntryPolicy.TryParseStatLine("/sdcard/a/photo.JPG|1733500001|81a4");
        Assert.NotNull(file);
        Assert.Equal("photo.JPG", file!.Name);
        Assert.False(file.IsDir);
        Assert.Equal(".jpg", file.Ext);
        Assert.True(file.Previewable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/sdcard/a|1733500000")]
    [InlineData("/sdcard/a|not-a-time|81a4")]
    [InlineData("/sdcard/a|1733500000|zzzz")]
    public void TryParseStatLineRejectsMalformedLines(string line)
    {
        Assert.Null(DeviceEntryPolicy.TryParseStatLine(line));
    }

    [Theory]
    [InlineData(".jpg", true)]
    [InlineData(".JPEG", true)]
    [InlineData(".png", true)]
    [InlineData(".bmp", true)]
    [InlineData(".gif", true)]
    [InlineData(".mp4", false)]
    [InlineData(".txt", false)]
    public void IsPreviewableImageMatchesKnownExtensions(string ext, bool expected)
    {
        Assert.Equal(expected, DeviceEntryPolicy.IsPreviewableImage(ext));
    }

    [Fact]
    public void PreviewMimeMapsKnownImages()
    {
        Assert.Equal("image/jpeg", DeviceEntryPolicy.PreviewMime(".jpg"));
        Assert.Equal("image/png", DeviceEntryPolicy.PreviewMime(".png"));
        Assert.Equal("application/octet-stream", DeviceEntryPolicy.PreviewMime(".txt"));
    }

    [Fact]
    public void PreviewCapIsFourMib()
    {
        Assert.Equal(4L * 1024 * 1024, DeviceEntryPolicy.PreviewMaxBytes);
    }
}
