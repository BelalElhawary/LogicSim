using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// A small window over the canvas with what is in a ROM or RAM while the circuit runs.
public sealed partial class Editor
{
    private const float PeekHeader = 28;
    private const float PeekHeads = 20;  // the row with the last digit of each address
    private const float PeekRow = 18;
    private const float PeekFooter = 34;
    private const int PeekRows = 16;
    private const int CardLines = 3;     // on the card of a part that is pointed at
    private const long FadeTime = 1200;  // how long a number that changed can be told from the rest
    private static readonly SKColor WriteColor = new(222, 110, 20);

    private bool _peeking;
    private (int Node, string Inside) _peekKey; // which memory: the part on the canvas, and the way to it in there
    private Vector2? _peekAt;                   // where it was dragged to
    private int _peekCorner;                    // of the canvas, until then
    private int _peekTop;                       // the first row in view
    private bool _peekFollow = true;
    private float _peekCarry;                   // dragging too little to have moved it by a row

    // What was in view the last time it was drawn, to see what has changed.
    private Session? _seenIn;
    private int _seenMemory;
    private int _seenFrom;
    private ulong[] _seen = [];
    private readonly Dictionary<int, long> _changedAt = [];

    private Session? _foundIn;
    private (int Node, string Inside)[] _memories = [];

    /// <summary>Every piece of memory in the circuit, in the order of the program, also those inside chips.</summary>
    private (int Node, string Inside)[] MemoryKeys()
    {
        if (_foundIn == _session) return _memories;
        _foundIn = _session;
        var nodes = new Dictionary<int, int>();
        foreach (var node in Canvas.Nodes.Where(n => n.Kind == NodeKind.Chip))
            if (_built.SourceOf(node.Id, 0) is { } source) nodes[source.Part] = node.Id;
        return _memories = [.. _session.Program.Memories.Select(m =>
            (nodes.GetValueOrDefault(m.Path[0], -1), string.Join('/', m.Path.Skip(1))))];
    }

    private IEnumerable<int> MemoriesIn(Node node)
    {
        var keys = MemoryKeys();
        return Enumerable.Range(0, keys.Length).Where(i => keys[i].Node == node.Id);
    }

    /// <summary>The memory that is being looked at, as a place in <see cref="VmProgram.Memories"/>.</summary>
    internal int? Peeked
    {
        get
        {
            if (!_peeking || ShowingProjects) return null;
            var keys = MemoryKeys();
            return keys.Length == 0 ? null : Math.Max(0, Array.IndexOf(keys, _peekKey)); // another one if it is gone
        }
    }

    private void OpenPeek(Node node) => PeekAt(MemoriesIn(node).First());

    private void PeekAt(int memory)
    {
        _peeking = true;
        _peekFollow = true;
        _peekTop = 0;
        _peekKey = MemoryKeys()[memory];
        if (_peekAt is not null || Canvas.Find(_peekKey.Node) is not { } node) return;

        // In a corner where it does not cover the part itself, if there is one.
        var (from, to) = (ToScreen(new Vector2(node.X, node.Y)), ToScreen(new Vector2(node.X, node.Y) + SizeOf(node)));
        for (_peekCorner = 0; _peekCorner < 4; _peekCorner++)
            if (!PeekRect().IntersectsWith(new SKRect(from.X, from.Y, to.X, to.Y))) return;
        _peekCorner = 0;
    }

    private void TogglePeek(Node? about = null)
    {
        var wanted = about is null ? [] : MemoriesIn(about).ToArray();
        if (Peeked is { } shown && (wanted.Length == 0 || wanted.Contains(shown))) _peeking = false;
        else if (wanted.Length > 0) PeekAt(wanted[0]);
        else if (MemoryKeys().Length == 0) _message = "There is no RAM or ROM here yet.";
        else PeekAt(Math.Max(0, Array.IndexOf(MemoryKeys(), _peekKey)));
    }

    private void PeekNext(int step)
    {
        if (Peeked is { } shown) PeekAt((shown + step + MemoryKeys().Length) % MemoryKeys().Length);
    }

