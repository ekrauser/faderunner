using System.Diagnostics;
using System.Text.Json.Nodes;
using Faderunner.Core.Bench;
using Faderunner.Core.Lights;
using Faderunner.Core.Loading;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Settings;

namespace Faderunner.App.Tests;

/// <summary>
/// What the Home Assistant page does, without the page: a change of the settings goes to the
/// file and to the connection, and a light that arrives is there for a fader.
/// </summary>
public sealed class ControlHubTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;
    private readonly Worker worker = new(_ => { });

    public void Dispose()
    {
        worker.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    private static void WaitFor(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Waited too long for " + what);
            Thread.Sleep(20);
        }
    }

    [Fact]
    public async Task An_address_typed_on_the_page_is_written_down_and_connected_to_and_its_lights_can_be_given_a_fader()
    {
        using var authority = TestCertificates.Authority();
        using var certificate = TestCertificates.For(authority, "localhost");
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(certificate);

        SimulatedConsole.Board board = SimulatedConsole.NewBoard();
        var log = new AppLog(folder);
        var passwords = new PasswordStore(Path.Combine(folder, "broker-password.bin"));
        MqttHome? way = null;
        var lights = new HomeAssistantLights((topic, payload) => way?.Publish(topic, payload), log.Write);
        var parts = new AppParts
        {
            Log = log,
            Starting = "A test.",
            ConfigPath = Path.Combine(folder, "config.json"),
            Audio = made => new DemoAudio(made, silent: true),
            Media = made => new DemoMedia(made, silent: true),
            MockBoard = true,
            ConsolePort = () => new SimulatedConsole(board),
            Startup = new FakeStartup(),
            Home = (_, _) => way!,
        };
        var device = new MockDevice();
        var engine = new MixerEngine(new DemoAudio(worker, silent: true), device, new SlotAllocator(), log.Write);
        lights.Added += engine.AddSource;
        using var home = way = new MqttHome(worker, lights, log.Write, passwords, [authority]);
        using var hub = new ControlHub(
            parts, worker, engine, new MidiModes(engine), lights, home, new BoardHold(null, null, TimeSpan.Zero), () => "Test board", () => null);
        hub.Watching = true;
        home.Start();
        Assert.Equal(HomeState.NotSetUp, home.Status.State);

        // What the page does when the three boxes are filled in and "Keep it" is pressed.
        hub.Home.SetPassword(ThrowawayBroker.Password);
        hub.Change(s => s with { Home = new HomeSettings("localhost", broker.Port, ThrowawayBroker.Login) });
        WaitFor(() => home.Status.State == HomeState.Connected, "the connection; it says: " + home.Status.Text);

        string written = File.ReadAllText(parts.ConfigPath);
        Assert.Equal("localhost", JsonNode.Parse(written)!["homeAssistant"]!["broker"]!.GetValue<string>());
        Assert.DoesNotContain(ThrowawayBroker.Password, written);
        Assert.DoesNotContain(ThrowawayBroker.Password, File.ReadAllText(log.FilePath));

        // Home Assistant's list arrives; the Faders page gives the light to fader 4.
        await broker.Say(HomeAssistantLights.ListTopic,
            """{"lights":[{"id":"light.desk","name":"Desk","area":"Loft","on":true,"brightness":128,"dimmable":true}]}""");
        hub.Change(s => s.WithFader(4, "light.desk"));
        WaitFor(
            () =>
            {
                worker.Invoke(hub.Publish);
                return hub.Lights.Lights.Count == 1 && hub.Mixer.Faders[4] is { Assigned: true, Name: "Desk", Level: 502 };
            },
            "the light on fader 4");
        Assert.Equal(Faderunner.Core.Protocol.SlotKind.Light, hub.Mixer.Faders[4].Kind);

        // Fader 4 is given what comes after the light, which is "Programs", with its own button.
        DateTimeOffset at = DateTimeOffset.UtcNow;
        void Button(bool down, double seconds) => worker.Invoke(() => engine.OnDevice(new Faderunner.Core.Protocol.Button(4, down), at.AddSeconds(seconds)));
        worker.Invoke(() =>
        {
            engine.OnLinkOpened(at);
            engine.OnDevice(new Faderunner.Core.Protocol.DeviceHello(Faderunner.Core.Protocol.ProtocolConstants.Version, "test", 5), at);
        });
        Button(true, 0);
        Button(false, 0.6);
        Button(true, 1);
        Button(false, 1.1);
        Button(true, 2);
        Button(false, 2.6);
        WaitFor(() => JsonNode.Parse(File.ReadAllText(parts.ConfigPath))!["faders"]?["4"] is null, "the choice in the settings file");
    }
}
