![LogicSim: build a computer out of NAND gates](docs/banner.png)

LogicSim is a digital logic simulator for Windows. You place parts, wire them together and watch the signals
move. Save a circuit as a chip and you can use it inside the next one, from a single gate up to a working CPU.

Every built-in chip, from the adder to the RAM, is made of NAND gates, and you can open any of them up to see how.

![A counter reads text from a ROM and writes it to an LCD](docs/editor.png)

## What it does

- **Shows what is going on.** Wires light up when they are on, buses show their value, and arrows show which way a
  signal flows.
- **Explains itself.** Rest the pointer on a part to see what it does. Small chips show their truth table, with the
  current row marked.
- **Keeps wiring easy.** Wires route themselves around parts. Drag a line to move it, double-click to add a point, or
  join distant places by name with labels.
- **Works with buses.** Wires carry 1, 4, 8 or 16 bits, and most parts come in every width.
- **Runs your programs.** Write a program in the built-in [assembler](#programs-for-your-cpu) and put it straight into
  the ROM of a CPU you built.
- **Saves as you go.** There is undo and redo, projects save themselves, and unsaved work is rescued after a crash.

| Truth tables on hover | A 4-bit adder, opened up |
|---|---|
| ![The truth table of an XOR gate, with the current row marked](docs/card.png) | ![The gates inside a 4-bit adder](docs/expanded.png) |

## Parts

| Group | Parts |
|---|---|
| Pins and wiring | Input, output, constant, split, merge, label |
| Gates | NAND, NOT, AND, OR, NOR, XOR, XNOR, on single bits or whole buses |
| Selecting | Multiplexers, decoders, priority encoders |
| Memory | Register, counter, ROM, RAM |
| Math | Add, subtract, multiply, divide, compare, shift |
| Displays and sound | LED, 7-segment, number, dot matrix, pixel, text and color LCDs, buzzer |
| Controls | Switch, button, number pad, keyboard, game pad |

![A counter, an AND gate and a comparison draw a Sierpinski triangle](docs/screen.png)

## Getting started

You need Windows and the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```
git clone https://github.com/BelalElhawary/LogicSim.git
cd LogicSim
dotnet run -c Release --project LogicSim
```

An empty canvas offers a few small circuits to start from. To make your own:

1. Click a part in the list, then click the canvas to place it.
2. Drag from one pin to another to wire them.
3. Click an input to switch it on or off.
4. Press <kbd>Enter</kbd> to save the circuit as a chip.

| Keys | |
|---|---|
| <kbd>Ctrl</kbd>+<kbd>F</kbd> | Find a part |
| <kbd>Space</kbd> | Pause and run |
| <kbd>S</kbd> | Go on by one tick |
| <kbd>W</kbd> | Next bus width |
| <kbd>V</kbd> | Open up every chip, down to its NANDs |
| <kbd>F4</kbd> | Open the assembler |
| <kbd>F1</kbd> | All shortcuts |

Your projects are kept in `%APPDATA%\LogicSim`.

To build a copy that runs without the SDK:

```
dotnet publish LogicSim -c Release -r win-x64 --self-contained -o LogicSim/bin/publish
```

## Programs for your CPU

LogicSim has an assembler for the CPU you build. Select a ROM and press **Write a program**, or press
**Assembler** in the toolbar.

![A program with the bytes of each line beside it, the CPU's commands and the contents of the ROM](docs/assembler.png)

Each line shows its bytes as you type, and mistakes are marked where they are. **Put in ROM** fills the ROM and takes you
back to the circuit to see the program run.

A program looks like [`programs/demo.asm`](programs/demo.asm):

```asm
; (5 + 3) * 2 - 1 = 15, which the display shows as 0F
result = 3          ; a place in RAM

        LDI 5
        ADD 3
        MUL 2
        STA result
        LDI 0       ; forget it...
        LDA result  ; ...and get it back
        SUB 1
        OUT
```

`name:` marks a place in the program, `name = 3` names a number, `.byte 1, 0xFF` puts in bytes as they are, and `;`
starts a comment.

The commands come from a JSON file that describes your CPU, as in [`programs/cpu.json`](programs/cpu.json). Press
**Edit** in the assembler to change it to fit yours:

```json
{
  "valueBits": 4,
  "romSize": 256,
  "start": [ "NOP" ],
  "commands": {
    "NOP": { "code": 0, "about": "does nothing" },
    "LDI": { "code": 1, "value": true, "about": "A = value" }
  }
}
```

| Setting | |
|---|---|
| `valueBits` | How many of a byte's low bits hold the value. The rest hold the command's code. |
| `romSize` | The most bytes a program can have |
| `start` | Commands put in front of every program |
| `code` | The command's number |
| `value` | Whether a value goes with the command |
| `about` | What the assembler says the command does |

`LogicSim.Asm` does the same from the command line. This writes `demo.hex` and `demo.bin` next to the program:

```
dotnet run --project LogicSim.Asm -- programs/demo.asm
```

## How it works

A circuit is flattened into NAND gates, simplified, and compiled into instructions for a small virtual machine. Parts
without feedback run straight through. Loops, such as latches, are simulated gate by gate until they settle.

| Folder | |
|---|---|
| `LogicSim.Core` | Chips, compiler, simulator and assembler |
| `LogicSim` | The editor and the assembler, drawn with SkiaSharp in a Silk.NET window |
| `LogicSim.Asm` | The assembler as a command line tool |
| `LogicSim.Tests` | Tests: `dotnet test LogicSim.Tests` |

## License

[MIT](LICENSE). The IBM Plex fonts are under the [SIL Open Font License](LogicSim/Fonts/OFL.txt).