    private void AskAddress()
    {
        if (Peeked is not { } shown) return;
        var memory = _session.Program.Memories[shown].Memory;
        AskNumber("Which address? In hex, as they are listed", "", "Show", text =>
        {
            if (!TryHex(text, out var address) || address >= (ulong)memory.Count) return $"Type an address from 0 to {memory.Count - 1:X}.";
            _peekFollow = false;
            _peekTop = (int)address / ColumnsOf(memory) - PeekRows / 2; // kept in range where it is used
            _changedAt[(int)address] = Environment.TickCount64;         // catches the eye
            return null;
        });
    }

    // ---- where everything is --------------------------------------------------------------

    private static int ColumnsOf(Memory memory) => memory.Width switch { <= 16 => 8, 32 => 4, _ => 2 };
    private static int RowsOf(Memory memory) => memory.Count / ColumnsOf(memory);
    private static int RowsShown(Memory memory) => Math.Min(PeekRows, RowsOf(memory));

    private float MonoWidth => _mono.MeasureText("0");
    private float AddressWidth(Memory memory) => memory.AddressBits / 4 * MonoWidth + 24;
    private float WordWidth(Memory memory) => memory.Width / 4 * MonoWidth + 9;

    private SKRect PeekRect()
    {
        if (Peeked is not { } shown) return SKRect.Empty;
        var memory = _session.Program.Memories[shown].Memory;
        var columns = ColumnsOf(memory);
        var letters = memory.Width == 8 ? columns * MonoWidth + 12 : 0;
        var width = Math.Max(306, AddressWidth(memory) + columns * WordWidth(memory) + letters + 18);
        var height = PeekHeader + PeekHeads + RowsShown(memory) * PeekRow + PeekFooter;
        var at = _peekAt ?? new Vector2(_peekCorner < 2 ? CanvasRight - width - 12 : CanvasLeft + 12,
            _peekCorner % 2 == 0 ? ToolbarHeight + 12 : _viewport.Y - StatusHeight - height - 12);
        return SKRect.Create(
            Math.Clamp(at.X, CanvasLeft + 4, Math.Max(CanvasLeft + 4, CanvasRight - width - 4)),
            Math.Clamp(at.Y, ToolbarHeight + 4, Math.Max(ToolbarHeight + 4, _viewport.Y - StatusHeight - height - 4)), width, height);
    }

    private bool IsOnPeek(Vector2 screen) => _peeking && PeekRect().Contains(screen.X, screen.Y);

    private static SKRect PeekTrack(SKRect rect) =>
        new(rect.Right - 11, rect.Top + PeekHeader + PeekHeads, rect.Right - 4, rect.Bottom - PeekFooter);

    private static SKRect PeekThumb(SKRect rect, int top, Memory memory)
    {
        var track = PeekTrack(rect);
        var hidden = RowsOf(memory) - RowsShown(memory);
        if (hidden == 0) return SKRect.Empty;
        var size = Math.Max(24, track.Height * RowsShown(memory) / RowsOf(memory));
        return SKRect.Create(track.Left, track.Top + (track.Height - size) * top / hidden, track.Width, size);
    }

    /// <summary>The middle of the number at an address, if that is in view; used to drive the UI in tests.</summary>
    internal Vector2? PeekPosition(int address)
    {
        if (Peeked is not { } shown) return null;
        var (memory, rect) = (_session.Program.Memories[shown].Memory, PeekRect());
        var columns = ColumnsOf(memory);
        var row = address / columns - ClampedTop(memory);
        if (row < 0 || row >= RowsShown(memory)) return null;
        return new Vector2(rect.Left + AddressWidth(memory) + (address % columns + 0.5f) * WordWidth(memory),
            rect.Top + PeekHeader + PeekHeads + (row + 0.5f) * PeekRow);
    }

    private int ClampedTop(Memory memory) => _peekTop = Math.Clamp(_peekTop, 0, RowsOf(memory) - RowsShown(memory));

    private void ArrangePeek(Layout layout)
    {
        if (Peeked is null) return;
        var rect = PeekRect();
        var x = rect.Right - 4;
        void Tool(string id, Action run)
        {
            x -= 24;
            layout.Widgets.Add(new Widget(new Command("peek." + id, "", run), SKRect.Create(x, rect.Top + 3, 22, 22)));
        }
        Tool("close", () => _peeking = false);
        if (MemoryKeys().Length > 1)
        {
            Tool("after", () => PeekNext(1));
            Tool("before", () => PeekNext(-1));
        }
        layout.Widgets.Add(new Widget(new Command("peek.follow", "Follow", () => _peekFollow = !_peekFollow) { Active = _peekFollow },
            SKRect.Create(rect.Right - 126, rect.Bottom - 29, 60, 24)));
        layout.Widgets.Add(new Widget(new Command("peek.goto", "Go to…", AskAddress), SKRect.Create(rect.Right - 63, rect.Bottom - 29, 58, 24)));
    }

