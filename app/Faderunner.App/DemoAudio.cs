using System.Diagnostics;
using Faderunner.Core.Mixing;

namespace Faderunner.App;

/// <summary>Programs, volumes and meters that do not exist, for --demo. Nothing here reaches Windows.</summary>
internal sealed class DemoAudio(Worker worker, bool silent) : IAudioBackend
{
    private sealed record Item(string Key, string Name, double Volume, bool Muted, bool Active, double Loudness, double Tempo);

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<string, Item> programs = new Item[]
    {
        new("firefox.exe", "Firefox", 0.80, false, true, 0.55, 1.9),
        new("spotify.exe", "Spotify", 0.62, false, true, 0.85, 2.3),
        new("discord.exe", "Discord", 0.45, true, false, 0.0, 1.0),
        new("tidewater.exe", "Tidewater", 0.30, false, true, 0.70, 1.3),
        new("vlc.exe", "VLC media player", 1.00, true, false, 0.0, 1.0),
    }.ToDictionary(item => item.Key);

    private double master = 0.72;
    private bool masterMuted;
    private double mic = 0.58;
    private bool micMuted;

    public event Action<AudioEvent>? Changed;

    public void Start()
    {
        Changed?.Invoke(new MasterChanged(master, masterMuted, "Speakers"));
        Changed?.Invoke(new MicChanged(mic, micMuted, "Desk microphone"));
        foreach (Item item in programs.Values)
        {
            // Every one has played at some time, so the first four have a fader.
            Changed?.Invoke(new AppChanged(item.Key, item.Name, item.Volume, item.Muted, true));
        }
        foreach (Item item in programs.Values)
        {
            Report(item.Key);
        }
    }

    public void Prune()
    {
    }

    public void SetMasterVolume(double volume)
    {
        master = volume;
        Later(() => new MasterChanged(master, masterMuted, "Speakers"));
    }

    public void SetMasterMute(bool muted)
    {
        masterMuted = muted;
        Later(() => new MasterChanged(master, masterMuted, "Speakers"));
    }

    public void SetMicVolume(double volume)
    {
        mic = volume;
        Later(() => new MicChanged(mic, micMuted, "Desk microphone"));
    }

    public void SetMicMute(bool muted)
    {
        micMuted = muted;
        Later(() => new MicChanged(mic, micMuted, "Desk microphone"));
    }

    public void SetAppVolume(string key, double volume)
    {
        programs[key] = programs[key] with { Volume = volume };
        worker.Post(() => Report(key));
    }

    public void SetAppMute(string key, bool muted)
    {
        programs[key] = programs[key] with { Muted = muted };
        worker.Post(() => Report(key));
    }

    public MeterReading ReadMeters()
    {
        if (silent)
        {
            return MeterReading.Silent;
        }
        double t = clock.Elapsed.TotalSeconds;
        var peaks = programs.Values.Where(p => p.Active).ToDictionary(
            p => p.Key,
            p => new StereoPeak(Beat(t, p, 0.0) * p.Volume, Beat(t, p, 0.35) * p.Volume));
        double left = peaks.Values.Max(p => p.Left) * master;
        double right = peaks.Values.Max(p => p.Right) * master;
        double voice = 0.12 + 0.1 * Math.Sin(t * 3.1);
        return new MeterReading(new StereoPeak(left, right), new StereoPeak(voice, voice), peaks);
    }

    public void Dispose()
    {
    }

    /// <summary>Something that rises on a beat and dies away, a little different on each side.</summary>
    private static double Beat(double t, Item item, double side)
    {
        double phase = (t * item.Tempo + side * 0.2) % 1.0;
        double swell = 0.7 + 0.3 * Math.Sin(t * 0.7 * item.Tempo + side * 4);
        return Math.Clamp(item.Loudness * swell * (0.35 + 0.65 * Math.Exp(-3.2 * phase)), 0.0, 1.0);
    }

    private void Report(string key)
    {
        Item item = programs[key];
        Changed?.Invoke(new AppChanged(item.Key, item.Name, item.Volume, item.Muted, item.Active));
    }

    private void Later(Func<AudioEvent> report) => worker.Post(() => Changed?.Invoke(report()));
}
