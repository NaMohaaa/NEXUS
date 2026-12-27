using Nexus.Core.Fire;

namespace Nexus.Tests.CoreServices;

public sealed class FlameMoodTests
{
    private static void Burn(FlameMood mood, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.05) mood.Step(0.05);
    }

    [Fact]
    public void It_flares_up_in_two_seconds_and_calms_down_in_eight()
    {
        var mood = new FlameMood();
        Assert.Equal(FirePainter.Normal, mood.Strength);
        mood.Feel(0);
        Burn(mood, 20);
        Assert.InRange(mood.Strength, 0, 0.01);

        mood.Feel(1);
        Burn(mood, 0.3);
        Assert.InRange(mood.Strength, 0.2, 0.6);
        Burn(mood, 1.7);
        Assert.InRange(mood.Strength, 0.94, 1);

        mood.Feel(0);
        Burn(mood, 2);
        Assert.InRange(mood.Strength, 0.4, 0.6);
        Burn(mood, 6);
        Assert.InRange(mood.Strength, 0, 0.06);
    }

    [Fact]
    public void Small_changes_are_left_alone()
    {
        var mood = new FlameMood();
        mood.Feel(0.30);
        Burn(mood, 20);
        var before = mood.Strength;
        foreach (var load in (double[])[0.32, 0.28, 0.33, 0.27])
        {
            mood.Feel(load);
            Burn(mood, 2);
        }
        Assert.Equal(before, mood.Strength, 3);
        mood.Feel(0.45);
        Burn(mood, 5);
        Assert.True(mood.Strength > before + 0.1);
    }

    [Theory]
    [InlineData(-3, 0), InlineData(0.05, 0), InlineData(0.8, 1), InlineData(7, 1)]
    public void Every_load_has_a_strength(double load, double strength)
    {
        var mood = new FlameMood();
        mood.Feel(load);
        Burn(mood, 30);
        Assert.Equal(strength, mood.Strength, 2);
        mood.Relax();
        Burn(mood, 30);
        Assert.Equal(FirePainter.Normal, mood.Strength, 2);
    }

    [Fact]
    public void A_wild_fire_moves_faster_and_a_pause_does_not_make_it_jump()
    {
        double Way(double load)
        {
            var mood = new FlameMood();
            mood.Feel(load);
            Burn(mood, 30);
            var start = mood.Moment;
            mood.Step(0.1);
            return (mood.Moment - start + 1) % 1;
        }
        Assert.True(Way(0) < Way(0.425) && Way(0.425) < Way(1));

        var paused = new FlameMood();
        paused.Step(3600);
        Assert.InRange(paused.Moment, 0, 0.2);
        paused.Step(-5);
        Assert.InRange(paused.Moment, 0, 0.2);
    }

    [Fact]
    public void The_words_for_the_mood_do_not_flicker()
    {
        Assert.Equal([0, 1, 2], new[] { 0.10, 0.30, 0.90 }.Select(load => FlameMood.LevelOf(load, 0)));
        // A little less than what made it busy is still busy.
        Assert.Equal(0, FlameMood.LevelOf(0.15, 0));
        Assert.Equal(1, FlameMood.LevelOf(0.15, 1));
        Assert.Equal(0, FlameMood.LevelOf(0.12, 1));
        Assert.Equal(1, FlameMood.LevelOf(0.52, 1));
        Assert.Equal(2, FlameMood.LevelOf(0.52, 2));
    }
}
