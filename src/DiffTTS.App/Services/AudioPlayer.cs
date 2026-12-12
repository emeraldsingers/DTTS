using SDL3;
using Serilog;

namespace DiffTTS.App.Services;

/// <summary>Plays one mono float buffer at a time through SDL3 (the audio backend OpenUtau uses).</summary>
public sealed class AudioPlayer : IDisposable
{
    private readonly bool ready;
    private IntPtr stream;
    private int sampleRate;
    private int totalBytes;

    public AudioPlayer()
    {
        ready = SDL.Init(SDL.InitFlags.Audio);
        if (!ready)
        {
            Log.Error("SDL audio failed to start: {Error}", SDL.GetError());
        }
    }

    public bool IsPlaying => stream != IntPtr.Zero && SDL.GetAudioStreamQueued(stream) > 0;

    public bool IsPaused { get; private set; }

    /// <summary>Pauses or resumes the current buffer; the queued data stays, so <see cref="Position"/> holds still.</summary>
    public void TogglePause()
    {
        if (stream == IntPtr.Zero)
        {
            return;
        }
        IsPaused = !IsPaused;
        if (IsPaused)
        {
            SDL.PauseAudioStreamDevice(stream);
        }
        else
        {
            SDL.ResumeAudioStreamDevice(stream);
        }
    }

    /// <summary>Seconds played since the last <see cref="Play"/>.</summary>
    public double Position => stream == IntPtr.Zero || sampleRate == 0 ? 0 : (totalBytes - SDL.GetAudioStreamQueued(stream)) / (double)sizeof(float) / sampleRate;

    public void Play(float[] samples, int rate)
    {
        Stop();
        IsPaused = false;
        if (!ready || samples.Length == 0)
        {
            return;
        }
        var spec = new SDL.AudioSpec
        {
            Format = BitConverter.IsLittleEndian ? SDL.AudioFormat.AudioF32LE : SDL.AudioFormat.AudioF32BE,
            Channels = 1,
            Freq = rate,
        };
        stream = SDL.OpenAudioDeviceStream(SDL.AudioDeviceDefaultPlayback, in spec, null!, IntPtr.Zero);
        if (stream == IntPtr.Zero)
        {
            Log.Error("Could not open the audio device: {Error}", SDL.GetError());
            return;
        }
        var bytes = new byte[samples.Length * sizeof(float)];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        SDL.PutAudioStreamData(stream, bytes, bytes.Length);
        SDL.FlushAudioStream(stream);
        sampleRate = rate;
        totalBytes = bytes.Length;
        SDL.ResumeAudioStreamDevice(stream);
    }

    public void Stop()
    {
        if (stream != IntPtr.Zero)
        {
            SDL.DestroyAudioStream(stream);
            stream = IntPtr.Zero;
        }
        IsPaused = false;
    }

    public void Dispose()
    {
        Stop();
        if (ready)
        {
            SDL.QuitSubSystem(SDL.InitFlags.Audio);
        }
    }
}
