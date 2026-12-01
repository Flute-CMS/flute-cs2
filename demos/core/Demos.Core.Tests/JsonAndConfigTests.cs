using System.Text.Json.Nodes;

namespace Demos.Core.Tests;

public sealed class JsonAndConfigTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeHost _host = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Dump_is_nlohmann_dump4_sorted_keys_4_spaces_raw_utf8()
    {
        var json = MetaJson.Dump(new JsonObject
        {
            ["name"] = "Flames 👾 Привет \"q\"",
            ["assister"] = null,
            ["rounds"] = new JsonArray(),
            ["distance"] = 12.5,
            ["demo_uuid"] = 1729012345000001UL,
        });

        Assert.Equal(
            "{\n    \"assister\": null,\n    \"demo_uuid\": 1729012345000001,\n    \"distance\": 12.5,\n    \"name\": \"Flames 👾 Привет \\\"q\\\"\",\n    \"rounds\": []\n}",
            json.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Control_characters_are_escaped_like_nlohmann()
        => Assert.Equal("{\n    \"m\": \"a\\tb\\u0001\\\\\"\n}", MetaJson.Dump(new JsonObject { ["m"] = "a\tb\u0001\\" }).ReplaceLineEndings("\n"));

    [Fact]
    public void Float_distance_widens_like_the_cpp_build()
    {
        // GetFloat() → double in nlohmann: 3.3f is written as 3.299999952316284.
        Assert.Contains("3.299999952316284", MetaJson.Dump(new JsonObject { ["d"] = (double)3.3f }));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("ok 👾", "ok 👾")]
    [InlineData("bad�byte", "badbyte")]
    [InlineData("lone\uD83Dhigh", "lonehigh")]
    [InlineData("lone\uDC7Elow", "lonelow")]
    [InlineData("nul\0x", "nulx")]
    [InlineData(null, "")]
    public void Sanitize_strips_what_cannot_be_valid_utf8(string? input, string expected)
        => Assert.Equal(expected, MetaJson.Sanitize(input));

    [Fact]
    public void Missing_config_creates_the_template_with_uploads_disabled()
    {
        var path = Path.Combine(_dir.Path, "sub", "Demos.json");
        var c = DemoConfig.Load(path, _host);

        Assert.True(File.Exists(path));
        Assert.False(c.UploadsEnabled);
        Assert.True(c.VoiceCapture);
        Assert.True(c.VoicePrivacyNotice);
        Assert.Contains(_host.Logs, l => l.Contains("'site' empty"));
    }

    [Fact]
    public void Config_reads_the_ini_keys_and_flag_spellings()
    {
        var path = Path.Combine(_dir.Path, "Demos.json");
        File.WriteAllText(path, """
            {
              // comment
              "site": "https://demos.example/upload.php",
              "token": "k",
              "voice_capture": "0",
              "voice_privacy_notice": 0,
            }
            """);
        var c = DemoConfig.Load(path, _host);

        Assert.Equal("https://demos.example/upload.php", c.Site);
        Assert.Equal("k", c.Token);
        Assert.False(c.VoiceCapture);
        Assert.False(c.VoicePrivacyNotice);
    }

    [Fact]
    public void A_non_http_site_disables_uploads_and_a_default_token_warns()
    {
        var path = Path.Combine(_dir.Path, "Demos.json");
        File.WriteAllText(path, """{"site":"ftp://x","token":"k"}""");
        Assert.False(DemoConfig.Load(path, _host).UploadsEnabled);

        File.WriteAllText(path, """{"site":"http://x","token":"some_secret_key"}""");
        Assert.True(DemoConfig.Load(path, _host).UploadsEnabled);
        Assert.Contains(_host.Logs, l => l.Contains("'token' empty or default"));
    }

    [Fact]
    public void A_broken_config_is_reported_and_left_untouched()
    {
        var path = Path.Combine(_dir.Path, "Demos.json");
        File.WriteAllText(path, "{\"site\": ");
        var c = DemoConfig.Load(path, _host);

        Assert.False(c.UploadsEnabled);
        Assert.Equal("{\"site\": ", File.ReadAllText(path));
        Assert.Contains(_host.Logs, l => l.StartsWith("E [Demos] failed to load"));
    }
}
