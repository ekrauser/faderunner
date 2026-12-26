using System.Text;
using System.Text.Json;
using Faderunner.Core.Mixing;

namespace Faderunner.Core.Lights;

/// <summary>One light as Home Assistant last described it.</summary>
/// <param name="Id">Its entity ID, "light.desk".</param>
/// <param name="Area">The room it is in, or null if it has none.</param>
/// <param name="Brightness">1 to 255 as Home Assistant counts it; null while off, and for some lights while on.</param>
/// <param name="Dimmable">False for one that can only be switched.</param>
public sealed record LightInfo(string Id, string Name, string? Area, bool On, int? Brightness, bool Dimmable);

/// <summary>What there is to say about the lights, taken at one moment and safe to read on any thread.</summary>
/// <param name="Connected">The broker is there.</param>
/// <param name="Heard">A list has come from Home Assistant and is not too old.</param>
/// <param name="Problem">What is wrong with what Home Assistant sends, or null.</param>
/// <param name="Lights">The lights that can be reached, by area and then by name.</param>
public sealed record LightsSnapshot(bool Connected, bool Heard, string? Problem, IReadOnlyList<LightInfo> Lights)
{
    public static readonly LightsSnapshot None = new(false, false, null, []);
}

/// <summary>
/// Home Assistant's lights, as docs/home-assistant.md has them: it reads the list Home
/// Assistant sends, keeps a source for each light that a fader can be given, and writes the
/// commands for what a hand does. Three topics: the app asks for the list on
/// <see cref="AskTopic"/>, Home Assistant sends every offered light in one message on
/// <see cref="ListTopic"/>, and the app sets one light with a message on <see cref="SetTopic"/>.
///
/// There is no network in here. Whoever holds the connection says when it comes and goes,
/// hands over what arrives and sends what this publishes. Everything is called on the
/// engine's thread: a connection that hears from the broker on another queues its work.
/// </summary>
public sealed class HomeAssistantLights
{
    public const string AskTopic = "faderunner/ask";
    public const string ListTopic = "faderunner/lights";
    public const string SetTopic = "faderunner/lights/set";

    /// <summary>Home Assistant sends the list once a minute. With none for this long the lights are gone.</summary>
    public static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(3);

    /// <summary>A light is sent at most one command in this time: five a second.</summary>
    public static readonly TimeSpan CommandInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// For this long after a hand's last word, what the light reports may still be the answer
    /// to an earlier one. Not measured on a light yet.
    /// </summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How far a lever has to be from where it rests, of 1000, before it turns on a light that
    /// is off. A hand that only rests on the lever does not light the room. Not measured on a
    /// fader yet.
    /// </summary>
    public const int WakeTravel = 20;

    /// <summary>A source stays for good once made, so a broker that sends nonsense is not followed for ever.</summary>
    public const int MaxLights = 64;

    private const int MaxIdLength = 100;

    private readonly Action<string, string> publish;
    private readonly Action<string> log;
    private readonly Dictionary<string, LightSource> sources = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? listAt;
    private bool full;

    /// <param name="publish">Sends a payload to a topic. Called on the engine's thread; it must not wait.</param>
    public HomeAssistantLights(Action<string, string> publish, Action<string>? log = null)
    {
        this.publish = publish;
        this.log = log ?? (_ => { });
    }

    /// <summary>A light was heard of for the first time. Give it to the engine with AddSource.</summary>
    public event Action<IFaderSource>? Added;

    /// <summary>What <see cref="Snapshot"/> returns is different.</summary>
    public event Action? Changed;

    public bool Connected { get; private set; }

    /// <summary>A list has come and is not too old.</summary>
    public bool Heard => listAt is not null;

    /// <summary>What is wrong with what Home Assistant sends, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The time of the last call that brought one.</summary>
    internal DateTimeOffset Clock { get; private set; } = DateTimeOffset.MinValue;

