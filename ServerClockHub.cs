using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using ADMG101.ModApi.Guest;
using ADMG101.ModApi.Servers;
using EmeraldExpansion.Sdk;

namespace EmeraldExpansion.Mods.HoennStandardTime;

/// <summary>
/// Writes the game's local time from the server's clock, so that on a game server every game shares the server's real date
/// and its time of day. The cartridge clock is not used: a server's games start with a fresh cartridge clock that the
/// game's boot check resets to 1 January 2000.
/// </summary>
internal sealed class ServerClockHub : IServerClockUser
{
    // The game's own local time and the callback the bedroom clock screen returns to
    private const string LocalTimeSymbol = "gLocalTime";
    private const string ReturnToFieldSymbol = "CB2_ReturnToFieldContinueScriptPlayMapMusic";

    // The function that recomputes gLocalTime, and the two the bedroom clock screen calls when it closes
    private const string CalcLocalTimeFunction = "RtcCalcLocalTime";
    private const string InitTimeBasedEventsFunction = "InitTimeBasedEvents";
    private const string SetMainCallback2Function = "SetMainCallback2";

    // The mod's save block holding the character's first day on a server (4-byte little-endian day count)
    private const string FirstDayBlock = "first-day";

    // Base date for absolute day numbers
    private static readonly DateTime Epoch = new(2000, 1, 1);

    // Everything that decides what time of day it is from gLocalTime. The roulette's Task_InitBallRoll reads it directly for
    // its Taillow/Shroomish morning check without calling RtcCalcLocalTime, which is why it is here too.
    private static readonly string[] TimeReaders =
    [
        "UpdateTimeOfDay",
        "AnimTask_GetTimeOfDay",
        "ScrCmd_gettime",
        "InitClockWithRtc",
        "CB2_StartWallClock",
        "Task_MapNamePopUpWindow",
        "Task_InitBallRoll",
    ];

    // A game server runs many games in one process, each on its own thread, and the hook depth belongs to one game, not to
    // the process: keep it per machine and let the table drop a game's entry with the game.
    private static readonly ConditionalWeakTable<object, MachineTime> Machines = [];

    private readonly ExpansionGame _game;
    private readonly uint _localTime;
    private readonly uint _returnToField;
    private readonly int _daysOffset;
    private readonly int _hoursOffset;
    private readonly int _minutesOffset;
    private readonly int _secondsOffset;

    private IServerClock? _clock;
    private int _attachLogged;
    private int _restoreWarnLogged;

    internal ServerClockHub(ExpansionGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        _game = game;

        game.Functions.Require(
            CalcLocalTimeFunction,
            "StartWallClock",
            InitTimeBasedEventsFunction,
            SetMainCallback2Function);
        game.Functions.Require(TimeReaders);

        _localTime = game.Symbols.Address(LocalTimeSymbol);
        _returnToField = game.Symbols.Address(ReturnToFieldSymbol);

        var time = game.Layout.Struct("Time");
        var days = time["days"];
        if (days.Size != 4)
        {
            throw new InvalidOperationException($"Time.days is {days.Size} bytes, not the 4 of an s32.");
        }

        _daysOffset = days.Offset;
        _hoursOffset = time["hours"].Offset;
        _minutesOffset = time["minutes"].Offset;
        _secondsOffset = time["seconds"].Offset;
    }

    /// <summary>
    /// Reads the attached server clock with <see cref="Volatile.Read{T}(ref T)"/> so updates from <see cref="Attach"/>
    /// are visible to hooks running on each game's thread; returns <see langword="null"/> when no clock is attached, so
    /// hooks pass straight through.
    /// </summary>
    private IServerClock? Clock => Volatile.Read(ref _clock);

    /// <summary>The hook depth of the game running on the calling thread.</summary>
    private static MachineTime State => Machines.GetValue(Guest.Machine.Current, static _ => new MachineTime());

    /// <inheritdoc/>
    public void Attach(IServerClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Volatile.Write(ref _clock, clock);
        if (Interlocked.Exchange(ref _attachLogged, 1) == 0)
        {
            _game.Mod.Log.Info("Attached to the server's clock.");
        }
    }

    /// <summary>
    /// Installs every hook. With no clock attached, each one calls straight through to the game.
    /// </summary>
    internal void Install()
    {
        InstallSaveEvents();
        InstallCalcLocalTimeHook();
        InstallTimeReaderHooks();
        InstallStartWallClockHook();
    }

    private void InstallSaveEvents()
    {
        _game.Events.SaveLoaded += _ =>
        {
            var state = State;
            state.HasSave = true;
            state.FirstDay = null;
        };
        _game.Events.ContinueGame += _ =>
        {
            var state = State;
            state.HasSave = true;
            state.FirstDay = null;
        };
        _game.Events.NewGame += _ =>
        {
            _game.SaveData.Remove(FirstDayBlock);
            var state = State;
            state.HasSave = true;
            state.FirstDay = null;
        };
    }

