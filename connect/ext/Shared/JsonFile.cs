using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluteConnect.Extensions;

/// An extension's config.json and state file: snake_case, comments and trailing commas allowed.
public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// Missing file: defaults are written and returned. Broken file: defaults are returned, the file is
    /// left alone (it holds a human's edits along with their typo) and `error` says what is wrong.
    public static T Load<T>(string path, out string? error) where T : new()
    {
        error = null;
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
            var fresh = new T();
            Save(path, fresh);
            return fresh;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            error = $"{path}: {ex.Message}";
            return new T();
        }
    }

    /// Atomic: a crash mid-write must not leave half a ban list.
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
