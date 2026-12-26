using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace Faderunner.App.Tests;

/// <summary>
/// A broker for one test: MQTTnet's own server, in this process, on a free port of this PC's
/// loopback address and nowhere else, speaking TLS with a certificate made for the test.
/// Nothing is installed and nothing leaves the PC.
/// </summary>
internal sealed class ThrowawayBroker : IAsyncDisposable
{
    public const string Login = "faderunner";
    public const string Password = "the right one";

    private readonly MqttServer server;

    private ThrowawayBroker(MqttServer server, int port)
    {
        this.server = server;
        Port = port;
    }

    public int Port { get; }

    /// <summary>Every login that was tried, as "name:password".</summary>
    public ConcurrentQueue<string> Logins { get; } = new();

    /// <summary>What each client that tried called itself.</summary>
    public ConcurrentQueue<string> ClientIds { get; } = new();

    /// <summary>Everything a client published, as topic and payload.</summary>
    public ConcurrentQueue<(string Topic, string Payload)> Published { get; } = new();

    public static async Task<ThrowawayBroker> Start(X509Certificate2 certificate, int? port = null)
    {
        int at = port ?? FreePort();
        MqttServerOptions options = new MqttServerOptionsBuilder()
            .WithoutDefaultEndpoint()
            .WithEncryptedEndpoint()
            .WithEncryptedEndpointPort(at)
            .WithEncryptedEndpointBoundIPAddress(IPAddress.Loopback)
            .WithEncryptedEndpointBoundIPV6Address(IPAddress.IPv6Loopback)
            .WithEncryptionCertificate(certificate)
            .Build();
        MqttServer server = new MqttServerFactory().CreateMqttServer(options);
        var broker = new ThrowawayBroker(server, at);
        server.ValidatingConnectionAsync += connecting =>
        {
            broker.Logins.Enqueue(connecting.UserName + ":" + connecting.Password);
            broker.ClientIds.Enqueue(connecting.ClientId);
            if (connecting.UserName != Login || connecting.Password != Password)
            {
                connecting.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
            }
            return Task.CompletedTask;
        };
        server.InterceptingPublishAsync += publishing =>
        {
            broker.Published.Enqueue((publishing.ApplicationMessage.Topic, publishing.ApplicationMessage.ConvertPayloadToString() ?? string.Empty));
            return Task.CompletedTask;
        };
        await server.StartAsync();
        return broker;
    }

    /// <summary>What Home Assistant would do: a message from another client.</summary>
    public Task Say(string topic, string payload) => server.InjectApplicationMessage(
        new InjectedMqttApplicationMessage(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).Build())
        {
            SenderClientId = "home-assistant",
        });

    /// <summary>Closes every client's connection, as a broker that restarts does.</summary>
    public async Task CutEveryone()
    {
        foreach (MqttClientStatus client in await server.GetClientsAsync())
        {
            await client.DisconnectAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await server.StopAsync();
        server.Dispose();
    }

    /// <summary>A port nothing listens on now.</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>Certificates for the throwaway brokers: an authority of the tests' own, and what it signs.</summary>
internal static class TestCertificates
{
    /// <summary>An authority no PC trusts. The tests hand it to the connection as one more to trust.</summary>
    public static X509Certificate2 Authority()
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Faderunner test authority", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(30));
    }

    /// <summary>A broker's certificate for one name, signed by the authority, with its key.</summary>
    public static X509Certificate2 For(X509Certificate2 authority, string name, int validFromDays = -1, int validToDays = 1)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false)); // a server's
        byte[] serial = RandomNumberGenerator.GetBytes(12);
        using X509Certificate2 signed = request.Create(
            authority, DateTimeOffset.UtcNow.AddDays(validFromDays), DateTimeOffset.UtcNow.AddDays(validToDays), serial);
        using X509Certificate2 withKey = signed.CopyWithPrivateKey(key);
        // Windows serves TLS only with a key it holds itself: through a PFX it does.
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }
}
