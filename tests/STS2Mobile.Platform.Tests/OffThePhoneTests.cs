namespace STS2Mobile.Platform.Tests;

public class OffThePhoneTests
{
    [Fact]
    public void PowerReadingsAreUnknown()
    {
        Assert.Equal(DevicePower.UnknownThermalState, DevicePower.ThermalState());
        Assert.Equal(1, DevicePower.RenderScale());
        Assert.Equal(DevicePower.UnknownBatteryPercent, DevicePower.BatteryPercent());
        Assert.Equal("unknown", DevicePower.BatteryState());
        Assert.Equal((-1d, -1d), DevicePower.TaskUsage());
    }

    [Fact]
    public void FilesPickerIsUnavailableAndReportsNoFile()
    {
        Assert.False(FilesPicker.Available);
        Assert.False(FilesPicker.Open());
        Assert.Equal(FilesPickerResult.Failed, FilesPicker.Poll(out string? path));
        Assert.Null(path);
    }

    [Fact]
    public void TheAboutScreenHasNoVersionAndNoStorePrompt()
    {
        Assert.Null(AppAbout.Version());
        Assert.False(AppAbout.RequestStorePage());
        DeviceHaptics.Selection();
        DeviceHaptics.PrimaryTap();
        DeviceHaptics.LightTap();
        DeviceHaptics.Success();
        DeviceHaptics.Warning();
        DeviceHaptics.Error();
        Assert.Equal(DeviceAppearance.Unknown, DeviceAppearance.SystemStyle());
        Assert.False(DeviceAppearance.IsSystemDark());
        DeviceAppearance.SetOverride(LauncherAppearanceMode.Dark);
    }

    [Fact]
    public void ModImportRequestReachesTheBoundHostOnly()
    {
        ModImportRequests.Request();
        int presses = 0;
        ModImportRequests.Bind(() => presses++);
        ModImportRequests.Request();
        Assert.Equal(1, presses);
    }

    [Theory]
    [InlineData(-25293, true)]  // errSecAuthFailed
    [InlineData(-25291, true)]  // errSecNotAvailable
    [InlineData(-50, true)]     // errSecParam
    [InlineData(-26275, true)]  // errSecDecode
    [InlineData(0, false)]      // errSecSuccess
    [InlineData(-25308, false)] // errSecInteractionNotAllowed
    [InlineData(-128, false)]   // errSecUserCanceled
    [InlineData(-34018, false)] // errSecMissingEntitlement
    [InlineData(-25299, false)] // errSecDuplicateItem
    public void KeychainUnlockedFallbackOnlyAllowsNoPasscodeStatuses(int status, bool expected) =>
        Assert.Equal(expected, AppleKeychain.IsPasscodeUnavailable(status));
}
