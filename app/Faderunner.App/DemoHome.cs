using System.Text;
using System.Text.Json;
using Faderunner.Core.Lights;
using Faderunner.Core.Settings;

namespace Faderunner.App;

/// <summary>
/// A house that does not exist, for --demo: a few lights that do what they are told and say
/// so a moment later, in the same messages Home Assistant's two automations use
/// (docs/home-assistant.md). Nothing here reaches a network.
/// </summary>
internal sealed class DemoHome(Worker worker, HomeAssistantLights lights) : IHomeLink
{
    private sealed record Lamp(string Id, string Name, string? Area, bool On, int Brightness, bool Dimmable);

    /// <summary>How long a light takes to answer.</summary>
    private const int AnswerMs = 120;

    // Used on the worker only.
    private readonly Dictionary<string, Lamp> lamps = new Lamp[]
    {
        new("light.loft_couch", "Couch lamp", "Loft", true, 150, true),
        new("light.loft_bed", "Bed lamp", "Loft", false, 90, true),
        new("light.loft_shelves", "Shelf strips", "Loft", true, 255, true),
        new("light.desk_leds", "Desk LEDs", "Office", true, 60, true),
        new("light.kitchen_counter", "Counter", "Kitchen", false, 200, true),
        new("light.hall_ceiling", "Hall ceiling", "Hall", true, 255, false),
        new("light.porch", "Porch", null, false, 255, true),
    }.ToDictionary(lamp => lamp.Id);

    private System.Threading.Timer? everyMinute;
    private volatile bool password = true;

    public HomeStatus Status { get; } = new(HomeState.Connected, "Connected to a house that does not exist. Nothing here reaches a network.");

    public bool HasPassword => password;

    public string? PasswordProblem => null;

    public void Configure(HomeSettings settings)
    {
    }

    public void SetPassword(string? kept) => password = kept is not null;

    public void Retry()
    {
    }

    public void Start()
    {
        worker.Post(() => lights.OnConnected(DateTimeOffset.UtcNow));
        // Home Assistant sends the list once a minute whatever happens; without it the lights would go after three.
        everyMinute = new System.Threading.Timer(_ => worker.Post(SendList), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public void Publish(string topic, string payload)
    {
        if (topic == HomeAssistantLights.SetTopic)
        {
            Obey(payload);
        }
        if (topic is HomeAssistantLights.SetTopic or HomeAssistantLights.AskTopic)
        {
            _ = Task.Delay(AnswerMs).ContinueWith(_ => worker.Post(SendList), TaskScheduler.Default);
        }
    }

    public void Dispose() => everyMinute?.Dispose();

    /// <summary>What the automation "Faderunner: set a light" does with a command.</summary>
    private void Obey(string payload)
    {
        try
        {
            using JsonDocument command = JsonDocument.Parse(payload);
            JsonElement root = command.RootElement;
            if (root.GetProperty("id").GetString() is not string id || !lamps.TryGetValue(id, out Lamp? lamp))
            {
                return;
            }
            if (!root.GetProperty("on").GetBoolean())
            {
                lamps[id] = lamp with { On = false };
            }
            else if (lamp.Dimmable && root.TryGetProperty("brightness", out JsonElement brightness))
            {
                lamps[id] = lamp with { On = true, Brightness = Math.Clamp(brightness.GetInt32(), 1, 255) };
            }
            else
            {
                lamps[id] = lamp with { On = true };
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Not a command: Home Assistant's automation would drop it too.
        }
    }

    /// <summary>What the automation "Faderunner: send the lights" publishes.</summary>
    private void SendList()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("lights");
            foreach (Lamp lamp in lamps.Values.OrderBy(lamp => lamp.Id, StringComparer.Ordinal))
            {
                json.WriteStartObject();
                json.WriteString("id", lamp.Id);
                json.WriteString("name", lamp.Name);
                json.WriteString("area", lamp.Area);
                json.WriteBoolean("on", lamp.On);
                if (lamp.On && lamp.Dimmable)
                {
                    json.WriteNumber("brightness", lamp.Brightness);
                }
                else
                {
                    json.WriteNull("brightness");
                }
                json.WriteBoolean("dimmable", lamp.Dimmable);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        lights.OnMessage(HomeAssistantLights.ListTopic, buffer.ToArray(), DateTimeOffset.UtcNow);
    }
}
