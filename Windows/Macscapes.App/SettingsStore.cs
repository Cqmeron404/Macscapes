// Saves settings to %APPDATA%\Macscapes\settings.json and handles "Start with Windows".

using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Macscapes.App;

internal static class SettingsStore
{
    sealed class Data
    {
        public string Effect { get; set; } = "Snow";
        public double Intensity { get; set; } = 1;
        public bool SolidIcons { get; set; } = true;
        public double WindStrength { get; set; } = 1;
        public double WindAngle { get; set; } = 0;
        public bool Flood { get; set; }
        public bool Paused { get; set; }
    }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Macscapes", "settings.json");

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var d = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath));
            if (d == null) return;
            if (Enum.TryParse<Effect>(d.Effect, true, out var e)) Settings.Effect = e;
            Settings.Intensity = d.Intensity > 0 && d.Intensity <= 10 ? d.Intensity : 1;
            Settings.SolidIcons = d.SolidIcons;
            Settings.WindStrength = Math.Clamp(d.WindStrength, 0, 3);
            Settings.WindAngle = Math.Clamp(d.WindAngle, -60, 60);
            Settings.Flood = d.Flood;
            Settings.Paused = d.Paused;
        }
        catch
        {
            // A damaged settings file just means defaults.
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var d = new Data
            {
                Effect = Settings.Effect.ToString(),
                Intensity = Settings.Intensity,
                SolidIcons = Settings.SolidIcons,
                WindStrength = Settings.WindStrength,
                WindAngle = Settings.WindAngle,
                Flood = Settings.Flood,
                Paused = Settings.Paused,
            };
            File.WriteAllText(FilePath, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Not being able to save settings is not worth interrupting anyone for.
        }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "Macscapes";

    public static bool StartWithWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(RunName) is string;
            }
            catch { return false; }
        }
    }

    /// Returns an error message, or null when it worked.
    public static string? SetStartWithWindows(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return "Could not find where Macscapes is installed.";
                key.SetValue(RunName, "\"" + exe + "\"");
            }
            else
            {
                key.DeleteValue(RunName, false);
            }
            return null;
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }
}
