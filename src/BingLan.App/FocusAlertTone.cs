using System.IO;
using System.Media;
using BingLan.App.Services;

namespace BingLan.App;

/// <summary>
/// The "time is up" chime: five short beeps written to a small WAV the first time and cached, so the
/// card does not depend on the volume of whatever the Windows sound scheme happens to use for the
/// asterisk. Samples sit near full scale, which is the loudest a WAV can be without clipping.
/// </summary>
internal static class FocusAlertTone
{
    /// <summary>How many beeps one alert plays.</summary>
    private const int BeepCount = 5;

    private const int SampleRate = 44100;
    private const double BeepSeconds = 0.16d;
    private const double GapSeconds = 0.28d;
    private const double Frequency = 1046.5d; // C6: cuts through room noise without sounding shrill.

    private static SoundPlayer? _player;
    private static bool _unavailable;

    /// <summary>Starts the five beeps. Safe to call from the UI thread; playback is asynchronous.</summary>
    public static void Play()
    {
        if (!TryPrepare())
        {
            // Fall back to the shell sound rather than staying silent.
            SystemSounds.Asterisk.Play();
            return;
        }
        try
        {
            _player!.Play();
        }
        catch (Exception)
        {
            _unavailable = true;
            _player = null;
            SystemSounds.Asterisk.Play();
        }
    }

    private static bool TryPrepare()
    {
        if (_player is not null) return true;
        if (_unavailable) return false;
        try
        {
            // The chime lives beside the widgets state, not in the shared temp folder: it belongs to
            // this app, and it is regenerated on the next alert anyway.
            var direction = StartupLog.DataDirectory;
            Directory.CreateDirectory(direction);
            var path = Path.Combine(direction, "focus-alert.wav");
            Write(path);
            _player = new SoundPlayer(path);
            _player.Load();
            return true;
        }
        catch (Exception)
        {
            _unavailable = true;
            return false;
        }
    }

    private static void Write(string path)
    {
        var samples = BuildSamples();
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        var dataBytes = samples.Length * sizeof(short);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);                       // PCM chunk size
        writer.Write((short)1);                 // PCM
        writer.Write((short)1);                 // mono
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short)); // byte rate
        writer.Write((short)sizeof(short));       // block align
        writer.Write((short)16);                  // bits per sample
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);
        foreach (var sample in samples)
        {
            writer.Write(sample);
        }
    }

    private static short[] BuildSamples()
    {
        var beepSamples = (int)(BeepSeconds * SampleRate);
        var gapSamples = (int)(GapSeconds * SampleRate);
        var total = (beepSamples + gapSamples) * BeepCount;
        var samples = new short[total];

        for (var beep = 0; beep < BeepCount; beep++)
        {
            var start = beep * (beepSamples + gapSamples);
            for (var i = 0; i < beepSamples; i++)
            {
                var t = i / (double)SampleRate;
                // A third harmonic makes a small laptop speaker sound louder at the same peak level.
                var tone = Math.Sin(2d * Math.PI * Frequency * t)
                    + 0.35d * Math.Sin(2d * Math.PI * Frequency * 3d * t);
                var envelope = Envelope(i, beepSamples);
                samples[start + i] = (short)Math.Clamp(tone * envelope * short.MaxValue, short.MinValue, short.MaxValue);
            }
        }

        // Normalise to just under full scale: the harmonic mix peaks below the sum of its parts, and
        // the alert is supposed to be as loud as a WAV can be without clipping.
        var peak = 0d;
        foreach (var sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample / (double)short.MaxValue));
        }
        if (peak > 0.0001d)
        {
            var gain = 0.97d / peak;
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (short)Math.Clamp(samples[i] * gain, short.MinValue, short.MaxValue);
            }
        }
        return samples;
    }

    /// <summary>Short fade in and out so each beep starts and ends without a click.</summary>
    private static double Envelope(int index, int length)
    {
        const double fade = 0.12d;
        var position = index / (double)Math.Max(1, length - 1);
        if (position < fade) return position / fade;
        if (position > 1d - fade) return (1d - position) / fade;
        return 1d;
    }
}
