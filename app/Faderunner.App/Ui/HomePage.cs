using System.Globalization;
using Faderunner.Core.Lights;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

/// <summary>
/// Home Assistant: the broker's address, the login and its password, whether it is connected
/// or what is wrong, and the lights it has heard of.
/// </summary>
internal sealed class HomePage : Page
{
    private sealed record Row(string Id, TextBlock Name, TextBlock Where, TextBlock State, TextBlock Fader, Grid Lit, LightBar Bar);

    private readonly ControlHub hub;
    private readonly TextBlock state = Parts.Block("", 20, "Bright");
    private readonly TextBlock where = Parts.Read("", 13, "Soft");
    private readonly TextBlock offered = Parts.Read("", 13, "Soft");
    private readonly Cable toBroker = new();
    private readonly Cable toHome = new();
    private readonly TextBlock detail = Parts.Text("", 14, "Soft", wrap: true);
    private readonly Button again;
    private readonly TextBox broker;
    private readonly TextBox port;
    private readonly TextBox login;
    private readonly PasswordBox password = new() { MaxLength = 256 };
    private readonly Button forget;
    private readonly TextBlock kept = Parts.Text("", 13, "Soft", wrap: true);
    private readonly StackPanel rows = new();
    private readonly TextBlock none = Parts.Text("", 14, "Soft", wrap: true);
    private readonly TextBlock trouble = Parts.Text("", 13, "Alert", wrap: true);
    private readonly List<Row> shown = [];
    private HomeStatus? statusShown;
    private SettingsState? settingsShown;
    private LightsSnapshot? lightsShown;
    private MixerSnapshot? mixerShown;
    private (bool, string?) passwordShown = (false, "?");