    public LightsSnapshot Snapshot() => new(
        Connected,
        Heard,
        Problem,
        sources.Values
            .Select(source => source.Info)
            .OfType<LightInfo>()
            .OrderBy(light => light.Area is null) // those with no room last
            .ThenBy(light => light.Area, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(light => light.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(light => light.Id, StringComparer.Ordinal)
            .ToArray());

    // ---- From the connection --------------------------------------------------------

    /// <summary>The broker is there, and the list topic is subscribed to.</summary>
    public void OnConnected(DateTimeOffset now)
    {
        Clock = now;
        Connected = true;
        listAt = null;
        publish(AskTopic, string.Empty);
        Changed?.Invoke();
    }

    /// <summary>The broker is gone: so are the lights, at once.</summary>
    public void OnDisconnected(DateTimeOffset now)
    {
        Clock = now;
        Connected = false;
        Forget();
        Changed?.Invoke();
    }

    public void OnMessage(string topic, ReadOnlySpan<byte> payload, DateTimeOffset now)
    {
        Clock = now;
        if (topic != ListTopic || !Connected)
        {
            return;
        }
        if (!TryRead(payload, out List<LightInfo> lights, out string? problem))
        {
            // What there was stays as it was. If this goes on, the lights go when the last good list is too old.
            Say(problem);
            Changed?.Invoke();
            return;
        }
        Say(null);
        listAt = now;

        var listed = new HashSet<LightSource>();
        foreach (LightInfo light in lights)
        {
            if (!sources.TryGetValue(light.Id, out LightSource? source))
            {
                if (sources.Count >= MaxLights)
                {
                    if (!full)
                    {
                        full = true;
                        log($"Home Assistant has offered more than {MaxLights} lights since the app started; the rest are left out.");
                    }
                    continue;
                }
                source = new LightSource(this, light.Id);
                sources.Add(light.Id, source);
                Added?.Invoke(source);
            }
            if (listed.Add(source))
            {
                source.Hear(light);
            }
        }
        foreach (LightSource source in sources.Values)
        {
            if (!listed.Contains(source))
            {
                // It lost its label, or it cannot be reached.
                source.Hear(null);
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Call often: sends the commands that were held back, and notices a list that is overdue.</summary>
    public void Tick(DateTimeOffset now)
    {
        Clock = now;
        if (!Connected)
        {
            return;
        }
        if (listAt is DateTimeOffset last && now - last > ListTimeout)
        {
            log($"No list of lights from Home Assistant for {ListTimeout.TotalMinutes:0} minutes; the lights are gone until one comes.");
            Forget();
            Changed?.Invoke();
            return;
        }
        foreach (LightSource source in sources.Values)
        {
            source.Flush();
        }
    }

    // ---- For the sources ------------------------------------------------------------

    internal void Send(string id, bool on, int? brightness)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("id", id);
            json.WriteBoolean("on", on);
            if (on && brightness is int value)
            {
                json.WriteNumber("brightness", value);
            }
            json.WriteEndObject();
        }
        publish(SetTopic, Encoding.UTF8.GetString(buffer.ToArray()));
    }

    // ---- Internals ------------------------------------------------------------------

    private void Forget()
    {
        listAt = null;
        foreach (LightSource source in sources.Values)
        {
            source.Hear(null);
        }
    }

    private void Say(string? problem)
    {
        if (problem != Problem)
        {
            Problem = problem;
            if (problem is not null)
            {
                log(problem);
            }
        }
    }

    /// <summary>
    /// {"lights":[{"id":"light.desk","name":"Desk","area":"Loft","on":true,"brightness":128,"dimmable":true}]}.
    /// An entry that is not a light with an entity ID is left out; anything else wrong and the whole list is refused.
    /// </summary>
    private static bool TryRead(ReadOnlySpan<byte> payload, out List<LightInfo> lights, out string? problem)
    {
        lights = [];
        problem = null;
        try
        {
            var reader = new Utf8JsonReader(payload);
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("lights", out JsonElement list)
                || list.ValueKind != JsonValueKind.Array)
            {
                problem = "Home Assistant's list of lights is not in the form the app reads: it has no \"lights\".";
                return false;
            }
            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("id", out JsonElement idValue)
                    || idValue.ValueKind != JsonValueKind.String
                    || idValue.GetString() is not string id
                    || !IsEntityId(id))
                {
                    continue;
                }
                string name = Text(item, "name") is { Length: > 0 } given ? given : id;
                string? area = Text(item, "area") is { Length: > 0 } room ? room : null;
                bool on = item.TryGetProperty("on", out JsonElement onValue) && onValue.ValueKind == JsonValueKind.True;
                int? brightness = item.TryGetProperty("brightness", out JsonElement level)
                    && level.ValueKind == JsonValueKind.Number && level.TryGetDouble(out double value) && value >= 1
                    ? (int)Math.Min(Math.Round(value), 255)
                    : null;
                bool dimmable = !item.TryGetProperty("dimmable", out JsonElement dim) || dim.ValueKind != JsonValueKind.False;
                lights.Add(new LightInfo(id, name, area, on, on && dimmable ? brightness : null, dimmable));
            }
            return true;
        }
        catch (JsonException)
        {
            problem = "Home Assistant's list of lights is not JSON, so the app cannot read it.";
            return false;
        }
    }

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim()
            : null;

    /// <summary>"light." and then what Home Assistant puts in an entity ID: lower-case letters, digits and underscores.</summary>
    private static bool IsEntityId(string id)
    {
        if (!id.StartsWith(SourceIds.LightPrefix, StringComparison.Ordinal)
            || id.Length == SourceIds.LightPrefix.Length || id.Length > MaxIdLength)
        {
            return false;
        }
        foreach (char c in id.AsSpan(SourceIds.LightPrefix.Length))
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }
        return true;
    }
}
