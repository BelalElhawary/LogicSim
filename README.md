![LogicSim: build a computer out of NAND gates](docs/banner.png)

LogicSim is a digital logic simulator for Windows. You place parts, wire them together and watch the signals
move. Save a circuit as a chip and you can use it inside the next one, from a single gate up to a working CPU.

Gates, adders, registers and counters are all worked out as NAND gates underneath. Only ROM and RAM are not, which lets
them hold up to 65,536 numbers and still run at full speed.

![A counter reads text from a ROM and writes it to an LCD](docs/editor.png)

## What it does

- **Shows what is going on.** Wires light up when they are on, buses show their value, and arrows show which way a
  signal flows.
- **Explains itself.** Rest the pointer on a part to see what it does. Small chips show their truth table, with the
  current row marked.
- **Keeps wiring easy.** Wires route themselves around parts. Drag a line to move it, double-click to add a point, or
  join distant places by name with labels.
- **Works with buses.** Wires carry 1, 4, 8, 16, 32 or 64 bits, and most parts come in every width. Wide
  inputs are typed in hex, digit by digit.
- **Lets you look into memory.** Double-click a ROM or RAM to see what is in it while the circuit runs, with the place it
  is reading or writing marked.
- **Runs your programs.** Write a program in the built-in [assembler](#programs-for-your-cpu) and put it straight into
  the ROM of a CPU you built.
- **Speaks your language.** [Build the commands](#build-your-own-language) your CPU understands by painting their bits,
  and statements, functions and arithmetic on top of them.
- **Saves as you go.** There is undo and redo, projects save themselves, and unsaved work is rescued after a crash.

| Truth tables on hover | Looking into a RAM while it is written |
|---|---|
| ![The truth table of an XOR gate, with the current row marked](docs/card.png) | ![A window with the bytes in a RAM, the one being written marked](docs/memory.png) |

## Parts

| Group | Parts |
|---|---|
| Pins and wiring | Input, output, constant, split, merge, label |
| Gates | NAND, NOT, AND, OR, NOR, XOR, XNOR, on single bits or whole buses |
| Selecting | Multiplexers, decoders, priority encoders |
| Memory | Register, counter, ROM and RAM with 16 to 65,536 addresses of 8 to 64 bits |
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
| <kbd>M</kbd> | Look into ROM and RAM |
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

`name:` marks a place in the program, `name = 3` names a number, and `;` starts a comment. Directives such as `.byte`,
`.text`, `.org`, `.repeat`, `.if`, `.macro` and `.include` work in every language.

### Build your own language

What a program can say is up to you. Press **Build** in the assembler (<kbd>F2</kbd>) to open the language builder, and
start from an example or from nothing.

![The language builder with the bits of a command painted in the color of what they hold](docs/command.png)

**Commands** are what your CPU understands. Write how one looks, with a hole for each value or register, and paint which
bits hold what. The map shows which codes are taken, and a click on a free one makes a command of it.

![A while loop, with the commands it turns into and arrows for the jumps](docs/language.png)

**Statements** and **calculations** are made of those commands, up to a complete language with `if`, `while`, functions
and arithmetic. Common ones are there to pick, filled in with your commands where their names are known. **Try it** shows
at once what a few lines turn into.

[`programs/tiny.json`](programs/tiny.json) is such a language, and [`programs/tiny.asm`](programs/tiny.asm) finds prime
numbers in it:

```
function prime(n)
    d = 2
    while d * d <= n
        if n % d == 0
            return 0
        end
        d = d + 1
    end
    return 1
end
```

A language is kept in a JSON file that can also be edited by hand:

```json
{
  "commands": [
    { "write": "LDI {value}", "bits": "0001aaaa", "about": "A = value" },
    { "write": "OUT", "bits": "01110000", "about": "show A" }
  ],
  "statements": [
    { "write": "show {value}", "becomes": ["{value}", "OUT"], "about": "shows a value" }
  ],
  "math": [
    { "write": "{n:number}", "becomes": "LDI {n}" }
  ]
}
```

A program uses the file with its own name, such as `tiny.json` for `tiny.asm`, or else the `cpu.json` beside it. Files
made for earlier versions still work.

If your ROM holds more than a byte at each address, choose how many under **Settings** (`"addressBytes": 4` in the file for
a ROM of 32 bits). Labels and jumps then count addresses, and every command starts at one of its own.

### From the command line

`LogicSim.Asm` does the same without a window. This writes `demo.hex` and `demo.bin` next to the program:

```
dotnet run --project LogicSim.Asm -- programs/demo.asm
```

## How it works

A circuit is flattened into NAND gates, simplified, and compiled into instructions for a small virtual machine. Parts
without feedback run straight through. Loops, such as latches, are simulated gate by gate until they settle. ROM and RAM
are an instruction of their own.

| Folder | |
|---|---|
| `LogicSim.Core` | Chips, compiler, simulator and assembler |
| `LogicSim` | The editor, the assembler and the language builder, drawn with SkiaSharp in a Silk.NET window |
| `LogicSim.Asm` | The assembler as a command line tool |
| `LogicSim.Tests` | Tests: `dotnet test LogicSim.Tests` |

## License

[MIT](LICENSE). The IBM Plex fonts are under the [SIL Open Font License](LogicSim/Fonts/OFL.txt).
