using LogicSim.Asm;
using Xunit;

namespace LogicSim.Tests;

public class AssemblerTests
{
    private static readonly InstructionSet Set = InstructionSet.FromJson("""
        { "start": ["NOP"], "commands": {
            "NOP": { "code": 0 }, "LDI": { "code": 1, "value": true }, "OUT": { "code": 7 } } }
        """);

    [Fact]
    public void TurnsCommandsNamesAndLabelsIntoBytes()
    {
        var program = Assembler.Assemble("five = 5\nagain: ldi five ; comment\n LDI again\n out\n .byte 0xAB, 2", Set);
        Assert.Equal("00 15 11 70 AB 02", Assembler.ToHex(program));
    }

    [Theory]
    [InlineData("FLY 1", "no command")]
    [InlineData("LDI", "needs one value")]
    [InlineData("OUT 1", "takes no value")]
    [InlineData("LDI 16", "does not fit")]
    [InlineData("LDI nowhere", "not a number")]
    public void SaysWhatIsWrongAndWhere(string source, string problem)
    {
        var error = Assert.Throws<AssemblyException>(() => Assembler.Assemble(source, Set));
        Assert.Contains("Line 1", error.Message);
        Assert.Contains(problem, error.Message);
    }

    [Fact]
    public void RefusesTwoCommandsWithOneCode() =>
        Assert.Throws<AssemblyException>(() => InstructionSet.FromJson(
            """{ "commands": { "A": { "code": 1 }, "B": { "code": 1 } } }"""));
}
