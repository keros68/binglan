using System.IO;
using System.Media;

namespace BingLan.App;

/// <summary>
/// In-memory "time is up" chime synthesized at -6 dBFS peak (half full scale) into a
/// <see cref="MemoryStream"/> and played asynchronously via <see cref="SoundPlayer"/>.
/// Loaded lazily on the first audible alert, never written to disk, and disposed on silence or
/// window close so idle or muted cards allocate zero audio memory.
/// </summary>
internal sealed class FocusAlertTone : IDisposable
{
    private const int BeepCount = 5;
    private const int SampleRate = 44100;
    private const double BeepSeconds = 0.16d;
    private const double GapSeconds = 0.28d;
    private const double Frequency = 1046.5d; // C6

    /// <summary>-6 dBFS peak linear amplitude (half of full scale, leaving 6 dB headroom).</summary>
    internal const double TargetPeakScale = 0.50d;

    private readonly object _gate = new();
    private MemoryStream? _stream;
    private SoundPlayer? _player;
    private bool _unavailable;
    private bool _disposed;

    /// <summary>Starts the in-memory chime asynchronously. Safe to call from the UI thread.</summary>
    public void Play()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            if (!TryPrepareLocked())
            {
                SystemSounds.Asterisk.Play();
                return;
            }
            try
            {
                _player!.Play();
            }
            catch (Exception)
            {
                ReleaseLocked();
                _unavailable = true;
                SystemSounds.Asterisk.Play();
            }
        }
    }

    /// <summary>Stops any active playback and frees the in-memory WAV buffer and player.</summary>
    public void StopAndRelease()
    {
        lock (_gate)
        {
            ReleaseLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            ReleaseLocked();
        }
    }

    private bool TryPrepareLocked()
    {
        if (_player is not null)
        {
            return true;
        }
        if (_unavailable)
        {
            return false;
        }

        MemoryStream? stream = null;
        SoundPlayer? player = null;
        try
        {
            var wavBytes = BuildWavBytes();
            stream = new MemoryStream(wavBytes, writable: false);
            player = new SoundPlayer(stream);
            player.Load();
            _stream = stream;
            _player = player;
            return true;
        }
        catch (Exception)
        {
            player?.Dispose();
            stream?.Dispose();
            _unavailable = true;
            return false;
        }
    }

    private void ReleaseLocked()
    {
        if (_player is { } player)
        {
            try
            {
                player.Stop();
            }
            catch (Exception)
            {
            }
            player.Dispose();
            _player = null;
        }
        if (_stream is { } stream)
        {
            stream.Dispose();
            _stream = null;
        }
    }

    internal static byte[] BuildWavBytes()
    {
        var samples = BuildSamples();
        var dataBytes = samples.Length * sizeof(short);
        using var stream = new MemoryStream(44 + dataBytes);
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + dataBytes);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);                         // PCM chunk size
            writer.Write((short)1);                   // PCM format
            writer.Write((short)1);                   // mono
            writer.Write(SampleRate);
            writer.Write(SampleRate * sizeof(short)); // byte rate
            writer.Write((short)sizeof(short));       // block align
            writer.Write((short)16);                  // bits per sample
            writer.Write("data"u8);
            writer.Write(dataBytes);
            foreach (var sample in samples)
            {
                writer.Write(sample);
            }
        }
        return stream.ToArray();
    }

    private static short[] BuildSamples()
    {
        var beepSamples = (int)(BeepSeconds * SampleRate);
        var gapSamples = (int)(GapSeconds * SampleRate);
        var total = (beepSamples + gapSamples) * BeepCount;
        var raw = new double[total];
        var peak = 0d;

        for (var beep = 0; beep < BeepCount; beep++)
        {
            var start = beep * (beepSamples + gapSamples);
            for (var i = 0; i < beepSamples; i++)
            {
                var t = i / (double)SampleRate;
                var tone = Math.Sin(2d * Math.PI * Frequency * t)
                    + (0.35d * Math.Sin(2d * Math.PI * Frequency * 3d * t));
                var value = tone * Envelope(i, beepSamples);
                raw[start + i] = value;
                peak = Math.Max(peak, Math.Abs(value));
            }
        }

        var samples = new short[total];
        if (peak > 0.0001d)
        {
            var scale = (TargetPeakScale * short.MaxValue) / peak;
            for (var i = 0; i < total; i++)
            {
                samples[i] = (short)Math.Clamp(Math.Round(raw[i] * scale), short.MinValue, short.MaxValue);
            }
        }
        return samples;
    }

    /// <summary>Short fade in and out so each beep starts and ends without a click.</summary>
    private static double Envelope(int index, int length)
    {
        const double fade = 0.12d;
        var position = index / (double)Math.Max(1, length - 1);
        if (position < fade)
        {
            return position / fade;
        }
        if (position > 1d - fade)
        {
            return (1d - position) / fade;
        }
        return 1d;
    }
}
