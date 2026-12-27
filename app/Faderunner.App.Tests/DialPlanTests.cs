using System.Windows;
using Faderunner.App.Ui;

namespace Faderunner.App.Tests;

/// <summary>The mode switch's layout, for one mode to five.</summary>
public sealed class DialPlanTests
{
    /// <summary>What the rail has under its page keys at the window's smallest size.</summary>
    private const double Room = 119;

    private static DialPlan Plan(params string[] words) => new([.. words.Select(word => new Size(Math.Ceiling(word.Length * 6.25), 14))]);

    [Theory]
    [InlineData("MIXER")]
    [InlineData("MIXER", "DAW")]
    [InlineData("MIXER", "DAW", "CONTROLS")]
    [InlineData("MIXER", "DAW", "CONTROLS", "OBS")]
    [InlineData("MIXER", "DAW", "CONTROLS", "OBS", "LIGHTS")]
    public void Every_word_is_in_the_rail_and_on_nothing_else(params string[] words)
    {
        DialPlan plan = Plan(words);
        Assert.Equal(plan.Angles.Order(), plan.Angles);
        for (int i = 0; i < words.Length; i++)
        {
            Rect word = plan.Words[i];
            Assert.True(word.Left >= 0 && word.Right <= DialPlan.Wide && word.Top >= 0, words[i]);
            var nearest = new Point(Math.Clamp(plan.Centre.X, word.Left, word.Right), Math.Clamp(plan.Centre.Y, word.Top, word.Bottom));
            Assert.True((nearest - plan.Centre).Length >= DialPlan.Well, words[i]);
            Assert.DoesNotContain(plan.Words.Where((_, other) => other != i), other => other.IntersectsWith(word));
        }
        Assert.True(plan.Height <= Room, $"{plan.Height}");
    }

    [Fact]
    public void A_turned_knob_goes_to_the_nearest_position_it_may_stand_at()
    {
        DialPlan plan = Plan("MIXER", "DAW", "CONTROLS");
        Assert.Equal([-60, 60, 180], plan.Angles);
        Assert.Equal(1, plan.Nearest(5, _ => true));
        Assert.Equal(0, plan.Nearest(5, i => i != 1));
        Assert.Equal(2, plan.Nearest(-125, _ => true)); // the short way round
        Assert.Equal(-1, plan.Nearest(0, _ => false));
        Assert.Equal(60, plan.AngleOf(DialPlan.At(plan.Centre, 60, 20)), 6);
    }
}
