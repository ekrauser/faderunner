using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Settings;

/// <summary>
/// What config.json holds. Every key may be left out:
/// { "pins": { "discord.exe": 1 }, "ignore": [ "someapp.exe" ],
///   "faders": { "4": "microphone" }, "names": { "vodka.exe": "Vodka" },
///   "ledBrightness": 60, "ledMuted": "on", "ledLive": "off", "ledLiveBrightness": 20, "meters": true,
///   "nowPlaying": true }
/// A pin gives a program a fader of its own, 1 to 4; nothing else is put on a pinned fader.
/// "faders" gives a fader something that is not a program: "output", "microphone", "nothing",
/// or a light by its Home Assistant entity ID, "light.desk".
/// "names" is what a display shows instead of a program's own name; "output" and "microphone" can be named too.
/// "ledMuted" and "ledLive" are what a button's light does while its channel is muted and
/// while it is not: "on", "off", "slow", "fast" or "pulse".
/// "nowPlaying" false keeps what a program is playing off its display.
/// "homeAssistant" is where the MQTT broker is and the login to it:
/// { "broker": "broker.example", "port": 8883, "login": "faderunner" }. The password is never here.
/// "midi" is what the Controls mode sends: a MIDI channel, and for each control a name and the
/// controller numbers of its lever and its button. Control 5 is on the master fader:
/// { "channel": 16, "controls": { "1": { "name": "Drive", "lever": 20, "button": 25 } } }
/// </summary>
public sealed record AppSettings
{
    public IReadOnlyDictionary<string, int> Pins { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Ignore { get; init; } = [];

    /// <summary>Fader, 1 to 4, to a source id. One that is not listed takes programs.</summary>
    public IReadOnlyDictionary<int, string> Faders { get; init; } = new Dictionary<int, string>();

    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public LedLook Led { get; init; } = LedLook.Default;

    public bool Meters { get; init; } = true;

    public bool NowPlaying { get; init; } = true;

    public HomeSettings Home { get; init; } = new();

    public MidiSettings Midi { get; init; } = new();

    public MixerSettings ToMixer() => new()
    {
        Pins = Pins,
        Ignored = Ignore,
        Faders = Faders,
        Names = Names,
        Led = Led,
        Meters = Meters,
        NowPlaying = NowPlaying,
    };

    // ---- Changes, as a window makes them --------------------------------------------

    /// <summary>A program's rule: a fader of its own (1 to 4), or 0 for none. Either way it is no longer ignored.</summary>
    public AppSettings WithPin(string key, int fader)
    {
        var pins = new Dictionary<string, int>(Pins, StringComparer.OrdinalIgnoreCase);
        pins.Remove(key);
        if (fader is >= 1 and < ProtocolConstants.Channels)
        {
            pins[key] = fader;
        }
        return this with { Pins = pins, Ignore = Ignore.Where(k => !Same(k, key)).ToArray() };
    }

    /// <summary>A program that never gets a fader. Its pin, if it had one, goes.</summary>
    public AppSettings WithIgnored(string key) => WithPin(key, 0) with
    {
        Ignore = [.. Ignore.Where(k => !Same(k, key)), key],
    };

    /// <summary>What a fader, 1 to 4, has: a source id, a light's among them, or <see cref="SourceIds.Programs"/>.</summary>
    public AppSettings WithFader(int fader, string source)
    {
        var faders = new Dictionary<int, string>(Faders);
        faders.Remove(fader);
        if (source != SourceIds.Programs)
        {
            faders[fader] = source;
        }
        return this with { Faders = faders };
    }

    /// <summary>The name a display shows; empty puts back the source's own.</summary>
    public AppSettings WithName(string id, string name)
    {
        var names = new Dictionary<string, string>(Names, StringComparer.OrdinalIgnoreCase);
        names.Remove(id);
        if (!string.IsNullOrWhiteSpace(name))
        {
            names[id] = Codec.CleanName(name.Trim());
        }
        return this with { Names = names };
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Where Home Assistant's MQTT broker is, and who the app is to it. The connection is always
/// TLS. The password is not a setting: it is kept apart, encrypted, and never in this file.
/// </summary>
/// <param name="Broker">The broker's name or address. Empty: lights are not set up.</param>
/// <param name="Login">A login of the broker's own. Empty: none is sent.</param>
public sealed record HomeSettings(string Broker = "", int Port = HomeSettings.DefaultPort, string Login = "")
{
    /// <summary>The port for MQTT over TLS.</summary>
    public const int DefaultPort = 8883;

    public bool IsSet => Broker.Length > 0;
}
