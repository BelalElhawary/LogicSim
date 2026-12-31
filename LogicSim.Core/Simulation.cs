using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LogicSim.Core;

/// <summary>
/// The register VM. Every register is 64 bits wide, so one run can simulate 64 independent copies
/// ("lanes") of a circuit at no extra cost; the bool accessors use the same value on all of them.
/// </summary>
public sealed class Simulation
{
    private const int TieBreakPasses = 8;

    private readonly VmProgram _program;
    private readonly ulong[] _registers;

    // Work lists for feedback blocks, sized for the largest one.
    private int[] _current;
    private int[] _next;
    private readonly bool[] _queued;
    private readonly ulong[] _results;
    private readonly List<int> _waiting = []; // patient gates to look at once the others are at rest

    public Simulation(VmProgram program)
    {
        _program = program;
        _registers = new ulong[program.RegisterCount];
        var largest = program.Blocks.Where(b => b.IsFeedback).Select(b => b.Length).DefaultIfEmpty().Max();
        _current = new int[largest];
        _next = new int[largest];
        _queued = new bool[largest];
        _results = new ulong[largest];
        Reset();
    }

    /// <summary>False if some feedback loop was still oscillating at the end of the last step.</summary>
    public bool IsStable { get; private set; } = true;

    public void Reset()
    {
        Array.Clear(_registers);
        _registers[Netlist.One] = ulong.MaxValue;
        foreach (var register in _program.High) _registers[register] = ulong.MaxValue;
        IsStable = true;
    }

    public void SetInput(int index, bool value) => SetInputLanes(index, value ? ulong.MaxValue : 0);
    public void SetInput(string name, bool value) => SetInput(IndexOf(_program.Inputs, name), value);

    public void SetInputLanes(int index, ulong lanes)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_program.Inputs.Count);
        _registers[2 + index] = lanes;
    }

    public bool GetOutput(int index) => (GetOutputLanes(index) & 1) != 0;
    public bool GetOutput(string name) => GetOutput(IndexOf(_program.Outputs, name));
    public ulong GetOutputLanes(int index) => _registers[_program.OutputRegisters[index]];

    /// <summary>Value on a wire of the top-level chip. Needs <see cref="CompileOptions.Probes"/>.</summary>
    public bool Read(Source source) => (_registers[_program.Probes[source]] & 1) != 0;

    internal bool ReadRegister(int register) => (_registers[register] & 1) != 0;

    public void CopyRegisters(Span<ulong> destination) => _registers.CopyTo(destination);

    /// <summary>Propagates the current inputs through the whole circuit.</summary>
    public void Step()
    {
        var stable = true;
        foreach (var block in _program.Blocks)
        {
            if (block.IsFeedback) stable &= Settle(block);
            else Run(_program.Code.AsSpan(block.Start, block.Length));
        }
        IsStable = stable;
    }

    private void Run(ReadOnlySpan<Instruction> code)
    {
        // Register indices are produced by the compiler, so the bounds checks are skipped here.
        ref var r = ref MemoryMarshal.GetArrayDataReference(_registers);
        foreach (ref readonly var i in code)
            Unsafe.Add(ref r, i.Dst) = i.Evaluate(Unsafe.Add(ref r, i.A), Unsafe.Add(ref r, i.B));
    }

    /// <summary>
    /// Simulates a loop with one time unit of delay per gate, re-evaluating only gates whose inputs
    /// changed. A perfectly symmetric latch would flip forever that way (real hardware is saved by
    /// noise), so after too long the gates are updated one at a time, which breaks the tie.
    /// Patient gates are the exception to the time unit: they wait for all the others to come to rest.
    /// </summary>
    private bool Settle(Block block)
    {
        var code = _program.Code.AsSpan(block.Start, block.Length);
        var r = _registers;
        var patient = block.Patient;
        var count = 0;
        _waiting.Clear();
        for (var i = 0; i < code.Length; i++)
            if (patient is null || !patient[i]) _current[count++] = i;
            else
            {
                _waiting.Add(i);
                _queued[i] = true;
            }

        // A loop that never settles must not be chased for long: in a big one, as long as it has
        // gates would be billions of steps every tick. One that does settle needs far less than this.
        var budget = 16L * code.Length + 100_000;

        for (var delta = 0; delta < 2 * code.Length + 16 && budget > 0; delta++)
        {
            budget -= count;
            for (var i = 0; i < count; i++)
            {
                ref readonly var instruction = ref code[_current[i]];
                _results[i] = instruction.Evaluate(r[instruction.A], r[instruction.B]);
            }

            var pending = 0;
            for (var i = 0; i < count; i++)
            {
                var gate = _current[i];
                var destination = code[gate].Dst;
                if (r[destination] == _results[i]) continue;
                r[destination] = _results[i];

                for (var f = block.FanoutStart![gate]; f < block.FanoutStart[gate + 1]; f++)
                {
                    var reader = block.Fanout![f];
                    if (_queued[reader]) continue;
                    _queued[reader] = true;
                    if (patient is not null && patient[reader]) _waiting.Add(reader); // stays queued until it has its turn
                    else _next[pending++] = reader;
                }
            }

            if (pending == 0)
            {
                if (_waiting.Count == 0) return true;
                foreach (var gate in _waiting) _next[pending++] = gate;
                _waiting.Clear();
            }
            for (var i = 0; i < pending; i++) _queued[_next[i]] = false;
            (_current, _next) = (_next, _current);
            count = pending;
        }

        foreach (var gate in _waiting) _queued[gate] = false;
        for (var pass = 0; pass < TieBreakPasses; pass++)
        {
            var changed = false;
            foreach (ref readonly var instruction in code)
            {
                var value = instruction.Evaluate(r[instruction.A], r[instruction.B]);
                changed |= r[instruction.Dst] != value;
                r[instruction.Dst] = value;
            }
            if (!changed) return true;
        }
        return false;
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (names[i] == name) return i;
        throw new ArgumentException($"No pin named '{name}'.");
    }
}
