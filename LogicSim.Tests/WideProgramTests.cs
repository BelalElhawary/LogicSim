using LogicSim.Asm;
using Xunit;

namespace LogicSim.Tests;

/// <summary>Programs for a ROM that holds several bytes at each address.</summary>
public class WideProgramTests
{
    private static Language Wide(int bytes = 4) => new()
    {
        AddressBytes = bytes, RomSize = 65536 * bytes, WordBits = 32,
        Commands =
        [
            new CommandRule { Write = "SET {to:register}, {value}", Bits = "0001 aaaa" + string.Concat(Enumerable.Repeat(" bbbbbbbb", bytes - 1)) },
            new CommandRule { Write = "JMP {to}", Bits = "0010 0000" + string.Concat(Enumerable.Repeat(" aaaaaaaa", bytes - 1)) },
            new CommandRule { Write = "BR {to:relative}", Bits = "0011 0000" + string.Concat(Enumerable.Repeat(" aaaaaaaa", bytes - 1)) },
        ],
        Sets = [new NameSet { Name = "register", Names = [("r0", 0), ("r1", 1)] }],
    };

    private static string Hex(string source, int bytes = 4) => Assembler.ToHex(Assembler.Assemble(source, new Dialect(Wide(bytes))), bytes);

    [Fact]
    public void LabelsJumpsAndDistancesCountAddresses()
    {
        Assert.Equal("10000005 11001234\n20000001 30FFFFFE\n30000000", Hex("""
            SET r0, 5
            loop: SET r1, 0x1234
            back: JMP loop
            BR back
            BR next
            next:
            """));
        Assert.Equal("2000 2001", Hex("JMP $\nJMP $", 2)[..9]);
    }

    [Fact]
    public void DataIsFilledUpToTheNextAddress()
    {
        Assert.Equal("20000002 41424344\n45000000 20000001", Hex("""
            JMP 2
            text: .text "ABCDE"
            JMP text
            """));
        Assert.Equal("000186A0 01020000\n20000001", Hex(".long 100000\ndata: .word 0x0102\nJMP data"));
        Assert.Equal("01", Hex(".byte 1")); // the ROM is zero after it anyway
        Assert.Equal("01000000 02", Hex(".byte 1\nafter:\n.byte 2"));
    }

    [Fact]
    public void OrgAndAlignCountAddressesToo()
    {
        var program = Assembler.Assemble("JMP there\n.org 0x10\nthere: SET r0, there\n.align 8\nend: JMP end", new Dialect(Wide()));
        Assert.Equal(0x19 * 4, program.Count);
        Assert.Equal([0x20, 0, 0, 0x10], program.Take(4).Select(l => l.Byte));
        Assert.Equal([0x10, 0, 0, 0x10], program.Skip(0x40).Take(4).Select(l => l.Byte));
        Assert.Equal([0x20, 0, 0, 0x18], program.Skip(0x60).Take(4).Select(l => l.Byte));
        Assert.Equal(Enumerable.Range(0, program.Count), program.Select(l => l.Address));
        Assert.Contains("already at 2", Assert.Throws<AssemblyException>(() => Hex("JMP 0\nJMP 0\n.org 1")).Message);
        Assert.Equal(65536 * 4, Assembler.Assemble(".org 0xFFFF\nJMP 0", new Dialect(Wide())).Count); // all of a large ROM
        Assert.Contains("holds", Assert.Throws<AssemblyException>(() => Hex(".org 0xFFFF\nJMP 0\nJMP 0")).Message);
    }

    [Fact]
    public void CommandsMustFillWholeAddressesAndTheSettingIsSaved()
    {
        var language = Wide();
        language.Commands.Add(new CommandRule { Write = "NOP", Bits = "00000000" });
        Assert.Contains("whole addresses", Assert.Single(new Dialect(language).Problems).Text);

        var again = Language.FromJson(Wide().ToJson());
        Assert.Equal((4, 65536 * 4), (again.AddressBytes, again.RomSize));
        Assert.DoesNotContain("addressBytes", new Language().ToJson());
        Assert.Throws<AssemblyException>(() => Language.Read("""{ "addressBytes": 3 }"""));
        Assert.Throws<AssemblyException>(() => Language.Read("""{ "romSize": 65537 }"""));
    }
}
