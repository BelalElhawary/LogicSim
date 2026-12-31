using System.Runtime.CompilerServices;

namespace LogicSim.Core;

public enum OpCode : byte { Nand, And, Or, Nor, Xor, Xnor, Not }

/// <summary><c>r[Dst] = r[A] op r[B]</c></summary>
public readonly record struct Instruction(OpCode Op, int Dst, int A, int B)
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
        _ => ~a,
    };
}

/// <summary>A run of instructions: either straight-line code or a feedback loop.</summary>
internal sealed class Block
{
    public required int Start { get; init; }
    public required int Length { get; init; }
    public bool IsFeedback => FanoutStart is not null;

    // Feedback only: the instructions (relative to Start) that read the result of instruction i
    // are Fanout[FanoutStart[i] .. FanoutStart[i + 1]].
    public int[]? FanoutStart { get; init; }
    public int[]? Fanout { get; init; }

    /// <summary>Which instructions are <see cref="Trait.Patient"/>; null if none are.</summary>
    public bool[]? Patient { get; init; }
}

/// <summary>Compiled, immutable VM code. Register 0 is all zeros, register 1 all ones.</summary>
public sealed class VmProgram
{
    internal VmProgram(Instruction[] code, Block[] blocks, int registerCount,
        IReadOnlyList<string> inputs, IReadOnlyList<string> outputs,
        int[] outputRegisters, Dictionary<Source, int> probes, int[] deep, Scope? root, int[] high)
    {
        Code = code;
        Blocks = blocks;
        RegisterCount = registerCount;
        Inputs = inputs;
        Outputs = outputs;
        OutputRegisters = outputRegisters;
        Probes = probes;
        Deep = deep;
        Root = root;
        High = high;
    }

    internal int[] Deep { get; }

    /// <summary>Registers that begin high; all the others begin low.</summary>
    internal int[] High { get; }

    /// <summary>The way to the signals inside chips; null without <see cref="CompileOptions.DeepProbes"/>.</summary>
    public Scope? Root { get; }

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
