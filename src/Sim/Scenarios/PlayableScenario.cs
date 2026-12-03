using PointBlank.Sim.Artillery;
using PointBlank.Sim.Data;
using PointBlank.Sim.Fire;
using PointBlank.Sim.Map;
using PointBlank.Sim.Morale;
using PointBlank.Sim.Movement;
using PointBlank.Sim.Orders;
using PointBlank.Sim.Org;
using PointBlank.Sim.Replays;
using PointBlank.Sim.Sight;
using PointBlank.Sim.Spotting;
using PointBlank.Sim.Suppression;
using PointBlank.Sim.UnitAi;

namespace PointBlank.Sim.Scenarios;

/// <summary>
/// The two first playable scenarios (item 2.7). The player commands the US side through the normal order pipeline; the
/// German side is a simple scripted defender: at tick 0 its fighting squad (4) is ordered to Defend facing the Americans and
/// from then on acts on the unit AI alone, using only what its own side knows. There is no commander AI (milestone 6) and no
/// scripted reaction. A headless run (the runner) also gives the US side a simple scripted plan, or none (<c>-idle</c>).
/// There are no vehicles yet (milestone 5), so <c>fix-and-assault</c> has no tank: a third rifle squad stands in for it as the
/// base of fire. A referee (<see cref="BattleFlow"/>) ends the battle. Squads: US 0, 1, 2 rifle squads (fix: 3 is the platoon HQ;
/// bombard: 1 is the platoon HQ), then in both the German Gruppe (4) and the German platoon HQ (fix: 5; bombard: 3).
/// </summary>
internal sealed class PlayableScenario : IScenario
{
    public const string FixAndAssaultId = "fix-and-assault";
    public const string BombardAndCreepId = "bombard-and-creep";

    private const int FixLimit = 6000;
    private const int BombardLimit = 7200;
    private const int BombardAdvance = 1600;

    private static readonly string[] ControlLines =
    [
        "Left-click a squad, or drag a box, to select. Shift adds.",
        "Pick an order (M move, F fast, S sneak, B fall back, D defend, A fire, C call fire), then right-click the map.",
        "H hold, R rules of engagement, Space pause, 1 / 2 / 4 speed, L symbols, F1 to F4 overlays.",
        "Arrow keys or the middle mouse drag move the view; the wheel zooms.",
    ];

    private static readonly Lazy<DataSet> Data = new(() => DataLoader.LoadDirectory(DataDirectory()));

    private readonly bool _fix;
    private readonly bool _plan;

    public PlayableScenario(bool fix, bool plan)
    {
        _fix = fix;
        _plan = plan;
        var map = BuildMap(fix);
        Map = new ContentRef(map.Id, 1, map.ComputeContentHash());
        var orders = new List<ReplayOrder>
        {
            // The defender: his fighting squad defends facing east.
            new(0, "order", [1, 4, (long)OrderKind.Defend, 340_000, 60_000]),
        };
        if (plan && fix)
        {
            // A simple attacker: the third squad (2) fires on the position as the base of fire while the other two (0 and 1)
            // move up to a start line at x = 190 m, then assault the position at tick 700.
            orders.Add(new(0, "order", [0, 2, (long)OrderKind.Fire, 100_000, 60_000]));
            orders.Add(new(0, "order", [0, 0, (long)OrderKind.Move, 190_000, 40_000]));
            orders.Add(new(0, "order", [0, 1, (long)OrderKind.Move, 190_000, 80_000]));
            orders.Add(new(700, "order", [0, 0, (long)OrderKind.MoveFast, 112_000, 48_000]));
            orders.Add(new(700, "order", [0, 1, (long)OrderKind.MoveFast, 112_000, 72_000]));
        }
        else if (plan)
        {
            // The platoon HQ (1) calls fire on the hedge; the rifle squads creep up once it has landed.
            orders.Add(new(0, "order", [0, 1, (long)OrderKind.CallFire, 112_000, 60_000]));
            orders.Add(new(BombardAdvance, "order", [0, 0, (long)OrderKind.Sneak, 112_000, 52_000]));
            orders.Add(new(BombardAdvance, "order", [0, 2, (long)OrderKind.Sneak, 112_000, 68_000]));
        }

        ScriptedOrders = orders;
    }

    /// <summary>The briefing of each playable scenario, for the menu and the briefing screen.</summary>
    public static IReadOnlyList<ScenarioBriefing> Briefings { get; } = [Brief(true), Brief(false)];

    public string Id => (_fix ? FixAndAssaultId : BombardAndCreepId) + (_plan ? string.Empty : "-idle");

