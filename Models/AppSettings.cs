using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;
using System.Windows.Input;

namespace Moonsplice.Models
{
    public class AppSettings
    {
        public bool AlwaysOnTop { get; set; } = true;
        public bool ShowSplashScreen { get; set; } = true;
        public string FFmpegPath { get; set; } = "ffmpeg.exe";
        public string SegmentTransition { get; set; } = "None"; // "None", "Black", "Crossfade"
        public int TransitionDurationMs { get; set; } = 1000; // Default 1000ms (1 second)



        public Dictionary<string, string> Hotkeys { get; set; } = new Dictionary<string, string>
        {
            { "SetStart", "OemOpenBrackets" },
            { "SetEnd", "OemCloseBrackets" },
            { "Jump5Back", "OemComma" },
            { "Jump5Forward", "OemPeriod" },
            { "Jump15Back", "K" },
            { "Jump15Forward", "L" },
            { "AddSegment", "Enter" },
            { "PlayPause", "Space" }
        };

        private static string SettingsFilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Moonsplice", "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    var json = File.ReadAllText(SettingsFilePath);
                    return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load settings: {ex.Message}");
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                var directory = Path.GetDirectoryName(SettingsFilePath);
                if (directory != null && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
                {
                    WriteIndented = true
                });
                File.WriteAllText(SettingsFilePath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save settings: {ex.Message}");
            }
        }
    }
}
