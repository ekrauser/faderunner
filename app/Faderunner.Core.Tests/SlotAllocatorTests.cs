using Faderunner.Core.Mixing;

namespace Faderunner.Core.Tests;

public class SlotAllocatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void A_program_takes_the_lowest_free_slot_when_it_plays()
    {
        var a = new SlotAllocator();
        a.Upsert("firefox.exe", true, At(0));
        a.Upsert("game.exe", true, At(1));
        Assert.Equal(new string?[] { "firefox.exe", "game.exe", null, null }, a.Slots);
    }

    [Fact]
    public void A_program_that_has_never_played_gets_no_slot()
    {
        var a = new SlotAllocator();
        Assert.Empty(a.Upsert("discord.exe", false, At(0)));
        Assert.All(a.Slots, slot => Assert.Null(slot));

        var changes = a.Upsert("discord.exe", true, At(5));
        Assert.Equal(new SlotChange(0, null, "discord.exe"), Assert.Single(changes));
    }

    [Fact]
    public void A_program_keeps_its_slot_when_it_goes_silent()
    {
        var a = new SlotAllocator();
        a.Upsert("firefox.exe", true, At(0));
        Assert.Empty(a.Upsert("firefox.exe", false, At(10)));
        Assert.Equal(0, a.SlotOf("firefox.exe"));
    }

    [Fact]
    public void Slots_do_not_reshuffle_when_one_is_freed()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));

        var changes = a.Remove("a.exe");

        Assert.Equal(new SlotChange(0, "a.exe", null), Assert.Single(changes));
        Assert.Equal(new string?[] { null, "b.exe", "c.exe", null }, a.Slots);
    }

    [Fact]
    public void A_freed_slot_is_reused_by_the_next_program()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Remove("a.exe");
        a.Upsert("c.exe", true, At(2));
        Assert.Equal(new string?[] { "c.exe", "b.exe", null, null }, a.Slots);
    }

    [Fact]
    public void A_fifth_program_takes_the_slot_of_the_one_silent_longest()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));
        a.Upsert("d.exe", true, At(3));
        a.Upsert("c.exe", false, At(10));  // silent since 10
        a.Upsert("b.exe", false, At(20));  // silent since 20

        var changes = a.Upsert("e.exe", true, At(30));

        Assert.Equal(new SlotChange(2, "c.exe", "e.exe"), Assert.Single(changes));
        Assert.Equal(new string?[] { "a.exe", "b.exe", "e.exe", "d.exe" }, a.Slots);
    }

    [Fact]
    public void A_playing_program_is_never_evicted_and_the_newcomer_waits()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));
        a.Upsert("d.exe", true, At(3));

        Assert.Empty(a.Upsert("e.exe", true, At(4)));
        Assert.Equal(-1, a.SlotOf("e.exe"));

        // When a slot's program ends, the waiting one gets that slot.
        var changes = a.Remove("b.exe");
        Assert.Equal(new SlotChange(1, "b.exe", "e.exe"), Assert.Single(changes));
    }

    [Fact]
    public void A_waiting_program_gets_in_when_an_occupant_goes_silent()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));
        a.Upsert("d.exe", true, At(3));
        a.Upsert("e.exe", true, At(4));

        var changes = a.Upsert("d.exe", false, At(5));

        Assert.Equal(new SlotChange(3, "d.exe", "e.exe"), Assert.Single(changes));
    }

    [Fact]
    public void A_waiting_program_that_stops_playing_stops_waiting()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));
        a.Upsert("d.exe", true, At(3));
        a.Upsert("e.exe", true, At(4));
        a.Upsert("e.exe", false, At(5));

        var changes = a.Remove("a.exe");

        Assert.Equal(new SlotChange(0, "a.exe", null), Assert.Single(changes));
    }

    [Fact]
    public void An_evicted_program_comes_back_through_the_normal_rules()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));
        a.Upsert("d.exe", true, At(3));
        a.Upsert("a.exe", false, At(4));
        a.Upsert("e.exe", true, At(5));          // evicts a.exe from slot 0
        a.Upsert("b.exe", false, At(6));

        var changes = a.Upsert("a.exe", true, At(7));

        Assert.Equal(new SlotChange(1, "b.exe", "a.exe"), Assert.Single(changes));
    }

    [Fact]
    public void An_ignored_program_never_gets_a_slot()
    {
        var a = new SlotAllocator(new AllocatorOptions { Ignored = ["noisy.exe"] });
        Assert.Empty(a.Upsert("NOISY.EXE", true, At(0)));
        Assert.All(a.Slots, slot => Assert.Null(slot));
    }

    [Fact]
    public void A_pinned_slot_is_reserved_for_its_program()
    {
        var a = new SlotAllocator(new AllocatorOptions
        {
            Pins = new Dictionary<string, int> { ["discord.exe"] = 0 },
        });

        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));
        a.Upsert("c.exe", true, At(2));
        Assert.Equal(new string?[] { null, "a.exe", "b.exe", "c.exe" }, a.Slots);

        // With the three open slots all playing, a fourth unpinned program waits
        // even though the pinned slot is empty.
        Assert.Empty(a.Upsert("d.exe", true, At(3)));

        a.Upsert("discord.exe", true, At(4));
        Assert.Equal("discord.exe", a.Slots[0]);
    }

    [Fact]
    public void Keys_are_case_insensitive()
    {
        var a = new SlotAllocator();
        a.Upsert("Firefox.exe", true, At(0));
        Assert.Equal(0, a.SlotOf("firefox.EXE"));
        Assert.Empty(a.Upsert("FIREFOX.EXE", true, At(1)));
    }

    [Fact]
    public void Reset_empties_every_slot()
    {
        var a = new SlotAllocator();
        a.Upsert("a.exe", true, At(0));
        a.Upsert("b.exe", true, At(1));

        var changes = a.Reset();

        Assert.Equal(2, changes.Count);
        Assert.All(a.Slots, slot => Assert.Null(slot));
        // And the programs are forgotten: a.exe is new again.
        Assert.Equal(new SlotChange(0, null, "a.exe"), Assert.Single(a.Upsert("a.exe", true, At(2))));
    }
}