    public ContentRef Map { get; }

    public IReadOnlyList<ContentRef> Forces => _fix
        ? [new("us_rifle_squad", 3), new("us_platoon_hq", 1), new("de_gruppe", 1), new("de_zugtrupp", 1)]
        : [new("us_rifle_squad", 2), new("us_platoon_hq", 1), new("de_gruppe", 1), new("de_zugtrupp", 1)];

    public int Ticks => _fix ? FixLimit : BombardLimit;

    /// <summary>Args: [side (0 us, 1 de), unit, order kind, x mm, y mm].</summary>
    public IReadOnlyList<ReplayOrder> ScriptedOrders { get; }

    public World CreateWorld(ulong seed)
    {
        var data = Data.Value;
        var map = BuildMap(_fix);
        var org = new OrgSystem(OrgTables.FromData(data));
        var suppression = new SuppressionSystem(org, SuppressionRules.FromData(data));
        var move = new MovementSystem(map, org, MovementRules.FromData(data), suppression);
        var sight = SightRules.FromData(data);
        var los = new LineOfSight(map, sight);
        var spot = new SpottingSystem(map, org, move, los, SpottingRules.FromData(data), suppression);
        var fire = new FireSystem(map, org, sight, FireRules.FromData(data), spot, suppression);
        var command = new CommandSystem(org, move, CommandRules.FromData(data), fire, suppression);
        var ai = new UnitAiSystem(map, org, move, fire, command, UnitAiRules.FromData(data));
        var morale = new MoraleSystem(org, MoraleRules.FromData(data), suppression, command, move, spot);
        var flow = new BattleFlow(org, _fix ? 100 : 110, 60, 30, Ticks);

        // Fix and assault has no artillery: the platoon HQ's radio then has no battery to call.
        ISimSystem[] systems = _fix
            ? [new MapSystem(map), org, command, move, spot, ai, fire, suppression, morale, flow]
            : [new MapSystem(map), org, command, move, spot, ai, fire, new ArtillerySystem(map, org, los, ArtilleryRules.FromData(data), command, suppression, morale), suppression, morale, flow];
        var world = new World(seed, systems);

        var rng = new SimRng((seed * 7919UL) + (_fix ? 53UL : 67UL));
        Fixed Jitter(int metres) => Fixed.FromRatio(rng.NextInt(-metres * 1000, (metres * 1000) + 1), 1000);
        Fixed At(int metres, int j) => Fixed.FromInt(metres) + Jitter(j);
        if (_fix)
        {
            org.SpawnSquad("us_rifle_squad", At(265, 3), At(38, 4), Posture.Kneeling); // 0: 1st squad
            org.SpawnSquad("us_rifle_squad", At(265, 3), At(82, 4), Posture.Kneeling); // 1: 2nd squad
            org.SpawnSquad("us_rifle_squad", At(262, 3), At(60, 4), Posture.Kneeling); // 2: 3rd squad, the tank's stand-in
            org.SpawnSquad("us_platoon_hq", At(285, 3), At(60, 4), Posture.Kneeling); // 3
            org.SpawnSquad("de_gruppe", At(102, 2), At(60, 4), Posture.Kneeling); // 4
            org.SpawnSquad("de_zugtrupp", At(62, 3), At(60, 5), Posture.Prone); // 5
        }
        else
        {
            org.SpawnSquad("us_rifle_squad", At(308, 3), At(45, 4), Posture.Prone); // 0
            org.SpawnSquad("us_platoon_hq", At(340, 3), At(55, 5), Posture.Kneeling); // 1
            org.SpawnSquad("us_rifle_squad", At(308, 3), At(75, 4), Posture.Prone); // 2
            org.SpawnSquad("de_zugtrupp", At(60, 3), At(60, 5), Posture.Prone); // 3
            var de = org.SpawnSquad("de_gruppe", Fixed.FromInt(104), Fixed.FromInt(60), Posture.Prone); // 4
            var step = Fixed.FromInt(36) / Fixed.FromInt(Math.Max(1, de.Soldiers.Count - 1));
            for (var i = 0; i < de.Soldiers.Count; i++)
            {
                de.Soldiers[i].X = At(104, 1);
                de.Soldiers[i].Y = Fixed.FromInt(42) + (step * Fixed.FromInt(i)) + Jitter(1);
            }
        }

        return world;
    }

