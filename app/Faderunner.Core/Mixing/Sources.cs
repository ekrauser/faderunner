using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>
/// What a fader's source says about itself. Volume is 0.0 to 1.0: for a light, its
/// brightness. Muted, for a light, is off, and for a MIDI controller, that its button is on.
/// </summary>
public readonly record struct SourceState(string Name, double Volume, bool Muted);

/// <summary>
/// Something a fader can control: a Windows program, the output device, the microphone, a
/// light. The engine shows its state on a fader and passes on what the hand does.
///
/// The state can come from anywhere and at any time, such as a message from an MQTT broker
/// that arrives before a fader has the source, after it, or while a hand is on the fader. The
/// commands are one-way: nothing waits for an answer. Everything here is called on the
/// engine's thread and <see cref="Changed"/> has to be raised on it, so a source that hears
/// from the outside on another thread queues its work first.
/// </summary>
public interface IFaderSource
{
    /// <summary>Names it in the settings file: "output", "microphone", a program's executable, a light's entity ID.</summary>
    string Id { get; }

    /// <summary>What it is. It decides what the button's light marks and what the display says.</summary>
    SlotKind Kind => SlotKind.Program;

    /// <summary>What to call it when it has no state to take a name from.</summary>
    string Title { get; }

    /// <summary>
    /// The last state heard, or null while there is none to show: not heard from yet, or out
    /// of reach. A fader whose source has no state is empty: it parks at 0 and does nothing.
    /// </summary>
    SourceState? State { get; }

    /// <summary>How loud it is now, for the level meter. A source with no sound leaves it at zero.</summary>
    StereoPeak Peak => default;

    /// <summary>A second line for the display, or empty.</summary>
    string Text => string.Empty;

    /// <summary>
    /// How long after a hand's last word an older state may still come in. For that long the
    /// fader stays where the hand left it, whatever the source reports, and then goes to what
    /// the source says. Zero for Windows, which answers at once.
    /// </summary>
    TimeSpan Settle => TimeSpan.Zero;

    /// <summary>The state is different from what it was.</summary>
    event Action? Changed;

    void SetVolume(double volume);

    void SetMuted(bool muted);

    /// <summary>
    /// A hand went on the fader that has this source, or came off it, and the same for the
    /// window's hand. Let go is also said when the fader is given to something else.
    /// </summary>
    void SetTouched(bool touched)
    {
    }
}

/// <summary>What a mode did with a button that was pressed.</summary>
public enum PressResult
{
    /// <summary>Nothing: it means what it means on any fader.</summary>
    NotTaken,
    Taken,
    /// <summary>
    /// The faders stand for something else from here. A hand that is on one was put there for
    /// what it had before, and has to touch it again.
    /// </summary>
    NewHands,
}

/// <summary>
/// A mode that takes over all five faders, MIDI for example: a source for each, the master
/// first. While it is on, the ordinary mixer goes on out of sight and is shown as it then is
/// when the mode ends.
/// </summary>
public sealed class DedicatedMode
{
    public DedicatedMode(string id, string name, IReadOnlyList<IFaderSource?> faders)
    {
        if (faders.Count != ProtocolConstants.Channels)
        {
            throw new ArgumentException("A dedicated mode has something, or null, for each fader", nameof(faders));
        }
        Id = id;
        Name = name;
        Faders = faders;
    }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<IFaderSource?> Faders { get; }

    /// <summary>
    /// It is no use without the board, since what it works is reached through the board: it
    /// cannot be switched to while there is none, and its faders are empty if the board goes.
    /// </summary>
    public bool NeedsBoard { get; init; }

    /// <summary>
    /// Asked first about every press of a button, the channel and whether it was a long one,
    /// on an empty fader too.
    /// </summary>
    public Func<int, bool, PressResult>? Pressed { get; init; }
}
