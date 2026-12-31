using System.Diagnostics;

namespace LogicSim.Core;

/// <summary>One compiled circuit being run. Inputs can be changed while it runs.</summary>
public sealed class Session
{
    private readonly Simulation _simulation;
    private readonly ulong[] _snapshot;
    private readonly bool[] _values;
    private readonly bool[] _clocks;
    private readonly Lock _lock = new();
    private readonly List<(Device Device, int[] Registers)> _devices = [];
    private long _ticks;
    private bool _stable = true;

    public Session(VmProgram program)
    {
        Program = program;
        _simulation = new Simulation(program);
        _snapshot = new ulong[program.RegisterCount];
        _values = new bool[program.Inputs.Count];
        _clocks = new bool[program.Inputs.Count];
    }

    public VmProgram Program { get; }
    public bool IsStable => Volatile.Read(ref _stable);

    public void SetInput(int index, bool value) => _values[index] = value;
    public void SetClock(int index, bool isClock) => _clocks[index] = isClock;

    /// <summary>Feeds a device after every tick. Do this before handing the session to a runner.</summary>
    public void Attach(Device device)
    {
        // Register 0 is always low, which is what an unconnected pin reads.
        var registers = device.Pins.Select(p => p is { } source ? Program.RegisterOf(source) : 0).ToArray();
        _devices.Add((device, registers));
    }

    /// <summary>
    /// Runs ticks on the calling thread, then publishes the result for <see cref="Read"/>. Stops early once
    /// <paramref name="milliseconds"/> have gone by, and returns how many ticks were run.
    /// </summary>
    public int Advance(int ticks, int clockHalfPeriod, long milliseconds = long.MaxValue)
    {
        var began = Environment.TickCount64;
        var done = 0;
        while (done < ticks && (done == 0 || Environment.TickCount64 - began < milliseconds))
        {
            done++;
            var clock = _ticks++ / Math.Max(1, clockHalfPeriod) % 2 != 0;
            for (var i = 0; i < _values.Length; i++)
                _simulation.SetInput(i, _clocks[i] ? clock : _values[i]);
            _simulation.Step();

            foreach (var (device, registers) in _devices)
            {
                var bits = 0L;
                for (var i = 0; i < registers.Length; i++)
                    if (_simulation.ReadRegister(registers[i])) bits |= 1L << i;
                device.Sample(bits);
            }
        }
        lock (_lock) _simulation.CopyRegisters(_snapshot);
        Volatile.Write(ref _stable, _simulation.IsStable);
        return done;
    }

    /// <summary>The value of several signals at once, lowest bit first; null reads as low.</summary>
    public ulong Read(ReadOnlySpan<Source?> sources)
    {
        var value = 0UL;
        lock (_lock)
            for (var i = 0; i < sources.Length; i++)
                if (sources[i] is { } source && (_snapshot[Program.RegisterOf(source)] & 1) != 0) value |= 1UL << i;
        return value;
    }

    /// <summary>
    /// Looks into one of <see cref="VmProgram.Memories"/>: what is at a run of addresses. Returns the address
    /// its pins ask for now, and whether it is being written there.
    /// </summary>
    public (int Address, bool Writing) Peek(int memory, int from, Span<ulong> into)
    {
        for (var i = 0; i < into.Length; i++) into[i] = _simulation.ReadCell(memory, from + i);

        var port = Program.Memories[memory];
        var address = 0;
        lock (_lock)
        {
            for (var i = 0; i < port.Memory.AddressBits; i++)
                if ((_snapshot[port.Inputs[i]] & 1) != 0) address |= 1 << i;
            return (address, port.Memory.Writable && (_snapshot[port.Inputs[^1]] & 1) != 0);
        }
    }

    public bool Read(Source source)
    {
        lock (_lock) return (_snapshot[Program.RegisterOf(source)] & 1) != 0;
    }
}

/// <summary>Drives the current session at a fixed tick rate on its own thread.</summary>
public sealed class Runner : IDisposable
{
    private readonly Thread _thread;
    private volatile Session? _session;
    private volatile bool _stopping;
    private volatile bool _paused;
    private int _pendingSteps;

    public Runner()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Simulation" };
        _thread.Start();
    }

    public int TicksPerSecond { get; init; } = 1000;
    public int ClockHalfPeriod { get; set; } = 500;
    public bool Paused { get => _paused; set => _paused = value; }
    public double MeasuredTicksPerSecond { get; private set; }

    public Session? Session { get => _session; set => _session = value; }

    /// <summary>While paused, runs a single tick.</summary>
    public void StepOnce() => Interlocked.Increment(ref _pendingSteps);

    private void Loop()
    {
        var watch = Stopwatch.StartNew();
        var last = 0.0;
        var owed = 0.0;
        var done = 0;
        var measuredSince = 0.0;

        while (!_stopping)
        {
            var now = watch.Elapsed.TotalSeconds;
            owed += (now - last) * TicksPerSecond;
            last = now;

            var session = _session;
            var manual = Interlocked.Exchange(ref _pendingSteps, 0);
            var due = _paused ? manual : (int)owed;
            // A circuit too slow to keep up runs as fast as it can instead of falling ever further behind.
            var limit = TicksPerSecond / 20;
            if (due > limit) { due = limit; owed = 0; }
            else owed -= (int)owed;

            if (session is not null)
            {
                // With 0 ticks this still publishes. A slow circuit is shown often, even if that is every tick.
                done += session.Advance(due, ClockHalfPeriod, milliseconds: 30);
            }

            if (now - measuredSince >= 0.5)
            {
                MeasuredTicksPerSecond = done / (now - measuredSince);
                done = 0;
                measuredSince = now;
            }
            Thread.Sleep(1);
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _thread.Join();
    }
}
