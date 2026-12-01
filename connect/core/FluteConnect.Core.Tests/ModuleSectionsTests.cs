using System.Text.Json;
using FluteConnect.Core.Config;

namespace FluteConnect.Core.Tests;

public class ModuleSectionsTests
{
    public sealed class Sample
    {
        public string Language { get; set; } = "en";
        public int Limit { get; set; } = 3;
    }

    private static string Dir() => Path.Combine(Path.GetTempPath(), "flute-sections-" + Guid.NewGuid().ToString("N"));

    private static JsonElement Section(string dir, string name)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, ConfigStore.FileName))).RootElement.GetProperty(name).Clone();

    [Fact]
    public void A_missing_section_is_written_with_the_defaults_and_speaks_the_language_of_the_connection()
    {
        var dir = Dir();
        ConfigStore.Save(dir, new ConnectConfig { Url = "https://site.test", Token = "flute_srv_x", Language = "ru" });

        var settings = ModuleSections.Load<Sample>(dir, "reports", new FakeHost());

        Assert.Equal(("ru", 3), (settings!.Language, settings.Limit));
        Assert.Equal("""{"enabled":true,"limit":3}""", JsonSerializer.Serialize(Section(dir, "reports")));
        Assert.Equal("flute_srv_x", ConfigStore.Load(dir, out _).Token);
    }

    [Fact]
    public void A_module_switched_off_stays_off()
    {
        var dir = Dir();
        ConfigStore.Save(dir, new ConnectConfig());
        Assert.NotNull(ModuleSections.Load<Sample>(dir, "stats", new FakeHost()));
        Assert.True(Section(dir, "stats").GetProperty("enabled").GetBoolean());

        var config = ConfigStore.Load(dir, out _);
        config.Sections["stats"] = JsonDocument.Parse("""{"enabled":false}""").RootElement.Clone();
        ConfigStore.Save(dir, config);
        Assert.Null(ModuleSections.Load<Sample>(dir, "stats", new FakeHost()));
    }

    [Fact]
    public void Setup_saving_the_config_keeps_every_section()
    {
        var dir = Dir();
        ConfigStore.Save(dir, new ConnectConfig());
        ModuleSections.Load<Sample>(dir, "reports", new FakeHost());

        var config = ConfigStore.Load(dir, out _);
        config.Url = "https://other.test";
        ConfigStore.Save(dir, config);

        Assert.Equal(3, Section(dir, "reports").GetProperty("limit").GetInt32());
    }

    [Fact]
    public void A_broken_config_is_left_alone_and_the_module_runs_on_defaults()
    {
        var dir = Dir();
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ConfigStore.FileName), "{ broken");

        Assert.Equal(3, ModuleSections.Load<Sample>(dir, "reports", new FakeHost())!.Limit);
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(dir, ConfigStore.FileName)));
    }
}
