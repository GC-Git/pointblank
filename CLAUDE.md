# Point Blank

An original single-player, real-time WWII tactics game (US vs Germany, Normandy 1944,
2D top-down, 15–20 units per side). Same genre as the old Close Combat games, but it
shares no names, art, maps, UI layout or data files with them or any other game. The
owner wants to sell it someday.

- Spec: [vision & design](docs/superpowers/specs/2026-11-25-pointblank-vision-design.md)
- Checklist: [docs/checklist.md](docs/checklist.md)
- Starting a session: [docs/process/session-brief.md](docs/process/session-brief.md)
- Reviewing a PR: [docs/process/evaluator.md](docs/process/evaluator.md)

## Layout

| Path | What |
|---|---|
| `src/Sim/` | Pure C# deterministic simulation core. All game rules. |
| `tests/Sim.Tests/` | xUnit tests, run headless. |
| `data/` | JSON data tables (units, weapons, ammo, materials, organisation, command, fire, suppression, morale, unit_ai, ...); every value has a `source`. Loader: `src/Sim/Data`. |
| `tools/Runner/` | Headless battle runner CLI and its scenarios. References `Sim`. |
| `src/Presentation/` | Plain C#: draw lists, camera, clock, selection and orders, from a `SideView` only. References `Sim`. |
| `game/` | Godot 4.7 .NET project. Rendering and input only. References `Sim` and `Presentation`. |
| `PointBlank.sln` | All five projects. Godot builds this one (`solution_directory=".."`). |
| `docs/` | Spec, checklist, plans, process prompts. |

Requires .NET SDK 9 and the .NET 8 runtime (projects target `net8.0`, the default of
Godot 4.7), and Godot 4.7 mono at `C:\Godot_v4.7-stable_mono_win64`.

## Commands (PowerShell, from the repo root)

Build:

```powershell
dotnet build PointBlank.sln
```

Quick tests, for everyday work (leaves out only the tests marked `[Trait("Speed", "Slow")]`, the
many-seed runs):

```powershell
dotnet test PointBlank.sln --filter "Speed!=Slow"
```

Full tests, every test and seed. Run them once before opening a pull request and once in review;
**a merge requires a green full run** (a quick run never counts):

```powershell
dotnet test PointBlank.sln
```

Mark a new test slow when it takes more than a few seconds, and keep a smaller check of the same
behaviour in the quick set (`tests/Sim.Tests/TestSpeedTests.cs` guards this). Tests that run many
independent seeds use `SeedRuns` to spread them over the cores; wall-clock budget tests go in
`TimingCollection`, which runs alone. `Sim` compiles optimised in all configurations; add
`-p:Optimize=false` to step through it in a debugger.

Run battles headless and save their stats (add `--replays <directory>` to keep one
replay file per seed):

```powershell
dotnet run --project tools/Runner -- --scenario wander --seeds 1..100 --out TestResults/stats.json
```

Re-run a saved replay and check its final hash (exit code 0 match, 1 mismatch, 2 bad
input):

```powershell
dotnet run --project tools/Runner -- --replay TestResults/replays/wander-seed1.replay.json
```

List placeholder counts in the data files (deterministic; optional directory argument):

```powershell
dotnet run --project tools/Runner -- --data-report
```

Game controls: left-click or drag selects (Shift adds), right-click gives the order (Shift fast,
Ctrl sneak); M move, F fast, S sneak, B fall back, D defend, A fire, C call fire, H hold, R rules of
engagement; Space pause, 1 / 2 / 4 speed; arrows or middle-drag pan, wheel zoom; L legend of the
symbols; F1-F4 debug overlays; Escape clears the selection.

Build the C# project through Godot (headless):

```powershell
& "C:\Godot_v4.7-stable_mono_win64\Godot_v4.7-stable_mono_win64_console.exe" --headless --path game --build-solutions --quit
```

`Directory.Build.rsp` (`-nodeReuse:false`) and `Directory.Build.props`
(`UseSharedCompilation=false`) keep builds from leaving processes running; without them
the command above reaches `DONE` and does not exit. Keep both.

Run the game headless (loads the main scene and quits):

```powershell
& "C:\Godot_v4.7-stable_mono_win64\Godot_v4.7-stable_mono_win64_console.exe" --headless --path game --quit
```

Don't rely on the exit code alone: read the output and confirm there are no `ERROR`
lines.

Play (player is the US side; scenarios `fix-assault`, `bombard-creep`, `view-sandbox`;
build first):

