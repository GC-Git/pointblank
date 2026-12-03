using PointBlank.Presentation;
using PointBlank.Sim.Orders;
using PointBlank.Sim.Org;
using PointBlank.Sim.Replays;
using PointBlank.Sim.Scenarios;

namespace PointBlank.Sim.Tests.Presentation;

/// <summary>Item 2.7: the two playable scenarios, their referee, the menu, the briefing and the results text.</summary>
public class PlayableScenarioTests
{
    private static readonly string[] Ids = [PlayableScenario.FixAndAssaultId, PlayableScenario.BombardAndCreepId];

    public static IEnumerable<object[]> Scenarios() => Ids.Select(id => new object[] { id });

    private static PlayerBattle Run(string id, ulong seed, bool script, int ticks)
    {
        var battle = PlayerBattle.Create(id, seed, script);
        for (var i = 0; i < ticks && battle.Result == null; i++)
        {
            battle.Step();
        }

        return battle;
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Playable_scenarios_are_listed_with_a_briefing(string id)
    {
        Assert.Contains(id, PlayerBattle.ScenarioIds);
        var briefing = Assert.Single(PlayerBattle.Playable, b => b.Id == id);
        Assert.NotEmpty(briefing.Objective);
        Assert.NotEmpty(briefing.Forces);
        Assert.NotEmpty(briefing.Missing);
        Assert.NotEmpty(briefing.Controls);
        Assert.True(briefing.TimeLimitTicks > 0);
        Assert.Equal(briefing, PlayerBattle.Create(id, 1).Briefing);
        Assert.Null(PlayerBattle.Create("fix-assault", 1).Briefing);
    }

    [Fact]
    public void The_fix_and_assault_briefing_says_plainly_that_there_is_no_tank()
    {
        var text = string.Join(' ', PlayerBattle.Playable.First(b => b.Id == PlayableScenario.FixAndAssaultId).Missing);
        Assert.Contains("no tank", text);
        Assert.Contains("stands in", text);
    }

    [Fact]
    public void Only_bombard_and_creep_has_artillery()
    {
        Assert.Equal(0, PlayerBattle.Create(PlayableScenario.FixAndAssaultId, 1).View.MissionsLeft);
        Assert.True(PlayerBattle.Create(PlayableScenario.BombardAndCreepId, 1).View.MissionsLeft > 0);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void The_player_has_no_orders_of_their_own_but_the_defender_does(string id)
    {
        var battle = PlayerBattle.Create(id, 3);
        battle.Step();
        battle.Step();
        Assert.All(battle.View.Squads, q => Assert.Null(battle.View.StatusOf(q.Id)?.Order));
        var org = battle.World.GetSystem<OrgSystem>();
        var german = org.Squads.First(q => q.Side == "de" && q.OrgId == "de_gruppe");
        Assert.Equal(OrderKind.Defend, battle.World.GetSystem<CommandSystem>().StatusOf(german.Id).Order?.Kind);
        Assert.Null(battle.Result);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void A_battle_with_no_orders_ends_at_the_time_limit_with_plain_results(string id)
    {
        var limit = PlayerBattle.Playable.First(b => b.Id == id).TimeLimitTicks;
        var battle = Run(id, 2, script: false, limit + 20);
        var result = Assert.IsType<BattleVerdict>(battle.Result);
        Assert.True(result.Tick <= limit);
        Assert.Contains(result.Lines, l => l.StartsWith("Your losses:"));
        Assert.Contains(result.Lines, l => l.StartsWith("German losses:"));
        Assert.NotEqual(BattleOutcome.Victory, result.Outcome);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void The_same_seed_and_orders_give_the_same_ending(string id)
    {
        var a = Run(id, 5, script: true, 7300);
        var b = Run(id, 5, script: true, 7300);
        Assert.Equal(a.Result, b.Result, new ResultComparer());
        Assert.Equal(a.World.ComputeStateHash(), b.World.ComputeStateHash());
    }

    [Fact]
    public void The_referee_calls_a_victory_when_the_germans_are_out_of_action_and_a_defeat_when_the_Americans_are()
    {
        foreach (var (side, expected) in new[] { ("de", BattleOutcome.Victory), ("us", BattleOutcome.Defeat) })
        {
            var battle = PlayerBattle.Create(PlayableScenario.FixAndAssaultId, 1);
            var org = battle.World.GetSystem<OrgSystem>();
            foreach (var q in org.Squads.Where(q => q.Side == side))
            {
                foreach (var s in q.Soldiers)
                {
                    q.SetHealth(s.Id, HealthState.Dead);
                }
            }

            for (var i = 0; i < 12; i++)
            {
                battle.Step();
            }

            Assert.Equal(expected, battle.Result?.Outcome);
        }
    }

    [Fact]
    public void The_position_is_taken_when_no_German_is_left_in_it_and_enough_Americans_are()
    {
        var battle = PlayerBattle.Create(PlayableScenario.FixAndAssaultId, 1);
        var org = battle.World.GetSystem<OrgSystem>();
        foreach (var s in org.Squads.First(q => q.Side == "de" && q.OrgId == "de_gruppe").Soldiers)
        {
            s.X = Fixed.FromInt(20);
        }

        foreach (var s in org.Squads[0].Soldiers.Take(BattleFlow.TakersNeeded))
        {
            s.X = Fixed.FromInt(100);
            s.Y = Fixed.FromInt(60);
        }

        for (var i = 0; i < 12; i++)
        {
            battle.Step();
        }

        Assert.Equal(BattleOutcome.Victory, battle.Result?.Outcome);
        Assert.Contains("position is taken", battle.Result!.Headline);
    }

    [Fact]
    public void The_clock_waits_for_the_briefing_and_stops_at_the_end()
    {
        var game = new GameController(PlayerBattle.Create(PlayableScenario.FixAndAssaultId, 1));
        game.StartWithBriefing();
        Assert.True(game.ShowBriefing);
        Assert.Equal(0, game.Advance(1));
        game.DismissBriefing();
        Assert.True(game.Advance(0.5) > 0);
        foreach (var q in game.Battle.World.GetSystem<OrgSystem>().Squads.Where(q => q.Side == "us"))
        {
            foreach (var s in q.Soldiers)
            {
                q.SetHealth(s.Id, HealthState.Dead);
            }
        }

        while (!game.Over)
        {
            game.Step();
        }

        Assert.Equal(0, game.Advance(1));
        Assert.Contains(game.Frame(), p => p is TextPrim t && t.Text.StartsWith("DEFEAT"));
    }

    [Fact]
    public void A_test_scenario_has_no_briefing_and_no_end()
    {
        var game = new GameController(PlayerBattle.Create("fix-assault", 1));
        game.StartWithBriefing();
        Assert.False(game.ShowBriefing);
        Assert.False(game.Over);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void The_briefing_screen_holds_its_text_inside_the_panel(string id)
    {
        var layout = new Layout();
        var list = new List<Prim>();
        Screens.Briefing(list, layout, PlayerBattle.Playable.First(b => b.Id == id));
        var texts = list.OfType<TextPrim>().ToArray();
        Assert.Contains(texts, t => t.Text.StartsWith("BRIEFING"));
        Assert.Contains(texts, t => t.Text.Contains("Start the battle"));
        var panel = list.OfType<RectPrim>().First();
        foreach (var t in texts)
        {
            var box = TextBox.Of(t);
            Assert.True(box.Right <= panel.X + panel.W - 8 && box.Bottom <= panel.Y + panel.H, $"'{t.Text}' leaves the panel");
        }

        var start = Screens.StartButton(layout);
        Assert.True(start.Bottom <= panel.Y + panel.H && texts.All(t => TextBox.Of(t).Bottom <= start.Y || t.Text.StartsWith("Start")));
    }

    [Fact]
    public void The_results_text_shows_the_outcome_and_both_sides_losses()
    {
        var result = new BattleVerdict(BattleOutcome.TimeUp, 6000, "TIME UP: the position was not taken", ["Battle time: 10:00", "Your losses: 3 killed, 4 wounded or out of action, of 40 men.", "German losses: 1 killed."]);
        var list = new List<Prim>();
        Screens.Results(list, new Layout(), result);
        var texts = list.OfType<TextPrim>().Select(t => t.Text).ToArray();
        Assert.Contains("TIME UP: the position was not taken", texts);
        Assert.Contains(texts, t => t.StartsWith("Your losses:"));
        Assert.Contains(texts, t => t.StartsWith("German losses:"));
        Assert.Contains(texts, t => t.Contains("Enter"));
    }

    [Fact]
    public void The_menu_has_a_clickable_entry_for_each_playable_scenario()
    {
        var layout = new Layout();
        var entries = Screens.MenuEntries(layout, PlayerBattle.Playable);
        Assert.Equal(PlayerBattle.Playable.Select(b => b.Id), entries.Select(e => e.Id));
        Assert.All(entries, e => Assert.True(new Area(0, 0, layout.Width, layout.Height).Contains(e.Area.Middle)));
        Assert.Empty(entries.SelectMany((a, i) => entries.Skip(i + 1).Where(b => a.Area.Contains(b.Area.Middle))));
        var texts = Screens.Menu(layout, PlayerBattle.Playable).OfType<TextPrim>().Select(t => t.Text).ToArray();
        Assert.Contains(texts, t => t.Contains("Fix and Assault"));
        Assert.Contains(texts, t => t.Contains("Bombard and Creep"));
    }

    [Fact]
    public void Every_playable_variant_is_in_the_runner_catalog_and_replays_start_to_finish()
    {
        foreach (var id in new[] { "fix-and-assault", "fix-and-assault-idle", "bombard-and-creep", "bombard-and-creep-idle" })
        {
            var scenario = new PlayableScenario(id.StartsWith("fix"), !id.EndsWith("idle"));
            Assert.Equal(id, scenario.Id);
            var world = scenario.CreateWorld(1);
            foreach (var order in scenario.ScriptedOrders)
            {
                world.Schedule(order.Tick, scenario.CreateInput(order));
            }

            for (var i = 0; i < scenario.Ticks + 1; i++)
            {
                world.Step();
            }

            Assert.Contains(scenario.Measure(world), m => m.Name == "outcome" && m.Value >= Fixed.Zero);
        }
    }

    private sealed class ResultComparer : IEqualityComparer<BattleVerdict?>
    {
        public bool Equals(BattleVerdict? x, BattleVerdict? y) =>
            x?.Outcome == y?.Outcome && x?.Tick == y?.Tick && x?.Lines.SequenceEqual(y?.Lines ?? []) == true;

        public int GetHashCode(BattleVerdict? obj) => obj?.Tick.GetHashCode() ?? 0;
    }
}
