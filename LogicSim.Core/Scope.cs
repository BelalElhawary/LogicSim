namespace LogicSim.Core;

/// <summary>
/// One chip instance inside a compiled circuit, with a way to the value of every signal in it.
/// Needs <see cref="CompileOptions.DeepProbes"/>.
/// </summary>
public sealed class Scope
{
    internal Scope(Chip chip) => Chip = chip;

    public Chip Chip { get; }

    // Where each signal is in the program's list of deep probes.
    internal Dictionary<Source, int> Slots { get; } = [];
    internal Dictionary<int, Scope> Parts { get; } = [];

    /// <summary>For <see cref="Session.ReadSlot"/>: an input of this chip or an output of one of its parts.</summary>
    public int SlotOf(Source source) => Slots[source];

    /// <summary>The inside of one of the parts. NAND has none.</summary>
    public Scope Child(int part) => Parts[part];
}
