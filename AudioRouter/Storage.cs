using Microsoft.Win32;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioRouter;

internal sealed record Preferences(
    string? Headphones = null, string? Speakers = null,
    string? HeadphonesName = null, string? SpeakersName = null,
    bool ShowVolume = true, bool Configured = false);

[JsonSerializable(typeof(Preferences))]
internal partial class PreferencesJson : JsonSerializerContext;

internal sealed class Storage
{
    internal readonly string Folder;

    internal Storage(string? folder = null) =>
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioRouter");

    internal Preferences Load()
    {
        try
        {
            string path = Path.Combine(Folder, "settings.json");
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), PreferencesJson.Default.Preferences) ?? new();
        }
        catch (Exception ex) { Log("Настройки", ex); }
        return new();
    }

    internal void Save(Preferences settings)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "settings.json");
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, PreferencesJson.Default.Preferences));
        File.Move(temporary, path, true);
    }

    internal void Log(string area, Exception ex)
    {
        lock (this)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string path = Path.Combine(Folder, "audio-router.log");
                if (new FileInfo(path) is { Exists: true, Length: > 262144 }) File.Move(path, path + ".1", true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {area} [{ex.HResult:X8}] {ex.Message}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AudioRouter";

    internal static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    internal static void Set(bool enabled)
    {
        using var key = enabled ? Registry.CurrentUser.CreateSubKey(RunKey) : Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (enabled)
            key!.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --background", RegistryValueKind.String);
        else
            key?.DeleteValue(ValueName, false);
    }
}