    // ---- mouse ----------------------------------------------------------------------------

    /// <summary>True if the press was for the memory window: on its scrollbar, or anywhere else to move it.</summary>
    private bool PressPeek(Vector2 screen)
    {
        if (!IsOnPeek(screen) || Peeked is not { } shown) return false;
        var (memory, rect) = (_session.Program.Memories[shown].Memory, PeekRect());
        _peekCarry = 0;
        if (screen.X >= PeekTrack(rect).Left - 2 && PeekThumb(rect, ClampedTop(memory), memory) is { IsEmpty: false } thumb &&
            screen.Y >= rect.Top + PeekHeader && screen.Y < rect.Bottom - PeekFooter)
        {
            _drag = Drag.PeekScroll;
            if (!thumb.Contains(thumb.MidX, screen.Y)) DragPeek(new Vector2(0, screen.Y - thumb.MidY));
        }
        else if (screen.Y < rect.Top + PeekHeader)
        {
            _peekAt = new Vector2(rect.Left, rect.Top);
            _drag = Drag.Peek;
        }
        return true;
    }

    private void DragPeek(Vector2 delta)
    {
        if (Peeked is not { } shown) return;
        if (_drag == Drag.Peek)
        {
            _peekAt += delta;
            return;
        }
        var memory = _session.Program.Memories[shown].Memory;
        var rect = PeekRect();
        var room = PeekTrack(rect).Height - PeekThumb(rect, 0, memory).Height;
        if (room <= 0) return;
        _peekCarry += delta.Y * (RowsOf(memory) - RowsShown(memory)) / room;
        var rows = (int)_peekCarry;
        _peekCarry -= rows;
        ScrollPeek(rows);
    }

    private void ScrollPeek(int rows)
    {
        if (rows == 0) return;
        _peekFollow = false;
        _peekTop += rows; // kept in range where it is used
        if (Peeked is { } shown) ClampedTop(_session.Program.Memories[shown].Memory);
    }

    // ---- drawing --------------------------------------------------------------------------