    private void InstallCalcLocalTimeHook()
    {
        // Let the game recompute gLocalTime, then put the server's time over it: the day of the clock's real date and,
        // while a time-of-day reader is asking, the cycle's time of day; otherwise the real time of day.
        _game.Functions.Wrap(CalcLocalTimeFunction, (context, next) =>
        {
            var clock = Clock;
            if (clock is null)
            {
                next();
                return;
            }

            next();
            WriteLocalTime(context, clock, State.Depth > 0);
        });
    }

    private void InstallTimeReaderHooks()
    {
        foreach (string reader in TimeReaders)
        {
            _game.Functions.Wrap(reader, (context, next) =>
            {
                var clock = Clock;
                if (clock is null)
                {
                    next();
                    return;
                }

                var state = State;
                try
                {
                    state.Depth++;
                    if (state.Depth == 1)
                    {
                        // Some readers read gLocalTime without calling RtcCalcLocalTime, so put the cycle's time there now
                        WriteLocalTime(context, clock, cycle: true);
                    }

                    next();
                }
                finally
                {
                    state.Depth--;
                    if (state.Depth == 0 && !Guest.Machine.IsUnwinding)
                    {
                        // Put the real time back in gLocalTime for berries, daily events, tides and match calls.
                        // Skip while unwinding (the runtime refuses game calls then) and swallow InvalidOperationException
                        // so a failed restore never hides the wrapped function's own exception.
                        try
                        {
                            _game.Functions.Call(context, CalcLocalTimeFunction);
                        }
                        catch (InvalidOperationException ex)
                        {
                            if (Interlocked.Exchange(ref _restoreWarnLogged, 1) == 0)
                            {
                                _game.Mod.Log.Warn($"Could not restore real time after time-of-day reader: {ex.Message}");
                            }
                        }
                    }
                }
            });
        }
    }

    private void InstallStartWallClockHook()
    {
        // The bedroom's set-the-clock screen asks the player what time it is. On a server the time comes from the clock, so
        // return to the map the way the screen does when it closes (InitTimeBasedEvents, then the return callback) and let the
        // script that opened it carry on.
        _game.Functions.Wrap("StartWallClock", (context, next) =>
        {
            if (Clock is null)
            {
                next();
                return;
            }

            _game.Functions.Call(context, InitTimeBasedEventsFunction);
            _game.Functions.Call(context, SetMainCallback2Function, _returnToField | 1u);
        });
    }

    /// <summary>
    /// Writes all of gLocalTime from the clock: the day the game counts for the clock's real date, and either the server's
    /// cycle time (while a time-of-day reader runs) or the clock's real time of day.
    /// </summary>
    private void WriteLocalTime(GuestContext context, IServerClock clock, bool cycle)
    {
        var now = clock.Now;
        var state = State;

        uint days;
        if (state.HasSave)
        {
            int absoluteDay = (now.Date - Epoch).Days;
            int firstDay = GetOrInitFirstDay(state, absoluteDay);

            // Days count from 0 on the character's first day on a server, as the game's own clock does after the bedroom clock
            // is set, so the Space Center's week count starts there; berries and daily events use only differences between days.
            days = (uint)Math.Max(0, absoluteDay - firstDay);
        }
        else
        {
            // Nothing reads the day count before a save is loaded or a game started, so the mod doesn't create the
            // first-day block until then.
            days = 0;
        }

        context.Write32(_localTime + (uint)_daysOffset, days);

        int hours;
        int minutes;
        int seconds;
        if (cycle)
        {
            var time = clock.TimeOfDay;
            hours = time.Hours;
            minutes = time.Minutes;
            seconds = time.Seconds;
        }
        else
        {
            var time = now.TimeOfDay;
            hours = time.Hours;
            minutes = time.Minutes;
            seconds = time.Seconds;
        }

        context.Write8(_localTime + (uint)_hoursOffset, (byte)hours);
        context.Write8(_localTime + (uint)_minutesOffset, (byte)minutes);
        context.Write8(_localTime + (uint)_secondsOffset, (byte)seconds);
    }

    private int GetOrInitFirstDay(MachineTime state, int todayAbsoluteDay)
    {
        if (state.FirstDay is { } cached)
        {
            return cached;
        }

        byte[]? saved = _game.SaveData.Get(FirstDayBlock);
        int firstDay;
        if (saved is { Length: 4 })
        {
            firstDay = BinaryPrimitives.ReadInt32LittleEndian(saved);
        }
        else
        {
            firstDay = todayAbsoluteDay;
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, firstDay);
            _game.SaveData.Set(FirstDayBlock, bytes);
        }

        state.FirstDay = firstDay;
        return firstDay;
    }

    // Per-machine hook depth and cached first-day anchor: a game server runs many games in one process, and the server's
    // time must stay in gLocalTime until the outermost time-of-day reader is done.
    private sealed class MachineTime
    {
        public int Depth;
        public bool HasSave;
        public int? FirstDay;
    }
}
