using Faderunner.App.Ui;
using Faderunner.Core.Lights;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App.Tests;

/// <summary>The Faders page without the page: which lines there are, and where a dragged one may go.</summary>
public sealed class FaderMapTests
{
    private const int Master = ProtocolConstants.MasterChannel;

    private static readonly LightsSnapshot Lights = new(true, true, null, [new("light.couch", "Couch lamp", "Loft", true, 150, true)]);

    private static ProgramView Program(string key, int fader, params int[] may) =>
        new(key, key.ToUpperInvariant(), true, fader, Enumerable.Range(1, 4).Select(may.Contains).ToArray());

    private static FaderMap Map(AppSettings settings, bool mic = false, params ProgramView[] programs) =>
        new(new MixerSnapshot(true, "0.4.2", null, "mixer", [], mic, "Speakers", "Desk microphone", [], programs), settings, Lights);

    private static MapSource Source(FaderMap map, string id) => map.Sources().Single(s => s.Id == id);

    [Fact]
    public void A_line_says_whether_the_mixer_or_the_settings_put_it_there()
    {
        AppSettings settings = new AppSettings().WithPin("b", 2).WithPin("gone", 3).WithFader(4, "light.couch");
        FaderMap map = Map(settings, false, Program("a", 1, 1), Program("b", 2, 2));

        Assert.Equal(
            [
                new(SourceGroup.Program, "a", 1, WireKind.Automatic),
                new(SourceGroup.Program, "b", 2, WireKind.Fixed),
                new(SourceGroup.Program, "gone", 3, WireKind.Waiting),
                new(SourceGroup.Light, "light.couch", 4, WireKind.Fixed),
                new MapWire(SourceGroup.Windows, SourceIds.Output, Master, WireKind.Automatic),
            ],
            map.Wires());
        Assert.Equal("Not running", Source(map, "gone").State);
    }

    [Fact]
    public void A_light_that_is_not_offered_keeps_its_row_and_its_line_waits()
    {
        FaderMap map = Map(new AppSettings().WithFader(1, "light.shed"));

        Assert.False(Source(map, "light.shed").Live);
        Assert.Contains(new MapWire(SourceGroup.Light, "light.shed", 1, WireKind.Waiting), map.Wires());
    }

    [Fact]
    public void The_masters_line_comes_from_what_it_has()
    {
        Assert.Contains(new MapWire(SourceGroup.Windows, SourceIds.Microphone, Master, WireKind.Automatic), Map(new AppSettings(), mic: true).Wires());
    }

    [Fact]
    public void Every_line_has_a_row_to_come_from()
    {
        AppSettings settings = new AppSettings().WithPin("gone", 1).WithFader(2, "light.shed").WithFader(3, SourceIds.Microphone).WithFader(4, SourceIds.Nothing);
        FaderMap map = Map(settings, false, Program("a", 1, 1));

        IReadOnlyList<MapSource> rows = map.Sources();
        Assert.All(map.Wires(), wire => Assert.Contains(rows, row => row.Group == wire.Group && row.Id == wire.Id));
        Assert.DoesNotContain(map.Wires(), wire => wire.Fader == 4);
    }

    [Fact]
    public void A_program_goes_only_where_the_mixer_lets_it()
    {
        FaderMap map = Map(new AppSettings(), false, Program("a", 1, 1, 3));
        MapSource a = Source(map, "a");

        Assert.Equal([1, 3], Enumerable.Range(0, ProtocolConstants.Channels).Where(fader => map.May(a, fader)));
    }

    [Fact]
    public void A_program_with_a_fader_of_its_own_can_be_moved_to_any_that_takes_programs()
    {
        FaderMap map = Map(new AppSettings().WithPin("a", 1).WithFader(4, "light.couch"), false, Program("a", 1, 1));
        MapSource a = Source(map, "a");

        Assert.Equal([1, 2, 3], Enumerable.Range(0, ProtocolConstants.Channels).Where(fader => map.May(a, fader)));
    }

    [Fact]
    public void A_program_that_is_never_to_have_a_fader_cannot_be_dragged_to_one()
    {
        FaderMap map = Map(new AppSettings().WithIgnored("a"), false, Program("a", 0));

        Assert.DoesNotContain(Enumerable.Range(0, ProtocolConstants.Channels), fader => map.May(Source(map, "a"), fader));
    }

    [Fact]
    public void The_master_takes_windows_devices_and_nothing_else()
    {
        FaderMap map = Map(new AppSettings(), false, Program("a", 1, 1));

        Assert.True(map.May(Source(map, SourceIds.Microphone), Master));
        Assert.False(map.May(Source(map, "light.couch"), Master));
        Assert.False(map.May(Source(map, "a"), Master));
        Assert.True(map.May(Source(map, "light.couch"), 2));
    }

    [Fact]
    public void A_light_that_moves_gives_its_old_fader_back_to_programs()
    {
        AppSettings settings = FaderMap.Given(new AppSettings().WithFader(4, "light.couch"), "light.couch", 4, 2);

        Assert.Equal("light.couch", settings.Faders[2]);
        Assert.False(settings.Faders.ContainsKey(4));
        Assert.Empty(FaderMap.Given(settings, "light.couch", 2, 0).Faders);
    }

    [Fact]
    public void A_fader_that_has_something_else_by_now_is_left_alone()
    {
        AppSettings settings = FaderMap.Given(new AppSettings().WithFader(4, SourceIds.Nothing), "light.couch", 4, 2);

        Assert.Equal(SourceIds.Nothing, settings.Faders[4]);
    }
}
