using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace XisoGUI
{
    /// <summary>User settings, stored in %AppData%\XisoGUI\settings.json.</summary>
    internal sealed class AppSettings
    {
        public string? OutputDir { get; set; }
        public Dictionary<string, bool> Options { get; set; } = new();
        public bool ContinueOnError { get; set; }
        public int[]? WindowBounds { get; set; } // x, y, width, height

        // Deliberately NOT stored: "Move ISO to Recycle Bin" — a destructive option
        // should never switch itself on at the next start.

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XisoGUI", "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
            catch { /* corrupt or unreadable: fall back to defaults */ }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { /* settings are a convenience; never fail because of them */ }
        }
    }
}