```powershell
& "C:\Godot_v4.7-stable_mono_win64\Godot_v4.7-stable_mono_win64.exe" --path game -- --scenario fix-assault --seed 1
```

Left-click or drag selects squads (Shift adds), right-click gives the chosen order
(Shift: move fast, Ctrl: sneak). Keys: M F S B D A C pick the order, H hold, R rules of
engagement, Space pause, 1/2/4 speed, arrows or middle-drag pan, wheel zoom, Esc
deselect.

Debug overlays, each toggled by its own key: F1 sight (ground the selected squads can
see), F2 suppression and morale values, F3 true against known positions, F4 intent
(movement, fire and unit-AI drill). F2 to F4 work only in development builds. In
screenshot mode `--press F3,F4` presses the named keys before the first frame.

Screenshot mode (needs a real renderer, so no `--headless`) saves one PNG per tick and
quits. `--scripted` also gives the US side's scripted orders; `--select 0,2`,
`--zoom <pixels per metre>` and `--center x,y` are optional:

```powershell
& "C:\Godot_v4.7-stable_mono_win64\Godot_v4.7-stable_mono_win64_console.exe" --path game -- --screenshot --scenario fix-assault --seed 1 --ticks 0,600 --scripted --out "$PWD\TestResults\screens"
```

Screenshot tests (skipped by a plain `dotnet test`; a small Godot window appears
briefly; set `PB_GODOT` if Godot is elsewhere; frames stay in `TestResults/screens`).
Run them for any change to `game/` or `src/Presentation/`. They build the game (Debug,
which Godot runs) themselves, and `dotnet test` builds it too for the UI boundary test,
so neither sees stale binaries (don't pass `--no-build`):

```powershell
$env:PB_SCREENSHOT=1; dotnet test PointBlank.sln --filter Category=Screenshot; $env:PB_SCREENSHOT=$null
```

## Rules

1. **`Sim` never references Godot** — no package, project or `using Godot`. Game rules
   go in `Sim`; `game/` only draws state and turns input into orders.
2. **`Sim` stays deterministic**: same seed and same orders give the same battle. No
   wall-clock time, no unseeded randomness, no machine-dependent floating point.
   Use `Fixed` (Q31.32) for numbers, `World.Rng` for randomness, `World.Tick` for time,
   and add every new piece of state to the state hash (`ISimSystem.AppendState`). A text
   scan fails the tests on banned APIs; its rules and allow list are in
   `tests/Sim.Tests/Determinism/`. It covers `tools/Runner/Scenarios/` too, because
   scenarios advance the battle. It can't see unnamed types, so check what new
   library calls return.
3. **No hard-coded historical numbers.** They belong in data files.
4. **Every data value has a source tag**: a reference (title, author/publisher, page or
   URL), `estimated` (with reasoning), or `placeholder`. Never present a made-up value
   as historical.
5. **Record every placeholder** (in the data with its tag, and in the table below until
   the data-file report from item 0.4 replaces the table).
6. **Original assets only**; data must be licence-clean.
7. **One checklist item per session, branch and pull request.** Tests from the item's
   "Done when" list are written first. Tick the item only when its PR is merged.
8. **Never push to `main`**, never force push, never merge your own PR. The owner's
   merge is the sign-off, except where the merge rule below applies.
9. **Don't run delete commands** (`rm`, `rmdir`, `Remove-Item`; see rule 14). If a delete is
   ever genuinely needed, raise it with the owner; it uses a relative path and stays inside
   the repo.
10. **Run `git push` and `gh pr create` as separate commands.** Combined in one line,
    `--base main` trips the push-to-main deny rule.
11. **Fog of war: UI and AI code may only use `SideView`** (`world.ViewFor(side)`). It shows
    the side's own units as copies, enemies only as spotted `ContactView` copies, and order
    status and issuing for its own units. The raw state of both sides (`World.GetSystem`,
    `OrgSystem.Squads`, live `Soldier`/`Squad` objects, `CommandSystem.StatusOf`,
    `SpottingSystem.KnownEnemies`, `MovementSystem.Execute`) is `internal` to `Sim`, visible
    only to `Sim.Tests` and the headless runner through `InternalsVisibleTo`. Never widen that
    list for `game/` or AI code, and never make those members public.
    What a side sees of fire, bursts and enemy casualties is `SideView.SeenShots`, `SeenBursts` and
    `SeenCasualties` (rules in `src/Sim/SideViewEvents.cs`); `ShellImpacts` is the truth and is
    `internal`.
    `SpottingSystem.DebugTruth()` is the public truth accessor, for debug overlays only.
    `PlayerBattle.DebugTruth()` is the only other (owner's approval, item 2.6): a
    debug-overlay-only bridge to it, called by the truth overlays alone, that works only
    in development builds (configurations `Debug` and `ExportDebug`). In any other build,
    including a release export, it returns null and those overlays are inert. `game/` and `src/Presentation/` get a battle from `PlayerBattle`, which
   hands out only the US `SideView`. Tests in `tests/Sim.Tests/Boundary/` enforce this by
   reflection, including an allow list of the Sim types those two assemblies may name.
12. **Realism first**: realistic unit behaviour beats hitting a scripted moment or test bar. Never
    tune or reshape a scenario only to make a test pass; report the conflict instead.
13. **Split scope creep into new checklist items**: when a new realism or scope problem
    appears mid-item, add it as a new item instead of growing the current one.
14. **Never run a plain `git push`** (always `git push origin <branch>`) and don't run delete
    commands (rule 9); both trigger approval prompts that block the owner.

## Merge rule (owner's standing instruction, 2026-11-25)

The coordinating session may merge a checklist item's PR when the independent evaluator's
verdict is MERGE and all tests pass, then start the next item. It always stops and waits
for the owner at every ⛳ sign-off item. On an evaluator FAIL or DON'T MERGE, or a blocked
build session, it first gives one automatic fix round if the fix is clear (below);
otherwise it stops and waits for the owner. Build sessions never merge their own PR.

**One automatic fix round (owner's rule):** on a FAIL or DON'T MERGE, or a blocked build,
with a clear fix, the coordinator sends it back for one fix round without asking. If there
is no clear fix, the second attempt also fails, or a design or realism decision is needed,
it stops and waits for the owner. Nothing is ever merged on a DON'T MERGE without the
owner's explicit OK.

**Lighter review (owner's decision, 2026-12-02):** low-risk items (docs, labels, small view
or screen changes, test-only changes) are merged on the builder's own tests plus a quick
coordinator check, with no separate evaluator. The full independent evaluator stays for
changes to how soldiers behave (Sim rules, AI, orders, morale, fire), anything touching fog
of war or hidden-enemy information, and every owner sign-off item. When unsure, use the
full review.

## Permissions

`.claude/settings.json` denies pushes to `main`, force pushes, `git reset --hard` and
deletes aimed outside the repo. These rules match command text, so they are a guard
rail and not a security boundary: for example, a plain `git push` while `main` is
checked out only prompts. Follow the rules above even where no pattern catches a case,
and don't rewrite a command to get around one. Optional allow rules:
[docs/process/settings-allow-proposal.md](docs/process/settings-allow-proposal.md).

## Placeholder values

The authoritative list is the report: `dotnet run --project tools/Runner -- --data-report`
(it lists every placeholder as `table/entry/value`). Currently every value in `data/` is a
sample placeholder, added by item 0.4 to exercise the loader; none is historical.

Data file format: `data/<table>.json` (tables: units, weapons, ammo, materials, organisation, terrain, postures, sight, movement, formation, command, spotting, fire, suppression, morale, unit_ai, unit_ai_tasks, artillery) = `{"table": "...", "entries": [{"id": "...", "values":
{"<name>": {"value": "853", "unit": "m/s", "source": {...}}}}]}`. `source` is
`{"kind":"reference","ref":"title, author/publisher, page or URL"}`,
`{"kind":"estimated","reasoning":"..."}` or `{"kind":"placeholder","note":"..."}`. The loader
(in `Sim`, so the banned-API scan covers it) rejects a value without a valid source. Each table
lists its required values with a type: `n` (numeric: strict decimal, at most 9 integer and 9
fractional digits, so it always fits Q31.32) or `t` (text, kept as written); a value the schema
doesn't list is numeric unless its unit is `"text"`. Maps are not data tables: they live in
`data/maps/*.map.json` (format in `src/Sim/Map/MapFile.cs`; wall materials must be ids in
`materials.json`). To regenerate the test map after editing `TestMapBuilder`, run the tests once
with `PB_WRITE_TEST_MAP=1`.

**Switching on the no-placeholders test (item 7.7):** in
`tests/Sim.Tests/Data/NoPlaceholdersTests.cs`, change the one line
`private const string? SkipUntilItem77 = "...";` to `= null;`. The test then fails while any
placeholder remains.