    public HomePage(ControlHub hub)
        : base("Home Assistant")
    {
        this.hub = hub;

        again = Parts.Button("Try again", hub.Home.Retry);
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Margin = new Thickness(0, 12, 0, 0);
        detail.Margin = new Thickness(0, 12, 0, 0);
        detail.MaxWidth = 760;
        detail.HorizontalAlignment = HorizontalAlignment.Left;

        broker = Parts.Entry("The broker's address", typed => Change(home => home with { Broker = typed.Trim() }));
        broker.Tag = "The name or address of the MQTT broker";
        port = Parts.Entry("The broker's port", typed =>
        {
            if (int.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 1 and <= 65535)
            {
                Change(home => home with { Port = number });
            }
            else
            {
                // Not a port: what was there is shown again.
                port!.Text = hub.Settings.Settings.Home.Port.ToString(CultureInfo.InvariantCulture);
            }
        });
        port.MaxLength = 5;
        port.Width = 80;
        port.HorizontalAlignment = HorizontalAlignment.Left;
        login = Parts.Entry("The login at the broker", typed => Change(home => home with { Login = typed.Trim() }));
        login.Tag = "A login of the broker's own";

        password.Named("The password for the login");
        password.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Keep();
            }
        };
        Button keep = Parts.Button("Keep it", Keep, primary: true);
        forget = Parts.Button("Forget it", () => hub.Home.SetPassword(null));
        kept.Margin = new Thickness(0, 8, 0, 0);
        kept.MaxWidth = 620;
        kept.HorizontalAlignment = HorizontalAlignment.Left;

        trouble.Margin = new Thickness(0, 0, 0, 10);
        none.MaxWidth = 760;
        none.HorizontalAlignment = HorizontalAlignment.Left;

        // From here to the lights, as they are joined.
        Grid chain = Parts.Columns("*", "90", "*", "90", "*");
        chain.Margin = new Thickness(0, 18, 0, 0);
        chain.Children.Add(Node("This app", Parts.Block("FADERUNNER", 20, "Bright").Named("Faderunner"), Parts.Read("On this PC", 13, "Soft")).At(0));
        chain.Children.Add(toBroker.At(1));
        chain.Children.Add(Node("Broker", state, where).At(2));
        chain.Children.Add(toHome.At(3));
        chain.Children.Add(Node("Lights", Parts.Block("HOME ASSISTANT", 20, "Bright").Named("Home Assistant"), offered).At(4));

        StackPanel fields = Parts.Stack(
            Parts.Heading("Broker",
                "Home Assistant's MQTT broker, always over TLS. The login is one of the broker's own and not a Home Assistant user: the app has no way into Home Assistant itself."),
            Field("Address", broker),
            Field("Port", port),
            Field("Login", login),
            Field("Password", password),
            Indented(Parts.Across(10, keep, forget)),
            Indented(kept));
        StackPanel lights = Parts.Stack(
            Parts.Heading("Lights",
                "The lights that carry the label \"faderunner\" in Home Assistant. Click one to turn it on or off, or drag across it to dim it. The Faders page gives one to a fader."),
            trouble,
            rows,
            none);
        Lay(chain, detail, again, Parts.Halves(fields, lights));
    }

    /// <summary>For --demo --shots: a state to show in place of the real one, so that each can be drawn.</summary>
    public HomeStatus? Pretend { get; set; }

    public override void Frame(double seconds, long milliseconds)
    {
        HomeStatus status = Pretend ?? hub.Home.Status;
        SettingsState settings = hub.Settings;
        LightsSnapshot lights = hub.Lights;
        MixerSnapshot mixer = hub.Mixer;
        toBroker.Step(seconds);
        toHome.Step(seconds);
        bool asking = false;
        foreach (Row row in shown)
        {
            row.Bar.Step(seconds);
            asking |= row.Bar.Asking;
        }
        if (asking)
        {
            mixerShown = null; // looked at again when the light's answer is due
        }

        if (!ReferenceEquals(settings, settingsShown))
        {
            HomeSettings home = settings.Settings.Home;
            broker.Set(home.Broker);
            port.Set(home.Port.ToString(CultureInfo.InvariantCulture));
            login.Set(home.Login);
            where.Set(home.Broker.Length > 0 ? $"{home.Broker}:{home.Port}" : "No address yet");
        }
        (bool, string?) has = (hub.Home.HasPassword, hub.Home.PasswordProblem);
        if (has != passwordShown)
        {
            passwordShown = has;
            forget.IsEnabled = has.Item1;
            kept.Set(has.Item2 ?? (has.Item1
                ? "A password is kept, encrypted by Windows for your account. It is not shown again, and it is not in the settings file or the log."
                : "No password is kept. Type the login's password and keep it: Windows encrypts it for your account."));
            kept.Coloured(TextBlock.ForegroundProperty, has.Item2 is null ? "Soft" : "Alert");
        }
        if (ReferenceEquals(status, statusShown) && ReferenceEquals(settings, settingsShown)
            && ReferenceEquals(lights, lightsShown) && ReferenceEquals(mixer, mixerShown))
        {
            return;
        }
        if (!ReferenceEquals(status, statusShown))
        {
            ShowStatus(status);
        }
        statusShown = status;
        settingsShown = settings;
        lightsShown = lights;
        mixerShown = mixer;
        ShowLights(status, lights, mixer, settings.Settings);
    }

    /// <summary>For --demo --shots: a light's row, to press and drag.</summary>
    public LightBar? BarOf(string id) => shown.Find(row => row.Id == id)?.Bar;

    private void Change(Func<HomeSettings, HomeSettings> change) => hub.Change(s => s with { Home = change(s.Home) });

    private void Keep()
    {
        if (password.Password.Length > 0)
        {
            hub.Home.SetPassword(password.Password);
            password.Clear();
        }
    }

    private void ShowStatus(HomeStatus status)
    {
        (string word, CableState cable) = status.State switch
        {
            HomeState.Connected => ("Connected", CableState.On),
            HomeState.Connecting => ("Connecting", CableState.Busy),
            HomeState.Waiting => ("Not connected", CableState.Broken),
            HomeState.Refused => ("Login refused", CableState.Broken),
            _ => ("Not set up", CableState.Idle),
        };
        state.Set(word.ToUpper(CultureInfo.CurrentCulture));
        state.Named(word);
        state.Coloured(TextBlock.ForegroundProperty, cable == CableState.Broken ? "Alert" : "Bright");
        toBroker.Set(cable);
        detail.Set(status.State switch
        {
            HomeState.NotSetUp => "No broker is set. Until one is, the app sends nothing to a network for lights.",
            HomeState.Refused => status.Text + " It is not tried again until the login or the password is changed, or you ask.",
            _ => status.Text,
        });
        again.ShowIf(status.State is HomeState.Waiting or HomeState.Refused);
    }

    private void ShowLights(HomeStatus status, LightsSnapshot lights, MixerSnapshot mixer, AppSettings settings)
    {
        bool reached = status.State == HomeState.Connected;
        toHome.Set(!reached ? CableState.Idle : lights.Heard ? CableState.On : CableState.Busy);
        offered.Set(!reached ? "Not reached" : !lights.Heard ? "No list of lights yet" : lights.Lights.Count == 1 ? "1 light" : lights.Lights.Count + " lights");
        if (!lights.Lights.Select(light => light.Id).SequenceEqual(shown.Select(row => row.Id)))
        {
            shown.Clear();
            rows.Children.Clear();
            foreach (LightInfo light in lights.Lights)
            {
                Grid lit = Parts.Columns("0*", "*");
                lit.Children.Add(new Border().Coloured(Border.BackgroundProperty, "SlabLit").At(0));
                string id = light.Id;
                var bar = new LightBar();
                bar.Moved += level => hub.MoveLight(id, level);
                bar.Switched += () => hub.ToggleLight(id);
                var row = new Row(id, Parts.Read("", 15, "Bright"), Parts.Read("", 13, "Soft"), Parts.Read("", 14), Parts.Block("", 20, "AccentText"), lit, bar);
                Grid line = Parts.Columns("*", "auto", "34");
                line.Margin = new Thickness(12, 6, 12, 6);
                row.State.Margin = new Thickness(10, 0, 0, 0);
                row.Fader.HorizontalAlignment = HorizontalAlignment.Right;
                line.Children.Add(Parts.Stack(row.Name, row.Where).At(0));
                line.Children.Add(row.State.At(1));
                line.Children.Add(row.Fader.At(2));
                var both = new Grid();
                both.Children.Add(lit);
                both.Children.Add(line);
                both.Children.Add(bar);
                Border slab = Parts.Slab(both, 0, 0);
                slab.Margin = new Thickness(0, 0, 0, 5);
                rows.Children.Add(slab);
                shown.Add(row);
            }
        }
        for (int i = 0; i < shown.Count; i++)
        {
            LightInfo light = lights.Lights[i];
            Row row = shown[i];
            row.Name.Set(light.Name);
            row.Where.Set((light.Area is null ? string.Empty : light.Area + ", ") + light.Id);
            // The slab is lit as far across as the light is bright, or as it was just dragged to.
            double share = !light.On ? 0 : light.Brightness is int level ? Math.Clamp(level / 255.0, 0, 1) : 1;
            if (row.Bar.Asking)
            {
                share = row.Bar.Value / row.Bar.Maximum;
                share = light.Dimmable ? share : share >= 0.5 ? 1 : 0;
            }
            else
            {
                row.Bar.Set(Math.Round(share * row.Bar.Maximum));
            }
            row.State.Set(
                share <= 0 ? "Off"
                : light.Dimmable && (row.Bar.Asking || light.Brightness is not null) ? "On, " + Math.Round(share * 100).ToString(CultureInfo.InvariantCulture) + " %"
                : "On");
            row.Bar.Named(light.Name + ", " + row.State.Text);
            row.Lit.ColumnDefinitions[0].Width = new GridLength(share, GridUnitType.Star);
            row.Lit.ColumnDefinitions[1].Width = new GridLength(1 - share, GridUnitType.Star);
            int[] faders = mixer.Faders.Where(f => f.Channel != ProtocolConstants.MasterChannel && Same(f.SourceId, light.Id)).Select(f => f.Channel).ToArray();
            row.Fader.Set(string.Join(" ", faders));
            row.Fader.Named(faders.Length == 0 ? "On no fader" : "On fader " + string.Join(" and ", faders));
        }

        none.Set(
            status.State != HomeState.Connected ? "No lights: the broker is not connected."
            : !lights.Heard ? "Connected, and Home Assistant has not sent its list of lights yet. It sends one when it is asked, when it starts, and once a minute."
            : lights.Lights.Count == 0 ? "Home Assistant's list is empty. A light is offered by giving it the label \"faderunner\" in Home Assistant."
            : string.Empty);
        none.ShowIf(lights.Lights.Count == 0);

        // The faders that are set to a light which is not in the list, and what Home Assistant sent that could not be read.
        string[] waiting = settings.Faders
            .Where(fader => SourceIds.IsLight(fader.Value) && !lights.Lights.Any(light => Same(light.Id, fader.Value)))
            .OrderBy(fader => fader.Key)
            .Select(fader => $"Fader {fader.Key} waits for {fader.Value}, which is not among them.")
            .ToArray();
        string said = string.Join("\n", waiting.Prepend(lights.Problem).Where(line => !string.IsNullOrEmpty(line)));
        trouble.Set(said);
        trouble.ShowIf(said.Length > 0);
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>One of the things that are joined: what it is, its name or state, and one line more.</summary>
    private static Border Node(string what, TextBlock name, TextBlock more)
    {
        name.Margin = new Thickness(0, 4, 0, 2);
        return Parts.Slab(Parts.Stack(Parts.Label(what), name, more), 14, 10);
    }

    private static Grid Field(string label, FrameworkElement box)
    {
        Grid line = Parts.Columns("90", "*");
        line.Margin = new Thickness(0, 0, 0, 8);
        line.Children.Add(Parts.Label(label).At(0));
        line.Children.Add(box.At(1));
        return line;
    }

    private static FrameworkElement Indented(FrameworkElement element)
    {
        element.Margin = new Thickness(90, 2, 0, 6);
        return element;
    }
}
