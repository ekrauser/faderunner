using System.Globalization;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

// Choosing what a fader controls with its button. Holding the button starts it: the display
// shows what the fader has, and the button's light pulses. Each press shows the next thing it
// could have, holding again takes the one shown, and leaving it alone changes nothing. The
// lever stands still and does nothing until then. The board knows nothing of it: it is sent
// names to show, as at any other time.
public sealed partial class MixerEngine
{
    /// <summary>Left alone for this long, choosing ends with nothing changed.</summary>
    public static readonly TimeSpan PickTimeout = TimeSpan.FromSeconds(10);

    /// <summary>One thing a fader could have. A program's id is its executable.</summary>
    private readonly record struct Option(string Id, string Name, SlotKind Kind, bool Program);

    /// <param name="Level">Where the lever was, and stays.</param>
    private sealed record Pick(Option Shown, int Place, int Of, int Level, DateTimeOffset Until);

    private readonly Pick?[] picks = new Pick?[ProtocolConstants.Channels];

    /// <summary>
    /// A fader, 1 to 4, was given a source with its button, and it is in force. Whoever keeps
    /// the settings has to write it down: a source id, or <see cref="SourceIds.Programs"/>.
    /// </summary>
    public event Action<int, string>? FaderGiven;

    /// <summary>True while a fader's button is choosing what it controls.</summary>
    public bool IsPicking(int channel) => picks[channel] is not null;

    private void StartPick(int channel, DateTimeOffset now)
    {
        List<Option> options = OptionsFor(channel);
        int at = Math.Max(options.FindIndex(o => SameId(o.Id, CurrentId(channel))), 0);
        Show(channel, options, at, now);
    }

    private void NextPick(int channel, DateTimeOffset now)
    {
        // The list is made afresh: a program may have started or ended since the last press.
        List<Option> options = OptionsFor(channel);
        int at = options.FindIndex(o => SameId(o.Id, picks[channel]!.Shown.Id));
        Show(channel, options, (at + 1) % options.Count, now);
    }

    private void Show(int channel, List<Option> options, int at, DateTimeOffset now)
    {
        int level = picks[channel]?.Level ?? desired[channel].Level;
        picks[channel] = new Pick(options[at], at + 1, options.Count, level, now + PickTimeout);
        settling[channel] = null;
        moved[channel] = false;
        Rebuild(channel);
        Sync(channel);
    }

    private void TakePick(int channel, DateTimeOffset now)
    {
        Option chosen = picks[channel]!.Shown;
        if (!OptionsFor(channel).Any(o => SameId(o.Id, chosen.Id)))
        {
            NextPick(channel, now); // it ended while it was shown; the next one is offered
            return;
        }
        bool same = SameId(chosen.Id, CurrentId(channel));
        EndPick(channel);
        if (same)
        {
            return;
        }
        string had = settings.Faders.GetValueOrDefault(channel, SourceIds.Programs);
        string given = chosen.Program ? SourceIds.Programs : chosen.Id;
        // A setting this version does not know counts as programs, and is left as it is.
        bool changes = chosen.Program ? !TakesPrograms(channel) : !SameId(had, given);
        if (changes)
        {
            var faders = new Dictionary<int, string>(settings.Faders);
            faders.Remove(channel);
            if (given != SourceIds.Programs)
            {
                faders[channel] = given;
            }
            Configure(settings with { Faders = faders }, now);
        }
        if (chosen.Program)
        {
            PutOnFader(chosen.Id, channel, now);
        }
        log($"Fader {channel} was given \"{chosen.Name}\" with its button.");
        if (changes)
        {
            FaderGiven?.Invoke(channel, given);
        }
    }

    /// <summary>Back to what the fader has, said in full, with the lever where that is.</summary>
    private void EndPick(int channel)
    {
        if (picks[channel] is null)
        {
            return;
        }
        picks[channel] = null;
        ChangedHands(channel);
        Rebuild(channel);
        sent[channel] = null;
        Sync(channel);
    }

    /// <summary>
    /// What a fader can be given, in an order that stays put: programs with a sound session by
    /// name, the output, the microphone, the lights, any program, nothing. The settings' rules
    /// hold: an ignored program is not among them, nor one that is kept to another fader.
    /// </summary>
    private List<Option> OptionsFor(int channel)
    {
        List<Option> options = [.. programs.Values
            .Where(p => MayHave(channel, p.Id))
            .Select(p => new Option(p.Id, NameOf(p), SlotKind.Program, true))
            .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(o => o.Id, StringComparer.OrdinalIgnoreCase)];
        foreach (IFaderSource source in new IFaderSource[] { output, mic }.Concat(sources.Values
            .Where(s => SourceIds.IsLight(s.Id))
            .OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.OrdinalIgnoreCase)))
        {
            // One that is out of reach is offered only to the fader that has it.
            if (source.State is not null || SameId(source.Id, CurrentId(channel)))
            {
                options.Add(new Option(source.Id, NameOf(source), source.Kind, false));
            }
        }
        string now = CurrentId(channel);
        if (SourceIds.IsLight(now) && !options.Exists(o => SameId(o.Id, now)))
        {
            options.Add(new Option(now, settings.Names.GetValueOrDefault(now, now), SlotKind.Light, false));
        }
        // With a program on the fader this would change nothing.
        if (!TakesPrograms(channel) || now == SourceIds.Programs)
        {
            options.Add(new Option(SourceIds.Programs, "Programs", SlotKind.Program, false));
        }
        options.Add(new Option(SourceIds.Nothing, "Nothing", SlotKind.Program, false));
        return options;
    }

    /// <summary>What a fader has: a program, a source, nothing, or "programs" while none is on it.</summary>
    private string CurrentId(int channel) => TakesPrograms(channel)
        ? allocator.Slots[channel - 1] ?? SourceIds.Programs
        : settings.Faders[channel];

    private bool MayHave(int channel, string key)
    {
        if (allocator.IsIgnored(key))
        {
            return false;
        }
        foreach (var (pinned, fader) in settings.Pins)
        {
            if (SameId(pinned, key))
            {
                return fader == channel;
            }
        }
        return !settings.Pins.Values.Contains(channel);
    }

    private string NameOf(IFaderSource source) =>
        settings.Names.TryGetValue(source.Id, out string? given) && !string.IsNullOrWhiteSpace(given)
            ? given
            : source.State?.Name ?? source.Title;

    /// <summary>The second line. Short enough to stand still: a longer one scrolls through the display.</summary>
    private static string HintOf(Pick pick) => string.Create(
        CultureInfo.InvariantCulture, $"{pick.Place}/{pick.Of}  {(pick.Of > 9 ? "Hold: set" : "Hold to set")}");

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
