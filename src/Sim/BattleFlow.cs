using System.Globalization;
using PointBlank.Sim.Org;

namespace PointBlank.Sim;

/// <summary>How a playable battle ended (item 2.7).</summary>
public enum BattleOutcome
{
    /// <summary>The US side took the objective, or the Germans were put out of the fight.</summary>
    Victory,

    /// <summary>The US force can no longer fight.</summary>
    Defeat,

    /// <summary>The time limit ran out with the objective not taken.</summary>
    TimeUp,
}

/// <summary>The plain end-of-battle text (item 2.7); milestone 7 builds the real results screen.</summary>
public sealed record BattleVerdict(BattleOutcome Outcome, long Tick, string Headline, IReadOnlyList<string> Lines);

/// <summary>What a playable scenario tells the player before it starts (item 2.7).</summary>
public sealed record ScenarioBriefing(
    string Id,
    string Title,
    string Summary,
    IReadOnlyList<string> Objective,
    IReadOnlyList<string> Forces,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Controls,
    int TimeLimitTicks);

/// <summary>
/// The referee of a playable battle (item 2.7): it ends the battle and writes the results. It reads both sides' truth, as a
/// referee must; it gives no orders and no side may read it except through <see cref="PlayerBattle.Result"/> once the battle
/// is over. The US side wins when the position is taken (no able German within <c>radius</c> metres of the objective and at
/// least <see cref="TakersNeeded"/> able US men there) or when no able German is left; it loses when fewer than
/// <see cref="BrokenBelow"/> able US men are left; otherwise the time limit decides. The state is hashed.
/// </summary>
internal sealed class BattleFlow(OrgSystem org, int objectiveX, int objectiveY, int radius, int timeLimitTicks) : ISimSystem
{
    public const int TakersNeeded = 3;
    public const int BrokenBelow = 4;
    private const int CheckEvery = 10;

    public BattleVerdict? Result { get; private set; }

    public int Outcome { get; private set; } = -1;

    public long EndTick { get; private set; } = -1;

    public int UsKilled { get; private set; }

    public int UsWounded { get; private set; }

    public int DeKilled { get; private set; }

    public int DeWounded { get; private set; }

    public void Tick(World world)
    {
        // World.Tick counts completed ticks, so this call is the tick that completes number Tick + 1.
        var done = world.Tick + 1;
        if (Result != null || (done % CheckEvery != 0 && done < timeLimitTicks))
        {
            return;
        }

        int usAble = 0, deAble = 0, takers = 0, deInZone = 0;
        var zone = Fixed.FromInt(radius) * Fixed.FromInt(radius);
        var (ox, oy) = (Fixed.FromInt(objectiveX), Fixed.FromInt(objectiveY));
        foreach (var squad in org.Squads)
        {
            foreach (var s in squad.Soldiers.Where(s => s.CanLead))
            {
                var inside = ((s.X - ox) * (s.X - ox)) + ((s.Y - oy) * (s.Y - oy)) <= zone;
                if (squad.Side == "us")
                {
                    usAble++;
                    takers += inside ? 1 : 0;
                }
                else
                {
                    deAble++;
                    deInZone += inside ? 1 : 0;
                }
            }
        }

        BattleOutcome? outcome = null;
        if (deAble == 0 || (deInZone == 0 && takers >= TakersNeeded))
        {
            outcome = BattleOutcome.Victory;
        }
        else if (usAble < BrokenBelow)
        {
            outcome = BattleOutcome.Defeat;
        }
        else if (done >= timeLimitTicks)
        {
            outcome = BattleOutcome.TimeUp;
        }

        if (outcome is { } o)
        {
            Finish(done, o, deAble == 0);
        }
    }

    private void Finish(long tick, BattleOutcome outcome, bool destroyed)
    {
        (UsKilled, UsWounded) = Count("us");
        (DeKilled, DeWounded) = Count("de");
        var usTotal = org.Squads.Where(q => q.Side == "us").Sum(q => q.Soldiers.Count);
        var deTotal = org.Squads.Where(q => q.Side == "de").Sum(q => q.Soldiers.Count);
        var seconds = tick / World.TicksPerSecond;
        var time = string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:00}:{seconds % 60:00}");
        var headline = outcome switch
        {
            BattleOutcome.Victory => destroyed ? "VICTORY: the German force is destroyed" : "VICTORY: the position is taken",
            BattleOutcome.Defeat => "DEFEAT: your force can no longer fight",
            _ => "TIME UP: the position was not taken",
        };
        Outcome = (int)outcome;
        EndTick = tick;
        Result = new BattleVerdict(
            outcome,
            tick,
            headline,
            [
                $"Battle time: {time}",
                $"Your losses: {UsKilled} killed, {UsWounded} wounded or out of action, of {usTotal} men.",
                $"German losses: {DeKilled} killed, {DeWounded} wounded or out of action, of {deTotal} men (the referee's count).",
            ]);
    }

    private (int Killed, int Wounded) Count(string side)
    {
        var men = org.Squads.Where(q => q.Side == side).SelectMany(q => q.Soldiers).ToArray();
        return (men.Count(s => s.Health == HealthState.Dead), men.Count(s => s.Health is HealthState.Wounded or HealthState.Incapacitated));
    }

    public void AppendState(StateHasher hasher)
    {
        hasher.Add(Outcome);
        hasher.Add(EndTick);
        hasher.Add(UsKilled);
        hasher.Add(UsWounded);
        hasher.Add(DeKilled);
        hasher.Add(DeWounded);
    }
}
