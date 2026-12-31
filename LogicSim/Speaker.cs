using Silk.NET.OpenAL;

namespace LogicSim;

/// <summary>Square-wave beeps through OpenAL: one looping source per note.</summary>
internal sealed unsafe class Speaker : IDisposable
{
    private const int SampleRate = 44100;
    private const int Notes = 16;
    private const double MiddleC = 261.6256;

    private readonly ALContext _context;
    private readonly AL _al;
    private readonly Device* _device;
    private readonly Context* _current;
    private readonly uint _buffer;
    private readonly uint[] _sources = new uint[Notes];
    private int _playing;

    private Speaker(float volume)
    {
        _context = ALContext.GetApi(true);
        _al = AL.GetApi(true);
        _device = _context.OpenDevice("");
        if (_device is null) throw new InvalidOperationException("No audio device.");
        _current = _context.CreateContext(_device, null);
        _context.MakeContextCurrent(_current);

        // A whole number of waves, so that looping does not click.
        var samples = new short[(int)Math.Round(100 * SampleRate / MiddleC)];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = i * 200L / samples.Length % 2 == 0 ? short.MaxValue : short.MinValue;
        _buffer = _al.GenBuffer();
        _al.BufferData(_buffer, BufferFormat.Mono16, samples, SampleRate);

        for (var note = 0; note < Notes; note++)
        {
            var source = _sources[note] = _al.GenSource();
            _al.SetSourceProperty(source, SourceInteger.Buffer, (int)_buffer);
            _al.SetSourceProperty(source, SourceBoolean.Looping, true);
            _al.SetSourceProperty(source, SourceFloat.Pitch, MathF.Pow(2, note / 12f));
            _al.SetSourceProperty(source, SourceFloat.Gain, volume);
        }
    }

    /// <summary>Null when the machine cannot play sound; the simulator works without it.</summary>
    public static Speaker? TryOpen(float volume)
    {
        try
        {
            return new Speaker(volume);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Sound is unavailable: {e.Message}");
            return null;
        }
    }

    /// <summary>Plays the notes whose bits are set and stops the rest.</summary>
    public void Play(int notes)
    {
        var changed = notes ^ _playing;
        for (var note = 0; note < Notes; note++)
        {
            if ((changed >> note & 1) == 0) continue;
            if ((notes >> note & 1) != 0) _al.SourcePlay(_sources[note]);
            else _al.SourceStop(_sources[note]);
        }
        _playing = notes;
    }

    public void Dispose()
    {
        Play(0);
        foreach (var source in _sources) _al.DeleteSource(source);
        _al.DeleteBuffer(_buffer);
        _context.MakeContextCurrent(null);
        _context.DestroyContext(_current);
        _context.CloseDevice(_device);
        _al.Dispose();
        _context.Dispose();
    }
}
