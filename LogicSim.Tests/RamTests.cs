using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class RamTests
{
    [Fact]
    public void KeepsEveryByteAtItsOwnAddress()
    {
        var simulation = new Simulation(Compiler.Compile(new Project().ChipNamed(Project.RamName)));
        void Set(int address, int data, bool write)
        {
            for (var i = 0; i < 8; i++)
            {
                simulation.SetInput(i, (address >> i & 1) != 0);
                simulation.SetInput(8 + i, (data >> i & 1) != 0);
            }
            simulation.SetInput(16, write);
            simulation.Step();
        }
        int Read(int address)
        {
            Set(address, 0, false);
            return Enumerable.Range(0, 8).Sum(i => simulation.GetOutput(i) ? 1 << i : 0);
        }
        static int Byte(int address) => (address * 37 + 11) & 255;

        simulation.Step();
        for (var address = 0; address < 256; address++) Assert.Equal(0, Read(address));

        for (var address = 0; address < 256; address++)
        {
            Set(address, Byte(address), false); // the address settles before write rises
            Set(address, Byte(address), true);
            Set(address, Byte(address), false);
        }
        for (var address = 0; address < 256; address++) Assert.Equal(Byte(address), Read(address));
    }
}
