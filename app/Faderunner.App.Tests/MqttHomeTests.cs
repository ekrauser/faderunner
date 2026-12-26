using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Faderunner.Core.Lights;
using Faderunner.Core.Settings;

namespace Faderunner.App.Tests;

/// <summary>
/// The connection to the broker (MqttHome) against a throwaway broker on this PC: that it
/// connects, carries the lights' messages both ways, comes back by itself, and that each thing
/// that can be wrong says what it is. The house's broker has no part in this.
/// </summary>
public sealed class MqttHomeTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private const string List = """{"lights":[{"id":"light.desk","name":"Desk","area":"Loft","on":true,"brightness":128,"dimmable":true}]}""";

    // One authority for all the tests, and the certificate of a broker that is called localhost.
    private static readonly X509Certificate2 Authority = TestCertificates.Authority();
    private static readonly X509Certificate2 Localhost = TestCertificates.For(Authority, "localhost");

    private readonly string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;
    private readonly ConcurrentQueue<string> log = new();
    private readonly Worker worker = new(_ => { });
    private readonly HomeAssistantLights lights;
    private readonly PasswordStore passwords;
    private MqttHome? link;

    public MqttHomeTests()
    {
        passwords = new PasswordStore(Path.Combine(folder, "broker-password.bin"));
        lights = new HomeAssistantLights((topic, payload) => link?.Publish(topic, payload), log.Enqueue);
    }

    public void Dispose()
    {
        link?.Dispose();
        worker.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>The connection as the app makes it, except that the tests' authority may be trusted too.</summary>
    private MqttHome Link(bool trustTheTests = true)
    {
        link = new MqttHome(worker, lights, log.Enqueue, passwords, trustTheTests ? [Authority] : null);
        link.Start();
        return link;
    }

    private static HomeSettings At(ThrowawayBroker broker, string host = "localhost") => new(host, broker.Port, ThrowawayBroker.Login);

    private static void WaitFor(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < Patience, "Waited too long for " + what);
            Thread.Sleep(20);
        }
    }

    private HomeStatus WaitForState(HomeState state)
    {
        WaitFor(() => link!.Status.State == state, $"the state {state}; it is {link!.Status.State}: {link.Status.Text}");
        return link!.Status;
    }

    private LightsSnapshot Lights()
    {
        LightsSnapshot now = LightsSnapshot.None;
        worker.Invoke(() => now = lights.Snapshot());
        return now;
    }

    // ---- When all is well -----------------------------------------------------------

    [Fact]
    public async Task With_the_right_password_it_connects_asks_for_the_lights_and_hears_them()
    {
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        passwords.Write(ThrowawayBroker.Password);
        Link().Configure(At(broker));

        HomeStatus status = WaitForState(HomeState.Connected);
        Assert.Equal($"Connected to localhost, port {broker.Port} as faderunner.", status.Text);
        WaitFor(() => broker.Published.Contains((HomeAssistantLights.AskTopic, string.Empty)), "the app to ask for the lights");
        Assert.Equal([ThrowawayBroker.Login + ":" + ThrowawayBroker.Password], broker.Logins);
        // The name it gives itself is one every broker has to take: letters and digits, 23 at most.
        Assert.Matches("^faderunner[0-9a-z]{0,13}$", Assert.Single(broker.ClientIds));

        await broker.Say(HomeAssistantLights.ListTopic, List);
        WaitFor(() => Lights().Lights.Count == 1, "the list to arrive");
        Assert.Equal(new LightInfo("light.desk", "Desk", "Loft", true, 128, true), Lights().Lights[0]);
        Assert.True(Lights().Connected);

        // And the other way: what the lights publish reaches the broker as it was written.
        const string Command = """{"id":"light.desk","on":true,"brightness":204}""";
        worker.Invoke(() => link!.Publish(HomeAssistantLights.SetTopic, Command));
        WaitFor(() => broker.Published.Contains((HomeAssistantLights.SetTopic, Command)), "the command to arrive");
    }

    [Fact]
    public async Task Nothing_is_tried_until_a_broker_is_set_and_a_new_address_is_taken_up_at_once()
    {
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        passwords.Write(ThrowawayBroker.Password);
        MqttHome home = Link();
        Assert.Equal(new HomeStatus(HomeState.NotSetUp, "No broker is set."), WaitForState(HomeState.NotSetUp));
        Thread.Sleep(300);
        Assert.Empty(broker.Logins);

        home.Configure(At(broker));
        WaitForState(HomeState.Connected);
        home.Configure(new HomeSettings());
        WaitForState(HomeState.NotSetUp);
        WaitFor(() => !Lights().Connected, "the lights to hear that the broker is gone");
    }

    // ---- Each thing that can be wrong says what it is -------------------------------

    [Fact]
    public async Task A_wrong_password_says_so_and_is_not_tried_again_until_it_is_changed()
    {
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        passwords.Write("a wrong one");
        MqttHome home = Link();
        home.Configure(At(broker));

        HomeStatus status = WaitForState(HomeState.Refused);
        Assert.Equal("The broker refused the login \"faderunner\": wrong name or password.", status.Text);
        Thread.Sleep(2500); // a second try would have come after one second
        Assert.Single(broker.Logins);
        Assert.Equal(HomeState.Refused, home.Status.State);
        Assert.False(Lights().Connected);

        home.SetPassword(ThrowawayBroker.Password);
        WaitForState(HomeState.Connected);
        Assert.Equal(2, broker.Logins.Count);

        // Neither password is in the log, whatever else is.
        Assert.NotEmpty(log);
        Assert.DoesNotContain(log, line => line.Contains("a wrong one") || line.Contains(ThrowawayBroker.Password));
    }

    [Fact]
    public async Task With_no_password_kept_the_broker_refuses_and_asking_again_tries_once_more()
    {
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        MqttHome home = Link();
        home.Configure(At(broker));
        WaitForState(HomeState.Refused);
        Assert.False(home.HasPassword);
        home.Retry();
        WaitFor(() => broker.Logins.Count == 2, "a second try");
        WaitForState(HomeState.Refused);
    }

    [Fact]
    public async Task A_cut_connection_says_so_takes_the_lights_away_and_comes_back_by_itself()
    {
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        passwords.Write(ThrowawayBroker.Password);
        MqttHome home = Link();
        home.Configure(At(broker));
        WaitForState(HomeState.Connected);
        await broker.Say(HomeAssistantLights.ListTopic, List);
        WaitFor(() => Lights().Lights.Count == 1, "the list to arrive");

        await broker.CutEveryone();
        WaitFor(() => log.Any(line => line.Contains("The connection to the broker was lost")), "the cut to be said");
        Assert.Contains("Home Assistant: The connection to the broker was lost: the broker closed it.", log);
        WaitFor(() => broker.Logins.Count == 2, "it to connect again by itself");
        WaitForState(HomeState.Connected);

        // The lights went with the connection, and it asked for them again when it was back.
        Assert.Empty(Lights().Lights);
        WaitFor(() => broker.Published.Count(sent => sent.Topic == HomeAssistantLights.AskTopic) == 2, "it to ask again");
    }

    [Fact]
    public async Task A_broker_that_is_gone_is_tried_again_after_longer_each_time()
    {
        ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        passwords.Write(ThrowawayBroker.Password);
        MqttHome home = Link();
        // By its number, so that there is one address to try and not two.
        home.Configure(new HomeSettings("127.0.0.1", broker.Port, ThrowawayBroker.Login));
        string nowhere = $"Nothing answers at 127.0.0.1, port {broker.Port}.";
        await broker.DisposeAsync();

        WaitFor(() => home.Status.Text == nowhere + " Trying again in 1 s.", "the first wait; it says: " + home.Status.Text);
        WaitFor(() => home.Status.Text == nowhere + " Trying again in 2 s.", "the second wait; it says: " + home.Status.Text);
        WaitFor(() => home.Status.Text == nowhere + " Trying again in 4 s.", "the third wait; it says: " + home.Status.Text);
        Assert.Equal(HomeState.Waiting, home.Status.State);
        Assert.Single(log, line => line == "Home Assistant: " + nowhere); // said once, not at every try
    }

    [Fact]
    public async Task A_certificate_from_an_authority_this_PC_does_not_trust_says_so_and_no_password_is_sent()
    {
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(Localhost);
        passwords.Write(ThrowawayBroker.Password);
        Link(trustTheTests: false).Configure(At(broker));

        HomeStatus status = WaitForState(HomeState.Waiting);
        Assert.StartsWith(
            "The broker's certificate was not accepted: it is not signed by an authority this PC trusts. Nothing was sent to it.",
            status.Text);
        Assert.Empty(broker.Logins);
    }

    [Fact]
    public async Task A_certificate_for_another_name_says_so()
    {
        using X509Certificate2 other = TestCertificates.For(Authority, "broker.example");
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(other);
        passwords.Write(ThrowawayBroker.Password);
        Link().Configure(At(broker));

        HomeStatus status = WaitForState(HomeState.Waiting);
        Assert.StartsWith("The broker's certificate was not accepted: it is for broker.example, not for localhost.", status.Text);
        Assert.Empty(broker.Logins);
    }

    [Fact]
    public async Task A_certificate_that_has_run_out_says_when()
    {
        using X509Certificate2 old = TestCertificates.For(Authority, "localhost", validFromDays: -20, validToDays: -2);
        await using ThrowawayBroker broker = await ThrowawayBroker.Start(old);
        passwords.Write(ThrowawayBroker.Password);
        Link().Configure(At(broker));

        HomeStatus status = WaitForState(HomeState.Waiting);
        Assert.StartsWith($"The broker's certificate was not accepted: it ran out on {old.NotAfter:yyyy-MM-dd}.", status.Text);
        Assert.Empty(broker.Logins);
    }

    [Fact]
    public void A_name_that_does_not_exist_says_so()
    {
        Link().Configure(new HomeSettings("no-such-broker.invalid", 8883, ThrowawayBroker.Login));
        HomeStatus status = WaitForState(HomeState.Waiting);
        Assert.StartsWith("The name no-such-broker.invalid was not found.", status.Text);
    }

    [Fact]
    public async Task A_port_that_does_not_speak_TLS_says_which_port_usually_does()
    {
        // What a broker's port without encryption is to this app: something that answers, and not with TLS.
        using var plain = new TcpListener(IPAddress.Loopback, 0);
        plain.Start();
        int port = ((IPEndPoint)plain.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        Task serving = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using TcpClient client = await plain.AcceptTcpClientAsync(stop.Token);
                await client.GetStream().WriteAsync(new byte[] { 0x20, 0x02, 0x00, 0x05 }, stop.Token); // an MQTT answer
            }
        });

        Link().Configure(new HomeSettings("127.0.0.1", port, ThrowawayBroker.Login));
        HomeStatus status = WaitForState(HomeState.Waiting);
        Assert.Contains("TLS", status.Text);
        Assert.Contains("usually 8883", status.Text);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serving);
    }
}
