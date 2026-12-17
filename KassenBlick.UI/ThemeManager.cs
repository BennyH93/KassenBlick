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
    public static readonly IReadOnlyList<ColorThemeDefinition> AvailableThemes = new List<ColorThemeDefinition>
    {
        new("RotBlauKlassik",
            "Rot-Blau Klassik (Standard)",
            HeaderBg: "#002D55",
            PrimaryBg: "#002D55",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#E60005",
            SoftBg: "#EBF5FF",
            SoftBorder: "#B4C3D7",
            AccentText: "#002D55",
            SuccessText: "#16A34A"),

        new("RotBlauGiftgruen",
            "Rot-Blau Fresh (Giftgrün-Akzente)",
            HeaderBg: "#002D55",
            PrimaryBg: "#32CD32",
            PrimaryFg: "#052E16",
            SaveBg: "#E60005",
            SoftBg: "#F0FDF4",
            SoftBorder: "#86EFAC",
            AccentText: "#15803D",
            SuccessText: "#16A34A"),

        new("GiftgruenAnthrazit",
            "Giftgrün & Anthrazit",
            HeaderBg: "#7f7f7f",
            PrimaryBg: "#32CD32",
            PrimaryFg: "#052E16",
            SaveBg: "#E60005",
            SoftBg: "#F0FDF4",
            SoftBorder: "#86EFAC",
            AccentText: "#15803D",
            SuccessText: "#16A34A"),

        new("ModernesBlau",
            "Modernes Vereinsblau",
            HeaderBg: "#0F172A",
            PrimaryBg: "#1D4ED8",
            PrimaryFg: "#FFFFFF",
            SaveBg: "#E60005",
            SoftBg: "#EFF6FF",
            SoftBorder: "#BFDBFE",
            AccentText: "#1D4ED8",
            SuccessText: "#16A34A")
    };

    public static void ApplyTheme(string? themeId)
    {
        var theme = FindTheme(themeId);
        var res = Application.Current?.Resources;
        if (res == null) return;

        res["ThemeHeaderBrush"] = CreateBrush(theme.HeaderBg);
        res["ThemePrimaryBrush"] = CreateBrush(theme.PrimaryBg);
        res["ThemePrimaryForegroundBrush"] = CreateBrush(theme.PrimaryFg);
        res["ThemeSaveBrush"] = CreateBrush(theme.SaveBg);
        res["ThemeSoftBgBrush"] = CreateBrush(theme.SoftBg);
        res["ThemeSoftBorderBrush"] = CreateBrush(theme.SoftBorder);
        res["ThemeAccentTextBrush"] = CreateBrush(theme.AccentText);
        res["ThemeSuccessBrush"] = CreateBrush(theme.SuccessText);
    }

    public static ColorThemeDefinition FindTheme(string? themeId)
    {
        if (!string.IsNullOrWhiteSpace(themeId))
        {
            foreach (var t in AvailableThemes)
            {
                if (string.Equals(t.Id, themeId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return t;
            }
        }
        return AvailableThemes[0];
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