    public ISimInput CreateInput(ReplayOrder order)
    {
        if (order.Type == "order" && order.Args is [var side, var unit, var kind, var x, var y]
            && side is 0 or 1 && unit is >= 0 and <= 5 && kind is >= 0 and <= byte.MaxValue && Enum.IsDefined((OrderKind)kind)
            && x is >= 0 and <= 1_000_000 && y is >= 0 and <= 1_000_000)
        {
            return new IssueOrderInput(
                side == 0 ? "us" : "de", (int)unit, new Order((OrderKind)kind, Fixed.FromRatio(x, 1000), Fixed.FromRatio(y, 1000)));
        }

        throw new FormatException($"Invalid order '{order.Type}' [{string.Join(", ", order.Args)}] for scenario '{Id}'.");
    }

    /// <summary>outcome: 0 victory, 1 defeat, 2 time up, -1 still going.</summary>
    public IReadOnlyList<Metric> Measure(World world)
    {
        var f = world.GetSystem<BattleFlow>();
        return
        [
            new("outcome", Fixed.FromInt(f.Outcome)),
            new("end_tick", Fixed.FromInt((int)f.EndTick)),
            new("us_killed", Fixed.FromInt(f.UsKilled)),
            new("us_wounded", Fixed.FromInt(f.UsWounded)),
            new("de_killed", Fixed.FromInt(f.DeKilled)),
            new("de_wounded", Fixed.FromInt(f.DeWounded)),
        ];
    }

    private static GameMap BuildMap(bool fix)
    {
        if (!fix)
        {
            return BombardCreepScenario.BuildMap();
        }

        // 400 x 120 m. The German hedge at x = 108 m; a hedge at x = 250 m behind the US start; a wood north of the
        // centre (x 150 to 200 m, y 8 to 72 m) and a smaller one south (x 170 to 210 m, y 90 to 116 m) to approach under.
        var map = new GameMap("fix-and-assault", 200, 60);
        for (var ty = 0; ty < map.Height; ty++)
        {
            map.SetHedge(53, ty, EdgeSide.East, true);
            map.SetHedge(124, ty, EdgeSide.East, true);
        }

        for (var tx = 75; tx < 100; tx++)
        {
            for (var ty = 4; ty < 36; ty++)
            {
                map.SetTerrain(tx, ty, TerrainType.LightWoods);
            }
        }

        for (var tx = 85; tx < 105; tx++)
        {
            for (var ty = 45; ty < 58; ty++)
            {
                map.SetTerrain(tx, ty, TerrainType.LightWoods);
            }
        }

        return map;
    }

    private static ScenarioBriefing Brief(bool fix) => fix
        ? new ScenarioBriefing(
            FixAndAssaultId,
            "Fix and Assault",
            "Pin the German machine-gun position with fire, then take it.",
            [
                "Take the German position on the far (west) hedge line, about 160 m ahead.",
                "Put its machine gun and riflemen out of action or drive them off, then get men onto the ground.",
                "You lose if too few of your men can still fight. You have 10 minutes.",
            ],
            [
                "Two rifle squads (1 and 2): the assault force.",
                "A third rifle squad (3): your base of fire. It stands in for the tank, see below.",
                "A platoon HQ.",
                "Against you: a German squad with its machine gun, and a small HQ behind it.",
            ],
            [
                "There is no tank yet: vehicles come with milestone 5. The third rifle squad stands in for it.",
                "There is no artillery in this scenario.",
                "The enemy is a simple scripted defender, not a commander: it holds its ground.",
            ],
            ControlLines,
            FixLimit)
        : new ScenarioBriefing(
            BombardAndCreepId,
            "Bombard and Creep",
            "Call artillery on the hedge, then creep up behind the barrage.",
            [
                "Take the hedge line, about 200 m ahead, from the German squad behind it.",
                "Call fire on the hedge with the platoon HQ, then creep up with the rifle squads while the enemy keeps its head down.",
                "You lose if too few of your men can still fight. You have 12 minutes.",
            ],
            [
                "Two rifle squads, lying in a dip behind a ridge that hides them from the hedge.",
                "A platoon HQ with a radio: only it can call fire (key C, then right-click the target).",
                "Against you: a German squad behind the hedge, and a small HQ behind it.",
            ],
            [
                "The Germans are behind a hedge: there are no foxholes or trenches yet.",
                "Missions are limited, and shells take time to arrive. There is no tank or other vehicle yet (milestone 5).",
                "The enemy is a simple scripted defender, not a commander: it holds its ground.",
            ],
            ControlLines,
            BombardLimit);

    /// <summary>The nearest <c>data</c> folder holding <c>artillery.json</c>, above the binaries or the working directory.</summary>
    private static string DataDirectory()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "data");
                if (File.Exists(Path.Combine(candidate, "artillery.json")))
                {
                    return candidate;
                }
            }
        }

        return "data";
    }
}
