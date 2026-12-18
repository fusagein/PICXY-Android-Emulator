using PICXY.Core.Models;
using Xunit;

namespace PICXY.Core.Tests;

public class InstanceModelTests
{
    private static Instance Valid() => new()
    {
        Name = "Test Device",
        AndroidVersionId = "android-14",
        DeviceProfileId = "pixel-7",
        CpuCores = 4,
        RamMegabytes = 4096,
        InternalStorageMegabytes = 8192,
        Width = 1080,
        Height = 2400,
        Dpi = 420,
        RefreshRate = 60,
        FpsLimit = 60,
        AdbPort = 5555
    };

    [Fact]
    public void Default_instance_is_valid()
    {
        var errors = Valid().Validate();
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("", "Instance name is required.")]
    [InlineData("   ", "Instance name is required.")]
    public void Empty_name_is_rejected(string name, string expected)
    {
        var instance = Valid();
        instance.Name = name;
        Assert.Contains(expected, instance.Validate());
    }

    [Fact]
    public void Name_longer_than_64_is_rejected()
    {
        var instance = Valid();
        instance.Name = new string('a', 65);
        Assert.Contains(instance.Validate(), e => e.Contains("64"));
    }

    [Fact]
    public void Unknown_android_version_is_rejected()
    {
        var instance = Valid();
        instance.AndroidVersionId = "android-99";
        Assert.Contains(instance.Validate(), e => e.Contains("Unknown Android version"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    [InlineData(-1)]
    public void Cpu_cores_out_of_range_are_rejected(int cores)
    {
        var instance = Valid();
        instance.CpuCores = cores;
        Assert.Contains(instance.Validate(), e => e.Contains("CPU cores"));
    }

    [Theory]
    [InlineData(256)]
    [InlineData(40000)]
    public void Ram_out_of_range_is_rejected(int ram)
    {
        var instance = Valid();
        instance.RamMegabytes = ram;
        Assert.Contains(instance.Validate(), e => e.Contains("RAM"));
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(262144)]
    public void Storage_out_of_range_is_rejected(int storage)
    {
        var instance = Valid();
        instance.InternalStorageMegabytes = storage;
        Assert.Contains(instance.Validate(), e => e.Contains("storage"));
    }

    [Theory]
    [InlineData(320, 240)]
    [InlineData(8000, 2400)]
    public void Resolution_out_of_range_is_rejected(int width, int height)
    {
        var instance = Valid();
        instance.Width = width;
        instance.Height = height;
        Assert.NotEmpty(instance.Validate());
    }

    [Theory]
    [InlineData(100)]
    [InlineData(700)]
    public void Dpi_out_of_range_is_rejected(int dpi)
    {
        var instance = Valid();
        instance.Dpi = dpi;
        Assert.Contains(instance.Validate(), e => e.Contains("DPI"));
    }

    [Fact]
    public void Refresh_rate_must_be_one_of_the_supported_values()
    {
        var instance = Valid();
        instance.RefreshRate = 75;
        Assert.Contains(instance.Validate(), e => e.Contains("Refresh rate"));
    }

    [Theory]
    [InlineData(5554)]
    [InlineData(5590)]
    public void Adb_port_out_of_range_is_rejected(int port)
    {
        var instance = Valid();
        instance.AdbPort = port;
        Assert.Contains(instance.Validate(), e => e.Contains("ADB port"));
    }

    [Fact]
    public void Clone_gets_a_new_identity_and_name()
    {
        var original = Valid();
        original.ProcessId = 4242;
        original.Status = InstanceStatus.Running;

        var copy = original.Clone("Copy Device");

        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal("Copy Device", copy.Name);
        Assert.Equal(InstanceStatus.Stopped, copy.Status);
        Assert.Null(copy.ProcessId);
        Assert.Equal(original.CpuCores, copy.CpuCores);
        Assert.Equal(original.RamMegabytes, copy.RamMegabytes);
    }
}

public class CatalogTests
{
    [Fact]
    public void All_supported_versions_are_x86_64_and_have_unique_ids()
    {
        Assert.NotEmpty(AndroidCatalog.Supported);
        Assert.All(AndroidCatalog.Supported, v => Assert.Equal("x86_64", v.Abi));
        Assert.Equal(AndroidCatalog.Supported.Count, AndroidCatalog.Supported.Select(v => v.Id).Distinct().Count());
    }

    [Fact]
    public void Only_android_14_is_supported_and_it_is_the_bundled_image()
    {
        // Single-version product: Android 14 (API 34, Google APIs, x86_64) is the one release, and
        // the package name must be the bundled google_apis image.
        var version = Assert.Single(AndroidCatalog.Supported);
        Assert.Equal("android-14", version.Id);
        Assert.Equal(34, version.ApiLevel);
        Assert.Equal("x86_64", version.Abi);
        Assert.Equal("system-images;android-34;google_apis;x86_64", version.SystemImagePackage);
        Assert.Same(version, AndroidCatalog.Default);
        Assert.Null(AndroidCatalog.Find("android-13"));
        Assert.Null(AndroidCatalog.Find("android-15"));
        Assert.Null(AndroidCatalog.Find("android-16"));
    }

    [Fact]
    public void Find_is_case_insensitive_and_returns_null_for_unknown()
    {
        Assert.NotNull(AndroidCatalog.Find("ANDROID-14"));
        Assert.Null(AndroidCatalog.Find("android-42"));
    }

    [Fact]
    public void Device_profiles_have_unique_ids()
    {
        Assert.Equal(DeviceProfileCatalog.Profiles.Count, DeviceProfileCatalog.Profiles.Select(p => p.Id).Distinct().Count());
    }
}

public class SettingsValidationTests
{
    [Fact]
    public void Default_settings_are_valid()
    {
        Assert.Empty(new AppSettings().Validate());
    }

    [Fact]
    public void Out_of_range_values_are_reported()
    {
        var settings = new AppSettings
        {
            TelemetryPollIntervalMs = 10,
            ResolutionScalePercent = 1000,
            AudioBufferMs = 1,
            DiskCacheMegabytes = 1,
            MaxLogFileMegabytes = 0,
            MaxLogFiles = 0,
            MouseSensitivity = 500
        };
        var errors = settings.Validate().ToList();
        Assert.Equal(7, errors.Count);
    }
}
