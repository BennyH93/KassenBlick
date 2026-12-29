
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace KassenBlick.UI;

public record ColorThemeDefinition(
    string Id,
    string DisplayName,
    string HeaderBg,
    string PrimaryBg,
    string PrimaryFg,
    string SaveBg,
    string SoftBg,
    string SoftBorder,
    string AccentText,
    string SuccessText);

public static class ThemeManager
{
    // Modern Blue ist das Standard-Theme
    public const string DefaultThemeId = "ModernBlue";

    public static readonly IReadOnlyList<ColorThemeDefinition> AvailableThemes =
        new List<ColorThemeDefinition>
    {
        new("ModernBlue",
            "Modern Blue (Standard)",
            HeaderBg: "#172554",
            PrimaryBg: "#2563EB",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#DC2626",
            SoftBg: "#EFF6FF",
            SoftBorder: "#BFDBFE",
            AccentText: "#1D4ED8",
            SuccessText: "#16A34A"),

        new("DRK",
            "DRK Corporate Design",
            HeaderBg: "#002D55",
            PrimaryBg: "#E60005",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#E60005",
            SoftBg: "#EBF5FF",
            SoftBorder: "#B4C3D7",
            AccentText: "#002D55",
            SuccessText: "#16A34A"),

        new("MidnightCopper",
            "Midnight & Copper",
            HeaderBg: "#1C2431",
            PrimaryBg: "#B7793E",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#C0392B",
            SoftBg: "#F5F1EB",
            SoftBorder: "#D8C6B0",
            AccentText: "#9A6535",
            SuccessText: "#27845A"),

        new("ForestMint",
            "Forest & Mint",
            HeaderBg: "#173F35",
            PrimaryBg: "#23866A",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#D94848",
            SoftBg: "#EFF7F2",
            SoftBorder: "#B9D9CB",
            AccentText: "#20745B",
            SuccessText: "#16834A"),

        new("GraphiteViolet",
            "Graphite & Violet",
            HeaderBg: "#27243A",
            PrimaryBg: "#7656D6",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#E05252",
            SoftBg: "#F5F3FA",
            SoftBorder: "#D8D0F0",
            AccentText: "#6848C7",
            SuccessText: "#199B72"),

        new("OceanTeal",
            "Ocean & Teal",
            HeaderBg: "#123B50",
            PrimaryBg: "#0D9488",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#E05252",
            SoftBg: "#ECF8F8",
            SoftBorder: "#B6DEDC",
            AccentText: "#0F766E",
            SuccessText: "#16A34A"),

        new("WarmNeutral",
            "Warm Neutral",
            HeaderBg: "#343434",
            PrimaryBg: "#78716C",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#C74646",
            SoftBg: "#F5F3EF",
            SoftBorder: "#D6D0C6",
            AccentText: "#57534E",
            SuccessText: "#39845B"),
    };

    public static void ApplyTheme(string? themeId)
    {
        var theme = FindTheme(themeId);
        var res = Application.Current?.Resources;

        if (res == null) return;

        res["ThemeHeaderBrush"] =
            CreateBrush(theme.HeaderBg);

        res["ThemePrimaryBrush"] =
            CreateBrush(theme.PrimaryBg);

        res["ThemePrimaryForegroundBrush"] =
            CreateBrush(theme.PrimaryFg);

        res["ThemeSaveBrush"] =
            CreateBrush(theme.SaveBg);

        res["ThemeSoftBgBrush"] =
            CreateBrush(theme.SoftBg);

        res["ThemeSoftBorderBrush"] =
            CreateBrush(theme.SoftBorder);

        res["ThemeAccentTextBrush"] =
            CreateBrush(theme.AccentText);

        res["ThemeSuccessBrush"] =
            CreateBrush(theme.SuccessText);
    }

    public static ColorThemeDefinition FindTheme(string? themeId)
    {
        if (!string.IsNullOrWhiteSpace(themeId))
        {
            foreach (var theme in AvailableThemes)
            {
                if (string.Equals(
                    theme.Id,
                    themeId.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                {
                    return theme;
                }
            }
        }

        return AvailableThemes[0];
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(hex));

        brush.Freeze();
        return brush;
    }
}
