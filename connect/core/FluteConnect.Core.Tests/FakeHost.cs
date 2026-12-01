using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Tests;

/// Records everything the core asks the "engine" to do. Runs "game thread" work inline.
internal sealed class FakeHost : IGameHost, IMenuRenderer, ILog
{
    public List<OnlinePlayer> Players { get; } = [];
    public List<string> Executed { get; } = [];
    public List<(ulong SteamId, string Text)> Chats { get; } = [];
    public List<(ulong SteamId, string Reason)> Kicks { get; } = [];
    public List<MenuView> Shown { get; } = [];
    public bool SupportsNotify { get; set; }

    public PlatformInfo Platform { get; } = new() { Software = "Fake 1.0" };
    public ILog Log => this;
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "flute-tests-" + Guid.NewGuid().ToString("N"));
    public string MapName => "de_test";
    public int MaxPlayers => 10;
    public string HostName => "Test server";
    public (int Ct, int T) TeamScores { get; set; } = (8, 5);
    public int RoundsPlayed { get; set; } = 13;
    public bool Warmup => false;
    public IMenuRenderer MenuRenderer => this;
    public MenuFeatures Features => new("fake", Rich: Rich, Descriptions: true, Toggles: true, Notifications: SupportsNotify);
    public bool Rich { get; set; }

    public Task<T> RunOnGameThread<T>(Func<T> action) => Task.FromResult(action());
    public IReadOnlyList<OnlinePlayer> GetPlayers() => Players;
    public void ExecuteServerCommand(string command) => Executed.Add(command);
    public void Kick(ulong steamId, string reason) => Kicks.Add((steamId, reason));
    public void PrintChat(ulong steamId, string message) => Chats.Add((steamId, message));
    public void PrintChatAll(string message) => Chats.Add((0, message));
    public void PrintCenter(ulong steamId, string message, int seconds, bool html) => Chats.Add((steamId, "center:" + message));
    public void PrintConsole(ulong steamId, string message) { }

    public void Show(ulong steamId, MenuView view, Action<string> onSelect, Action onBack) => Shown.Add(view);
    public void Close(ulong steamId) { }
    public bool Notify(ulong steamId, string title, string text, string type, float seconds) => SupportsNotify;

    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? ex = null) { }
    public void Debug(string message) { }
}
