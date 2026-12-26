using System.IO;
using System.Text.Json;

namespace Avero.Services;

public sealed class DiagnosticsPreferences
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Avero", "diagnostics-settings.json");

    public bool StartLoggingOnStartup { get; set; }

    public static DiagnosticsPreferences Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<DiagnosticsPreferences>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogException("AVD-0001", "Loading diagnostics preferences", ex);
        }
        return new DiagnosticsPreferences();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this));
            File.Move(temporaryPath, SettingsPath, true);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogException("AVD-0002", "Saving diagnostics preferences", ex);
            throw;
        }
    }
}
