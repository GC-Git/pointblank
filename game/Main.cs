using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using PointBlank.Presentation;
using PointBlank.Sim;

namespace PointBlank.Game;

/// <summary>
/// The game's one node: loads a battle, passes input to the <see cref="GameController"/> and paints what it returns.
/// Options (after Godot's <c>--</c>) are in <see cref="LaunchOptions"/>.
/// </summary>
public partial class Main : Node2D
{
    private const float DragPixels = 5;
    private const float PanPixelsPerSecond = 600;
    private const float ZoomStep = 1.2f;

    private readonly PrimLayer _terrain = new();
    private readonly PrimLayer _frame = new();
    private GameController? _game;
    private (float, float, float) _drawnCamera;
    private Pt? _dragFrom;
    private readonly Layout _layout = new();
    private LaunchOptions? _options;
    private bool _screenshot;

    public override void _Ready()
    {
        try
        {
            _options = LaunchOptions.Parse(OS.GetCmdlineUserArgs());
            _screenshot = _options.Screenshot;
            if (!_screenshot)
            {
                AddChild(_terrain);
            }

            if (!_screenshot)
            {
                AddChild(_frame);
            }

            // With no scenario named the game opens on the scenario menu (a screenshot run needs one: the default is fix-assault).
            if (_options.Scenario == null && !_screenshot)
            {
                ShowMenu();
            }
            else
            {
                StartBattle(_options.Scenario ?? "fix-assault");
            }
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    private void ShowMenu()
    {
        _game = null;
        _terrain.Show([]);
        _frame.Show(Screens.Menu(_layout, PlayerBattle.Playable));
    }

    private void StartBattle(string scenario)
    {
        var options = _options!;
        _game = new GameController(PlayerBattle.Create(scenario, options.Seed, options.Scripted), _layout);
        _game.Select(options.Select);
        _drawnCamera = (float.NaN, 0, 0);
        // The opening view is on the player's forces, unless the command line asks for something else.
        if (!options.WholeMap && options.Zoom == null && options.Center == null)
        {
            _game.FrameOwnForces();
        }

        if (options.Zoom != null || options.Center != null)
        {
            var (x, y) = options.Center ?? (_game.Camera.CentreX, _game.Camera.CentreY);
            _game.Camera.Set(x, y, options.Zoom ?? _game.Camera.Scale);
        }

        if (!_screenshot || options.Briefing)
        {
            _game.StartWithBriefing();
        }

        if (_screenshot)
        {
            _ = CaptureAsync(options, scenario);
        }
        else
        {
            Redraw();
        }
    }

    public override void _Process(double delta)
    {
        if (_game == null || _screenshot)
        {
            return;
        }

        if (_game.ShowBriefing || _game.Over)
        {
            Redraw();
            return;
        }

        var pan = (float)delta * PanPixelsPerSecond;
        _game.Camera.Pan(
            pan * ((Input.IsKeyPressed(Key.Left) ? 1 : 0) - (Input.IsKeyPressed(Key.Right) ? 1 : 0)),
            pan * ((Input.IsKeyPressed(Key.Up) ? 1 : 0) - (Input.IsKeyPressed(Key.Down) ? 1 : 0)));
        _game.Advance(delta);
        Redraw();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_screenshot)
        {
            return;
        }

        if (_game == null)
        {
            MenuInput(@event);
            return;
        }

        if (_game.ShowBriefing || _game.Over)
        {
            ScreenInput(_game, @event);
            return;
        }

        switch (@event)
        {
            case InputEventMouseButton button:
                MouseButtonInput(_game, button);
                break;
            case InputEventMouseMotion motion when (motion.ButtonMask & MouseButtonMask.Middle) != 0:
                _game.Camera.Pan(motion.Relative.X, motion.Relative.Y);
                break;
            case InputEventMouseMotion motion when _dragFrom is { } from:
                var to = At(motion.Position);
                _game.DragBox = new Area(
                    MathF.Min(from.X, to.X), MathF.Min(from.Y, to.Y), MathF.Abs(from.X - to.X), MathF.Abs(from.Y - to.Y));
                break;
            case InputEventKey { Pressed: true, Echo: false } key:
                KeyInput(_game, key.Keycode);
                break;
        }
    }

    private void MenuInput(InputEvent @event)
    {
        var scenarios = PlayerBattle.Playable;
        string? chosen = null;
        if (@event is InputEventKey { Pressed: true, Echo: false } key && key.Keycode >= Key.Key1 && key.Keycode < Key.Key1 + scenarios.Count)
        {
            chosen = scenarios[(int)(key.Keycode - Key.Key1)].Id;
        }
        else if (@event is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } click)
        {
            chosen = Screens.MenuEntries(_layout, scenarios).Where(e => e.Area.Contains(At(click.Position))).Select(e => e.Id).FirstOrDefault();
        }

        if (chosen != null)
        {
            try
            {
                StartBattle(chosen);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }
    }

    /// <summary>The briefing starts the battle (Enter, Space or the button); the end screen returns to the menu (Enter).</summary>
    private void ScreenInput(GameController game, InputEvent @event)
    {
        var key = @event is InputEventKey { Pressed: true, Echo: false } k && k.Keycode is Key.Enter or Key.KpEnter or Key.Space;
        var button = @event is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } click
            && Screens.StartButton(_layout).Contains(At(click.Position));
        if (game.ShowBriefing && (key || button))
        {
            game.DismissBriefing();
        }
        else if (game.Over && key)
        {
            ShowMenu();
        }
    }

