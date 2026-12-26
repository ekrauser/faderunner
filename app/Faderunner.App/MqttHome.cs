using System.Buffers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Faderunner.Core.Lights;
using Faderunner.Core.Settings;
using MQTTnet;
using MQTTnet.Exceptions;
using MQTTnet.Protocol;

namespace Faderunner.App;

internal enum HomeState
{
    /// <summary>No broker's address is set.</summary>
    NotSetUp,
    Connecting,
    Connected,

    /// <summary>Something is wrong, and it tries again by itself.</summary>
    Waiting,

    /// <summary>The broker refused the login. It is not tried again until something is changed, or it is asked to.</summary>
    Refused,
}

/// <summary>How the way to Home Assistant is doing.</summary>
/// <param name="Text">One sentence: what it is doing, or what is wrong.</param>
internal sealed record HomeStatus(HomeState State, string Text);

/// <summary>The way to Home Assistant's lights: the broker, or a pretend one.</summary>
internal interface IHomeLink : IDisposable
{
    /// <summary>Begins. From here it says when the broker comes and goes and hands over what arrives, all on the worker.</summary>
    void Start();

    /// <summary>Sends a payload to a topic. Called on the worker; it does not wait.</summary>
    void Publish(string topic, string payload);

    /// <summary>Safe to read on any thread.</summary>
    HomeStatus Status { get; }

    bool HasPassword { get; }

    /// <summary>Why the kept password could not be read or written, or null.</summary>
    string? PasswordProblem { get; }

    /// <summary>The broker's address and the login, as the settings have them now.</summary>
    void Configure(HomeSettings settings);

    /// <summary>Keeps a password, or with null forgets the one that is kept, and connects again.</summary>
    void SetPassword(string? password);

    /// <summary>Tries now, whatever it was waiting for.</summary>
    void Retry();
}

