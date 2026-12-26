using Faderunner.Core.Lights;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App.Ui;

internal enum SourceGroup
{
    Program,
    Light,
    Windows,
}

/// <summary>Something that can be on a fader.</summary>
/// <param name="Id">A program's key, a light's entity ID, or one of <see cref="SourceIds"/>.</param>
/// <param name="Live">It is there now: a program that runs, a light that is offered, a device Windows has.</param>
internal sealed record MapSource(SourceGroup Group, string Id, string Name, string State, bool Live);

/// <summary>How a source and a fader are joined.</summary>
internal enum WireKind
{
    /// <summary>The program took the first free fader, or was put there for now.</summary>
    Automatic,

    /// <summary>Settings keep it there.</summary>
    Fixed,

    /// <summary>Settings keep the fader for it, and it is not there now.</summary>
    Waiting,
}

internal sealed record MapWire(SourceGroup Group, string Id, int Fader, WireKind Kind);

/// <summary>
/// What the Faders page shows, worked out from what the mixer and the settings say, and what
/// a line dropped on a fader changes. It decides nothing of its own: a drop is one of the
/// changes the buttons make.
/// </summary>
internal sealed class FaderMap(MixerSnapshot mixer, AppSettings settings, LightsSnapshot lights)
{
    private readonly Dictionary<string, ProgramView> running = mixer.Programs.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);

    public ProgramView? Running(string key) => running.GetValueOrDefault(key);

    /// <summary>The fader a program is kept on, or 0.</summary>
    public int Pin(string key) => settings.Pins.Where(p => Same(p.Key, key)).Select(p => p.Value).FirstOrDefault();

    public bool Ignored(string key) => settings.Ignore.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>What settings give a fader, 1 to 4.</summary>
    public string Setting(int fader) => settings.Faders.GetValueOrDefault(fader, SourceIds.Programs);

    /// <summary>Everything that can be on a fader: programs, then Windows' two devices, then lights by area.</summary>
    public IReadOnlyList<MapSource> Sources()
    {
        var all = new List<MapSource>();
        // The running ones, then those that only have a rule.
        IEnumerable<string> ruled = settings.Pins.Keys.Concat(settings.Ignore).Distinct(StringComparer.OrdinalIgnoreCase).Where(k => !running.ContainsKey(k)).Order();
        foreach (string key in mixer.Programs.Select(p => p.Key).Concat(ruled))
        {
            ProgramView? program = Running(key);
            all.Add(new MapSource(
                SourceGroup.Program, key, settings.Names.GetValueOrDefault(key) ?? program?.Name ?? key,
                program is null ? "Not running" : Ignored(key) ? "Never" : program.Playing ? "Playing" : "Silent", program is not null));
        }
        all.Add(new MapSource(SourceGroup.Windows, SourceIds.Output, mixer.OutputName ?? "Output volume", "Output", mixer.OutputName is not null));
        all.Add(new MapSource(SourceGroup.Windows, SourceIds.Microphone, mixer.MicName ?? "Microphone", "Input", mixer.MicName is not null));
        foreach (LightInfo light in lights.Lights)
        {
            string on = light.On ? "on" : "off";
            all.Add(new MapSource(SourceGroup.Light, light.Id, settings.Names.GetValueOrDefault(light.Id) ?? light.Name,
                light.Area is null ? "Light, " + on : $"{light.Area}, {on}", true));
        }
        // A light that has a fader and is not offered now is still shown, or its line would come from nowhere.
        foreach (string id in settings.Faders.OrderBy(f => f.Key).Select(f => f.Value).Where(SourceIds.IsLight).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!lights.Lights.Any(light => Same(light.Id, id)))
            {
                all.Add(new MapSource(SourceGroup.Light, id, id, "Not there now", false));
            }
        }
        return all;
    }

    /// <summary>The lines, by fader.</summary>
    public IReadOnlyList<MapWire> Wires()
    {
        var all = new List<MapWire>();
        for (int fader = 1; fader < ProtocolConstants.Channels; fader++)
        {
            string setting = Setting(fader);
            if (SourceIds.IsLight(setting))
            {
                bool there = lights.Lights.Any(light => Same(light.Id, setting));
                all.Add(new MapWire(SourceGroup.Light, setting, fader, there ? WireKind.Fixed : WireKind.Waiting));
            }
            else if (setting is SourceIds.Output or SourceIds.Microphone)
            {
                bool there = (setting == SourceIds.Output ? mixer.OutputName : mixer.MicName) is not null;
                all.Add(new MapWire(SourceGroup.Windows, setting, fader, there ? WireKind.Fixed : WireKind.Waiting));
            }
            else if (setting == SourceIds.Programs)
            {
                foreach (ProgramView program in mixer.Programs.Where(p => p.Fader == fader))
                {
                    all.Add(new MapWire(SourceGroup.Program, program.Key, fader, Pin(program.Key) == fader ? WireKind.Fixed : WireKind.Automatic));
                }
                foreach (string key in settings.Pins.Where(p => p.Value == fader && Running(p.Key)?.Fader != fader).Select(p => p.Key).Order())
                {
                    all.Add(new MapWire(SourceGroup.Program, key, fader, WireKind.Waiting));
                }
            }
        }
        all.Add(new MapWire(SourceGroup.Windows, mixer.MasterIsMic ? SourceIds.Microphone : SourceIds.Output, ProtocolConstants.MasterChannel, WireKind.Automatic));
        return all;
    }

    /// <summary>Whether a source may be put on a fader by hand. A program goes only where the mixer would let it.</summary>
    public bool May(MapSource source, int fader)
    {
        if (fader == ProtocolConstants.MasterChannel)
        {
            return source.Group == SourceGroup.Windows && source.Live;
        }
        if (source.Group != SourceGroup.Program)
        {
            return true;
        }
        if (Setting(fader) != SourceIds.Programs || Ignored(source.Id))
        {
            return false;
        }
        // One with a fader of its own takes its rule along; any other goes where it may be.
        return Pin(source.Id) > 0 || Running(source.Id) is ProgramView program && program.MayUse[fader - 1];
    }

    /// <summary>The fader, 1 to 4, that settings give a light or a device, or 0.</summary>
    public int GivenTo(string id) =>
        Enumerable.Range(1, ProtocolConstants.Channels - 1).FirstOrDefault(fader => Same(Setting(fader), id));

    /// <summary>The change of the settings that puts a light or a device on a fader, and takes it off the one it leaves.</summary>
    /// <param name="from">The fader it leaves, or anything that is not 1 to 4 for none.</param>
    /// <param name="to">The fader it goes to, or 0 to only leave.</param>
    public static AppSettings Given(AppSettings settings, string id, int from, int to)
    {
        if (from is >= 1 and < ProtocolConstants.Channels && Same(settings.Faders.GetValueOrDefault(from, SourceIds.Programs), id))
        {
            settings = settings.WithFader(from, SourceIds.Programs);
        }
        return to is >= 1 and < ProtocolConstants.Channels ? settings.WithFader(to, id) : settings;
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
