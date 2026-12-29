using System.Text.Json;
using System.Text.Json.Serialization;

namespace Switchover;

internal sealed record Preferences
{
    public string Theme { get; init; } = "system";

    // Fields written by versions before 1.1.0 are kept, so going back to one still works.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Earlier { get; init; }

    private static string FileName => Path.Combine(CodexInstall.Root, "preferences.json");

    public static Preferences Read()
    {
        if (!File.Exists(FileName)) return new();
        var result = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName));
        return result?.Theme is "dark" or "light" or "system" ? result : throw new InvalidDataException();
    }

    public void Save()
    {
        Directory.CreateDirectory(CodexInstall.Root);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FileName + ".tmp", FileName, true);
    }
}
