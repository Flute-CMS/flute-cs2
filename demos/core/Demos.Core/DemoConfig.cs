using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Demos.Core;

/// The keys of the Metamod demos.ini, as JSON. Read once at plugin load.
public sealed class DemoConfig
{
    public const string PlaceholderToken = "some_secret_key";

    /// Upload endpoint; empty (or not http/https) = uploads disabled, demos stay on disk.
    public string Site { get; private set; } = "";
    /// The server token from the Flute admin panel. Never sent: every request is signed with it.
    public string Token { get; private set; } = "";
    public bool VoiceCapture { get; private set; } = true;
    public bool VoicePrivacyNotice { get; private set; } = true;

    public bool UploadsEnabled => Site.Length > 0;

    internal static DemoConfig From(string site, string token, bool voiceCapture = true, bool privacyNotice = true)
        => new() { Site = site, Token = token, VoiceCapture = voiceCapture, VoicePrivacyNotice = privacyNotice };

    private const string Template = """
        {
            // Upload endpoint (docs/demos/reference.md). Empty = record locally, never upload.
            "site": "",
            // The server token from the Flute admin panel. Never sent: every request is signed with it.
            "token": "some_secret_key",
            // Make SourceTV hear players so voice is embedded in the demo (docs/demos/README.md).
            "voice_capture": true,
            // Metadata flag: dashboards should tell players that voice is recorded.
            "voice_privacy_notice": true
        }

        """;

    /// Loads the config, creating the commented template when the file is missing. A broken file is
    /// reported and NOT overwritten (a typo must not destroy the token): uploads stay disabled.
    public static DemoConfig Load(string path, IDemoHost log)
    {
        var config = new DemoConfig();
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Template);
                log.Warn($"[Demos] created {path} — set 'site' and 'token' to enable uploads");
            }

            var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject ?? throw new JsonException("the root must be an object");

            config.Site = ReadString(root, "site");
            config.Token = ReadString(root, "token");
            config.VoiceCapture = ReadFlag(root, "voice_capture", true);
            config.VoicePrivacyNotice = ReadFlag(root, "voice_privacy_notice", true);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            log.Error($"[Demos] failed to load {path} — uploads will be disabled: {ex.Message}");
            return new DemoConfig();
        }

        config.Validate(log);
        return config;
    }

    /// Same rules and messages as the Metamod LoadConfig.
    internal void Validate(IDemoHost log)
    {
        if (Site.Length == 0)
        {
            log.Info("[Demos] config: 'site' empty — uploads disabled, demos will be kept locally");
        }
        else if (!Site.StartsWith("http://", StringComparison.Ordinal) && !Site.StartsWith("https://", StringComparison.Ordinal))
        {
            log.Error($"[Demos] config: 'site' must start with http:// or https:// (got {Site})");
            Site = "";
        }
        else if (Token.Length == 0 || Token == PlaceholderToken)
        {
            log.Error("[Demos] config: 'token' empty or default — server will likely reject uploads");
        }

        log.Info($"[Demos] voice capture: {(VoiceCapture ? "enabled" : "disabled")}{(VoiceCapture && VoicePrivacyNotice ? ", privacy notice required" : "")}");
    }

    private static string ReadString(JsonObject root, string key)
        => root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    /// true/false, 1/0 or "1"/"0" — the ini used "1"/"0", so both spellings keep working.
    private static bool ReadFlag(JsonObject root, string key, bool fallback)
    {
        if (root[key] is not JsonValue v) return fallback;
        if (v.TryGetValue<bool>(out var b)) return b;
        if (v.TryGetValue<int>(out var i)) return i != 0;
        if (v.TryGetValue<string>(out var s))
        {
            if (bool.TryParse(s, out b)) return b;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return i != 0;
        }
        return fallback;
    }
}