    private static Pt At(Vector2 v) => new(v.X, v.Y);

    private void MouseButtonInput(GameController game, InputEventMouseButton e)
    {
        var at = At(e.Position);
        switch (e.ButtonIndex)
        {
            case MouseButton.Left when e.Pressed:
                _dragFrom = at;
                break;
            case MouseButton.Left when _dragFrom is { } from:
                if (game.Layout.Map.Contains(from) && (MathF.Abs(at.X - from.X) > DragPixels || MathF.Abs(at.Y - from.Y) > DragPixels))
                {
                    game.BoxSelect(from, at, e.ShiftPressed);
                }
                else
                {
                    game.Click(at, e.ShiftPressed);
                }

                _dragFrom = null;
                game.DragBox = null;
                break;
            case MouseButton.Right when e.Pressed:
                // Shift and Ctrl order a fast move or a sneak without changing the chosen order.
                var mode = game.Mode;
                game.Mode = e.ShiftPressed ? OrderMode.MoveFast : e.CtrlPressed ? OrderMode.Sneak : mode;
                game.RightClick(at);
                game.Mode = mode;
                break;
            case MouseButton.WheelUp when e.Pressed:
                game.Camera.Zoom(at, ZoomStep);
                break;
            case MouseButton.WheelDown when e.Pressed:
                game.Camera.Zoom(at, 1 / ZoomStep);
                break;
        }
    }

    private static void KeyInput(GameController game, Key key)
    {
        Command? command = key switch
        {
            Key.M => Command.Move,
            Key.F => Command.MoveFast,
            Key.S => Command.Sneak,
            Key.B => Command.FallBack,
            Key.D => Command.Defend,
            Key.A => Command.Fire,
            Key.C => Command.CallFire,
            Key.H => Command.Hold,
            Key.R => Command.CycleRoe,
            Key.Space => Command.TogglePause,
            Key.Key1 => Command.Speed1,
            Key.Key2 => Command.Speed2,
            Key.Key4 => Command.Speed4,
            _ => null,
        };
        Overlay? overlay = key switch
        {
            Key.F1 => Overlay.Sight,
            Key.F2 => Overlay.Values,
            Key.F3 => Overlay.Truth,
            Key.F4 => Overlay.Intent,
            _ => null,
        };
        if (command is { } c)
        {
            game.Press(c);
        }
        else if (overlay is { } o)
        {
            game.Toggle(o);
        }
        else if (key == Key.L)
        {
            game.ToggleLegend();
        }
        else if (key == Key.Escape)
        {
            game.Select([]);
        }
    }

    private void Redraw()
    {
        if (_game == null)
        {
            return;
        }

        var game = _game;
        var camera = (game.Camera.CentreX, game.Camera.CentreY, game.Camera.Scale);
        if (camera != _drawnCamera)
        {
            _drawnCamera = camera;
            _terrain.Show(game.Terrain());
        }

        _frame.Show(game.Frame());
    }

    /// <summary>
    /// Screenshot mode: steps to each asked tick, paints into an off-screen viewport of the layout's size (so the window's
    /// size and display scaling do not matter), saves a PNG per tick and quits. It needs a real renderer.
    /// </summary>
    private async Task CaptureAsync(LaunchOptions options, string scenario)
    {
        try
        {
            if (DisplayServer.GetName() == "headless")
            {
                throw new InvalidOperationException("Screenshot mode needs a real renderer: run it without --headless.");
            }

            var game = _game!;
            var viewport = new SubViewport
            {
                Size = new Vector2I(game.Layout.Width, game.Layout.Height),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            };
            viewport.AddChild(_terrain);
            viewport.AddChild(_frame);
            AddChild(viewport);
            var directory = System.IO.Path.GetFullPath(options.Out);
            System.IO.Directory.CreateDirectory(directory);

            // Through the same handler as the keyboard, so a capture proves the key binding.
            foreach (var name in options.Press)
            {
                var key = OS.FindKeycodeFromString(name);
                if (key == Key.None)
                {
                    throw new ArgumentException($"Unknown key '{name}'.");
                }

                KeyInput(game, key);
            }

            foreach (var tick in options.Ticks)
            {
                // Only a capture at tick 0 can show the briefing.
                if (tick > 0)
                {
                    game.DismissBriefing();
                }

                while (game.Battle.View.Tick < tick)
                {
                    game.Step();
                }

                game.FinishOverlays();
                Redraw();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var path = System.IO.Path.Combine(directory, $"{scenario}-seed{options.Seed}-tick{tick}.png");
                var error = viewport.GetTexture().GetImage().SavePng(path);
                if (error != Error.Ok)
                {
                    throw new InvalidOperationException($"Could not save {path}: {error}.");
                }

                GD.Print($"screenshot saved {path}");
            }

            GetTree().Quit();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    private void Fail(Exception e)
    {
        GD.PrintErr($"ERROR: {e.Message}");
        GetTree().Quit(1);
    }
}
