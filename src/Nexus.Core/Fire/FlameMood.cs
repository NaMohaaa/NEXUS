namespace Nexus.Core.Fire;

/// <summary>Turns how hard the PC works into a fire that flares up quickly, calms down slowly and does not twitch at every little change.</summary>
public sealed class FlameMood
{
    /// <summary>The time until about 95 % of a change is done.</summary>
    private const double RiseSeconds = 2, CalmSeconds = 8;
    /// <summary>Some percent are always in use, and long before 100 % a PC is busy.</summary>
    private const double Idle = 0.05, Busy = 0.80;
    /// <summary>Smaller changes of the load are left alone.</summary>
    private const double Unimportant = 0.06;
    /// <summary>How long the loop of the film takes.</summary>
    private const double CalmLoop = 3.2, NormalLoop = 2.4, WildLoop = 1.7;
    /// <summary>After a pause the fire goes on where it was instead of jumping.</summary>
    private const double LongestStep = 0.25;

    private double _aim = FirePainter.Normal;

    /// <summary>0 is calm, 1 is wild.</summary>
    public double Strength { get; private set; } = FirePainter.Normal;

    /// <summary>Where in the loop the fire is, from 0 to 1.</summary>
    public double Moment { get; private set; }

    /// <summary>The fire takes its strength from this load, until it hears of another one.</summary>
    /// <param name="load">From 0 to 1.</param>
    public void Feel(double load)
    {
        var aim = Math.Clamp((load - Idle) / (Busy - Idle), 0, 1);
        if (aim is 0 or 1 || Math.Abs(aim - _aim) >= Unimportant) _aim = aim;
    }

    /// <summary>The fire burns as usual, whatever the PC does.</summary>
    public void Relax() => _aim = FirePainter.Normal;

    /// <param name="seconds">Since the last step.</param>
    public void Step(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, LongestStep);
        Strength += (_aim - Strength) * (1 - Math.Exp(-3 * seconds / (_aim > Strength ? RiseSeconds : CalmSeconds)));

        var loop = Strength < FirePainter.Normal
            ? double.Lerp(CalmLoop, NormalLoop, Strength / FirePainter.Normal)
            : double.Lerp(NormalLoop, WildLoop, (Strength - FirePainter.Normal) / (1 - FirePainter.Normal));
        Moment = (Moment + seconds / loop) % 1;
    }
}
