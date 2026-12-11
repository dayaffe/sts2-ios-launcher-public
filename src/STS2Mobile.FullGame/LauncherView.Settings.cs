using System;
using System.Collections.Generic;
using Godot;
using STS2Mobile.Launcher;
using STS2Mobile.Platform;

namespace STS2Mobile.FullGame;

/// <summary>
/// Native iOS HIG Settings screen for launcher Appearance and shared game graphics/orientation choices.
/// </summary>
public sealed partial class LauncherView
{
    private VBoxContainer _settingsSection = null!;

    public event Action? SettingsRequested;
    public event Action<LauncherAppearanceMode>? AppearanceSelected;
    public event Action<bool>? StartInPortraitSelected;
    public event Action<ScreenFit>? ScreenFitSelected;
    public event Action<int>? BatteryPresetSelected;
    public event Action<int>? RenderResolutionSelected;
    public event Action? LowerIdleFrameRateToggled;
    public event Action? CoolDownWhenHotToggled;

    private Control[] CreateSettingsControls(VBoxContainer page)
    {
        _settingsSection = new VBoxContainer { Visible = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _settingsSection.AddThemeConstantOverride("separation", 30);
        page.AddChild(_settingsSection);
        return [_settingsSection];
    }

    public void ShowSettings(LauncherAppearanceMode appearance, PhoneGraphicsSettings graphics, double appliedFactor, int? preserveScroll = null)
    {
        _dynamicButtons.Clear();
        ClearChildren(_settingsSection);

        // 1. Appearance
        var appearanceGroup = LauncherControls.Section(SettingsScreen.AppearanceSection, out var appearanceRows, SettingsScreen.AppearanceFooter);
        appearanceRows.AddChild(MakePickerBlock(
            title: null,
            trailingNote: null,
            SettingsScreen.AppearanceOptions,
            (int)appearance,
            index => AppearanceSelected?.Invoke(SettingsScreen.AppearanceForIndex(index))));
        _settingsSection.AddChild(appearanceGroup);

        // 2. Display & orientation
        var displayGroup = LauncherControls.Section(SettingsScreen.DisplaySection, out var displayRows, SettingsScreen.DisplayFooter(graphics));
        displayRows.AddChild(MakePickerBlock(
            title: "Launch orientation",
            trailingNote: null,
            SettingsScreen.OrientationOptions,
            graphics.StartInPortrait ? 1 : 0,
            index => StartInPortraitSelected?.Invoke(index == 1)));
        displayRows.AddChild(LauncherControls.InsetDivider(32));
        displayRows.AddChild(MakePickerBlock(
            title: "Landscape screen fit",
            trailingNote: null,
            SettingsScreen.ScreenFitOptions,
            graphics.ScreenFit == ScreenFit.FullScreen ? 1 : 0,
            index => ScreenFitSelected?.Invoke(SettingsScreen.ScreenFitForIndex(index))));
        _settingsSection.AddChild(displayGroup);

        // 3. Performance & battery
        var perfGroup = LauncherControls.Section(SettingsScreen.PerformanceSection, out var perfRows, SettingsScreen.PerformanceFooter);
        perfRows.AddChild(MakePickerBlock(
            title: "Battery saver",
            trailingNote: null,
            SettingsScreen.BatteryPresetOptions(graphics),
            SettingsScreen.BatteryPresetIndex(graphics),
            index => BatteryPresetSelected?.Invoke(index)));
        perfRows.AddChild(LauncherControls.InsetDivider(32));
        string? resPending = SettingsScreen.IsResolutionPending(graphics, appliedFactor) ? SettingsScreen.ResolutionPendingNote : null;
        perfRows.AddChild(MakePickerBlock(
            title: "Render resolution",
            trailingNote: resPending,
            SettingsScreen.ResolutionOptions,
            (int)graphics.Resolution,
            index => RenderResolutionSelected?.Invoke(index)));
        perfRows.AddChild(LauncherControls.InsetDivider(32));
        perfRows.AddChild(LauncherControls.MakeToggleRow(
            SettingsScreen.LowerIdleButton,
            SettingsScreen.LowerIdleButton,
            SettingsScreen.LowerIdleSubtitle,
            graphics.LowerIdleFrameRate,
            icon: null, iconWell: null, iconGlyph: null,
            () => LowerIdleFrameRateToggled?.Invoke(),
            out var idleBtn));
        _dynamicButtons.Add(idleBtn);
        perfRows.AddChild(LauncherControls.InsetDivider(32));
        perfRows.AddChild(LauncherControls.MakeToggleRow(
            SettingsScreen.CoolDownButton,
            SettingsScreen.CoolDownButton,
            SettingsScreen.CoolDownSubtitle(LauncherTheme.DeviceNoun()),
            graphics.CoolDownWhenHot,
            icon: null, iconWell: null, iconGlyph: null,
            () => CoolDownWhenHotToggled?.Invoke(),
            out var hotBtn));
        _dynamicButtons.Add(hotBtn);
        _settingsSection.AddChild(perfGroup);

        Show(null, "", form: false, navTitle: SettingsScreen.Heading, visible: [_settingsSection, _back],
            logOverride: SettingsScreen.Summary(appearance, graphics), preserveScroll: preserveScroll);
        _lastDynamicRebuild = () => ShowSettings(appearance, graphics, appliedFactor);
    }

    private MarginContainer MakePickerBlock(string? title, string? trailingNote, IReadOnlyList<string> options, int selectedIndex, Action<int> onSelect)
    {
        var pad = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        pad.AddThemeConstantOverride("margin_left", 28);
        pad.AddThemeConstantOverride("margin_right", 28);
        pad.AddThemeConstantOverride("margin_top", 22);
        pad.AddThemeConstantOverride("margin_bottom", 22);

        var stack = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        stack.AddThemeConstantOverride("separation", 16);

        if (!string.IsNullOrEmpty(title))
        {
            var header = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
            header.AddThemeConstantOverride("separation", 16);
            var titleLbl = LauncherTheme.Text(title, LauncherTheme.BodyStrong, LauncherTheme.RowTitleSize, LauncherTheme.Ink);
            titleLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            header.AddChild(titleLbl);
            if (!string.IsNullOrEmpty(trailingNote))
            {
                var noteLbl = LauncherTheme.Text(trailingNote, LauncherTheme.BodyStrong, LauncherTheme.CaptionSize, LauncherTheme.Accent);
                noteLbl.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
                header.AddChild(noteLbl);
            }
            stack.AddChild(header);
        }

        stack.AddChild(LauncherControls.MakeSegmented(options, selectedIndex, onSelect, out Button[] buttons));
        _dynamicButtons.AddRange(buttons);

        pad.AddChild(stack);
        return pad;
    }
}
