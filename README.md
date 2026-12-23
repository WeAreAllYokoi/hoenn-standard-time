# Hoenn Standard Time

One time of day for every player on a game server.

On an ADMG-101 game server, every player's game takes its time of day from the server's clock. The sky, wild Pokémon,
evolutions and every clock in the game show the same hour for everyone. Berries and daily events still count real time.

Without a game server, or on a server with no clock, the mod does nothing and the game keeps its own time. Kanto (the
FireRed maps in the Emerald build) uses the same clock functions as Hoenn, so the mod works the same in both.

## What it shows

This is a working example for romhackers, and a small one: two C# files. It shows how to:

- **Use a service the game server offers.** `HoennStandardTimeMod.cs`, the place to start, hands the server a
  `ServerClockHub`, and the server gives it the clock. Without a server that never happens, and the game runs as usual.
- **Change what the game reads, only while it reads it.** `ServerClockHub.cs` wraps the
  [game functions](https://github.com/WeAreAllYokoi/eesdk/blob/main/wiki/Game-functions.md) that ask for the time of day, puts the
  server's time of day in before each one and the server's real time back after. That's how the sky can follow the
  server's day while berries count real time.
- **Skip a screen without breaking the story.** The same file closes the bedroom clock screen the way the game does, so
  the script that opened it carries on.

It runs on our numbered builds of Emerald Expansion, build 47 now, and not on a hack you build yourself, which
[needs its own SDK](https://github.com/WeAreAllYokoi/pokeemerald-expansion#an-sdk-for-your-own-hack).
ADMG-101 and the packages this mod builds against aren't public yet, so for now you can read the code but not build or
run it.

The mod always needs a game server. For the game's own clock in a game played alone, see the SDK's
[clock guide](https://github.com/WeAreAllYokoi/eesdk/blob/main/wiki/Clock.md).

## Settings

The mod has no settings of its own. It follows the server's:

| Setting | Where the server sets it |
| --- | --- |
| `Day length` | each server's own settings file |
| `Locked time` | each server's own settings file |
| `Morning`, `Day`, `Evening`, `Night` | each server's own settings file |
| `Time zone` | `global.ini` |

## On a server

- The bedroom's set-the-clock screen does not open on a new game: the time comes from the server. The line of story
  before it still shows, and the game carries on afterwards.
- The game's real time is the server's, in the cluster's time zone: berries and daily events move to the next day at
  the same moment for everyone, whatever clock time a save carries. The Space Center's launch count starts at the
  character's first day.
- Players' launchers download the server's mods, so they need a launcher whose ModApi is 0.1.13 or later, like the
  server.

## Installing

Put `hoenn-standard-time-1.0.0.zip` in the game server's mods folder, the same as any other mod.

This needs an ADMG-101 game server with the server clock (ModApi 0.1.13 or later).

## Building

```powershell
dotnet build -c Release
```

The build writes `bin\Release\net10.0\package\hoenn-standard-time-1.0.0.zip`, which holds exactly `mod.json` and
`hoenn-standard-time.dll`.

You need the .NET 10 SDK and access to the package feed that has `EmeraldExpansion.Sdk` and `ADMG101.ModApi`. The
project compiles against `EmeraldExpansion.Sdk` 0.2.12 and `ADMG101.ModApi` 0.1.13, both for compiling only: the game
server supplies them at run time.

## How it's made

| File | What it does |
| --- | --- |
| `mod.json` | The mod's manifest: id, version, game, author and its dependency on the Emerald Expansion SDK. |
| `hoenn-standard-time.csproj` | Builds the assembly and, in Release, zips `mod.json` and the dll into the package the server installs. |
| `HoennStandardTimeMod.cs` | Entry point. Attaches to the SDK, installs the hub and provides it as the server clock user. |
| `ServerClockHub.cs` | Wraps the game's clock functions: writes the server's real date and the cycle's time of day into `gLocalTime` (real time when no reader is asking), and closes the bedroom clock screen on a server. |
| `LICENSE` | MIT licence. |
| `README.md` | This file. |
