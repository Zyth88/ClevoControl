using ClevoControl.Core;
using ClevoControl.Core.Hardware;
using Xunit;

namespace ClevoControl.Tests;

public sealed class ChassisLightBarTests
{
    [Fact]
    public void Detects_static_keyboard_controllers_without_matching_the_X58_light_bar()
    {
        var ite829x = new HidInfo(0x048D, 0x8910, 1, 0xFF89, 0xCC, 6, 0);
        var ite8291 = new HidInfo(0x048D, 0x600B, 3, 0xFF03, 0x01, 9, 65);
        var x58LightBar = new HidInfo(0x048D, 0x8911, 1, 0xFF89, 0xCD, 9, 0);

        Assert.Equal(StaticKeyboardController.Ite829x, StaticKeyboardProtocol.Classify(ite829x));
        Assert.Equal(StaticKeyboardController.Ite8291, StaticKeyboardProtocol.Classify(ite8291));
        Assert.Null(StaticKeyboardProtocol.Classify(x58LightBar));
        Assert.Null(StaticKeyboardProtocol.Classify(ite829x with { FeatureLength = 5 }));
        Assert.Null(StaticKeyboardProtocol.Classify(ite8291 with { OutputLength = 64 }));
    }

    [Fact]
    public void Builds_uniform_static_keyboard_reports_and_scales_brightness()
    {
        var color = new RgbColor(0x11, 0x22, 0x33);
        Assert.Equal(new byte[] { 0x08, 0x02, 0x33, 0, 0x32, 0, 0, 0 }, StaticKeyboardProtocol.Ite8291UserMode(255));
        Assert.Equal(new byte[] { 0x08, 0x01, 0, 0, 0, 0, 0, 0 }, StaticKeyboardProtocol.Ite8291Off());
        Assert.Equal(new byte[] { 0x16, 0, 5, 0, 0, 0, 0, 0 }, StaticKeyboardProtocol.Ite8291AnnounceRow(5));
        var row = StaticKeyboardProtocol.Ite8291Row(color);
        Assert.All(row[2..23], value => Assert.Equal((byte)0x33, value));
        Assert.All(row[23..44], value => Assert.Equal((byte)0x22, value));
        Assert.All(row[44..65], value => Assert.Equal((byte)0x11, value));
        Assert.Equal(new byte[] { 0xCC, 0x01, 0x46, 0x11, 0x22, 0x33 }, StaticKeyboardProtocol.Ite829xSetKey(2, 6, color));
        Assert.Equal(new byte[] { 0xCC, 0x09, 0x0A, 0x02, 0, 0 }, StaticKeyboardProtocol.Ite829xBrightness(255));
        Assert.Equal((byte)0, StaticKeyboardProtocol.Scale8291Brightness(0));
        Assert.Equal((byte)10, StaticKeyboardProtocol.Scale829xBrightness(255));
    }

    [Fact]
    public void Detects_only_the_expected_light_bar_hid_collection()
    {
        var supported = new HidInfo(0x048D, 0x6005, 3, 0xFF03, 0x01, 9, 65);
        Assert.True(Ite8291LightBarProtocol.Supports(supported));
        Assert.False(Ite8291LightBarProtocol.Supports(supported with { Product = 0x6004 }));
        Assert.False(Ite8291LightBarProtocol.Supports(supported with { Usage = 0x02 }));
        Assert.False(Ite8291LightBarProtocol.Supports(supported with { FeatureLength = 8 }));
        Assert.False(Ite8291LightBarProtocol.Supports(supported with { OutputLength = 64 }));
    }

    [Fact]
    public void Detects_clevo_light_bar_with_its_own_usage_and_feature_report_size()
    {
        var clevo = new HidInfo(0x048D, 0x7001, 3, 0xFF03, 0x02, 8, 0);
        Assert.True(Ite8291LightBarProtocol.Supports(clevo));
        Assert.True(Ite8291LightBarProtocol.IsClevo(clevo));
        Assert.False(Ite8291LightBarProtocol.IsIonico(clevo));
        Assert.False(Ite8291LightBarProtocol.Supports(clevo with { Usage = 0x01 }));
        Assert.False(Ite8291LightBarProtocol.Supports(clevo with { FeatureLength = 7 }));
    }

    [Fact]
    public void Detects_the_X58_light_bar_collection_without_matching_the_keyboard_collection()
    {
        var x58 = new HidInfo(0x048D, 0x8911, 1, 0xFF89, 0xCD, 9, 0);
        Assert.True(Ite8291LightBarProtocol.Supports(x58));
        Assert.True(Ite8291LightBarProtocol.IsX58(x58));
        Assert.False(Ite8291LightBarProtocol.Supports(x58 with { Usage = 0x12 }));
        Assert.False(Ite8291LightBarProtocol.Supports(x58 with { Product = 0x8910 }));
        Assert.False(Ite8291LightBarProtocol.Supports(x58 with { Product = 0x8910, UsagePage = 0xFF89, Usage = 0xCC, FeatureLength = 7 }));
        Assert.False(Ite8291LightBarProtocol.Supports(x58 with { FeatureLength = 8 }));
    }