/// <summary>
/// The connection to Home Assistant's MQTT broker, with MQTTnet. It only carries: what
/// arrives goes to <see cref="HomeAssistantLights"/> on the worker, and what that publishes
/// goes out. The app has no Home Assistant user and no token; this is a login of the
/// broker's own.
///
/// Always TLS, and the broker's certificate is checked as Windows checks any: there is no
/// switch to ignore what is wrong with one. It is not asked whether the certificate was
/// revoked, which .NET does not do unasked either: that needs the internet, and the lights
/// are to work without it.
///
/// When the connection goes it is made again, after 1 s and then twice as long each time, up
/// to a minute. A refused login is the exception: it is not repeated until the address, the
/// login or the password changes, or <see cref="Retry"/> is called.
/// </summary>
internal sealed class MqttHome : IHomeLink
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);
    private static readonly int[] WaitSeconds = [1, 2, 4, 8, 16, 32, 60];

    private sealed record Ended(string Text, bool Refused = false, bool WasConnected = false, bool ByChange = false);

    private readonly Worker worker;
    private readonly HomeAssistantLights lights;
    private readonly Action<string> log;
    private readonly PasswordStore passwords;
    private readonly X509Certificate2Collection? alsoTrusted;
    private readonly MqttClientFactory factory = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly object gate = new();
    private HomeSettings settings = new();
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IMqttClient? connected;
    private Task? loop;
    private string? logged;
    private volatile HomeStatus status = new(HomeState.NotSetUp, NotSetUp);

    private const string NotSetUp = "No broker is set.";

    /// <summary>
    /// What the app calls itself to the broker: "faderunner" and the PC's name, so that two PCs
    /// do not take each other's place. Letters and digits only and 23 at most, which is what
    /// every broker has to accept.
    /// </summary>
    internal static string ClientId { get; } =
        "faderunner" + new string(Environment.MachineName.Where(char.IsAsciiLetterOrDigit).Take(13).ToArray()).ToLowerInvariant();

    /// <param name="alsoTrusted">
    /// For the tests only: authorities to trust besides the ones Windows trusts, so that a
    /// throwaway broker on this PC can show a certificate the app accepts. The app passes none.
    /// </param>
    public MqttHome(
        Worker worker, HomeAssistantLights lights, Action<string> log, PasswordStore passwords,
        X509Certificate2Collection? alsoTrusted = null)
    {
        this.worker = worker;
        this.lights = lights;
        this.log = log;
        this.passwords = passwords;
        this.alsoTrusted = alsoTrusted;
    }

    public HomeStatus Status => status;

    public bool HasPassword => passwords.Has;

    public string? PasswordProblem => passwords.Problem;

    public void Start()
    {
        lock (gate)
        {
            loop ??= Task.Run(Run);
        }
    }

    public void Configure(HomeSettings wanted)
    {
        lock (gate)
        {
            if (wanted == settings)
            {
                return;
            }
            settings = wanted;
        }
        Signal();
    }

    public void SetPassword(string? password)
    {
        if (password is null)
        {
            passwords.Forget();
        }
        else
        {
            passwords.Write(password);
        }
        Signal();
    }

    public void Retry() => Signal();

    public void Publish(string topic, string payload)
    {
        IMqttClient? mqtt;
        lock (gate)
        {
            mqtt = connected;
        }
        if (mqtt is not null)
        {
            _ = Send(mqtt, topic, payload);
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        try
        {
            loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // It was told to stop, and stopped.
        }
    }

    // ---- The loop -------------------------------------------------------------------

    private async Task Run()
    {
        int failures = 0;
        while (!stopping.IsCancellationRequested)
        {
            HomeSettings now;
            Task change;
            lock (gate)
            {
                now = settings;
                change = changed.Task;
            }
            try
            {
                if (!now.IsSet)
                {
                    Say(HomeState.NotSetUp, NotSetUp);
                    await change.WaitAsync(stopping.Token);
                    failures = 0;
                    continue;
                }
                Say(HomeState.Connecting, $"Connecting to {now.Broker}, port {now.Port}.", forLog: string.Empty);
                Ended ended = await Session(now, change);
                if (ended.ByChange)
                {
                    failures = 0;
                }
                else if (ended.Refused)
                {
                    Say(HomeState.Refused, ended.Text);
                    await change.WaitAsync(stopping.Token);
                    failures = 0;
                }
                else
                {
                    failures = ended.WasConnected ? 0 : failures;
                    int wait = WaitSeconds[Math.Min(failures, WaitSeconds.Length - 1)];
                    failures++;
                    Say(HomeState.Waiting, $"{ended.Text} Trying again in {wait} s.", ended.Text);
                    await Task.WhenAny(change, Task.Delay(TimeSpan.FromSeconds(wait), stopping.Token));
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Nothing known gets here. If something does, the lights must not be gone for good without a word.
                int wait = WaitSeconds[^1];
                Say(HomeState.Waiting, $"The connection failed in a way the app does not know: {ex.GetBaseException().Message} Trying again in {wait} s.");
                await Task.WhenAny(change, Task.Delay(TimeSpan.FromSeconds(wait), stopping.Token));
            }
        }
    }

    /// <summary>One connection, from the first packet to its end. It returns why it ended.</summary>
    private async Task<Ended> Session(HomeSettings now, Task change)
    {
        string? wrongCertificate = null;
        using IMqttClient mqtt = factory.CreateMqttClient();
        var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        mqtt.ApplicationMessageReceivedAsync += message =>
        {
            string topic = message.ApplicationMessage.Topic;
            byte[] payload = message.ApplicationMessage.Payload.ToArray();
            worker.Post(() => lights.OnMessage(topic, payload, DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        };
        mqtt.DisconnectedAsync += gone =>
        {
            if (gone.ClientWasConnected)
            {
                lost.TrySetResult(WhyLost(gone));
            }
            return Task.CompletedTask;
        };

        MqttClientOptionsBuilder options = new MqttClientOptionsBuilder()
            .WithTcpServer(now.Broker, now.Port)
            .WithClientId(ClientId)
            .WithCleanSession(true)
            .WithKeepAlivePeriod(KeepAlive)
            .WithTimeout(ConnectTimeout)
            .WithTlsOptions(tls => tls
                .WithTargetHost(now.Broker)
                .WithRevocationMode(X509RevocationMode.NoCheck)
                .WithCertificateValidationHandler(shown =>
                {
                    wrongCertificate = WrongWith(shown, now.Broker);
                    return wrongCertificate is null;
                }));
        if (now.Login.Length > 0)
        {
            // Sent only after the certificate has been accepted, inside the encrypted connection.
            options.WithCredentials(now.Login, passwords.Read() ?? string.Empty);
        }

        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            limit.CancelAfter(ConnectTimeout);
            MqttClientConnectResult answer = await mqtt.ConnectAsync(options.Build(), limit.Token);
            if (answer.ResultCode != MqttClientConnectResultCode.Success)
            {
                return Refusal(answer.ResultCode, now);
            }
            await mqtt.SubscribeAsync(HomeAssistantLights.ListTopic, MqttQualityOfServiceLevel.AtLeastOnce, limit.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            stopping.Token.ThrowIfCancellationRequested();
            return WhyNot(ex, now, wrongCertificate);
        }

        lock (gate)
        {
            connected = mqtt;
        }
        string who = now.Login.Length > 0 ? " as " + now.Login : string.Empty;
        Say(HomeState.Connected, $"Connected to {now.Broker}, port {now.Port}{who}.");
        worker.Post(() => lights.OnConnected(DateTimeOffset.UtcNow));

        Task stop = Task.Delay(Timeout.Infinite, stopping.Token);
        Task first = await Task.WhenAny(lost.Task, change, stop);
        lock (gate)
        {
            connected = null;
        }
        worker.Post(() => lights.OnDisconnected(DateTimeOffset.UtcNow));
        if (first == lost.Task)
        {
            return new Ended($"The connection to the broker was lost: {await lost.Task}.", WasConnected: true);
        }
        // The settings changed, or the app is closing: say goodbye, so that the broker does not take it for a fault.
        await mqtt.TryDisconnectAsync();
        stopping.Token.ThrowIfCancellationRequested();
        return new Ended(string.Empty, ByChange: true);
    }

    private async Task Send(IMqttClient mqtt, string topic, string payload)
    {
        try
        {
            await mqtt.PublishStringAsync(topic, payload, MqttQualityOfServiceLevel.AtLeastOnce, retain: false, stopping.Token);
        }
        catch (Exception ex) when (ex is MqttCommunicationException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection went under it. The loop says so; the light's state comes with the next list.
        }
    }

    // ---- What went wrong, in words --------------------------------------------------

    private static Ended Refusal(MqttClientConnectResultCode code, HomeSettings now) => code switch
    {
        MqttClientConnectResultCode.BadUserNameOrPassword =>
            new Ended($"The broker refused the login{Named(now)}: wrong name or password.", Refused: true),
        MqttClientConnectResultCode.NotAuthorized =>
            new Ended($"The broker refused the login{Named(now)}: it is not allowed to connect.", Refused: true),
        MqttClientConnectResultCode.ClientIdentifierNotValid =>
            new Ended("The broker refused the name this app gives itself.", Refused: true),
        MqttClientConnectResultCode.ServerUnavailable or MqttClientConnectResultCode.ServerBusy =>
            new Ended("The broker answered that it is not ready."),
        _ => new Ended($"The broker refused the connection ({code})."),
    };

    private static string Named(HomeSettings now) => now.Login.Length > 0 ? $" \"{now.Login}\"" : string.Empty;

    private static Ended WhyNot(Exception ex, HomeSettings now, string? wrongCertificate)
    {
        string where = $"{now.Broker}, port {now.Port}";
        if (wrongCertificate is not null)
        {
            return new Ended($"The broker's certificate was not accepted: {wrongCertificate}. Nothing was sent to it.");
        }
        for (Exception? inner = ex; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                // Some versions of the library throw where others answer. The code is in the text.
                case MQTTnet.Adapter.MqttConnectingFailedException failed
                    when failed.Message.Contains(nameof(MqttClientConnectResultCode.BadUserNameOrPassword), StringComparison.Ordinal):
                    return Refusal(MqttClientConnectResultCode.BadUserNameOrPassword, now);
                case MQTTnet.Adapter.MqttConnectingFailedException failed
                    when failed.Message.Contains(nameof(MqttClientConnectResultCode.NotAuthorized), StringComparison.Ordinal):
                    return Refusal(MqttClientConnectResultCode.NotAuthorized, now);
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }:
                    return new Ended($"The name {now.Broker} was not found.");
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }:
                    return new Ended($"Nothing answers at {where}.");
                case SocketException { SocketErrorCode: SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.NetworkDown }:
                    return new Ended($"{now.Broker} cannot be reached from this PC.");
                case SocketException { SocketErrorCode: SocketError.TimedOut }:
                case OperationCanceledException:
                case TimeoutException:
                case MqttCommunicationTimedOutException:
                    return new Ended($"No answer from {where} within {ConnectTimeout.TotalSeconds:0} s.");
                case AuthenticationException:
                    return new Ended($"{where} does not answer as a broker that speaks TLS. The port for that is usually {HomeSettings.DefaultPort}.");
            }
        }
        if (ex is MqttCommunicationException)
        {
            // The connection closed under the first packets: what a port does that expects no TLS.
            return new Ended($"{where} closed the connection before it was made. If that is the broker's port without TLS, the one with it is usually {HomeSettings.DefaultPort}.");
        }
        return new Ended($"The broker at {where} could not be reached: {ex.GetBaseException().Message}");
    }

    /// <summary>Why a connection that was up is not. The app did not end it, or this would not be asked.</summary>
    private static string WhyLost(MqttClientDisconnectedEventArgs gone)
    {
        if (gone.Exception is null or MqttClientUnexpectedDisconnectReceivedException)
        {
            return "the broker closed it";
        }
        return gone.Exception.GetBaseException() switch
        {
            SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted } => "the broker closed it",
            MqttCommunicationTimedOutException or TimeoutException => "the broker stopped answering",
            Exception other => other.Message.TrimEnd('.'),
        };
    }

    /// <summary>What is wrong with the certificate the broker showed, or null if nothing is.</summary>
    private string? WrongWith(MqttClientCertificateValidationEventArgs shown, string host)
    {
        SslPolicyErrors errors = shown.SslPolicyErrors;
        if (errors == SslPolicyErrors.None)
        {
            return null;
        }
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) || shown.Certificate is null)
        {
            return "it showed none";
        }
        using var certificate = new X509Certificate2(shown.Certificate);
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return $"it is for {certificate.GetNameInfo(X509NameType.DnsName, forIssuer: false)}, not for {host}";
        }

        X509ChainStatusFlags flags = X509ChainStatusFlags.NoError;
        if (alsoTrusted is null)
        {
            foreach (X509ChainStatus one in shown.Chain?.ChainStatus ?? [])
            {
                flags |= one.Status;
            }
        }
        else
        {
            // The tests' own authority, in place of the ones Windows trusts. Everything else is checked the same.
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(alsoTrusted);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            if (chain.Build(certificate))
            {
                return null;
            }
            foreach (X509ChainStatus one in chain.ChainStatus)
            {
                flags |= one.Status;
            }
        }
        if (flags.HasFlag(X509ChainStatusFlags.NotTimeValid))
        {
            return certificate.NotAfter < DateTime.Now
                ? $"it ran out on {certificate.NotAfter:yyyy-MM-dd}"
                : $"it is not valid before {certificate.NotBefore:yyyy-MM-dd}";
        }
        if (flags.HasFlag(X509ChainStatusFlags.Revoked))
        {
            return "it has been revoked";
        }
        if ((flags & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0)
        {
            return "it is not signed by an authority this PC trusts";
        }
        return "Windows does not accept it (" + (flags == X509ChainStatusFlags.NoError ? errors.ToString() : flags.ToString()) + ")";
    }

    // ---- Internals ------------------------------------------------------------------

    private void Signal()
    {
        TaskCompletionSource old;
        lock (gate)
        {
            old = changed;
            changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        old.TrySetResult();
    }

    /// <param name="forLog">
    /// What goes into the log, if not the text; empty for nothing. The same thing wrong at every
    /// try is logged once.
    /// </param>
    private void Say(HomeState state, string text, string? forLog = null)
    {
        status = new HomeStatus(state, text);
        string line = forLog ?? text;
        if (line.Length > 0 && line != logged)
        {
            logged = line;
            log("Home Assistant: " + line);
        }
    }
}
