using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LogicSim.Core;

/// <summary>
/// <see cref="Memory"/> gives the whole number at an address, which only it does; every other register is a
/// single bit. <see cref="Bit"/> takes one bit out of it.
/// </summary>
public enum OpCode : byte { Nand, And, Or, Nor, Xor, Xnor, Not, Bit, Memory }

/// <summary><c>r[Dst] = r[A] op r[B]</c>. For memory, A says which one.</summary>
[StructLayout(LayoutKind.Auto)] // which keeps it at 16 bytes
public readonly record struct Instruction(OpCode Op, int Dst, int A, int B, byte Index = 0)
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ulong Evaluate(ulong a, ulong b) => Op switch
    {
        OpCode.Nand => ~(a & b),
        OpCode.And => a & b,
        OpCode.Or => a | b,
        OpCode.Nor => ~(a | b),
        OpCode.Xor => a ^ b,
        OpCode.Xnor => ~(a ^ b),
        OpCode.Bit => 0 - (a >> Index & 1),
        _ => ~a,
    };
}

/// <summary>A run of instructions: either straight-line code or a feedback loop.</summary>
internal sealed class Block
{
    public required int Start { get; init; }
    public required int Length { get; init; }
    public bool IsFeedback => FanoutStart is not null;

    /// <summary>A single memory instruction, outside of any loop.</summary>
    public bool IsMemory { get; init; }

    // Feedback only: the instructions (relative to Start) that read the result of instruction i
    // are Fanout[FanoutStart[i] .. FanoutStart[i + 1]].
    public int[]? FanoutStart { get; init; }
    public int[]? Fanout { get; init; }

    /// <summary>Which instructions are <see cref="Trait.Patient"/>; null if none are.</summary>
    public bool[]? Patient { get; init; }
}

/// <summary>
/// One piece of memory in a circuit: where it is, as the ids of the parts on the way to it and what they are
/// called, both ending with itself.
/// </summary>
public sealed record MemoryPort(Memory Memory, IReadOnlyList<int> Path, IReadOnlyList<string> Names)
{
    // The registers its pins are on: the address, then the data and write if it has them.
    internal int[] Inputs { get; init; } = [];
}

/// <summary>Compiled, immutable VM code. Register 0 is all zeros, register 1 all ones.</summary>
public sealed class VmProgram
{
    internal VmProgram(Instruction[] code, Block[] blocks, int registerCount,
        IReadOnlyList<string> inputs, IReadOnlyList<string> outputs,
        int[] outputRegisters, Dictionary<Source, int> probes, int[] high, MemoryPort[] memories)
    {
        Code = code;
        Blocks = blocks;
        RegisterCount = registerCount;
        Inputs = inputs;
        Outputs = outputs;
        OutputRegisters = outputRegisters;
        Probes = probes;
        High = high;
        Memories = memories;
    }

    public IReadOnlyList<MemoryPort> Memories { get; }

    /// <summary>Registers that begin high; all the others begin low.</summary>
    internal int[] High { get; }

    internal Instruction[] Code { get; }
    internal Block[] Blocks { get; }
    internal int[] OutputRegisters { get; }
    internal Dictionary<Source, int> Probes { get; }

    /// <summary>Register holding a wire of the top-level chip.</summary>
    public int RegisterOf(Source source) => Probes[source];

    public IReadOnlyList<Instruction> Instructions => Code;
    public int RegisterCount { get; }
    public IReadOnlyList<string> Inputs { get; }
    public IReadOnlyList<string> Outputs { get; }
    public int FeedbackInstructionCount => Blocks.Where(b => b.IsFeedback).Sum(b => b.Length);
}
