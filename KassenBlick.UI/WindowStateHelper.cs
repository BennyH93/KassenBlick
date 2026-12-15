using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace KassenBlick.UI;

public static class WindowStateHelper
{
    private sealed class SavedWindowBounds
    {
        public double Width { get; set; }
        public double Height { get; set; }
        public bool IsMaximized { get; set; }
    }

    private static string StateFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KassenBlick", "window_states.json");

    public static void Attach(Window window, string key)
    {
        try
        {
            var dict = LoadAll();
            if (dict.TryGetValue(key, out var saved))
            {
                if (saved.Width >= 400 && saved.Width <= SystemParameters.VirtualScreenWidth)
                    window.Width = saved.Width;
                if (saved.Height >= 300 && saved.Height <= SystemParameters.VirtualScreenHeight)
                    window.Height = saved.Height;
                if (saved.IsMaximized)
                    window.WindowState = WindowState.Maximized;
            }
        }
        catch { /* Fallback auf Standardgröße */ }

        window.Closing += (_, _) =>
        {
            try
            {
                var dict = LoadAll();
                bool isMax = window.WindowState == WindowState.Maximized;
                var bounds = isMax ? window.RestoreBounds : new Rect(window.Left, window.Top, window.Width, window.Height);
                dict[key] = new SavedWindowBounds
                {
                    Width = bounds.Width > 300 ? bounds.Width : window.Width,
                    Height = bounds.Height > 250 ? bounds.Height : window.Height,
                    IsMaximized = isMax
                };
                Directory.CreateDirectory(Path.GetDirectoryName(StateFilePath)!);
                File.WriteAllText(StateFilePath, JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        };
    }

    private static Dictionary<string, SavedWindowBounds> LoadAll()
    {
        if (!File.Exists(StateFilePath)) return new();
        return JsonSerializer.Deserialize<Dictionary<string, SavedWindowBounds>>(File.ReadAllText(StateFilePath)) ?? new();
    }
}