    private void DrawPeek(SKCanvas canvas, Layout layout)
    {
        if (Peeked is not { } shown) return;
        var port = _session.Program.Memories[shown];
        var memory = port.Memory;
        var columns = ColumnsOf(memory);
        var rows = RowsShown(memory);

        var (address, writing) = _session.Peek(shown, 0, []);
        if (_peekFollow && (address / columns < ClampedTop(memory) || address / columns >= _peekTop + rows))
            _peekTop = address / columns - rows / 3;
        var from = ClampedTop(memory) * columns;
        Span<ulong> words = stackalloc ulong[rows * columns];
        (address, writing) = _session.Peek(shown, from, words);
        NoticeChanges(shown, from, words);

        var rect = PeekRect();
        DrawFloat(canvas, rect, 5, Rim);
        canvas.Save();
        using (var round = new SKRoundRect(rect, 5, 5)) canvas.ClipRoundRect(round, antialias: true);
        _fill.Color = PanelHeader;
        canvas.DrawRect(rect.Left, rect.Top, rect.Width, PeekHeader, _fill);
        _fill.Color = ChipColor(memory.Writable ? Project.RamName : Project.RomName);
        canvas.DrawRect(rect.Left, rect.Top, rect.Width, 3, _fill);
        canvas.Restore();
        DrawGlyph(canvas, "memory", new Vector2(rect.Left + 16, rect.Top + 16), Mix(Accent, Text, 0.35f));
        var names = string.Join("  ›  ", port.Names.Select(Project.TitleOf));
        var size = SizeText(memory);
        var room = rect.Width - 34 - (MemoryKeys().Length > 1 ? 80 : 32) - _small.MeasureText(size) - 12;
        names = Shortened(names, room);
        DrawText(canvas, names, new Vector2(rect.Left + 30, rect.Top + 20), Text);
        DrawText(canvas, size, new Vector2(rect.Left + 30 + _font.MeasureText(names) + 10, rect.Top + 20), Muted, font: _small);

        var (left, top) = (rect.Left + AddressWidth(memory), rect.Top + PeekHeader + PeekHeads);
        var each = WordWidth(memory);
        for (var column = 0; column < columns; column++)
            DrawText(canvas, $"+{column}", new Vector2(left + (column + 0.5f) * each, top - 6), Low, SKTextAlign.Center, _small);

        var now = Environment.TickCount64;
        for (var row = 0; row < rows; row++)
        {
            var y = top + row * PeekRow;
            if (address >= from + row * columns && address < from + (row + 1) * columns)
            {
                _fill.Color = Mix(AccentSoft, Panel, 0.55f); // the line it is on
                canvas.DrawRect(rect.Left + 1, y, rect.Width - 14, PeekRow, _fill);
            }
            DrawText(canvas, (from + row * columns).ToString($"X{memory.AddressBits / 4}"), new Vector2(rect.Left + 12, y + 13), Muted, font: _mono);
            for (var column = 0; column < columns; column++)
            {
                var i = row * columns + column;
                var cell = SKRect.Create(left + column * each + 1, y + 1, each - 2, PeekRow - 2);
                var here = from + i == address;
                if (here)
                {
                    _fill.Color = writing ? WriteColor : Accent;
                    canvas.DrawRoundRect(cell, 3, 3, _fill);
                }
                else if (_changedAt.TryGetValue(from + i, out var at) && now - at < FadeTime)
                {
                    _fill.Color = WriteColor.WithAlpha((byte)(110 * (FadeTime - (now - at)) / FadeTime));
                    canvas.DrawRoundRect(cell, 3, 3, _fill);
                }
                DrawText(canvas, InHex(words[i], memory.Width), new Vector2(cell.MidX, y + 13),
                    here ? SKColors.White : words[i] == 0 ? Low : Text, SKTextAlign.Center, _mono);
                if (memory.Width == 8)
                {
                    var letter = words[i] is >= 32 and < 127;
                    DrawText(canvas, letter ? ((char)words[i]).ToString() : "·",
                        new Vector2(left + columns * each + 10 + column * MonoWidth, y + 13), letter ? Text : Edge, font: _mono);
                }
            }
        }

        if (PeekThumb(rect, _peekTop, memory) is { IsEmpty: false } thumb)
        {
            _fill.Color = PanelHeader;
            canvas.DrawRoundRect(PeekTrack(rect), 3, 3, _fill);
            _fill.Color = _drag == Drag.PeekScroll ? Accent : PeekTrack(rect).Contains(_mouse.X, _mouse.Y) ? Outline : Rim;
            canvas.DrawRoundRect(thumb, 3, 3, _fill);
        }

        // What it is doing, in the color it has above.
        _stroke.Color = Edge;
        _stroke.StrokeWidth = 1;
        canvas.DrawLine(rect.Left, rect.Bottom - PeekFooter, rect.Right, rect.Bottom - PeekFooter, _stroke);
        Span<ulong> current = stackalloc ulong[1];
        _session.Peek(shown, address, current);
        var word = writing ? "Writing" : "Reading";
        var middle = rect.Bottom - PeekFooter / 2;
        _fill.Color = writing ? WriteColor : Accent;
        canvas.DrawRoundRect(SKRect.Create(rect.Left + 12, middle - 5, 10, 10), 3, 3, _fill);
        DrawText(canvas, word, new Vector2(rect.Left + 28, middle + 4), Text, font: _small);
        var place = address.ToString($"X{memory.AddressBits / 4}");
        DrawText(canvas, place, new Vector2(rect.Left + 34 + _small.MeasureText(word), middle + 4), Text, font: _mono);

        foreach (var widget in layout.Widgets.Where(w => w.Command.Id.StartsWith("peek."))) DrawWidget(canvas, widget);
    }

    private static string SizeText(Memory memory) =>
        $"{(memory.Count >= 1024 ? $"{memory.Count / 1024}K" : memory.Count)} × {memory.Width}";