    [Fact]
    public void Builds_64_byte_X58_command_frames_and_maps_color_and_brightness()
    {
        var effect = Ite8291LightBarProtocol.X58EffectReport();
        Assert.Equal(64, effect.Length);
        Assert.Equal(new byte[] { 0xCD, 0xE2, 0x05 }, effect[..3]);
        Assert.All(effect[3..], value => Assert.Equal((byte)0, value));
        Assert.Equal(new byte[] { 0xCD, 0xE2, 0x03, 0x06 },
            Ite8291LightBarProtocol.X58ColorReport(new RgbColor(0, 0, 255))[..4]);
        Assert.Equal(new byte[] { 0xCD, 0xE2, 0x02, 0x03 },
            Ite8291LightBarProtocol.X58BrightnessReport(50)[..4]);
        Assert.Equal(new byte[] { 0xCD, 0xE2, 0x01, 0x03 },
            Ite8291LightBarProtocol.X58SpeedReport()[..4]);
        Assert.Equal((byte)1, Ite8291LightBarProtocol.X58ColorId(new RgbColor(255, 0, 0)));
        Assert.Equal((byte)4, Ite8291LightBarProtocol.X58ColorId(new RgbColor(0, 255, 0)));
        Assert.Equal((byte)0, Ite8291LightBarProtocol.X58BrightnessLevel(0));
        Assert.Equal((byte)1, Ite8291LightBarProtocol.X58BrightnessLevel(13));
        Assert.Equal((byte)2, Ite8291LightBarProtocol.X58BrightnessLevel(50));
        Assert.Equal((byte)4, Ite8291LightBarProtocol.X58BrightnessLevel(100));
    }

    [Fact]
    public void Builds_clevo_static_color_brightness_and_off_reports()
    {
        Assert.Equal(new byte[] { 0x14, 0, 1, 0x11, 0x22, 0x33, 0, 0 },
            Ite8291LightBarProtocol.ClevoColorReport(new RgbColor(0x11, 0x22, 0x33)));
        Assert.Equal(new byte[] { 8, 0x22, 1, 0x0B, 60, 1, 0, 0 }, Ite8291LightBarProtocol.ClevoModeReport(60));
        Assert.Equal(new byte[] { 0x12, 0, 3, 0, 0, 0, 0, 0 }, Ite8291LightBarProtocol.ClevoOffReports()[0]);
        Assert.Equal(new byte[] { 0x1A, 0, 0, 0, 0, 0, 0, 1 }, Ite8291LightBarProtocol.ClevoOffReports()[3]);
    }

    [Fact]
    public void Builds_direct_mode_reports_and_scales_brightness()
    {
        Assert.Equal((byte)0, Ite8291LightBarProtocol.HardwareBrightness(0));
        Assert.Equal((byte)1, Ite8291LightBarProtocol.HardwareBrightness(1));
        Assert.Equal((byte)25, Ite8291LightBarProtocol.HardwareBrightness(50));
        Assert.Equal((byte)50, Ite8291LightBarProtocol.HardwareBrightness(100));
        Assert.Equal((byte)50, Ite8291LightBarProtocol.HardwareBrightness(120));
        Assert.Equal(new byte[] { 0, 8, 2, 0x33, 0, 25, 8, 0, 0 }, Ite8291LightBarProtocol.ModeReport(25));
        Assert.Equal(new byte[] { 0, 9, 2, 0, 0, 0, 0, 0, 0 }, Ite8291LightBarProtocol.OffReport());
        Assert.Equal(new byte[] { 0, 0x12, 0, 0, 0, 0, 0, 0, 0 }, Ite8291LightBarProtocol.BeginReport());
        Assert.Equal(new byte[] { 0, 0x12, 0, 1, 0, 0, 0, 0, 0 }, Ite8291LightBarProtocol.CommitReport());
    }

    [Fact]
    public void Direct_output_repeats_rgb_as_controller_bgr_and_leaves_final_partial_led_empty()
    {
        var report = Ite8291LightBarProtocol.DirectFrame(new RgbColor(0x11, 0x22, 0x33));
        Assert.Equal(65, report.Length);
        Assert.Equal(new byte[] { 0, 0x11, 0x33, 0x22 }, report[..4]);
        Assert.Equal(new byte[] { 0x11, 0x33, 0x22 }, report[61..64]);
        Assert.Equal(0, report[64]);
    }
}
