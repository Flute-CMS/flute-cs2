using System.Text.Json;
using System.Text.Json.Nodes;
using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Config;

/// The built-in modules (stats, sanctions, reports, privileges) keep their settings as sections of config.json,
/// each with its own "enabled". A module that is off registers nothing, so the site sees the server exactly as
/// one without that part: no actions in capabilities, no groups, no events.
public static class ModuleSections
{
    /// The module's settings, or null when its section says "enabled": false.
    ///
    /// A missing section is written once with the defaults, so the owner finds every key in the file. A broken
    /// config.json is never rewritten: the module runs on defaults. Without "language" of its own a module speaks
    /// the language of the connection.
    public static T? Load<T>(string configDir, string section, ILog log)
        where T : class, new()
    {
        var config = ConfigStore.Load(configDir, out var error);
        if (error is null && !config.Sections.ContainsKey(section))
        {
            config.Sections[section] = Initial<T>();
            ConfigStore.Save(configDir, config);
        }

        if (!config.Sections.TryGetValue(section, out var value) || value.ValueKind != JsonValueKind.Object) return Defaults<T>(config);
        if (value.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.False) return null;
        try
        {
            var settings = value.Deserialize<T>(Json.File) ?? new T();
            if (!value.TryGetProperty("language", out _)) SetLanguage(settings, config.Language);
            return settings;
        }
        catch (JsonException ex)
        {
            log.Error($"config.json, section \"{section}\": {ex.Message}. The module runs on defaults.");
            return Defaults<T>(config);
        }
    }

    private static JsonElement Initial<T>() where T : new()
    {
        var source = JsonSerializer.SerializeToNode(new T(), Json.File) as JsonObject ?? [];
        source.Remove("language");
        var result = new JsonObject { ["enabled"] = true };
        foreach (var (key, node) in source)
            if (key != "enabled") result[key] = node?.DeepClone();
        return JsonSerializer.SerializeToElement(result);
    }

    private static T Defaults<T>(ConnectConfig config) where T : new()
    {
        var settings = new T();
        SetLanguage(settings, config.Language);
        return settings;
    }

    private static void SetLanguage<T>(T settings, string language)
    {
        if (typeof(T).GetProperty("Language") is { CanWrite: true } property && property.PropertyType == typeof(string))
            property.SetValue(settings, language);
    }
}