    // Only numbers that stayed in view count: the others may have changed long ago.
    private void NoticeChanges(int memory, int from, ReadOnlySpan<ulong> words)
    {
        if (_seenIn != _session || _seenMemory != memory)
        {
            (_seenIn, _seenMemory, _seen) = (_session, memory, []);
            _changedAt.Clear();
        }
        var now = Environment.TickCount64;
        for (var i = 0; i < words.Length; i++)
            if (from + i - _seenFrom is var before && before >= 0 && before < _seen.Length && _seen[before] != words[i])
                _changedAt[from + i] = now;
        if (_seen.Length != words.Length) _seen = new ulong[words.Length];
        words.CopyTo(_seen);
        _seenFrom = from;
        if (_changedAt.Count > 1000)
            foreach (var old in _changedAt.Where(c => now - c.Value >= FadeTime).Select(c => c.Key).ToArray()) _changedAt.Remove(old);
    }

    /// <summary>Says in full what is at the address that is pointed at.</summary>
    private void DrawPeekTip(SKCanvas canvas)
    {
        if (Peeked is not { } shown) return;
        var (memory, rect) = (_session.Program.Memories[shown].Memory, PeekRect());
        var column = (int)MathF.Floor((_mouse.X - rect.Left - AddressWidth(memory)) / WordWidth(memory));
        var row = (int)MathF.Floor((_mouse.Y - rect.Top - PeekHeader - PeekHeads) / PeekRow);
        if (column < 0 || column >= ColumnsOf(memory) || row < 0 || row >= RowsShown(memory)) return;
        var address = (ClampedTop(memory) + row) * ColumnsOf(memory) + column;
        Span<ulong> word = stackalloc ulong[1];
        _session.Peek(shown, address, word);
        DrawBubble(canvas, $"at {address:X}:  {InFull(word[0], memory.Width)}");
    }

    /// <summary>The numbers around the address a placed ROM or RAM is at, for its card. Returns how high that is.</summary>
    private float DrawPeekLines(SKCanvas canvas, Node node, Vector2 at, float width, float line)
    {
        if (MemoriesIn(node).Select(i => (int?)i).FirstOrDefault() is not { } index) return 0;
        var memory = _session.Program.Memories[index].Memory;
        var (address, writing) = _session.Peek(index, 0, []);
        var from = Math.Clamp(address - 1, 0, memory.Count - CardLines);
        Span<ulong> words = stackalloc ulong[CardLines];
        _session.Peek(index, from, words);
        for (var i = 0; i < CardLines; i++)
        {
            var y = at.Y + i * line;
            var here = from + i == address;
            if (here)
            {
                _fill.Color = writing ? WriteColor : Accent;
                canvas.DrawRoundRect(SKRect.Create(at.X - 4, y + 1, width + 8, line), 3, 3, _fill);
            }
            DrawText(canvas, (from + i).ToString($"X{memory.AddressBits / 4}"), new Vector2(at.X + 2, y + 12), here ? SKColors.White : Muted, font: _mono);
            DrawText(canvas, InHex(words[i], memory.Width), new Vector2(at.X + 50, y + 12), here ? SKColors.White : Text, font: _mono);
        }
        return CardLines * line + 8;
    }

    // ---- how much there is ----------------------------------------------------------------

    /// <summary>What is written on a part: memory also says how much it is.</summary>
    private string ChipTitle(Node node)
    {
        if (!Project.IsMemory(node.Type)) return Project.TitleOf(node.Type);
        var (address, width) = Project.SizeOfMemory(node);
        return $"{Project.TitleOf(node.Type)}  {(address > 10 ? $"{1 << address - 10}K" : 1 << address)} × {width}";
    }

    private void SetAddresses(Node node, int bits)
    {
        node.Address = bits == 8 ? 0 : bits;
        DropWire();
        _selectedWire = null;
        Project.Prune(Canvas);
        FitContents(node);
        Changed();
    }

    // A ROM that got smaller keeps what still fits.
    private void FitContents(Node node)
    {
        if (node.Type != Project.RomName || node.Data is not { } data || data.Length <= 2 * Project.BytesIn(node)) return;
        var bytes = Project.BytesIn(node);
        node.Data = data[..(2 * bytes)];
        _message = $"Only the first {bytes:N0} of its {data.Length / 2:N0} bytes fit. Undo brings the rest back.";
    }
}
