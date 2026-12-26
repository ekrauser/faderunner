using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Lights;

/// <summary>
/// One Home Assistant light as something a fader controls: the lever is its brightness, the
/// button turns it on and off, and "muted" means off.
///
/// What it shows is what Home Assistant last said, never what the hand asked for: a command
/// may be lost or not obeyed, and the lever then goes to what the light really did.
/// </summary>
public sealed class LightSource : IFaderSource
{
    private readonly record struct Command(bool On, int? Brightness);

    private readonly HomeAssistantLights home;
    private string title;

    // The last brightness it was seen lit at, 1 to 255: where the lever rests while it is off,
    // and what the button turns it on at.
    private int? lastLit;

    // It was turned off by pulling the lever to the bottom, and the lever stays there.
    private bool atBottom;

    // What the hand last asked for, and the lever's place then if it asked for a brightness.
    private Command? asked;
    private int askedLevel;
    private DateTimeOffset askedAt;

    // What still has to be sent, and when the next command may go.
    private Command? pending;
    private DateTimeOffset nextSend = DateTimeOffset.MinValue;

    internal LightSource(HomeAssistantLights home, string id)
    {
        this.home = home;
        Id = id;
        title = id;
    }

    public string Id { get; }

    public string Title => title;

    public SlotKind Kind => SlotKind.Light;

    public SourceState? State { get; private set; }

    public TimeSpan Settle => HomeAssistantLights.Settle;

    public event Action? Changed;

    /// <summary>As Home Assistant last described it, or null while it cannot be reached.</summary>
    internal LightInfo? Info { get; private set; }

    /// <summary>The lever moved. To the bottom is off; anywhere else is a brightness, and on.</summary>
    public void SetVolume(double volume)
    {
        if (Info is not LightInfo info || State is not SourceState state)
        {
            return;
        }
        int level = ProtocolConstants.ToLevel(volume);
        bool lit = Lit(info);
        if (!info.Dimmable)
        {
            // It can only be switched: on in the upper half of the lever's travel.
            bool on = level >= ProtocolConstants.MaxLevel / 2;
            if (on != lit)
            {
                Ask(new Command(on, null), level);
            }
            return;
        }
        if (level == 0)
        {
            if (lit)
            {
                atBottom = true;
                Ask(new Command(false, null), level);
            }
            return;
        }
        if (!lit && Math.Abs(level - ProtocolConstants.ToLevel(state.Volume)) < HomeAssistantLights.WakeTravel)
        {
            return; // a hand resting on the lever of a light that is off has not moved it
        }
        int brightness = ToBrightness(level);
        if (!Fresh && info.On && info.Brightness == brightness)
        {
            return; // a hand that came and went without moving the lever
        }
        Ask(new Command(true, brightness), level);
    }

    /// <summary>The button: off, or on at the brightness it last had.</summary>
    public void SetMuted(bool muted)
    {
        if (Info is not LightInfo info)
        {
            return;
        }
        // One never seen lit is turned on as it is, and comes on at whatever it chooses.
        Ask(muted ? new Command(false, null) : new Command(true, info.Dimmable ? lastLit : null), level: -1);
    }

    /// <summary>What Home Assistant says now, or null if the light is not in its list.</summary>
    internal void Hear(LightInfo? info)
    {
        Info = info;
        SourceState? before = State;
        if (info is null)
        {
            State = null;
            asked = null;
            pending = null;
        }
        else
        {
            title = info.Name;
            if (info.On && !(Fresh && asked is { On: false }))
            {
                // On, and not as the late answer to a brightness the hand passed on its way
                // down to off: the lever goes with the light again.
                atBottom = false;
            }
            if (info.On && info.Dimmable)
            {
                lastLit = info.Brightness ?? lastLit;
            }
            State = new SourceState(info.Name, Volume(info), !info.On);
        }
        if (State != before)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Sends what is waiting, if a command may go now.</summary>
    internal void Flush()
    {
        if (pending is Command command && home.Clock >= nextSend)
        {
            pending = null;
            nextSend = home.Clock + HomeAssistantLights.CommandInterval;
            home.Send(Id, command.On, command.Brightness);
        }
    }

    private double Volume(LightInfo info)
    {
        if (!info.Dimmable)
        {
            return info.On ? 1.0 : 0.0;
        }
        if (!info.On)
        {
            // Off has no brightness. The lever stays where the light was last lit, or at the
            // bottom if that is where a hand put it, or if it has never been seen lit.
            return atBottom ? 0.0 : (lastLit ?? 0) / 255.0;
        }
        // Some lights are on with no brightness, in an effect for example: the last one known, or the top.
        int brightness = info.Brightness ?? lastLit ?? 255;
        if (asked is { On: true, Brightness: int wanted } && wanted == brightness && askedLevel > 0)
        {
            // It did what the hand asked. The lever has 1000 places and the light 255: said as
            // the lever's own place, so that the motor does not move it by the difference.
            return ProtocolConstants.ToVolume(askedLevel);
        }
        return brightness / 255.0;
    }

    /// <summary>
    /// Whether the light is on, as the hand sees it: for a moment after a command it is what
    /// was asked for, because the answer may not be in yet.
    /// </summary>
    private bool Lit(LightInfo info) => Fresh && asked is Command command ? command.On : info.On;

    /// <summary>The hand's last word is so new that the light's answer to it may not be in yet.</summary>
    private bool Fresh => asked is not null && home.Clock - askedAt < HomeAssistantLights.Settle;

    /// <summary>At most one command in <see cref="HomeAssistantLights.CommandInterval"/>, and always the last one asked for.</summary>
    private void Ask(Command command, int level)
    {
        bool again = Fresh && asked == command && command.Brightness is not null;
        asked = command;
        askedLevel = level;
        askedAt = home.Clock;
        if (again)
        {
            return; // the same brightness again: the lever has 1000 places and the light 255
        }
        pending = command;
        Flush();
    }

    private static int ToBrightness(int level) =>
        Math.Clamp((int)Math.Round(level * 255.0 / ProtocolConstants.MaxLevel, MidpointRounding.AwayFromZero), 1, 255);
}
