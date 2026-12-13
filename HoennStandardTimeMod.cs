using ADMG101.ModApi;
using ADMG101.ModApi.Servers;
using EmeraldExpansion.Sdk;

namespace EmeraldExpansion.Mods.HoennStandardTime;

/// <summary>
/// Makes every player's game on a game server show the server's time of day, so the sky, wild encounters, evolutions and the
/// in-game clocks agree for everyone. A single-player host has no server clock, so the game keeps its own time.
/// </summary>
public sealed class HoennStandardTimeMod : IMod
{
    public void Load(Mod mod)
    {
        var game = ExpansionSdk.Attach(mod);
        var hub = new ServerClockHub(game);
        hub.Install();
        game.Mod.Provide<IServerClockUser>(hub);
    }
}
