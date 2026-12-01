namespace FluteExtensions.Tests;

/// The game server as the sanctions extension sees it.
internal sealed class FakeServer : FluteSanctions.ISanctionsHost
{
    public List<string> Executed { get; } = [];
    public HashSet<string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<(ulong SteamId, string Reason)> Kicks { get; } = [];
    public List<(ulong SteamId, bool Muted)> Mutes { get; } = [];

    public void ExecuteServerCommand(string command) => Executed.Add(command);
    public bool IsPluginPresent(string name) => Installed.Contains(name);
    public void Kick(ulong steamId, string reason) => Kicks.Add((steamId, reason));
    public void SetVoiceMuted(ulong steamId, bool muted) => Mutes.Add((steamId, muted));
    public void Log(string message) { }
}
