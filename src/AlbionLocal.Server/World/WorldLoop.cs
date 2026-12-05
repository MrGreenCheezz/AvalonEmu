using System.Diagnostics;
using System.Globalization;
using AlbionLocal.Photon;

namespace AlbionLocal.Server;

/// <summary>
/// Runs <see cref="World.Update"/> every <see cref="ServerConfig.TickTime"/> (50 ms) under <see cref="World.Sync"/>,
/// the lock the handlers run under (ARCHITECTURE.md §4.4). That lock also guards the ENet acks, so a tick that
/// holds it longer than 20 ms is logged as a warning. Started by <see cref="ServerHost.Start"/>, stopped first
/// in its Dispose. Its <see cref="WorldWatchdog"/> reports a world that stops ticking (public issue #28).
/// </summary>
public sealed class WorldLoop(World world) : IDisposable
{
    private static readonly TimeSpan SlowTick = TimeSpan.FromMilliseconds(20);

    private readonly CancellationTokenSource _cts = new();
    private Task? _run;
    private WorldWatchdog? _watchdog;
    private long _lastTick = Stopwatch.GetTimestamp();

    /// <summary>What <see cref="WorldActivity"/> names while a tick holds the world lock.</summary>
    public const string TickActivity = "the world tick";

    /// <summary>Starts the ticks. The timer is made here, so a bad <see cref="ServerConfig.TickTime"/> throws in the caller.</summary>
    public void Start()
    {
        if (_run is not null) return;
        var timer = new PeriodicTimer(world.Config.TickTime);
        Volatile.Write(ref _lastTick, Stopwatch.GetTimestamp());
        _run = Task.Run(() => Run(timer));
        _watchdog = new WorldWatchdog(world, () => Volatile.Read(ref _lastTick));
        _watchdog.Start();
    }

    private async Task Run(PeriodicTimer timer)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
            {
                TimeSpan took;
                TimeSpan paused;
                long allocated;
                int gen0, gen1, gen2;
                string? slowest = null;
                lock (world.Sync)
                {
                    var start = Stopwatch.GetTimestamp();
                    var (pausedBefore, allocatedBefore) = (GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes());
                    (gen0, gen1, gen2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
                    var before = WorldActivity.Enter(TickActivity);
                    try { world.Update(); }
                    catch (Exception e) { Log.Error("world", $"tick failed: {e}"); }
                    finally { WorldActivity.Restore(before); }
                    paused = GC.GetTotalPauseDuration() - pausedBefore;
                    allocated = GC.GetTotalAllocatedBytes() - allocatedBefore;
                    (gen0, gen1, gen2) = (GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2);
                    took = Stopwatch.GetElapsedTime(start);
                    if (took > SlowTick) slowest = world.Profile.Slowest();
                    Volatile.Write(ref _lastTick, Stopwatch.GetTimestamp());
                }
                if (took > SlowTick)
                    Log.Warn("world", string.Create(CultureInfo.InvariantCulture,
                        $"tick took {took.TotalMilliseconds:0} ms (over {SlowTick.TotalMilliseconds:0} ms; the lock also holds back ENet acks): {slowest}; "
                        + $"GC during tick {allocated / 1048576.0:0.00} MB allocated, collections {gen0}/{gen1}/{gen2}, pauses {paused.TotalMilliseconds:0} ms"));
            }
        }
        catch (OperationCanceledException) { }
        // Nothing ticks after this (no keepalives, no posted actions), so it must not go unnoticed.
        catch (Exception e) { Log.Error("world", $"world loop stopped: {e}"); }
        finally { timer.Dispose(); }
    }

    /// <summary>Stops the loop and waits for a running tick to finish. Safe to call twice.</summary>
    public void Dispose()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        _watchdog?.Dispose();
        try { _run?.Wait(1000); }
        catch (AggregateException) { }
    }
}
