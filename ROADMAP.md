# BluePrinceAPI — roadmap

Scope, order of work, and things deliberately deferred. Game knowledge lives in
`UnityExplorerClaude/games/blue-prince/`; this file is only about what this project
builds and when.

---

## Status

**Working and verified in game:**

- Room definitions in JSON, loaded from a consumer's own plugin folder
- Runtime room construction — prefab, engine, `RoomDatabase` record, pool membership
- Automatic re-registration on every scene load, surviving day transitions
- `Validate()` with 21/21 suite cases passing — broken definitions rejected, warnings fired,
  and negative controls confirming each rule is discriminating rather than trigger-happy
- `Room` component synthesis — walls, type, size, rotation flags
- A consumer plugin with **zero interop references**

- Custom doors from the game's own FSM templates — room-space placement, measured
  collider geometry, `Door Code` as a trigger, hinge offset on the panel
- The inactive-holder pattern (prefab `activeSelf=true` under an inactive
  `DontDestroyOnLoad` parent), verified by two drafts in one day
- Rotator vs wall-config validation
- **AssetBundle loading** — `BundleLoader`, pump-driven, verified end to end: a mesh
  authored in Unity, bundled, loaded at plugin start, and used as a door panel that
  renders and hinges correctly in a drafted room
- **A room ships as ONE bundle** — manifest, meshes, textures, materials and prefab,
  registered with a single `RoomApi.AddFromBundle(path)`
- **Prefab shells** — authored hierarchy and transforms survive the bundle intact
- **Materials in the bundle** — verified against the game's Built-In pipeline, both by
  internal prefab reference and by name lookup
- **Doors: full anatomy** — panel, frame (mesh + jamb colliders), and handle, with
  per-door `inset` / `offset` / `handleOffset`. Handle placement is free: the
  door-model FSM finds it by `GetChild` and turns it with `iTweenRotateTo`, which has
  no pivot field
- **Every room shape** — dead end, straight, corner, T and 4-way, with the rotator
  correspondence measured over 158 engines
- **Pool compatibility validation** — shape for positional pools, category for thematic
  ones; suite includes negative controls
- **Schema 2** — five author-facing fields removed, four of them by DERIVING what an
  author used to type twice. Verified in game 2026-07-29: both rooms register, draft,
  place and walk, 21/21 suite, zero API errors
- **Doors are three FSM template STUBS** — ~660 bytes, tracking the game's own templates
  rather than freezing a copy. ⚠️ The four continuous traits this bullet used to claim
  were REMOVED 2026-08-02: the writes landed and were verified, but a templated FSM
  rebuilds from its template when the room is drafted, so none of it reached play. The
  2026-07-29 verification checked that the writes did not LEAK between doors, which is a
  different question from whether they SURVIVE
- **Walkability measured, not synthesised** — the exporter casts 49 rays over the
  footprint against the room's own colliders instead of generating a floor slab
- **Validation costs one scene scan, not 47** — the name-collision gate was walking
  143k transforms twice per validation, 23 validations per launch, ~10 s. A single
  name census answers all of them: measured 352 ms, one build per scene, 21/21 suite
  still passing. Nothing was cut
- **The authored prefab IS the room root** — no wrapper, no generated doors, no
  generated dead-end markers. `RoomBuilder` 993 → 585 lines. Doors, dead ends and the
  item rig are authored content the exporter ships untouched
- **Items spawn from a custom room through the stock pipeline** — rig at
  `_GAMEPLAY/_Pickup Items` with its `Room Pickups` proxy and `<ITEM> SPWN` markers,
  reached by a root relay sending `Begin` by direct reference, as all eleven surveyed
  stock room roots do. Three items instantiated at their markers, verified by the
  clones rather than by the FSM's own state
- **Tags survive the bundle** — but only because the authoring project's TagManager
  now mirrors the game's, table order included. A tag serialises as an INDEX, so a
  mismatched table silently re-tags every authored object; `Blue Prince ▸ Sync Tags and
  Layers from Game` reads the real table off `globalgamemanagers` and reports drift

---

## Current scope

**Doors ship as part of the mod's own asset bundle** — or as JSON-described
primitives during early testing, which is how they were proven.

Everything needed for that is established: the room-space door convention, the
collider table, `Door Code` as a trigger, the hinge offset, and template attachment
by name. What a room author supplies is geometry; the API supplies structure, wiring
and validation.

## Next

### Public reference release — scoped 2026-08-15, NOT STARTED

**Goal: a public GitHub repo people can read, not a supported release.** No binaries, no
install instructions promising support, no issue triage commitment. That framing keeps the
scope small and lets the licence questions be answered once rather than per-feature.

#### What ships and what does not

The dividing line is **"is this a tool for authors, or is it how we found things out?"**

| | ships | why |
|---|---|---|
| `BluePrinceAPI/` | **yes** | the thing a mod author links against |
| `com.cecilarmitais.blueprince-roomtools` | **yes** | the authoring UI; useless to us alone |
| `tests/jsontest` | **yes** | 75 checks is the best evidence the JSON layer is sound |
| `docs/API-NOTES.md`, `FSM-SUPPORT.md` | **yes** | written for a consumer already |
| `RoomLab/` | **no** | its own header calls it throwaway probes. A trimmed *example* consumer is worth writing later; the current file is a test rig, not a sample |
| `bridge/` | **no**, and never in the same repo | GPL-3.0 (below), and it is an investigation tool, not an authoring one |
| `research/`, `games/` | **no** | reverse-engineering notes on a commercial game |
| `bpghidra/` | **no** — contains `GameAssembly.dll`, a copy of the game binary. Must never be committed anywhere |
| `ROADMAP.md` | **trim or omit** | internal reasoning, half of it about our own errors |

**One repo, two folders** (`api/`, `unity-package/`) rather than two repos, because
`tests/jsontest` compiles files out of the Unity package by path and splitting them breaks
that. UPM installs fine from a subfolder with `?path=`.

#### Licences

> **Bridge is GPL-3.0 and cannot be anything else.** It vendors UnityExplorer's
> `UnityCrashPrevention` (GPL-3.0) and UniverseLib (LGPL-2.1, relicensed under §3). That is
> already decided, documented in `bridge/src/Vendor/*/ATTRIBUTION.md`, and is the reason
> Bridge must stay a separate repo — a shared repo would raise the question of whether the
> API is a derivative work, and there is no reason to invite it.

**Verified clean:** neither `BluePrinceAPI` nor the RoomTools package contains vendored or
GPL-derived code. Their only dependencies are *references* — BepInEx and Il2CppInterop
(both LGPL-2.1, linked not copied) and the game's own assemblies, which are never
redistributed. So the licence is a free choice.

**Proposed: MIT for both.** The API is a library other people's mods link against, and
copyleft there would force every consuming mod to adopt it — actively hostile to the thing
we want to happen. MIT is also what the modding ecosystem expects. Apache-2.0 is the
alternative if an explicit patent grant is wanted; for a game mod that is ceremony.

#### The one genuine landmine: `fsm-catalogue.json`

It is **derived from PlayMaker**, a paid Unity Asset Store product. Their tooltip prose is
already stripped and never shipped. What remains is 1749 type names, 10,342 field
names/types, and their `ActionCategory` strings — extracted from HutongGames' assembly.

**Recommendation: do not ship the catalogue. Ship the harvester.** Every user of this
package owns Blue Prince and can generate the file from their own install in one command,
which distributes no derived data at all. Three things make this cheap rather than painful:

- `BpFsmActions.Load` already degrades honestly — it returns `false` with a reason and the
  picker disappears rather than the inspector breaking.
- `harvest-fsm-catalogue.cs.txt` and `derive-catalogue.py` are already the documented
  route, and both are **ours**.
- `catalogue-overrides.json` is entirely our own writing and ships regardless.

The alternative — ship it and argue names are factual API surface, not creative expression
— is probably defensible and is not a call to make casually. Generating locally avoids
needing the argument.

#### Self-harvesting on first launch — proposed 2026-08-15

Rather than asking the author to run a Bridge snippet, **the plugin harvests its own
catalogue the first time it runs against a given build.** That removes the last reason to
distribute derived data and removes a manual step at the same time.

> **Tags and layers do NOT belong in this.** `GameSettingsSync` reads the game's
> `globalgamemanagers` straight off disk and needs no running process — it is already a
> pure editor-side operation. Auto-running it is a separate and much easier change.

> **CORRECTED 2026-08-15.** This section first said the catalogue "genuinely needs the
> runtime, because attributes, the type hierarchy and `IsAssignableFrom` are not readable
> from a static file." **That is wrong, and it was asserted without checking.** Every part
> of the catalogue except `uses` is metadata, metadata lives in `global-metadata.dat`, and
> Cpp2IL reads it.
>
> Measured against the live-harvested catalogue, statically, with no game running:
>
> | | static | live |
> |---|---|---|
> | concrete `FsmStateAction` subclasses | **1749** | 1749 |
> | with `[ActionCategory]` | **1734** | 1734 |
> | `[Obsolete]` | **23** | 23 |
> | `[RequiredField]` | **2215** | 2215 |
> | `[Tooltip]` | **8625** | 8625 |
> | `[UIHint]` | **2544** | 2544 |
> | public instance fields | 10331 | 10342 |
>
> The genuinely uncertain part was attribute ARGUMENTS: from metadata v29 il2cpp stopped
> storing them as blobs and emits generator functions instead. `AnalyzeCustomAttributeData()`
> recovers them anyway at v31 — `SendEvent` comes back as
> `[ActionCategory(ActionCategory::StateMachine (13))]` with `[RequiredField]` on
> `sendEvent` and `[HasFloatSlider(0, 10)]` on `delay`, matching the live catalogue exactly.
>
> The first run was short (1438 types, 5954 fields) and that was **my walker, not Cpp2IL**:
> the type index was keyed by the open generic `ComponentAction\`1` while `BaseType.FullName`
> reads `ComponentAction\`1<Animator>`, so 660 base names failed to resolve and the chain
> aborted. Stripping the generic arguments and accumulating inherited fields — which
> `Type.GetFields()` returns and Cpp2IL's per-type `Fields` does not — produced the table
> above. **11 fields of 10342 are still unaccounted for (0.1%) and that residue is not
> explained.**

**So the catalogue does NOT need a running game.** `uses` does, and `uses` alone.

**Split by what each half needs.**

| half | needs | where it should run |
|---|---|---|
| structure — 1749 types, 10,342 fields, `category`, `obsolete` | `global-metadata.dat` + `GameAssembly.dll`, both files | **editor-side, no game running** |
| `uses` counts | loaded scenes and prefab assets | the plugin, on `sceneLoaded` |

`uses` only drives ordering *within* a category, and `BpFsmActions` already treats 0 as
normal — so the structural half alone is a fully working catalogue that sorts
alphabetically instead of usage-first.

> **BepInEx already ships Cpp2IL into the game folder.** `<game>/BepInEx/core/` holds
> `Cpp2IL.Core.dll`, `LibCpp2IL.dll` and every dependency — it is how BepInEx generates the
> interop assemblies in the first place, so the parser is already proven against this exact
> binary. The package therefore ships **no third-party binaries** and reads them from the
> user's own install, via the `GameRoot` `EditorPref` `GameSettingsSync` already keeps.
> No derived data distributed, no tools distributed, no running game, no writing into
> `Program Files`.
>
> **The open risk is the runtime, not the technique.** Cpp2IL.Core targets `net6.0` and the
> Unity editor runs Mono — loading it in-process may simply fail (the same reason PowerShell
> 5.1 cannot load these assemblies). If it does, the fallback is an out-of-process helper:
> the package shells out to `dotnet` against a small tool, in the same spirit as
> `derive-catalogue.py` today. **Test this before designing around it.**

The remaining risks below apply to the `uses` half only — the structural half runs
editor-side and needs none of this.

**The run-once gate is `Application.buildGUID`**, not the version string. Measured:
`buildGUID = 9292049d5cda416585495b0e520ff702` against `version = 1.1.10.25`. The GUID
changes on every build, so it catches a patch that ships without moving the version string
— which the version string cannot. Stamp file records the GUID, the version (for humans),
and our own catalogue schema version, and any mismatch re-harvests.

#### Staleness: the stamp travels with the artifact, NOT through the log

The editor also needs to answer *"is what I have out of date?"* — and it must answer it
**without launching the game**, which rules out asking the running process.

> **Reading the answer out of `LogOutput.log` was considered and rejected.** There is one
> log file, no rotation, and it carries only the current session — BepInEx rewrites it each
> launch. One launch without the API present, or one crash, and the fact is gone. It also
> records what the *last run said*, not what the catalogue was actually built from, and it
> would mean parsing human-facing text for a machine decision.

**Everything needed is readable off disk, and two of the three files are ones we already
open.** Measured 2026-08-15:

| fact | where | note |
|---|---|---|
| game version `1.1.10.25` | `globalgamemanagers` @ `0x788` | the file `GameSettingsSync` already parses |
| Unity version `6000.0.58f2` | `globalgamemanagers` @ `0x30` | |
| code identity | `GameAssembly.dll` size + mtime | 65,211,392 bytes, 2026-07-21 |

> **`BLUE PRINCE.exe` is NOT a version source, though it looks like one.** Its `FileVersion`
> is `6000.0.58.9625317` — the *Unity* version — and its mtime is 2026-04-29, three months
> older than `GameAssembly.dll`. It does not move when the game patches. Checked precisely
> because it was the obvious first choice.

So: **the API records the stamp inside the catalogue's `_meta`**, and the editor compares it
against what it reads off disk right now. No running game, no log, no text parsing, and the
stamp cannot drift from the artifact because it lives inside it. `GameSettingsSync` gets the
same treatment — record the `globalgamemanagers` size and mtime it synced from, warn when
the current file differs.

#### Two failure modes, reported differently

The editor's first-run flow asks for the game directory, then syncs tags/layers and loads
the catalogue. Those two do **not** fail together and should not be reported together:

- **no game directory** — both fail; nothing can proceed.
- **game directory, no catalogue** — tags and layers still sync fine, because that reads
  `globalgamemanagers` directly and never needed the API. Only the action picker is
  unavailable, which `BpFsmActions.Load` already degrades to honestly. The prompt should
  say *"install and run the API once to enable the action picker"*, not present a wall.

**Output goes to `<game>/BepInEx/plugins/BluePrinceAPI/fsm-catalogue.json`, and the editor
already knows where that is.** `GameSettingsSync` stores the game root in `EditorPrefs`
under `BluePrince.RoomTools.GameRoot`, so the package can find the harvested catalogue with
zero extra configuration — exactly symmetric with how tags are pulled today.

**Risks, in likelihood order:**

1. **Are all 87 assemblies loaded at `Load()`?** In il2cpp every assembly is a metadata
   partition of one `GameAssembly.dll`, so they should all be present — but that is
   reasoning, not measurement, and 26 of the catalogue's entries live in `ES3PlayMaker` and
   `Rewired.Integration.PlayMaker` rather than `Assembly-CSharp`. **Test before relying on
   it**; fall back to the first `sceneLoaded` if the count is short.
2. **Cost at startup.** 1749 types with per-field attribute reads produced a 1.7 MB dump
   and is not instant. A one-time hitch on first launch is acceptable *if it is announced
   in the log*; spreading it over frames via `ScenePump` is the fallback if it is worse
   than expected.
3. **`uses` will be lower than ours.** Our 12,036 FSMs were counted mid-game; a harvest at
   the main menu sees far fewer. Keeping the per-type maximum across scene loads and
   sessions converges over time. Expected behaviour, not a defect — say so in the file.
4. **The install directory may not be writable.** Blue Prince lives under `Program Files
   (x86)` by default. BepInEx already writes `LogOutput.log` there so it evidently works on
   a normal Steam install, but the failure must be a clear log line and a working editor
   (no catalogue → no picker), never a crash.

#### Implementation phases — PATH B chosen 2026-08-15

Two orders were considered. **Publish-first** (scrub, publish reference-only, build the
harvest later) was cheaper and was rejected: **the current harvest route runs through
Bridge, which is not shipping**, so a published repo would contain an editor whose action
picker no consumer could ever enable. Path B builds the harvest first and publishes
something that works.

Nothing in the scrub phase is undone by this ordering; it simply happens last.

---

**Phase 0 — ✅ MEASURED 2026-08-15. All three answers favour the simple design.**

| question | answer |
|---|---|
| assemblies visible inside `Load()` | **87** — identical to first `sceneLoaded` and to mid-game |
| the sweep at `Load()` | **1749 types, 1734 categorised, 23 obsolete, 10,342 fields, 8625 tooltips** — an exact match on all five figures |
| wall-time | **342 ms** at `Load()`, 105 ms warm |
| `BepInEx/plugins/BluePrinceAPI` writable under `Program Files (x86)` | **yes** |

**So the harvest runs inline in `Load()`.** No frame-spreading, no deferral to a scene hook.
And 342 ms one-time is cheap enough that **the config entry defaults ON** — the run-once
gate means a player pays it at most once per game patch, and the log line explains it.

> **A correction the spike caught.** This section previously said 26 catalogue entries "live
> in `ES3PlayMaker` and `Rewired.Integration.PlayMaker`", and the spike duly looked for
> assemblies by those names and found neither — while still finding all 1749 types. **Those
> are namespaces, not assemblies.** The real distribution is `Assembly-CSharp` 1311,
> `Assembly-CSharp-firstpass` 413 (which is where both Rewired and ES3 actually live),
> `FurySdkProjectUtils` 22, `PlayMaker` 2, `ConditionalExpression` 1. Harmless because the
> type count was the real check and it matched — but Phase 1 must filter on nothing but the
> `FsmStateAction` base type, never on an assembly name.

> **`InjectedMonoTypes` is not in `AppDomain.GetAssemblies()`** — confirmed at both
> measurement points. A whole-domain sweep therefore never reaches the assembly whose
> `GetTypes()` kills the process, so the harvest needs no special guard. It also explains
> why name resolution never finds an injected type: the sweep never visits its assembly.
> See `bridge/NOTES.md` #104.

---

**Phase 1 — ✅ BUILT 2026-08-15, verified across four launches.**

`BluePrinceAPI/Catalogue/` — `CatalogueHarvest`, `CatalogueUses`, `Stamp`, `Json`. The
harvest emits the shipped shape directly, so `sourceTooltip` is **never written at any
point** rather than stripped from a file that held it.

| | measured |
|---|---|
| harvest | 488 ms, **1749 types / 1734 categorised / 23 obsolete / 10,342 fields** — exact on all four |
| `tooltip` or `sourceTooltip` keys in the output | **0** |
| catalogue size | 908 KB |
| stamp at `Load()` | fully populated — `version='1.1.10.25' buildGUID='9292049d…' gameAssembly=65211392 @ 2026-07-21` |
| run-once gate | second launch logs *not re-harvesting*; file mtime unchanged |
| `uses` convergence | 18 → 120 → **373** types across `Initialize` → `Main Menu` → `Mount Holly Estate` |

> **The `uses` sampler cost had to be fixed twice, and the second time the log had already
> been saying so for three runs.** The estate walk is **646 ms**, and `Mount Holly Estate`
> reloads on every day transition — the cost is the 12,000-FSM walk itself, not the write,
> so it was paid again whether or not anything new was found.
>
> A once-per-scene-name guard fixed the within-session repeats. It did **not** fix the
> across-session ones: every launch still paid 646 ms to rediscover data it already had,
> and `nothing new (646 ms)` read as a success rather than as waste.
>
> The fix: `fsm-uses.json` records `_scenes` — which scenes have been walked for this build
> — and reloads it. **End state, verified: one 488 ms harvest and one 646 ms walk per game
> build, nothing recurring.** A launch after convergence logs `usage data carried forward:
> 373 type(s), 3 scene(s) already sampled` and walks nothing.

> **Two bugs caught by re-reading the output rather than trusting the build:**
>
> - Skipping the write on zero growth looked like an optimisation. It would have made
>   `_scenes` unrecordable for exactly the expensive case — a scene walked, found complete,
>   then walked again next session because nothing saved the finding.
> - `LoadExisting` matched any `"key": <int>` line, and `_meta` carries `"schema": 3` and
>   `"gameAssemblyBytes": 65211392`. Those would have been ingested as action counts and
>   written back as fake actions. It had never fired only because the zero-growth early
>   return was suppressing the write — making writes unconditional would have exposed it in
>   the same change. Now section-aware.

> **`uses` goes in its OWN file, not the catalogue.** They have different lifetimes: the
> structure is fixed per game build, while `uses` accumulates as scenes load and would
> otherwise mean rewriting 1.3 MB repeatedly. A small `fsm-uses.json` of name → count,
> keeping the per-type maximum across sessions, converges toward our 12,036-FSM figures
> without touching the catalogue. The editor merges the two at load.

> **A player running someone else's room mod does not need any of this.** Gate it behind a
> BepInEx config entry. Phase 0's timing decides the default: if the harvest is
> milliseconds, default it on and let the run-once gate make it free; if it is seconds,
> default it off and have the editor tell the author to enable it.

---

**Phase 2 — ✅ BUILT 2026-08-15.** `BpCatalogueSource` assembles the catalogue from four
files — two generated into the install, two shipped with the package and applied at load.
`BpGameRoot` centralises the install folder, shared with `GameSettingsSync`, which had its
own private copy. `BpCatalogueStatusGUI` draws the first-run flow above the tree.

State machine verified in-editor by driving the `EditorPref` directly (original captured
and restored, restore asserted): unset → `NoGameRoot` 0 types; a folder that exists but is
not the game → `NoGameRoot`, because it is validated on containing `*_Data/globalgamemanagers`
rather than on its name; real install → `Ok`, 1749 types. `Stale` and `ParseFailed` are not
exercised — both would need a doctored catalogue, and both are a two-line comparison.

`derive-catalogue.py`, the shipped `fsm-catalogue.json` and the Bridge-era
`harvest-fsm-catalogue.cs.txt` are deleted. The extraction trap documented in the last of
those — attribute strings need `Il2CppSystem.Convert.ToString`, and both obvious routes
fail quietly — moved into `CatalogueHarvest` first.

> **The harness caught a claim of mine that was wrong.** `none of them is used` failed with
> 2: `BP_ActivateScene` and `BP_SceneLoaded` are used twice each. Every measurement behind
> "no call sites" had been taken with `Mount Holly Estate` loaded, and those two run in the
> boot and menu scenes. Actions named for scene activation being missed by a sample that
> skipped the scene-activation path is the mistake that should have been anticipated.
>
> It surfaced only because the plugin's sampler covers every scene load. Re-probing live
> mid-game still returns zero — the blind spot reproducing itself. Nine marks became seven,
> and the same caveat now attaches to the "zero instances across 524,734 objects" figure
> for `AddressableSceneLoader`, which was also mid-game.

Original plan follows.

**Phase 2 — the editor consumes it, and our data stops being baked in.**

- Locate the catalogue through the existing `BluePrince.RoomTools.GameRoot` `EditorPref`.
- **Apply `catalogue-overrides.json` and the tooltips file AT LOAD**, rather than baking
  them into the generated file. The plugin's output then contains nothing of ours: it is
  pure game-derived fact, regenerable and disposable, and our writing becomes structurally
  unloseable instead of protected by a check.
- Staleness: compare `_meta` against the game version read from `globalgamemanagers` and
  `GameAssembly.dll`'s size and mtime — no running game, no log.
- First-run flow, with the two failure modes reported separately as above.
- **`derive-catalogue.py` is deleted, not kept alongside.** Its merge-forward and
  refuse-to-write machinery exists to protect data that will no longer live in the
  generated file. Keeping both routes would be exactly the legacy path this project does
  not carry.

---

**Phase 3 — scrub, licence, publish.** The section below, unchanged by the reordering.

**Phase 4 — an example consumer.** A real sample mod, which is what `RoomLab` was never
meant to be. Not a blocker for publishing.

#### Before publishing, a scrub pass

- `Directory.Build.props` and `deploy.ps1` carry `C:\Users\fako9\...` defaults. Both are
  already overridable; the defaults leak a username. **No shippable source file contains
  that path** — checked.
- Game-derived constants (room names, FSM structures, magic numbers) are throughout the
  API. That is ordinary interoperability information for a mod and stays, but it should be
  a conscious decision rather than an oversight.

### A general "run this function" action — scoped 2026-08-15, NOT STARTED

Mod code cannot be reached by any stock PlayMaker action that resolves a type by NAME.
`ReflectionUtils.GetGlobalType` is an `AppDomain.GetAssemblies()` sweep, and a
`ClassInjector`-injected type is invisible to it — see `bridge/NOTES.md` #104. That rules
out `CallStaticMethod` and `InvokeMethod` permanently.

**Two routes, and the cheap one is not obviously worse.**

*Route A — no new action.* `CallMethod` takes a Component **reference**, never resolves a
type, and its `GetType().GetMethod(name)` step already succeeds against injected instance
methods (verified). The missing link — getting the component into an `FsmObject` — is ours
to close, since our importer initialises FSM variables. Constraints: instance methods only
(statics are absent from the injected method table), everything through `FsmVar`.
**Untested: whether `MethodInfo.Invoke` works across the interop boundary on an injected
method.** The only live candidates were destructive, so it was not tried.

*Route B — our own `FsmStateAction`.* Structurally viable: `FsmStateAction` is
`abstract`, not sealed, public; `OnEnter` is virtual; and `FsmState.ActivateActions`
dispatches through the action's own vtable (slot `0x338`) — the same mechanism that already
makes an injected `Update` fire.

> **Route B's real advantage is that it needs no il2cpp reflection at all.** The action
> carries a key; the mod registers a handler in a MANAGED dictionary. Every constraint
> above disappears — no name wall, statics fine, real delegates, no per-call reflection,
> and a bad key fails in our code with an error we wrote.

**One deploy settles both:** a harmless public *instance* method on `ScenePump` tests Route
A's invocation, and a trivial injected `FsmStateAction` that logs in `OnEnter` tests Route
B's dispatch.

Three unverified risks for Route B, in likelihood order:

1. **`ClassInjector` with a non-Unity base.** `MonoBehaviour` injection is well-trodden;
   `FsmStateAction` is not. Most likely failure point.
2. **Serialization.** Ours would be constructed directly by our importer, bypassing
   `ActionData`. If PlayMaker ever calls `SaveActions` on that FSM, it probably will not
   survive the round trip.
3. **The catalogue cannot discover it.** The harvester enumerates il2cpp assemblies, and
   injected types are neither enumerable nor name-resolvable — `Assembly.GetTypes()` on
   `InjectedMonoTypes` *hard-crashes the process*. It would be a hand-authored row, which
   is what `catalogue-overrides.json` now exists for.

### Queued 2026-08-10 — laid out by the author, not yet started

Five items, in the order given. Items 1 and 3 are done; the rest have **not been scoped
or investigated yet**, and the notes under them are only pointers to where the relevant
work already sits — not a plan, and not a statement of what the author has in mind.

1. ~~**Room pool formatting in the Create Room menu.**~~ — ✅ BUILT 2026-08-12

   The preview now lists `RoomPools.Describe` names, one row per pool, each with a
   tooltip carrying `Explain` plus the real pool string. It matches the component's
   checklist exactly. The raw strings are no longer selectable text in that block; they
   remain on the component, in the tooltip, and in the exported manifest.

2. ~~**Concerns with the outer room claims.**~~ — ✅ INVESTIGATED 2026-08-13

   The concern was justified and the old position was wrong twice over. "The outer draft
   has no gem deck, so a priced outer room is unsatisfiable" inferred a cost capability
   from deck wiring, and it was about the wrong object entirely — those four `MASTER
   PICKER` slots are not what the outer draft reads.

   What it actually reads is `OuterDraftManager.InitialRoomList`, the **`OUTER ROOMS`**
   proxy, and it reads it *after* `InitializeOutput` calls `Awake()` on it, which rebuilds
   the list from `preFillGameObjectList`. So our registration was wrong on both axes —
   wrong proxy, and the live list rather than the prefill — and a custom outer room had
   never been a candidate. Fixed; a priced room now drafts and is charged.

   Two things came out of it that are their own entries: the door's spawn fallback sending
   unrecognised rooms to the Tomb (fixed, `PoolAccess.PatchSpawnFallback`), and slot 1
   having no gem-payment path (**still open** — see *Gem support for outer rooms*).

3. ~~**Rework the Type Text tooltip.**~~ — ✅ BUILT 2026-08-12

   Rewritten to the author's own copy, 481 characters against ~830. Getting it accurate
   meant changing the CODE rather than the wording, twice:

   - `Colourise` used to bail on the whole line when it saw a `<color=`, dropping the
     icon pad with the colours. Pad and colour are now independent passes, and the
     colour suppression is scoped to the keywords **inside** the author's region rather
     than the whole line.
   - Both passes now match on the token's VISIBLE text, so `<b>Blueprint</b>` keeps its
     colour and `<b>Mechanical</b>` keeps its pad. Previously any tag on a keyword
     silently defeated the exact-string match.

   One case is knowingly left: a tag *inside* a keyword (`Blue<b>print`) is coloured by
   us but not matched by the game's `StringContains`. Judged too niche to design around.

4. **Rework how FSMs work.** — ✅ SCOPED 2026-08-13, see *The FSM authoring rework* below

   The open question of whether those two fields belong under Advanced is answered by
   deleting them: they become marker components parented to their own target.

5. ~~**Is the Room Directory headline coloured by room type?**~~ — ✅ BUILT 2026-08-13

   The recollection was right, and `RoomTypeLine.AutoHeadline` now fills a blank headline
   with the room's name in its highest-priority category's colour. Surveyed over all 169
   engines: Bedroom 25/25, Green Room 24/24 and Shop 9/9 colour without exception, Hallway
   and Red Room have named exceptions, and Blueprint (69 of 70 plain) and Blackprint (0 of
   4 using its own colour) abstain — so both guesses in the original entry held. Seven
   exceptions in total, all enumerated in `drafting-pipeline.md`.

   Confirmed end to end on a Red Room + Shop custom room: exported as
   `<color=#C20F00>My Room</color>` and the directory drew it red.

   The original text below is kept because its framing was the useful part.

   Why it matters here. `BpRoom.Headline` is passed through to the manifest **untouched** —
   `RoomExporter` runs `StrIf(sb, "headline", room.Headline)`, with no colourising step.
   Only `TypeText` gets `RoomTypeLine.Colourise`. So if the game does colour headlines and
   does it from authored markup rather than at draw time, every custom room's directory
   entry is currently the wrong colour, silently, and nothing would report it.

   The colours already exist in `RoomTypeLine.ColourOfToken`, keyed by token text:

   ```
   Blueprint  #0093ec    Bedroom   #9A6FCF    Hallway    #E78F52
   Green Room #52B74F    Shop      #D2BE60    Red Room   #C20F00
   Blackprint #6A6E7B    Dead End  #6A6E7B    Addition   #FFEDA3    Puzzle #53A8A5
   ```

   Three things to separate, because they lead to different fixes: whether the colour is
   **authored into the headline string** on stock rooms or **applied at draw time** from
   the room's category; if authored, which categories carry it and which do not; and what
   a room with two categories does, since three stock engines carry two and AQUARIUM
   carries all seven. Read stock `Headline` values directly rather than inferring from
   screenshots.

   Note the interaction with a room whose category we cannot detect: the type line is
   matched with `StringContains`, so a headline colour derived from it would inherit the
   same "spelling is what counts" rule.

### The FSM authoring rework — scoped 2026-08-13

**This is an authoring-side rework.** The manifest keeps its shape, and `RoomFsmInstaller`,
`FsmImport` and the whole format are untouched until Phase 5, which adds one backward-
compatible form to an existing field. That containment is the main argument for doing it:
the thing being changed is the part with no design, and the part that works is not in the
blast radius.

#### What is decided

- **FSMs and proxies become MARKER COMPONENTS parented to their target.** `BpFsm` and
  `BpArrayList` replace `BpRoom.Fsms` / `BpRoom.ArrayLists`. There is no `Target` field —
  the parent *is* the target, so the exporter derives the path from the hierarchy and an
  entire class of authoring error stops existing (`CheckTargetInRoom` becomes unfailable).

- **`BpFsm` stores the document as RAW JSON TEXT.** A serialized model mirroring the schema
  was rejected on three counts: it cannot express `absent` vs `null` vs a value, which is a
  distinction the format exists to carry; it cannot represent an open leaf taxonomy (30-odd
  parameter kinds, `FsmProperty` nesting fifteen slots, `FsmArray` with six parallel typed
  arrays); and it would make every schema change a two-language edit. Raw text also means
  Phases 2–3 need **no format knowledge in Unity at all** — the exporter copies the string
  verbatim, so byte-identity is preserved by construction.

- **The editor parses to a GENERIC JSON DOM**, preserving insertion order and the original
  source lexeme of every leaf. **Unity implements JSON, not the FSM schema.** Re-emitting an
  untouched document is then byte-identical by construction rather than by matching
  `Json.cs`'s conventions, and only leaves the author actually edited get reformatted.

- **Display descriptors sit OVER the DOM as a cosmetic override.** Recognised action types
  get ordering, grouping, an advanced section, tooltips and widget hints; everything else
  falls back to the generic tree. Both paths write back to the same DOM nodes.

  > **Descriptors control ORDER and GROUPING, never MEMBERSHIP.** Every key present in a
  > node must render somewhere. A descriptor that is stale relative to the game must push
  > unknown keys into the fallback section, never hide them — otherwise an author saves a
  > document containing data they were never shown. This is "never silently drop" applied
  > to the UI, and it is free if it is a rule from the start.

- **Template mode is a checkbox plus a dropdown.** Ticking it hides everything but the
  template name; the exporter synthesises the 220-byte stub. Measured: the game has **36
  templates, 36 distinct names, zero duplicates**, so a flat dropdown needs no search or
  grouping, and all three of our shipped door documents are already stubs.

- **Ordering is not a problem and needs no UI.** The ordinal in a `fsmComponent` reference
  only disambiguates **same-named** FSMs on one object, so distinct names make it 0 and
  emission order stops mattering. Guarded by an export-time duplicate-name check rather
  than by preserving an authorable array — which matters because template mode hides the
  name field, and every stub ships as `"name": "FSM"`.

- **PlayMaker's tooltip text is NOT redistributed.** It survives il2cpp and reads out
  cleanly, but it is HutongGames' content, not a fact about an API, and shipping it in our
  package would redistribute it. We write our own, paraphrased, with theirs as reference.
  See Phase 1 for how that splits the artifacts.

#### Phase 0 — the safety net — ✅ BUILT 2026-08-13

`RoomExporter.VerifyStripped` walks the finished clone and **refuses the export** if any
component from `BluePrince.RoomTools.Runtime` survived the strip, or if any component is a
missing script. The rule is the ASSEMBLY rather than a list of type names, so `BpFsm` and
`BpArrayList` are covered the day they exist without anyone remembering to come back.

It is a no-op today — one component, on the root, destroyed the line above — and that is
exactly why it went in first. A survivor is not a degraded room: an authoring component is
a MonoBehaviour type the game does not have, so the prefab becomes **unloadable** and fails
to deserialize with no useful error. Added now, the check can be seen passing before
anything depends on it; added later alongside the markers, a bug in the check and a bug in
the strip would be indistinguishable.

> **A golden-output baseline was scoped and then dropped**, on the author's call. The idea
> was to capture every room's manifest and documents byte for byte and gate the rework on
> reproducing them. It does not fit how this project actually works: rooms are generated by
> Create Room and used as-is, and only `my_room` is currently exported — so there is no
> library of authored rooms to regress against, and a one-room golden is not worth the
> ceremony. The acceptance criteria below are stated in terms that survive that.

#### Phase 1 — the catalogue harvest — ✅ HARVESTED 2026-08-13, tooltips deferred to Phase 4

Runs against the live game through Bridge. The harvester is committed as
`Editor/FsmCatalogue/harvest-fsm-catalogue.cs.txt` — `.cs.txt` because Unity would
otherwise compile it and fail on `Il2CppSystem` / `PlayMakerFSM`, which exist only in the
game process.

Measured: **36 templates, 354 action types, 1976 fields** — 1548 carrying a Tooltip, 518 a
UIHint, 443 RequiredField. 333 of the 354 types are stock `HutongGames.PlayMaker.Actions`;
the rest are Rewired (10), ES3 (8) and two others.

`Editor/FsmCatalogue/fsm-catalogue.json` ships the structure, sorted by usage. **Tooltips
are omitted rather than emitted empty** — absence is the designed state, and it renders
exactly as the generic fallback does today, so the file is correct at every stage of the
writing rather than only at the end.

> **Writing the tooltips is deferred to Phase 4, action by action** — decided rather than
> postponed. Two reasons. Writing them now is writing blind: what a tooltip needs to say
> depends on what the layout around it already shows, and that layout does not exist yet.
> And doing descriptor and tooltips together per action makes "supported" **binary per
> action** instead of a spectrum, which keeps the generic fallback exercised throughout.
>
> The usage curve says how far this ever needs to go — **11 types are 50% of all 252,904
> action instances, 38 are 80%, 85 are 95%**. The top six (`SendEvent`, `SetFsmInt`,
> `ActivateGameObject`, `MousePickEvent`, `GetFsmGameObject`, `Wait`) are a third of
> everything and total 32 tooltips between them. This is never a 1548-field slog unless
> someone chooses to make it one.

**Two artifacts, and the split is legal as much as technical:**

| artifact | contents | shipped? |
|---|---|---|
| `fsm-catalogue.json` | template names; action type `FullName`s; per-field name, type, declared order; and the structural flags — required, slider, `UIHint`, `ObjectType`. Facts about an API. Our tooltips are added here as they are written. | **yes**, in the package |
| the reference dump | the same, carrying PlayMaker's own `Tooltip` strings verbatim | **no** — local working file, never committed |

The structural metadata carries over as-is: a field's name, type, and whether it is
required are not authorable expression. The tooltip *text* is, so ours are paraphrased
with the dump as reference and nothing of theirs is redistributed.

> **A re-harvest must MERGE tooltips forward, never overwrite.** Ours are hand-written
> into the shipped file, so regenerating from a fresh dump without carrying them across by
> (actionType, field) would silently delete the whole writing effort. Stated in the
> harvester's own header too, because that is where someone will be standing.

*Extraction trap, which cost three attempts:* the attribute text needs
`Il2CppSystem.Convert.ToString(raw)`. Both `ToString()` (returns the literal
`"Il2CppSystem.Object"`) and `TryCast<Il2CppSystem.String>()` (throws *"is not an Il2Cpp
reference type"*) fail. Belongs in `bridge/NOTES.md` as well.

#### Phase 2 — `BpFsm` — ✅ BUILT 2026-08-13, verified in game

- Component: `Mode {Template, Document}`, a template name, a raw JSON string. No `Target`.
- Inspector: template mode shows only the dropdown (catalogue-backed, free-text fallback so
  a game update cannot block an author); document mode shows a plain text area for now.
- Exporter: discover with `GetComponentsInChildren<BpFsm>(true)` — **`includeInactive` must
  be true**, an FSM on a disabled object is easy to author and easy to miss; derive the
  target path from the hierarchy; generate one TextAsset per marker; add them to the bundle
  roots exactly as `CollectAsset` does today; strip every marker.
- Document names derive from the hierarchy path, unique within a bundle by construction —
  `BundleLoader.FindText` resolves by name, so collisions would be ambiguous.
- Hard error if `BpRoom.Fsms` is non-empty, so nothing half-migrated can ship. Four rooms ×
  six entries is a manual migration; no converter tool.
- Export-time duplicate-name check for two FSMs on one object.
- `DoorTemplates` and `Assets/RoomTools/DoorTemplates/` go away.

*Acceptance:* the three generated template stubs are **byte-identical** to the three
currently shipped under `DoorTemplates/` — 220 bytes each, hand-checkable — and a room made
by Create Room exports, deploys, and opens its doors in game. That end-to-end check is what
this project has always actually validated with; the stub comparison is what makes it
specific.

#### Phase 3 — `BpArrayList` — ✅ BUILT 2026-08-13, all fifteen types

Mechanically the same. Kept separate from Phase 2 so one new thing is in flight at a time.

*Acceptance:* a room carrying a proxy exports, deploys, and the proxy arrives with the
right `referenceName` and entry count — which the installer already logs.

#### Phase 4 — the JSON editor — ◑ TREE BUILT, descriptor overlay not started

Pure addition on top of the string field; nothing structural depends on it, so it can be
built or abandoned without touching the migration.

- Generic JSON DOM: insertion-ordered, source lexeme retained per leaf.
- Tree UI with collapsible nested sections.
- Descriptor overlay from the catalogue, under the membership rule above.

**The unit of work here is ONE ACTION TYPE, done completely** — its field order, its
grouping and Advanced section, its widget hints, and its tooltips, together in one go.
That is what keeps "supported" binary rather than a spectrum, and it is why the tooltips
were not written during Phase 1: each one is written against the layout it appears in.

Work the usage order and stop wherever it stops paying: `SendEvent`, `SetFsmInt`,
`ActivateGameObject`, `MousePickEvent`, `GetFsmGameObject`, `Wait` are a third of every
action instance in the game and 32 tooltips between them. Everything not yet reached
renders generically, which is the status quo — never a regression.

*Acceptance, and it is the sharp one:* **parse → change nothing → re-emit is byte-identical**,
over every document to hand — the three shipped stubs plus a full graph exported from the
live game, which is where the interesting cases are. That single test catches the
`absent`/`null` collapse, key-order drift and float reformatting at once. If it does not
pass, the editor is not ready however good the UI looks.

> **PASSED 2026-08-13, and the design is why rather than the care taken.** `BpJson` nodes
> hold SOURCE SPANS, and `Write` splices — it copies the original text and substitutes only
> the regions an author edited. With no edits it returns the input string itself, so
> byte-identity is not something the writer achieves, it is something it never gets the
> chance to break. Whitespace, indentation, key order and `7.2500` staying `7.2500` all come
> free, and `absent` vs `null` survives because a missing key has no node while a present
> `null` does.
>
> ```
> IDENTICAL  example_items_fsm.json    41501 chars      <- the 11-state item rig
> IDENTICAL  fsm-catalogue.json       199855 chars
> IDENTICAL  my_room.manifest.json      1986 chars
> IDENTICAL  door_*_fsm.json x3, example_items_proxy, example_room_relay
> ok absent-is-absent · null-present · number-verbatim · key-order · revert-restores-source
> ```
>
> **Tested OFFLINE, and deliberately so.** `BpJson.cs` has no UnityEngine dependency, so a
> throwaway console project compiles THE REAL FILE — not a copy, which would drift — and
> runs the whole corpus in a second. That is a better test than an in-editor one: no game,
> no editor, reproducible, and it can run in CI. Worth promoting from scratch harness to a
> kept test.

#### Phase 4 status

- **`BpJson`** — span-preserving parser and splicing writer. **Built and verified offline.**
- **`BpFsmTreeGUI`** — nested foldouts over the DOM. Collapsed by default, because IMGUI
  builds every control in an open block and the rig is a few thousand nodes. Numbers use a
  TEXT field so a float control cannot reformat them; `null` is shown and never silently
  filled in. **Built.**
- **`BpFsmEditor`** — tree with a Raw-text escape hatch, which is also the only way to
  *paste* a document since the tree edits values but cannot add or remove keys. **Built.**

  > Both said "Written, NOT yet compiled by Unity" until 2026-08-15. They compile: the
  > Editor assembly is one unit, so a broken file there would stop
  > **Blue Prince ▸ Export Selected Room** running at all — and that menu action produced
  > the `my_room` bundle now deployed and drafting in game.
- **The descriptor overlay is NOT started.** Ordering, grouping, Advanced sections and
  tooltips from the catalogue, under the membership rule.

One bug found by review rather than by running: the editor first assigned `f.Json` directly
while `OnInspectorGUI` was inside an `Update()`/`ApplyModifiedProperties()` pair, so Apply
would have written the stale cached string back over every edit — working for one repaint
and then vanishing. It goes through the `SerializedProperty` now, which also gets Undo for
free.

#### Phase 5 — `BpExternalTarget` — ✅ BUILT 2026-08-13, verified across a day transition

Last: the only importer change, the only one that can break the game rather than one room,
and additive to a field that stays backward-compatible — a bare relative path keeps meaning
exactly what it means today.

- Marker holding an `FsmRef`-encoded string, reusing the existing `abs:` / `pool:` / `uobj:`
  resolver rather than inventing a second scheme. FSMs parented to it install on the
  referenced object.
- `RoomFsmInstaller.Resolve` gains a branch: prefixed forms go to `FsmRef`, bare paths walk
  from the room root as now.
- **Destroy-same-named before installing.** A day transition reloads the scene and
  registration re-runs, so an external FSM on a `DontDestroyOnLoad` object — the one class
  of object that survives the reload — would otherwise stack a component per day.

Accepted risk, stated so it is a decision rather than an oversight: an FSM on a `__SYSTEM`
object can break the game, and it ships in someone's mod. That is the cost of letting
competent authors reach outside the room at all, and it is the same bargain every modding
API makes.

*Acceptance:* install on a DDOL object, pass a day transition, confirm exactly one component.

> **PASSED — on the second attempt, and the first one was a false pass worth recording.**
>
> The installer was originally on the WRONG TRIGGER. Both internal and external entries
> went in once, at registration, justified by "registration re-runs every day". It does
> not: the POOL re-application is daily, room building is not, and I generalised from one
> to the other without checking. The log settles it - `installed 9 FSM(s)` appears once
> across two days while the engine rebuild and pool rejoin appear twice.
>
> That bug was invisible because of the target I chose. The API's own template holder is
> `DontDestroyOnLoad`, so it survives the reload and an install-once FSM stays on it - the
> single case where the wrong trigger still works. **Any target under `__SYSTEM` would have
> lost its FSM overnight, silently.** Caught by the author reading the log, not by the test.
>
> The fix is a split by lifetime rather than a patch:
>
> | | trigger | why |
> |---|---|---|
> | internal | once per process, at `Add` | the prefab is DDOL; re-installing would double it |
> | external | **every scene load, in `Apply`** | the host is usually rebuilt; when it is not, `RemoveExisting` stops it stacking |
>
> `Install` takes an `externalPass` flag and both loops filter symmetrically on it, so
> "unchanged for internal rooms" is true by construction rather than by inspection.
>
> Verified in game across a day transition:
>
> ```
> installed 8 FSM(s)            x1   internal, once per process
> installed 1 EXTERNAL FSM(s)   x2   once per scene load
> replaced 1 existing FSM(s) named 'BpExternalTargetProbe'   day two only
> holder: exactly 1 FSM, same instanceID, 0 copies elsewhere
> ```
>
> `RemoveExisting` also gains a correct justification. It is not for a daily reinstall - it
> is for the MINORITY case of a host that survives the reload and would otherwise collect
> one copy per day.

#### Explicitly not in scope

- **A node-graph FSM editor.** The tree UI edits a document; it does not draw a state
  machine.
- **Validating in-game names at export.** The exporter cannot know what the target build
  contains, so a name checked against a stale catalogue proves nothing. The importer already
  checks against the real thing and fails with a Problem naming the fix — catalogue for
  discoverability, importer for correctness.

### The API organisation pass — ✅ BUILT 2026-08-15, verified in game

**This is a surface rework, not a behaviour change.** No format changes, no runtime
semantics move, and the manifest is untouched. Every item below is a deletion, a
visibility change, a rename, or a namespace move. That containment is deliberate: the
pipeline is verified in game and must stay that way, so nothing here is allowed to need
re-verification beyond a build and a launch.

#### Verification

Both phases deployed and run. The room pipeline's log output is **identical to the
pre-Phase-A run line for line** — proxy path, 8 FSMs, 1 external FSM, 525 pool entries,
`validate 'my_room': OK` — which is what B3 had to leave alone, having rewired 18 error
branches underneath it. `ScenePump` registers and ticks as an internal type, settling the
one A3 question that had been decided from reference source rather than measured.

`tests/fsm_regression.cs` — the only consumer the compiler cannot check, since it resolves
against the deployed assembly through Mono.CSharp — passed all six checks:

```
R1  unimplemented param kind or variable type: 0 of 12045          PASS
R2  broad sample: 240 ok / 15 failed / 219 byte-identical of 255   PASS
R3  proxies (untemplated subject)                                  PASS
R4  enabled (disabled subject)                                     PASS
R5  template link                                                  PASS
R6  CONTROL Nook rig byte-identity: True (83290 bytes)             PASS
```

That it ran at all is B1's runtime proof: Mono.CSharp compiles the whole snippet before
executing any of it, so the 15 hand-rewritten `BluePrinceAPI.FsmTools.*` references had to
resolve or nothing would have happened. R2's 15 failures are dominated by ambiguous-
reference refusals (`2 objects share a name`) — the documented refuse-never-guess policy
working, not a regression.

> **A timed-out Bridge call is not a no-op, and that nearly produced a wrong report.** The
> first run exceeded the client's 180 s default and died on `recv`; the work had already
> executed — the log grew 158 → 286 lines — and only the reply was lost. The 13 `[Error]`
> rollbacks it left behind looked like a Phase B regression until the suite was re-run with
> `--timeout 600` and came back green. Read the log before concluding a hung call did
> nothing, and raise the timeout rather than the alarm.

#### The file merges — ✅ BUILT 2026-08-15, verified in game

Phases A and B did renames, visibility, deduplication and a namespace split, but merged
nothing. Four merges followed, chosen by measured coupling rather than by size:

| | | |
|---|---|---|
| **M1** | `Json` → private nested inside `FsmExport` | all 14 references were already there; it is the half of the export format that decides byte layout, not a general-purpose writer |
| **M2** | `FsmParamClassifier` → private statics on `FsmReflect` | one call site; deciding what a field IS and reading it safely are one job. `FsmParam`/`Band`/`Kind` stay public |
| **M3** | `SceneRefs` + `SceneNameCensus` → `LiveScene` | two answers to one question, sharing every caller, governed by one rule — nothing either holds survives a scene load |
| **M4** | `ScenePump` → `Plugin.cs` | one reference, `Plugin.Load`'s `AddComponent`; its load-bearing constructor comment now sits beside the injection |

**30 files → 26. Namespace-visible types 50 → 47.**

Verified by the same two instruments as Phase B. The launch log is identical to the
pre-merge baseline line for line — 0 errors, 21 warnings, `imported 8 FSM(s): 14 state(s),
42 action(s)`, `joined 525 pool list(s)` — which covers M3 and M4 end to end and M2
shallowly, since every one of those 42 actions is classified through the folded-in
`Classify`. `tests/fsm_regression.cs` passed all six checks, `R1: 0 of 12046`.

> **M1 is invisible to the log and R6 is the only thing that tests it.** Nothing in the
> room pipeline calls `FsmExport` — the pipeline imports, it never exports — so a broken
> `Json` would have drafted a perfect room and corrupted every document written from the
> console. R6 returned byte-identity at **83,290 bytes, the identical figure to the
> pre-merge run**, which is the distinction worth keeping: not that the export round-trips
> against itself, but that it produces the same bytes it did before the merge.

**Considered and rejected**, each on measured coupling: `FsmGuard` + `FsmIntegrity`
(different questions, different policy enums, different callers), `ValidationReport` +
`RoomValidator` (public contract, internal producer — keeping them apart is the right way
round), `RoomManifests` → `BundleLoader` (would push room knowledge into the generic asset
loader), `FsmArrays` (four consumers, a genuine shared utility), and the nine large files,
which each answer one question — size was never the defect.

**Left open by decision:** the FSM mutation surface is five classes — `FsmEdit`,
`FsmStructure`, `FsmCopy`, `FsmLifecycle`, `FsmCommit`, 1,893 lines — and is the only place
in `FsmTools` where *"which class do I call?"* is a real question. Merging all five gives an
unreadable 1,900-line class; merging just `FsmEdit` + `FsmStructure` gives 1,127. Left as
is, to be fixed with documentation if it is fixed at all.

#### Still not verified, and deliberately so

The **21-case validation suite did not run in either pass**, along with RoomLab's lifecycle
test and acceptance checks. All three need `example_room`, which is not deployed. Phase A
moved `RoomValidator`'s two name-count call sites, so the gate's positive path is confirmed
— it ran against `my_room` and correctly found no collision — while its *discriminating*
power is unexercised.

> **`example_room` is hopelessly outdated and is not being refreshed until every planned
> change has landed** — decided 2026-08-15. It predates several format and pipeline
> reworks, so re-authoring it now would verify against a moving target and have to be
> redone after the next change. Sequencing it last is the decision; the gap above is a
> known, accepted consequence of it, not an outstanding action. The
> `example_room (exporter-built) is not loaded; skipping the lifecycle test…` line in every
> launch log is expected output.

#### The problem, measured

One assembly, one flat namespace (`BluePrinceAPI` — the `Rooms/` and `Fsm/` folders carry
no namespace of their own), 29 files, ~11,600 lines, **43 public types and 6 internal**.
`Fsm/` is 53% of the code and touches the room pipeline at exactly **four call sites**:
`RoomFsmInstaller.cs:149, :514, :683` and `PoolAccess.cs:291`.

**The root cause of the flat namespace is that "public" means two different things here
and never distinguished them** — *"a mod author calls this"* and *"the Bridge console
needs to reach this."* Mono.CSharp compiles into a dynamic assembly, so `internal` is
invisible to `eval`; every FSM toolkit type must stay public for the console workflow.
That makes a namespace the only available lever, not a stylistic preference.

Also found: **seven error conventions** in one assembly (`ValidationReport`,
`FsmEditResult`, `FsmCommitResult`, `FsmImportResult`/`FsmBatchImportResult`, `bool` +
`out string`, `bool` + direct logging, bare `null`-means-failure), and four confirmed
duplicates listed under Phase A4.

> **A census miscount, recorded rather than quietly fixed.** The first pass reported "68
> public methods with no reference anywhere" and used it to argue for deleting
> `RoomDefinitionLoader`'s entry points. The regex counted only qualified `Type.Method`
> call sites, and that class calls itself unqualified — so the entire bundle branch
> (`FromLoadedBundles` → `FromBundle` → `FromJson`) looked dead when it is the live path.
> Corrected figure: **38 of 137**. Of the four entry points claimed dead, the conclusion
> survived for `FromFile` and `FromDirectory` and was wrong for `FromJson` and
> `FromBundle`. Any future census of this kind must count intra-file
> unqualified calls, and must discount doc-comment mentions — `RoomApi.Load`'s three
> apparent internal callers are all prose.

#### What is decided

- **The FSM toolkit moves to `BluePrinceAPI.FsmTools`.** A mod author typing
  `BluePrinceAPI.` currently gets 43 completions and needs about 11.

  > **`BluePrinceAPI.Fsm` is not available** — inside that namespace every bare `Fsm`
  > becomes CS0118 against `HutongGames.PlayMaker.Fsm`, which the toolkit uses on nearly
  > every line. The suffixed form is a constraint, not a style choice.

- **Nothing we name may contain "PlayMaker".** It is HutongGames' trademark; referencing
  their types (`PlayMakerFSM`, `PlayMakerArrayListProxy`) and naming them in prose is
  ordinary nominative use, but our own identifiers must not borrow it. Audited: the API
  assembly is already clean — every occurrence is either one of their types or doc-comment
  prose. Two private methods in the Unity package are not; see below.

  > `FsmTools` was chosen over `StateMachines` on the author's call: **the stack's
  > vocabulary is already "FSM" everywhere** — PlayMaker's own types, `BpFsm` and its
  > `Blue Prince/FSM` menu path, the manifest's `fsms[]` key, the exporter's `fsm_`
  > document prefix, `FsmDefinition`. `StateMachines` would have been the one layer using
  > a different word for the same thing. "FSM" is a generic term of art, not a mark.

- **`RoomDefinitionLoader` leaves the public surface entirely.** `FromFile` and
  `FromDirectory` are deleted; `FromBundle` and `FromLoadedBundles` become internal;
  `FromJson` moves to **`RoomDefinition.Parse(json)`**.

- **`RoomApi.Load` is kept.** It has zero callers, but it is the back half of the pipeline
  — validate, build prefab, install FSMs, register, apply — and is not something a
  consumer could replicate. Deleting the disk loaders is safe *because* `Parse` stays
  public: `BundleLoader.Load(path)` + `RoomDefinition.Parse(text)` + `RoomApi.Load(def)`
  is the whole hand-authored workflow in three lines, and that workflow must be
  documented, since today it is discoverable only by reading a class comment.

#### Phase A — deletions, visibility, duplicates

No format change, no cross-repo cost, nothing downstream. Do this first: it shrinks the
surface before anything harder touches it.

**A1 — delete the disk-loading branch.** `RoomDefinitionLoader.FromFile` and
`FromDirectory`. Zero callers; no documentation references them.

> **CORRECTED during implementation — "removes the assembly's only `using System.IO`" was
> wrong.** `BundleLoader.cs:169` calls `System.IO.File.Exists` **fully qualified**, to check
> a bundle path before trying to load it, and my grep looked for the `using` *directive* so
> it never saw the call. The plugin reads the filesystem and always did; A1 removes two
> unused methods, which is reason enough, but it does not change what the assembly touches.

**A2 — `RoomDefinition.Parse(json)`.** The body moves verbatim, `JsonSerializerOptions`
becomes a private static on `RoomDefinition`. `FromBundle` and `FromLoadedBundles` move to
an internal `RoomManifests`; `FromBundle`'s one distinctive job is setting `SourceBundle`,
which is itself `internal`, so it was never usable from outside.

**A3 — visibility.**

| type / members | → | why |
|---|---|---|
| `RoomFsmInstaller` | internal | build step, called only from `RoomApi` |
| `Json` | internal | only `FsmExport` uses it |
| `ScenePump` | internal | see the callout below |
| `BundleLoader.BundleNameForPath` / `LoadedBundleNames` / `TextAssetNames` / `LoadedAssetNames` | internal | pipeline plumbing and introspection with no author use |
| `BundleLoader.Load` / `AllDone` | **stay public** | see the correction below |
| `BundleLoader.FindPrefab` / `FindText` / `FindTexture` / `FindMaterial` / `FindMesh` / `HasAsset` | **stay public** | authors shipping their own assets need these |

> **CORRECTED before implementation — this table originally sent `BundleLoader.Load`
> internal, which contradicts the workflow two paragraphs above it.** `Load` is step one of
> `BundleLoader.Load(path)` + `RoomDefinition.Parse(text)` + `RoomApi.Load(def)`; it is the
> assets-only entry point, the only way to get a bundle's geometry without registering its
> manifest, and internalising it would have deleted the hand-authored path in the same pass
> that documented it. `AllDone` joins it: `LoadFromBundle` returns void and tells the caller
> to poll, and this is the honest thing to poll.
>
> Two other rows were no-ops — `Pump` (`BundleLoader.cs:198`) and `Separator` (`:424`) are
> already `internal`. The table was written from the public-surface census, which listed
> what was public without re-checking each member's current modifier.

> **`ScenePump` may be internal, but its `ScenePump(IntPtr)` constructor must stay
> public.** Settled from `reference/il2cppinterop`, which is **1.5.1** and matches the
> deployed `Il2CppInterop.Runtime` 1.5.1.0. `ClassInjector.RegisterTypeInIl2Cpp` validates
> four things — not generic, base not generic, base not sealed, base not an interface —
> and has **no type-visibility check**; member discovery uses
> `BindingFlags.Public | NonPublic`, which is why the private `Update()` already works.
> The one constraint is `ClassInjector.cs:744`,
> `targetType.GetConstructor(new[] { typeof(IntPtr) })` — the public-only overload. A
> public constructor on an internal type is ordinary C#, but it looks like an
> inconsistency, so it needs a comment saying the visibility is load-bearing. A later
> tidy-up "fixing" it would produce a runtime failure, not a compile error.

**A4 — the four confirmed duplicates.**

| | resolution | call sites |
|---|---|---|
| `FsmRef.FindType` / `FsmImport.ResolveType` | identical algorithm, two caches. Delete `ResolveType`; keep `FindType`, which already guards its `Type.GetType` in a try | 2, both inside `FsmImport.cs` |
| three private `PathOf` / `AbsolutePath` | one internal `TransformPath.Absolute(t)` + `RelativeTo(t, root)`, **guard 32** — the three current limits (32 / 16 / 12) were never individually justified, and a longer guard only costs a longer string before bailing | `FsmRef`, `RoomFsmInstaller`, `RoomDiagnostics` |
| `SceneRefs.CountSceneObjectsNamed` | a one-line pass-through to `SceneNameCensus.CountNamed`; delete it | `RoomValidator.cs:252`, `:639` |
| `RoomBuilder.FindMaterial` | rename `ResolveMaterial`. The bundle-then-game layering is correct; only the name shadows `BundleLoader.FindMaterial` | 1, intra-file |

**A5 — stale doc comments.**

- Six `Fsm/` files open with `Phase 1:` … `Phase 6:`. Build-order fossil that tells a
  reader nothing about what the type owns. Replace.
- **`ScenePump`'s summary is wrong.** It says *"used only to wait for the draft system to
  appear"*, but `BundleLoader.Pump()` runs unconditionally every frame for the life of the
  process, and `DrainPendingBundles` is checked every tick regardless of whether anything
  is waiting. It is a permanent heartbeat, not a one-shot waiter.

#### Phase B — the namespace split

One commit per item. The namespace move is mechanical but touches every file, so it must
not be entangled with anything else.

**B1 — 26 types move to `BluePrinceAPI.FsmTools`.** Everything in `Fsm/`.
**`FsmDefinition` and `ArrayListDefinition` stay in `BluePrinceAPI`** — they are
`Fsm`-prefixed but they are manifest records, not toolkit. Four call sites gain a `using`.

> **The folder is renamed `Fsm/` → `FsmTools/` to match** — beyond what this plan
> originally said, and done because leaving a folder whose name disagrees with the
> namespace inside it is the same small incoherence this pass exists to remove. Pure
> renames; git tracks them as such. References to `Fsm/` elsewhere in this section
> describe the state before the move and are left alone.

> **No churn for logging, and this retires the old objection.** `FsmCommit` and `FsmGuard`
> log through `BluePrinceAPI.Plugin`. From `BluePrinceAPI.FsmTools`, unqualified `Plugin`
> resolves by walking up the enclosing namespace, so nothing changes — and the coupling
> that was cited as "the split was already violated on arrival" is not a violation under a
> nested namespace.

**B2 — correct the placement decision in `FsmParam.cs` in place.** That comment records
`PlayMakerKit` as tried and rejected, and its reasoning stands **for the question it was
answering, which was portability**. Two things changed. The split is now for
discoverability, not separability. And its load-bearing premise — *"code in one assembly
has one reader"* — is no longer true: `PluginInfo` is public precisely so third-party mods
can depend on this, so there are two readers, a room-mod author and the console. The
comment must say what changed rather than be replaced. **This remains a namespace split,
not a project split**; the project split keeps its stated trigger, a second PlayMaker game.

**B3 — one error channel for the two JSON decoders.** `FsmImport` collects into
`Problems`; `RoomFsmInstaller` logs straight to `Plugin.Logger`.

**B4 — one `AllOk`.** ❌ **NOT DONE — cut on inspection 2026-08-15, third of three.**

The premise was right: `FsmCopy.AllOk(List<FsmEditResult>)` and
`FsmCommit.AllOk(List<FsmCommitResult>)` are byte-identical bodies over different element
types. Six duplicated lines.

Merging them needs a shared `IFsmResult { bool Ok { get; } }` implemented by both structs
plus a home for `AllOk<T>(List<T>) where T : struct, IFsmResult` — **two new public types
to delete six lines**, in a pass whose whole purpose is a smaller public surface. It also
moves the helper off the type that produced the list, so a consumer holding a
`List<FsmEditResult>` from `FsmCopy.CopyAllStates` no longer finds `AllOk` where they
would look for it.

Both are consumer API, so neither can simply be deleted. Two small conveniences, each
sitting on the type that hands you the list it consumes, is the better arrangement. The
duplication is real and is being kept deliberately.

> **Three of Phase B's four riders were cut after reading the code, and the pattern is
> worth naming.** The result-type merge was lossy, the decoder unification abstracted over
> two things that only rhyme, and this one traded public surface for line count. Each was
> written into the plan from a census that could see *shape* — same name, same signature,
> same body — and not *cost*. A duplication census is a list of candidates, not a list of
> work.

> **Two items were scoped larger and then cut, both on inspection rather than on cost.**
>
> **Merging the four FSM result types into two was dropped as lossy.** `FsmCommitResult`
> carries `ActionCount` and `SerializedCount`, and the entire point of a commit result is
> the two numbers agreeing; folding them into a text `After` field discards the thing the
> caller checks. The four keep their shapes; B4 removes only the redundant helper.
>
> **Unifying the two JSON decoders was cut to B3, the error channel alone.** The shared
> part is small — resolving `{"ref": …}` through `FsmRef`, and reporting failure. The type
> dispatch genuinely differs: FSM action parameters carry wrappers, enums and arrays,
> while proxy prefill items are fifteen flat types. A full unification would abstract over
> two things that only rhyme.

#### The Unity package — two renames

Both private, no external surface.

| file | now | after |
|---|---|---|
| `Editor/ExportValidation.cs:385` | `CheckPlayMaker` | `CheckFsms` |
| `Editor/RoomExporter.cs:566` | `BuildPlayMakerSections` | `BuildFsmSections` |

`games/_shared/playmaker.md` in the research repo is **kept**: the file's subject *is*
PlayMaker, so the name describes rather than brands, and it ships with nothing. Noted
because `games/_shared/` is the directory explicitly meant to be portable, so it is the
filename most likely to travel if any of this is distributed.

#### Deferred

**Regrouping `RoomDefinition`'s 31 flat properties** into `directory{}` / `art{}` /
`draft{}`. This was argued *for* on the premise that authors hand-edit manifests, and
**A1 removes that premise** — with the disk loaders gone the manifest is exporter-generated
and API-consumed, and the author's real interface is the Unity inspector. Regrouping now
improves a surface almost nobody types into, at the cost of a schema bump, an exporter
change and a re-export. Cheap today (one bundle exists, `my_room`) and cheap later; revisit
only if the grouped JSON is wanted for its own sake when debugging.

#### Explicitly not in scope

- **Splitting the assembly in two.** `BluePrinceAPI.FsmTools.dll` would enforce the
  boundary the namespace only signals, at the cost of a second DLL in the deploy chain.
  Reserved for the trigger `FsmParam.cs` already names: a second PlayMaker game.
- **`RoomApi`'s six Add/Remove methods.** They are already one implementation behind two
  booleans (`SetActive(active, immediate, todayOnly)`) with accurate docs, and the
  unreachable fourth combination is simply not exposed. An enum would make it
  unrepresentable rather than merely unexposed, at a real cost in discoverability. Not
  where the mess is.
- **Renaming the `Fsm*` types.** "FSM" is a generic term of art and is the vocabulary the
  whole stack already uses. Only "PlayMaker" is off limits.

### FSM editor — adding and removing elements — scoped 2026-08-14

The tree UI edits values. It cannot add a state, delete an action, or append a transition,
so any structural change still means editing raw JSON in the text area — which is the one
thing the editor was built to stop.

**Sequenced after the API organisation pass**, and independent of it: this is Unity-side
only and touches no API code.

#### The problem is in `BpJson`, not in the UI

`BpJson.Write` splices **replacements**: `Collect` gathers nodes with `Edit != null`, sorts
by `Start`, and copies source between them. There is no representation for "insert a child"
or "remove a child".

Insertion is *reachable* today by setting `Edit` on the container — `Collect` already stops
at an edited container, so its subtree is skipped by design. And because every child can
reproduce itself verbatim via `Raw(src)`, the elements survive byte-for-byte.

**What does not survive is the whitespace between them.** Rebuilding a container means
choosing new separators, so adding one action to a state reformats that state's whole
`actions` array. On `example_room`'s item rig — 41 KB, a few thousand nodes — that is a
large diff for a one-element change, and it breaks the property the span design exists to
provide.

> **The fix is that the gaps are already in the source, and copying one is free.** The text
> between `Children[i].End` and `Children[i+1].Start` is the comma plus the document's own
> indentation. Reusing an existing gap verbatim as the separator for a new element makes an
> inserted node inherit the surrounding formatting without the writer knowing anything
> about indentation. That is the whole trick, and it is why this belongs in `BpJson` rather
> than as string surgery in the GUI.

#### Phase 1 — structural edits in `BpJson` — ✅ BUILT 2026-08-15

`BpJsonNode` gains pending inserts and removals alongside `Edit`; `Write` learns to emit a
container that has them. No UI, no FSM knowledge.

Four cases that must be got right, each of which produces a document that still parses
while being wrong:

- **Insert position and comma side.** At index 0 the separator follows the new element; at
  the end it precedes it. A single "always append a comma" rule yields a trailing comma,
  which our own parser accepts and a strict one does not.
- **The empty container.** `[]` has no child spans and no gap to copy, so the only anchors
  are the brackets themselves and the container's own line indentation.
- **Removing the last element.** Must collapse to `[]`, not leave `[\n\n  ]` or a stranded
  comma.
- **A container that is structurally edited AND has an edited child.** `Collect` currently
  returns early on an edited container. Structural edits must **compose with** child edits,
  not shadow them — otherwise renaming a state and adding a state in the same session
  silently drops the rename.

> **BUILT AND GREEN — 29 checks, including all four cases above.** `BpJsonNode` gained
> `Insert`/`RemoveAt` over a parsed index, and `Write` now copies a container whose
> membership is unchanged and rebuilds only one that changed. The gap trick worked as
> designed: a kept entry reuses the separator that originally preceded it, so an
> irregularly laid-out container keeps its irregularities everywhere except where it
> actually changed.
>
> Two bugs, both found by byte comparison and neither visible to a parse:
>
>   - Rebuilding *every* touched container reflowed any container with uneven
>     whitespace — which is every container holding a multi-line child.
>   - Emitting only the root's span **dropped the trailing newline** every document ends
>     with, on any edit. Caught because a value-edit length assertion came out one short.
>
> The harness now lives in `tests/jsontest`, compiled against the real `BpJson.cs` rather
> than a copy, and out of the solution so it cannot break a plugin build.

> **Test this offline, as Phase 4 of the FSM rework did.** `BpJson.cs` has no UnityEngine
> dependency, so the whole thing runs in a console project with real documents as fixtures
> and byte-identity as the assertion. That harness currently lives in a session scratchpad
> and gets cleaned; **give it a real home in the package before starting**, because the
> acceptance criterion here is the same one it already proves: a document opened, modified
> and re-emitted differs only where the author actually changed something.

#### Phase 2 — generic add and remove in the tree — ✅ BUILT 2026-08-15

Array and object rows gain add/remove affordances. **Still no schema knowledge**: adding to
an array of unknown shape offers the JSON primitives and an empty object.

> **SCOPE NARROWED, deliberately: arrays are structurally editable, objects are not.**
> Adding an object member means inventing a key the tree cannot then rename, so the author
> would be left with a `newKey` reachable only through the Raw text box. Removal was
> shipped and then withdrawn, because offering one half of that pair is worse than
> offering neither: it let an author delete `startState` with no way back.
>
> **And removing a root field does not fail, which is the real argument.** `FsmImport`
> reads every root key defensively — `Text()` returns null when absent, the collections
> use `TryGetProperty`, `name` falls back to `"FSM"` — so a document missing `startState`
> imports cleanly and produces an FSM that never runs. Silent, which is the failure class
> this project exists to remove.
>
> **There is nothing at that level to drop anyway. Measured, not assumed:** 60 FSMs
> exported from the live game produced **one** distinct root-key shape and zero refusals —
> `schema, name, startState, description, component, settings, events, variables,
> globalTransitions, states`. `component` is emitted even for an FSM that has none.
> Objects get add and remove together, once keys are editable.

**Verified in the editor 2026-08-15:** add, remove, and undo of both. The dangling-
reference report is an inspector HelpBox rather than a console warning, so it clears on
undo — recomputed from what the document currently says rather than logged when something
happened, which a `Debug.LogWarning` cannot take back.

> **A wrong diagnosis, recorded because the reasoning was the useful part.** The
> `settings` warnings in every launch log were read as our exporter and our stub writer
> disagreeing at schema 2, and the fix was going to be teaching `MakeTemplateStub` to emit
> the block. It was already right. `FsmImport` deliberately suppresses that warning for a
> document that names a template and carries no graph, which is exactly a stub, and all
> three stubs meet it — writing 30 booleans a template immediately supersedes would have
> made the output worse. The warnings come from two **schema 1** documents that predate
> the block, plus the `_EXTERNAL TEST` probe.

- **Removal reports, it does not refuse.** Deleting a state leaves `toState` strings
  pointing at nothing. That is legal and the game ships 1774 such transitions; the tree
  already shows an unmatched `toState` as `(not in this document)` rather than rewriting
  it. Deletion follows the same position — warn, never block, never silently repair.
- **Deletion must be undoable.** A foldout row that removes a state and its forty actions
  is a large destructive click. Edits already write back through the serialized property,
  so Unity's undo should cover it — that is a requirement to verify, not an assumption.

#### Phase 3 — templates for named levels — ✅ BUILT 2026-08-15

The third table of the same kind the tree already has. `Choices` maps a field to the array
that declares its options; `IdentifyingKeys` names the fields that label a row; both live in
one place because both are FSM knowledge. **`Templates` maps an array name to the skeleton
inserted when you add to it.**

**`FsmExport`'s writers are the authority for every key set** — they define the format, and
export → import → export byte-identity is the existing test. `states` comes out of
`WriteStates` exactly: `name`, `description`, `isSequence`, `maxLoopCount`, `colorIndex`,
`transitions: []`, `actions: []`. `transitions`, `events` and `variables` take theirs from
the matching writers.

> **The key sets were transcribed from `FsmExport`'s writers, and the fixtures could not
> have supplied them.** Every shipped document is schema 1 and predates `maxLoopCount`,
> `colorIndex` and three of the variable fields — a state there has five keys where the
> exporter writes seven. Copying one would have baked a stale shape into every entry an
> author ever adds. Cross-checked against a fresh export from the live game: 60 FSMs, one
> root-key shape, zero variation.
>
> **`maxLoopCount` and `colorIndex` are omitted on purpose.** Both are read with
> `TryGetProperty`, so leaving them out gives a new state PlayMaker's own defaults, which
> is what a new state should have. Writing a guessed number is the one way to get them
> wrong, and neither has a default this code can see.
>
> **Variables get one variant per type**, because `value` is shaped by `type` and
> `BuildVariable` returns early when either is missing — a template naming a type it could
> not fill would import as nothing at all.
>
> The templates live in `BpFsmTemplates.cs` with no UnityEngine dependency, so
> `tests/jsontest` exercises them: every key set, every variable variant, the unique-name
> rule, and a template inserted into the 41 KB item rig re-parsing while the rest stays
> byte-identical. That matters because a wrong key name is invisible in play — `FsmImport`
> reads what it recognises and ignores the rest, so a typo imports cleanly and does
> nothing.

> **A template is a starting point, never a schema gate.** The same rule the descriptor
> overlay carries — *control order and grouping, never membership* — applies here in its
> other direction: an author must remain able to add a key the template omitted and remove
> one it included. This format distinguishes absent from null from a value, and a template
> that hardened into a required key set would erase that distinction at the point of
> authoring.

#### Phase 4 — the action picker — ✅ BUILT 2026-08-15, overlay still not started

Adding to an `actions` array needs a type before it can produce fields, so this one is a
picker rather than a template. **The data already exists**: `fsm-catalogue.json` carries
354 action types, each with its field list, `required` flags, and a `uses` count — so the
picker can be ordered by real frequency rather than alphabetically, and `SendEvent` (20,483
uses) sits where it belongs.

> **BUILT, and the failure mode that warning names is avoided.** The catalogue is parsed
> once, in `BpFsmActions`, which already holds the per-type field list the overlay wants —
> one table over the 354 types rather than two. The overlay itself is still not started.
>
> **Every field is emitted, not only the 443 marked required.** The tree cannot add a key
> to an object, so a field left out is one the author cannot reach without the Raw text
> box; the median action carries six, so writing all of them costs little and strands
> nobody. The `required` flag goes unused for that reason.
>
> **A field with no shape worth guessing is written `{"kind": …, "absent": true}`** —
> which the format already means: the wrapper object is missing, so the importer leaves
> whatever the action constructed for itself. That covers `FsmVar`, `FsmArray`,
> `FsmProperty`, `FsmEventTarget` and the enums, about 5% of fields, where a guessed
> structure would import cleanly and misbehave. `FsmOwnerDefault` — the commonest field
> type at 165 of 1976 — defaults to `UseOwner`.
>
> `tests/jsontest` covers it: the ordering, the element key set, per-action params against
> the catalogue's own field list, the `UseOwner` default, absent-not-invented, and that
> **all 354 build valid JSON naming their type**.

> **This is where the deferred descriptor overlay becomes load-bearing.** Phase 4 of the FSM
> authoring rework left ordering, grouping, Advanced sections and paraphrased tooltips
> unstarted, to be written action by action. An action picker wants the same per-type
> metadata, so the two should be built together for whichever actions get done first rather
> than growing two parallel tables over the same 354 types.

#### Phase 5 — the generic add retreats to unknown keys — ✅ BUILT 2026-08-15

Phase 2 gave every array the seven raw JSON shapes because nothing schema-aware existed
yet. Phases 3 and 4 supplied that, which raised the question of whether the raw shapes
still had a job. **They did not, and on three arrays they were actively harmful.**

> **Every array this format defines holds exactly one kind of element.** Measured over 120
> live FSMs rather than argued from the writers: 1083 `states`, 802 `events`, 571
> `variables`, 1402 `transitions`, 3353 `actions` and 999 array-param `items` — **zero**
> non-objects, and zero missing the key that identifies the shape (`name`, `event`,
> `type`). Every writer in `FsmExport` opens `j.Obj()` per element unconditionally, so this
> is structural, not incidental.
>
> **The harm is asymmetric, because `FsmImport`'s loops do not agree with each other.**
> `events` skips an entry with no name and `BuildVariable` returns early without
> `name`/`type` — a malformed entry there simply vanishes. But `states` has no such guard: a
> non-object becomes a real `FsmState` with `Name = null`, appended to the array, which
> nothing can ever name as a transition target. `BuildTransitions` is the same — a real
> `FsmTransition` with no event and no `ToState`. Both import without a single problem
> reported. An editor offering "add a string to `states`" was offering to produce a document
> that is silently broken.
>
> **`actions` was already the precedent.** It is the most schema-rigid of the six and has
> never had a generic add — `AddRow` returns straight into the picker. If the escape hatch
> mattered on principle, that is the array where it would have mattered most.
>
> So the raw shapes are now the `else`, reached only for an array key `BpFsmTemplates` does
> not recognise — a hand-authored file, or a schema newer than the editor. **This does not
> narrow the principle below**, which is about keys within an entry, not the type of an
> element; the Raw text box remains where that one is honoured.
>
> **One prediction of mine was wrong and is worth recording.** I had held that array-valued
> action params were the case keeping the generic add alive, since `items` has no template.
> The measurement killed it: `WriteParam` writes each element as `j.Obj()` around a wrapper
> body, so `items` is single-shape too. It is a candidate for a template of its own, not for
> raw shapes. The first probe that looked for it searched `"kind": "array"` — the flag is
> actually `"array": true` beside an *element* kind — and returned a confident `0` that meant
> only that the scan was broken. The re-run carried a positive control (526 flagged params)
> before its element figures were allowed to mean anything.

Four of the five recognised keys have a single variant, so the "+" now inserts directly
instead of opening a one-item menu. Only `variables` still asks, and it asks with a flat
list of the nine value types rather than a `New variable/…` submenu.

#### Phase 6 — the catalogue is the library, and the picker has a shape — ✅ BUILT 2026-08-15

Phase 4's picker offered 354 action types ordered by use. Asking whether a "Common
actions" shortlist was worth building turned up the reason it had to be: **the catalogue
was a census of what Blue Prince happens to call, not of what PlayMaker offers.**

> **1395 of 1749 types — 80% of the library — could not be picked at all.** The harvester
> built its type list by walking FSMs, so its minimum `uses` was 1 and nothing sat at 0.
> A shipped game contains no debug actions BY CONSTRUCTION, so the failure was worst
> exactly where it hurts: the entire `Debug` category (17 actions) was absent, and those
> are what an author reaches for when an FSM will not fire.
>
> The harvester now enumerates all 87 loaded assemblies. Not just Assembly-CSharp — 26 of
> the original 354 live in `ES3PlayMaker` and `Rewired.Integration.PlayMaker`, and a
> single-assembly scan would have dropped them silently. The used set is unioned in as a
> backstop, so the derive reports `-0` removed as a structural guarantee rather than luck.
>
> **`uses` survives as an ordering signal, measured by BREADTH rather than volume.**
> Distinct FSMs that use a thing, not total occurrences: a few enormous machines dominate
> the raw count. `SetParent` rises 26 ranks on breadth, `PmtSpawn` falls 13. The two
> rankings agree on the top 7 and diverge sharply after.

**Grouping is PlayMaker's own `[ActionCategory]`, not the alphabet.** The alphabet is the
obvious axis and a bad one: verb-first naming puts 36% of the library in `G` (256) and `S`
(212) while `J/X/Y/Z` are empty, and "move an object" lives under S, T and M — so choosing
a letter requires already knowing the name, and anyone who knows the name uses the search
box. The category attribute is present on 1734 of 1749 and is already a path
(`ArrayMaker/ArrayList`), mapping straight onto `AdvancedDropdown` nesting.
[PlayMaker's own Action Reference](https://hutonggames.fogbugz.com/default.asp?W2)
confirms the scheme is one level deep; the only nesting in the data is three third-party
packs namespacing themselves.

> **The 15 uncategorised were not 15 mysteries.** Cross-referencing that reference
> accounts for 10 — six `Gamepad*` belong to a `Gamepad` category PlayMaker documents and
> this build ships without, four `FsmArray*` to `Array` — and the remaining five are Blue
> Prince's own. They live in `category-overrides.json`, applied by `derive-catalogue.py`,
> because fifteen hand edits inside 1.3 MB of generated JSON would be unreviewable and the
> next harvest would erase them without a word. The derive reports both ways that file can
> rot: a row naming an action that no longer exists, and a row that replaces a harvested
> category rather than filling a gap.

**Within a category, used-first then alphabetical.** Categories are wildly uneven in how
much of them this game touches — `Rewired` holds 359 and Blue Prince calls 12, `Easy Save
3` holds 50 and it calls 8. Sorting by `uses` floats the real ones to the top of their own
category without hiding anything, and alphabetical breaks the tie so the tail stays
browsable. Obsolete types sort last; the two that are used in-game (`BroadcastEvent`,
`SendEventToFsm`) stay pickable, because a document containing one must not become
uneditable.

> **The shortlist is curated, and that is the point.** Frequency describes the game, not
> the author. `DebugLog` is used 6 times and ranks ~330th; a frequency-ranked shortlist
> would omit precisely what a stuck author needs. The sharpest case is input:
> `GetKeyDown` beats `RewiredPlayerGetButtonDown` 2676 to 876 on raw uses and **loses 64
> to 183 on breadth** — it is concentrated in keyboard-literal screens (`RESOLUTIONS`, the
> password entry) while the Rewired action spans actual gameplay and is the one that
> respects rebinding and gamepads. The shortlist carries the Rewired action and omits
> `GetKeyDown` entirely. `SetProperty` and `CallMethod` are also omitted despite ranking
> 8th and 11th: generic reflection escape hatches, where a beginner gets a silent no-op
> rather than an error.
>
> Verified in-editor by reflecting on `BuildRoot`, since the offline harness cannot see a
> `UnityEditor` type: 76 top-level entries, 26 in the shortlist, 1775 leaves (1749 + the
> shortlist's deliberate duplicates), depth 3 where `ArrayMaker/ArrayList` needs it, and
> zero leaves whose id disagrees with its label. Folders carry `id = -1` on purpose — the
> default is 0, a valid index, so a folder left at the default would silently insert
> whichever action sorted first.

#### Phase 7 — two kinds of dead, marked as two different claims — ✅ BUILT 2026-08-15

Asking which of Blue Prince's own actions are deprecated has a flat answer: **none carry
`[Obsolete]`.** All 23 that do are stock legacy — `Movie*`, `Substance*`, `GUITexture*`,
`GUIElement*`. But 9 of the game's 13 have no call sites, and saying so is useful.

> **A counting bug surfaced on the way and had to be fixed first.** `uses` was harvested
> by walking `PlayMakerFSM` only; `FsmTemplate` was opened for its NAME and never looked
> inside. That hid **1104 action occurrences across 94 types**, and an action used only in
> a reusable template read as 0 — indistinguishable from one nobody ever wrote. Templates
> are call sites. Folding them in changed no membership (still 354 types used, templates
> introduce none of their own) but deepened counts: `SendEvent` 20485 → 20583.
>
> It made no difference to the nine, which is the point of having checked rather than
> assumed.

**`deprecated` is a separate key from `obsolete` on purpose.** One is PlayMaker's
attribute, harvested; the other is our judgement, hand-written in
`catalogue-overrides.json` with its reason. Merging them would let our opinion masquerade
as the vendor's — and since not one Blue Prince action carries `[Obsolete]`, every mark
here would have been falsely attributed. The harness asserts the two sets never overlap.

> **The label says "(unused)", not "(deprecated)".** What was measured is that nothing in
> this game calls them, not that anyone retired them. The helper types they need —
> `AddressableSceneLoader`, `AddressablePrefabLoader`, `PlayerData` — all still exist in
> the build, so none is broken. And `Resources.FindObjectsOfTypeAll` sees loaded content
> while this game streams rooms through Addressables; one of the nine is literally about
> releasing them. The claim is "no call sites in what was resident", and the label should
> not out-run it.
>
> `derive-catalogue.py` reports **CONTRADICTED** when a marked action turns out to have
> uses, because every one of these rests on that single fact. Tested by marking
> `SendEvent`. Deprecated entries sort last within their category, below the used ones.

#### Explicitly not in scope

- **Folding small categories into "Other".** Proposed and dropped. 30 categories hold
  fewer than 10 actions, but with a search box 75 predictable alphabetical entries beat 46
  plus a grab-bag in which `Color` and the `Gamepad` category we just created become
  harder to find, not easier.
- **Adding a key the template omitted, in the tree.** The Raw text box does it. The tree
  cannot add object members and — since `a0074d2`, the Phase 2 fixup — cannot remove them
  either, which is what makes that symmetric rather than a trap.
- **Reordering elements by drag.** Moving a state is expressible with the same gap
  machinery, but the format does not care about order for anything except action sequence,
  and the case for it is unproven. Revisit if authoring a sequenced state proves painful.
- **Refusing structurally invalid documents.** The editor's job is to let an author write
  what they mean; `FsmImport` already reports what the game rejects, against the real build
  rather than a catalogue that can go stale.

### The room component refactor — decided 2026-08-09

`BpRoom` grew field by field and its inspector now reflects that. The changes below are
decided, not proposed; what follows is the ORDER, which is chosen by what each costs
rather than by how visible it is.

**The ordering principle it replaces.** `BpRoom`'s field order was documented as
*"FIELD ORDER MIRRORS RISK, not importance"* — silent-failure fields first. That is
retired. It came from an era before `Create Room`, which now sets rotator and pools
correctly and raises every warning at the point of authoring. The only way to reach a
bad value is to hand-edit the component afterwards, which is an advanced act. Fields are
reordered by **simplicity and frequency of use** instead.

#### Phase 1 — subtractions. No re-authoring, nothing to redeploy. — ✅ BUILT

> **Marked 2026-08-15, on evidence rather than memory: it had been done and never
> ticked.** `DeriveWallsFromDoors` survives only as two comments saying it used to
> exist (`RoomExporter.cs:909`, `BpRoom.cs:249`), and `RoomSize` is now a read-only
> property returning a fixed `GridFootprint` rather than a serialized field. Phases 2-4
> carried BUILT markers while Phase 1 did not, which read as "the cheap phase is still
> outstanding" for some time.

- **Remove `DeriveWallsFromDoors`** and the exporter branch behind it. Unchecking it
  returns `Closed` for all four walls and bypasses the doorless-dead-end net, which is
  unplaceable and silent — broken in every case rather than an alternative. See
  *Wall configuration should be four dropdowns* under Deferred for what replaces it.
- **Stop exposing `RoomSize`.** Fix it at 10 and hide the field until we know what the
  game does with it. See *What `Room.RoomSize` actually controls* under Deferred.

Unity drops removed fields silently, so this phase costs nothing and shrinks the surface
the reorder in Phase 4 has to lay out.

#### Phase 2 — API and schema, for per-direction art. ✅ BUILT

The engine picks art by the room's drafted orientation, so one image shows the same
picture whichever way the room is turned. Schema 2 named a single `Icon` and found the
rest BY FILENAME CONVENTION (`foo-n` -> `foo-e`, `-textless`, ...), which also required
listing them in `ExtraIcons` so the bundle's dependency closure packed them. Two invisible
coupled mechanisms, and a filename typo degraded to a fallback with no error.

**What shipped:**

- `RoomDefinition` gains `CardN/S/E/W`, with the engine-variable mapping in one place
  (`ExplicitTextureFor`). Schema **3**, checked for equality.
- `Icon`, `ExtraIcons` and the filename-convention resolver are **gone**. There is no
  ninth image: `RoomTemplate.Icon` is one of the facings in 172 of 172 stock engines,
  always the north one, so `PrimaryIcon` simply returns `CardNorth`.
- One real bug fixed on the way: the texture block was gated on `Icon != null`, so a room
  naming its facings and no icon got ZERO texture variables and a blank card.
- The absence warning lives on the COMPONENT (`BpRoomEditor`), never in export or import.
  169 of 172 stock rooms fill every facing, so an empty one is worth saying; it is also
  legal and degrades quietly, so nothing refuses over it.

**Deprecated builds were deliberately NOT supported.** Schema 2 manifests are refused with
`SCHEMA_UNSUPPORTED` rather than half-loaded into blank cards. `example_room` and
`zelda_cave` are unloadable until re-exported; their generators are migrated and their art
is untouched, so that is a re-export away.

**Measured first, and it overturned two guesses.** Over all 172 engines with texture
variables, compared by INSTANCE ID rather than by name:

```
169 fill every facing     3 leave some null      0 entirely null
124 use 8 DISTINCT textures    675 of 688 <DIR>/<DIR>_textless pairs DIFFER
cards 512x512     overlay 256x256     Icon is among them in 172/172
```

The titled and `_textless` assets **share a name** — `aquarium-n` is both — so a
name-based comparison calls them identical. That mistake was made and corrected here.

Authoring for the handheld map overlay came out of this phase and is deferred - see
*The handheld map overlay* under Deferred.

#### Phase 3 — component retyping. ✅ BUILT

Two typed strings/ints became closed sets, because both had exactly one correct spelling
and no way to say so.

- **`BaseRarity` → `RoomRarity`**, Commonplace/Standard/Unusual/Rare. **0 is not offered**:
  a room that should not be drafted is one with no pools, and 0 additionally risks a
  directory showing a rarity for a room nothing can draw.
- **`RotatorTarget` → `RoomRotator`**, five entries. The sixth rotator in the game,
  `Dead End Rotator (90 degree cheat)`, is deliberately NOT offered — its direction table
  is identical to the ordinary dead end's and it rotates rooms identically; the only
  difference is that it draws the card from the room's EAST image, a fix for art authored
  a quarter-turn off. That is a problem to fix in the art, and no shipped engine points at
  it. See `games/blue-prince/room-anatomy.md`.
- Both enums live in **Runtime** (`RoomEnums.cs`) because `BpRoom` needs them and a runtime
  assembly cannot reference an editor one.

**The wire format did not change, and that was verified rather than assumed.** The manifest
still carries the game's exact rotator NAME and the 1-4 rarity INT. A re-export produced a
manifest **byte-identical** to the one before the change, so the API needed no edit, no
schema bump, and **no deploy** — the shipped bundle was already correct.

**Serialization behaved exactly as the two choices predicted**, which is the reason the
field name was kept:

```
BaseRarity     kept its NAME and its 1-4 values  ->  survived  (scene line unchanged)
RotatorTarget  string -> enum, not compatible    ->  RESET     (Corner Rotator -> DeadEnd)
```

So the phase cost one field re-set on one room, not a re-author of everything. Had
`BaseRarity` been renamed, every authored room would have silently reverted to Commonplace.

**One check was deleted rather than relaxed.** `ExportValidation`'s "RotatorTarget is empty"
error guarded a typed string, where empty and misspelt were both reachable and both
softlock the game on the next draft. Neither state is authorable now, so the check has no
failing input left. The API's validator still checks the manifest's string, which is where
a hand-written definition could still get it wrong.

The icon work listed here originally landed in Phase 2 instead, and as four fields rather
than eight — see the handheld overlay deferral.

#### Phase 4 — editor presentation. ✅ BUILT

No serialization change and nothing to deploy, and that was verified rather than assumed:
a re-export produced a manifest **byte-identical** to the one before, and the scene did not
even dirty. Reordering fields is safe because Unity serializes by NAME, not position.

- **Pools are a checklist**, twelve places rather than an array of internal strings - the
  eleven assemblers' exclusive feeds plus the outer draft. Each row shows the plain-English
  place with the real pool name as its tooltip, since the array still holds those strings
  and an author hand-editing later has to recognise them. Checked against the generator:
  `RoomPools.For` can emit exactly those twelve, none missing and none unused.
- **Anything unrecognised is shown, not dropped.** A room hand-edited into a pool outside
  the twelve keeps it, with a note saying so. Silently deleting it on first inspector draw
  would be the worst possible way to discover the list exists.
- **"Draft card" is now "Room Directory"** throughout the author-facing text. Players know
  the system by that name and the card/directory distinction is not one an author needs.
  The phrase survives only in `RoomEnums.cs`, describing what a ROTATOR picks, where it is
  the mechanism's name rather than a label.
- **Advanced** folds away Rotator, Pools, Room Count, Is Dead End, Room Type and Fallback
  Material - the six `Create Room` decides. They are CONTIGUOUS in `BpRoom`, so the editor
  groups a range rather than matching six names, and a field added between them joins
  Advanced by default.
- **Field order is simplicity then frequency**: Identity, Room Directory, Drafting,
  Advanced, PlayMaker.

**The risk-ordering principle is formally retired**, and the reason is recorded on the
component. It predates `Create Room`, which now sets rotator and pools together and raises
every warning at the point of authoring - so the only route to a bad value is hand-editing
the component, which is an advanced act, which is where those fields now live.

#### What is NOT changing, and why

**`Id` and `Name` stay two fields.** They are not two spellings of one identity; they are
keys to two different tables, and only one of them is the game's:

| | binds where | evidence |
|---|---|---|
| `Name` → engine object name | **in the game** | `GetRoomByName` resolves by it, case-insensitively. It does NOT match `Headline` — tested against `AQUARIUM`, whose Headline is per-letter rich text. |
| `Id` → prefab/shell name | **in our API only** | registration key, RoomLab's override string, bundle filename. The game holds the prefab as an OBJECT REFERENCE; the string route `RoomPrefabRef` is empty on all 173 rooms. |

The stock convention is therefore **logical, not binding** — 106 of 170 prefab names match
their engine name, and the 64 that differ are the upgrade-disk variants, where several
engines deliberately share one prefab. Nothing resolves a prefab by name, which is what
makes that sharing possible at all. See *Upgrade disk support* under Long term.

Worth auto-filling `Id` from `Name` while untouched, then leaving it alone once edited —
convenience without coupling.

### Previously in this section — all done

Kept as a record of what was resolved and why, because two items were closed by a design
decision rather than by being built:

1. ~~**Registration lifecycle**~~ — **DONE and verified in game.** `Load(activate:)`,
   `Add` / `AddImmediately` / `AddToday` / `Remove` / `RemoveImmediately` /
   `RemoveToday`, plus `RoomOverride`. Confirmed live across three in-game days:
   load-inactive stays out of all pools, `AddToday` applies mid-day and lapses
   overnight, `AddImmediately` applies *and* persists, and the drafting system honours
   pool additions made mid-day.
2. ~~**`RemoveRoom`**~~ — **obsolete, not built.** A loaded-but-inactive room costs one
   inactive GameObject and is invisible to the game: no pool entry, no database record.
   Full teardown buys nothing and the ordered engine/record teardown it needed was the
   riskiest thing on the list. Removal means "stop being a draft candidate", which
   `RemoveImmediately` does.
3. ~~**Manifest and `AddRoom(bundlePath)`**~~ — **DONE.** A room ships as one bundle
   carrying its manifest, meshes, textures, materials and prefab. Multi-room bundles
   work: every TextAsset is scanned, and one declaring `schemaVersion` is taken as a
   room. **Amended 2026-08-04:** the original gate accepted "anything with
   `engineName`/`prefabName`", which admitted every FSM document in the bundle — those
   are derived properties that fall back to the text asset's own name, so they were
   never empty. Documents declaring `schema` (FSM and array-list) are now rejected
   first.
4. ~~**Room geometry beyond doors**~~ — **DONE via prefab shells**, which carry
   arbitrary authored hierarchy with transforms intact.
5. ~~**The special-cased floor**~~ — **removed, not fixed.** It was the last piece of
   geometry the API synthesised, from a mesh name, a toggle and a slab size. It only
   ever helped a room with *no* contents, and fought one that had its own; an author
   whose floor is part of a single room-shell mesh should not have to carve a piece out
   and name it "floor". What actually mattered was never the slab, it was **collision** —
   a room you fall through drops you into the next day, silently. So the exporter
   measures walkability directly: 49 downward raycasts over the footprint against the
   room's own colliders, refusing an export with none and warning below 90% coverage.
   That checks the real property instead of substituting for it.

Two things are worth doing but block nothing:

- **Consumer-facing docs for the lifecycle API.** The exporter's users need it anyway.
- **Suite coverage for the activation methods.** They are currently proven by a
  one-shot lifecycle test and a live bridge session, not by the standing suite — which
  is what would catch a regression later.

One known wart: `activate` is a **per-bundle** flag, not per-room. A mod shipping three
rooms where one is conditional loads all three inactive and calls `Add` on two.

### Schema 2 — five author-facing fields removed

Shipped together, because they are one idea: **a field an author cannot get wrong is
better than a field the validator checks.** Each of these was a value the author typed
that could disagree with another value the author typed, with no runtime complaint.

| was | now | what it removes |
|---|---|---|
| `engineName`, `prefabName`, `roomName` | derived from `name` and `id` | The game keeps the room's name in four places and maintains an `upper(ROOM NAME) == object name` invariant that nothing enforces. Four fields meant four chances to write four different names. |
| `rarity` | derived from `baseRarity` | They are the room's *current* rarity and its *authored tier*. Independent fields allowed a card displaying one tier while the room drew from another's pools. |
| `doorFsm`, `doorModel`, `deadEndFinder` | fixed constants + door **traits** | See below. |
| `poolWeight` | `roomCount` | Same value, honest name: a pool is a list, so this is a count of entries in it. |
| `floor` block | gone | See item 5 above. |

`schemaVersion` is 2 and a version-1 manifest is **refused**, not migrated. Half of the
dropped fields would be silently ignored and the room would ship under default names
colliding with every other v1 room — a loud failure is strictly better.

### Doors are described by BEHAVIOUR, not by template name — ⚠️ INEFFECTIVE IN PLAY

> **CORRECTED 2026-08-02. `DoorTuner` has no effect on any drafted room.** It runs in
> `BuildDoor`, at room-TEMPLATE build time. Drafting clones that prefab, and the clone's
> `Awake` finds no loaded actions, takes the template path, and `Basic Door B`'s values
> overwrite everything the tuner wrote — before the player ever sees the door.
>
> Measured with the comparison anchored to a specific room, which is what earlier passes
> lacked:
>
> ```
> TEMPLATE  scratch_room          W z36    E z90    S z36
> DRAFTED   scratch_room(Clone)002         E z36    S z36
> ```
>
> The E Door is tuned to a 90° handle on the template and comes back at the stock 36°.
> Four of our six template doors already carried exact `Basic Door B` values, which was
> the same result showing and going unread.
>
> **The safety verification below was sound and answered a different question.** Writing a
> sentinel into one door and re-reading two stock doors proved the tuning does not LEAK
> across instances. It never tested whether the tuning SURVIVES, and a templated FSM
> rebuilding on a fresh Init is what makes those two different questions.
>
> This is not fixable by moving when the tuner runs. Per-door values cannot coexist with a
> template link across instantiation, so the replacement is a **split**, both halves of
> which the importer already supports:
>
> - **the game's door** → ship a template STUB. ~220 bytes, always current, and identical
>   in effect to what happens today since the template governs either way.
> - **a custom door** → ship the panel document UNLINKED. ~22.6 KB with the author's values
>   baked in, immune to Init. The only way per-door tuning reaches play.
>
> `DoorTuner` (282 lines), `AttachTemplate` and the four trait fields go with it. See
> [`../../Documents/UnityExplorerClaude/games/blue-prince/doors-system.md`](../../Documents/UnityExplorerClaude/games/blue-prince/doors-system.md).

The original reasoning, kept because the survey behind it is still correct. **Read the
rest of this section in the past tense** — `DoorTuner`, `AttachTemplate` and the four
trait fields no longer exist, so the present-tense claims below describe deleted code:


An author used to pick a door from eight stock template names. Surveying all eight
showed the names promise a choice they do not deliver: **six of the seven hinged
templates are mechanically and audibly identical** — same 88° swing over 2.5s, same 36°
handle turn, same clips, same knock, same cheat-tab fast-open — differing only in volume
floats and 0.3s of handle timing.

So the API always attaches `Basic Door B` and retunes *that door's own copy* of the FSM
from four traits: `handleRotation`, `handleReturnRotation`, `openVolume`, `lockedVolume`.
That is a strictly **larger** space than the eight names covered, since the values are
continuous — a handle that stays turned is `handleReturnRotation == handleRotation`,
which no stock template offers except by deleting a state.

Safe because **FSM instance data is per-instance, not shared with the template** —
verified by writing a sentinel into one door's tween and re-reading two stock doors on
the same template, both unchanged. Without that result this approach would retune every
door in the game.

The two genuinely distinct templates are both excluded, and neither is a loss:
`port-door` is the Pump Room valve, and `Security Door` is not hinged at all — 11 states,
zero tweens, no handle, with `Door SLide` / `Key Reader` / `Keycard Light Controller`
machinery we cannot reach. See *Advanced custom doors* below.

**Targets are found by property, never by index.** The handle tween is the one rotating
about Z (the panel's is about Y); the open sound is the `PlayRandomSound` (the game
alternates two clips) and the locked rattle the single-clip `PlaySound`. An index-based
pick that guessed wrong would rotate the *panel* 36° — a door stuck ajar, with nothing
logged. `DoorTuner` reports every field it writes, before and after, and warns loudly
when it matches nothing.

## Next up — the exporter — ✅ BUILT

> **The exporter exists and is the standard build step.** `Blue Prince ▸ Export Selected
> Room` in the RoomTools package: clone, derive, strip, emit, build. Everything below is
> the original proposal, kept because the reasoning still holds — except point 3's second
> half. Items did **not** become placement markers converted into manifest entries; the
> item work went the other way, to authored objects and generated FSMs, for the reasons
> in *Item authoring* above. Doors did become `doors[]` records read off transforms,
> exactly as proposed.
>
> The "two sources of truth" complaint below is also resolved for door placement, which
> is now derived off the transform rather than retyped.

**A room mod keeps its own DLL.** An earlier draft floated making the API scan a folder
so a mod could be a bundle with no code. That is wrong for this project: almost every
mod wants custom mechanics, and things like "register this room only once the player
has reached day N" cannot live in a manifest. The DLL is the mod; the API's job is to
make writing it standard. The exporter therefore emits a bundle for that DLL to
consume, not a self-installing artifact.

A room author wants to place things *visibly, in context* — a door needs its wall
opening to line up, and a coin or gem needs to be seen where it will actually sit.
But most of those things cannot ship inside the prefab: doors need `PlayMakerFSM`
wiring to live game templates, and item placements are manifest entries, not
geometry. So today the author positions something in Unity, deletes it, and retypes
its coordinates into JSON — **two sources of truth for one fact**, which is the exact
failure mode that produced the stale-bundle deploy (project bundle and build output
disagreed, and the deploy reported success).

The proposal is a custom exporter as the single build step. It would:

1. Take the complete authored room, doors and item placements included.
2. Strip the objects that must not ship as geometry.
3. Convert each into its manifest entry — a door into a `doors[]` record with
   direction, inset and offset read off its transform; an item into a placement
   marker.
4. Emit prefab, manifest and bundle together, already consistent.

**The API never sees the difference.** That is the point: this is an authoring-side
convenience built on the existing manifest, not a new runtime path, so it can be
added whenever without a breaking change.

Generalises beyond doors — anything the author wants to see in place but ship as
data. Items are the next such case.

---

## Known issues

### ~~Asset names are a single global namespace~~ — FIXED

Assets are now filed as **`bundleName:assetName`**, the bundle's own
`AssetBundle.name` being the scope. Two mods can each ship a `DoorPanel` without one
silently rendering the other's geometry.

Resolution order for a bare name in a manifest:

1. **Explicit qualification** (`otherMod:DoorPanel`) — exact, no fallback.
2. **The room's own bundle** — a manifest carries `SourceBundle`, set by the loader
   and never by the author, since it is the room's namespace.
3. **Global** — and this step **REFUSES when more than one bundle offers the name**,
   logging both candidates. Picking arbitrarily is the silent-wrong-asset failure the
   scoping exists to remove, and it would look identical to success at the call site.

Two bundles claiming the same `AssetBundle.name` are rejected at load with both file
paths named — the namespace cannot be ambiguous.

Still scoped globally, and still fine: room `id`, `engineName`, `prefabName`. Those
already fail loudly (`FindById` refuses; the validator catches live-scene collisions).

### Custom rooms never cull, and the mechanism is unidentified — RESEARCH

Stock rooms disable their renderers when the player is elsewhere. **Ours never do** —
measured across every live room: `scratch_room`, `example_room` and `zelda_cave` sit at
zero disabled renderers permanently, while stock clones cull their whole
`Light Layer N` group.

That is a per-room cost that scales with how many custom rooms a player has drafted, and
we cannot fix it because **we do not know what performs the culling**.

Seven candidates have been eliminated — full detail and evidence in
[`room-anatomy.md`](../../Documents/UnityExplorerClaude/games/blue-prince/room-anatomy.md):

| ruled out | how |
|---|---|
| PlayMaker on `_CULLABLE` | 43 of 48 live nodes have no FSM |
| `Room.ClearRoomMeshes` | tested live — nulls meshes, leaves `renderer.enabled` alone |
| `CullableEntity` / `DistanceCullingManager` | 1120 instances, all on `GRASS` |
| `Culler` / `CullingContainer` | none in a room or its ancestors |
| `BPSetChildrenInvisible` | all 206 on objects named `Paths` |
| `LODGroup` | zero in any drafted room |
| any PlayMaker action | 0 across 12157 FSMs |

What is known: something sets `Renderer.enabled` directly, holds renderer references rather
than walking the hierarchy (an object moved between containers keeps toggling), never
touches colliders, and operates on the `Light Layer N` group as a unit.

**Leading hypothesis, untested:** the `_Combined Mesh [Layer 1 - …]` objects are
runtime-merged geometry, and a mesh combiner disables each source renderer once baked.
That predicts TWO mechanisms — sources off permanently at combine time, combined meshes
toggled dynamically — which would explain why room-wide renderer counts never made sense.

**The Bridge is the wrong instrument for the rest.** Every reachable angle has been tried.
The next step is decompiling `Assembly-CSharp` offline and searching for writes to
`Renderer.enabled` — a different tool and a bigger job, which is why this is research
rather than a task.

Worth knowing before it becomes urgent: the cost is invisible until someone drafts a
manor full of custom rooms, at which point it presents as a general performance complaint
with no obvious cause.

## Deferred

### Dead-end AUTOMATION stops at the markers — decided, not pending

Two different things share the name, and only one is automated:

- **Dead-end MARKERS** — the `<DIR> DeadEnd` objects on every side that is not a door,
  carrying the `deadend` tag a neighbour's `FindClosest` searches for.
  ~~**Automated.** They are derivable from the wall configuration…~~
  **NO LONGER AUTOMATED — changed 2026-08-04.** `AddDeadEndMarkers`, `MaybeDeadEnd` and
  `DeadEndTag` were removed with the hierarchy collapse. Markers are now authored under
  `_GAMEPLAY/DeadEnds` and exported like any other object, which is the same move doors
  made. Omitting one still leaves a neighbouring doorway opening into a wall, and the
  failure still shows on the NEIGHBOUR, so this is a candidate for an export
  validation — derivable from the wall configuration is an argument for *checking*, not
  for generating.

  > The tag cannot be reinstated at runtime as a fix, and this is the part worth
  > remembering: a tag serialises as an INDEX into the authoring project's TagManager.
  > It survives only because that table now matches the game's, via
  > **Blue Prince ▸ Sync Tags and Layers from Game**. Before the match, an authored
  > `deadend` arrived in game as `SYSTEM`.
- **Dead-end ROOMS** — one door, no other exits, and `DEADEND LIST` membership.
  **Deliberately NOT automated.** A room's shape and its pool membership are an
  authoring decision, and inferring "you have one door, so you must want DEADEND LIST"
  takes that decision away. Too much automation risks hurting creativity.

`isDeadEnd` likewise stays an explicit field rather than being derived from door count.
The game derives it from pool membership rather than from wall configuration, so a
derived value would disagree with the game's own notion in exactly the cases an author
was being deliberate.

Recorded because both were settled by decision rather than by being built, and an
unrecorded decision gets re-argued.

### Ambiguous asset references are REFUSED, not disambiguated — decided, not pending

`uobj:<Type>:<name>` refuses when two objects share a type and name. The regression
suite reports ten such refusals per run, all card art, so this looks like an open bug
every time someone reads the output. It is not.

**The duplicates are real assets, not redundant copies.** Measured 2026-08-04: `garage-e`
exists as **512x512 and 256x256**, both DXT1, both named the same — a resolution pair,
and the same holds for every affected card. Across all 596 duplicated `Texture2D` names,
**581 genuinely differ; only 15 are content-identical.** So first-wins would be a coin
flip that silently sets a room's draft card to half resolution.

There is no location to fall back on either: `AssetDatabase` is editor-only, so a built
game offers no path for an asset with no transform. Name is the only handle the format
has, and `Texture2D` is the worst type for it — 24 of 415 refs uniquely resolvable.

**A fix exists and is deliberately not taken.** Recording a disambiguator
(`uobj:UnityEngine.Texture2D:garage-e@512x512`) would resolve nearly all of them, since
the pairs differ exactly in dimensions. It is declined because the format's job is to
carry what an author authored, not to become a complete asset-resolution language —
every ambiguity chased through JSON is unbounded work for a case authored rooms do not
hit. Our own card art resolves through `BundleLoader`, which is bundle-scoped and whose
names are unique; `uobj:` global resolution only matters when re-importing a GAME FSM.

**The escape hatch is the FSM tools**, which already exist for exactly this: a consumer
that genuinely needs one of these selects the object itself and writes it onto the FSM
after construction. That is a better boundary than growing the format.

### The exporter does not check authored door-part PLACEMENT — ✅ DISSOLVED

This described a marker-era hazard: the exporter harvested mesh and material off a
`BpDoor`'s `Panel` / `Frame` / `Handle` children but not their POSITIONS, because the
runtime rebuilt the stock skeleton and those objects only supplied art for it. Dragging
the panel moved it in the scene and changed nothing in the bundle.

**The whole failure mode is gone with the marker.** Doors are ordinary authored objects
under `_GAMEPLAY/_DOORS` and ship inside the prefab, transforms and all, so what the
author positions IS what ships. Nothing is rebuilt, so there is nothing for a placement
check to disagree with. The proposed check — duplicate the `Door Code` → `Door Quads`
chain in the authoring package and warn on divergence — is not deferred, it is
meaningless now.

### Utility and mechanic pools are not validated

`CheckPoolShape` and `CheckPoolCategory` cover the two families whose membership rules
were actually established:

- **Positional** (`CORNER*`, `*PIERCE*`, `EDGECREEP*`, `EDGE ADVANCE/RETREAT*`,
  `FRONT*`, `CENTER*`) — validated on door topology.
- **Category** (`HALLWAYS LIST`, `BEDROOMS LIST`, `RED/GREEN ROOMS LIST`, `SHOPS LIST`,
  `OUTER ROOMS`, `TIME ROOMS`, `BLUEPRINTS`, `BLACKPRINTS`, `DEADEND LIST`) —
  validated on the room's `typeText`.

The remaining ~30 pools are **deliberately unchecked**: `SILVER KEY LIST 2/3/4`,
`MirrorRooms`, the `LIBRARY` family, `Berry Pick`, `DOWSING NOMBOS`,
`DROPTARGET 1 ROOMS`, `DUCT ROOMS`, `DEADEND PRIORITY REMOVAL`, `NO DOUBLE DOWNS`,
`NO SPECIAL ROOMS`, `STANDALONE ARRAY`, `PATIO MORNING`, `RARITY BUMP MAJOR/MINOR`,
`Rooms in House`, `Drafting Studio UI`, `4WAY LIST`, `AQ LIST`, `Demo Drafts`,
`CLASSROOMS`, `GEAR ROOMS`.

These gate game MECHANICS rather than map geometry, and what a wrong membership would
*do* is unknown — so there is no defensible warning text yet. Two patterns were
measured and are worth starting from:

- **`SILVER KEY` pools exclude dead ends** — 3 of 97 memberships, against ~29 expected
  at the population rate.
- **The `LIBRARY` family excludes `BaseRarity 1` outright** — 0 of 112.
- `CLASSROOMS` and `GEAR ROOMS` map to no observed category name at all.

Adding a rule here needs the mechanic understood first, not just the composition
counted. A warning that names a constraint without knowing its consequence is worse
than none.

### What `Room.RoomSize` actually controls — RESEARCH, and not editable until it is known

`BpRoom.RoomSize` is currently an editable float defaulting to 10, described as the grid
footprint. We do not know what the game does with it, so it should NOT be author-facing
until we do — an author who raises it has no way to predict the result.

Measured across all 117 live `Room` components (2026-08-09):

```
RoomSize    116 x 10.0        1 x 15.0   (Conservatory, and it is RoomType Generic)
```

**It is not what makes a room break through the mansion wall.** That was the natural
guess and it is wrong: the wall-breakers are a ROOM TYPE — `Border_buster`, carried by
`Morning Room`, `Tunnel`, `Greenhouse` and `Antechamber` — and all four sit at RoomSize
**10.0**. Conservatory is the only size outlier and is not a border-buster.

It also cannot be tile occupancy, or a 15-wide room would not fit the grid the other 116
share. So the honest position is that one room disagrees and we do not know why.

The research: read `Room.RoomSize` at every consumer — placement, culling bounds, camera,
the `_COLLIDERS` fit — and compare Conservatory against a Generic 10 room in the same
slot. Until then, ship it fixed at 10 and hide the field.

### What `RoomType` selects — RESEARCH, and not editable until it is known

`BpRoom.RoomType` was an editable string defaulting to `Generic`. It is now a **const**,
the same treatment `RoomSize` got and for the same reason: a value an author cannot
predict the consequence of should not be a control, and a const cannot leave a stale
value behind in a scene saved while it *was* one.

Nothing about behaviour changed. The exporter still writes `"roomType": "Generic"`, and a
re-export of `my_room` after the change produced a **byte-identical manifest**.

What we know:

```
Generic          147 of the game's 158 rooms
Border_buster    Morning Room, Tunnel, Greenhouse, Antechamber
Entrance / Garage / ... the remaining special cases
```

`Border_buster` is the only one whose effect is even guessed at — and that guess is a
*by-product* of disproving a different theory (it is what actually makes a room break
through the mansion wall, which `RoomSize` was wrongly assumed to do). We have never
ablated any of them.

The research: enumerate `RoomType` across all live `Room` components, then for each
non-`Generic` value find its readers — placement, the exterior flags
(`AlwaysOffExterior` / `IndirectOffExterior` sit right beside it in the component), map
drawing, and the draft. A dropdown is only worth offering once each option can be
described in a sentence an author can act on.

Until then: `Generic` for every custom room, and no UI.

### Gem support for outer rooms — BLOCKED on draft slot 1

Outer rooms are gated to `gemCost == 0` by `RoomPools.CanBeOuter`. **The cost mechanism
itself works** — a priced custom outer room was drafted and charged correctly in slots 2
and 3. What does not work is **slot 1**, and a pool member can land in any slot.

Slot 1 is under-implemented in three independent places, all measured:

```
DRAFT PLAN 1 :: FSM     7 states, no gem handling anywhere
DRAFT PLAN 2 :: FSM    42 states, including a '2 Gem Pay' state
Gem Dare Check         reads 'Plan 2 Gems Total' and 'Plan 3 Gems Total'
                       — there is no 'Plan 1 Gems Total'
MASTER PICKER          has GEM ODDS - 2ND SLOT and GEM ODDS - 3RD SLOT,
                       no first-slot equivalent
```

A priced room offered in slot 1 **crashes the game**. Reproduced in play.

**The game never trips this**, which is why it ships this way: its own route for putting a
non-stock room into the outer draft is the Monk blessing, and that is gated on `$SLOT > 2`
in `MASTER PICKER`'s `SLOT 2` state — reachable only at slot 3. `Outerroom Slot 1` and
`Outerroom Slot 3` likewise hardcode `ROOT CELLAR` and `HOVEL`, both stock and both free.

Three routes out, none investigated:

1. **Pin the room away from slot 1.** `OuterDraftManager` exposes `MoveRoomTop`,
   `MoveRoomsTop`, `SetFirstDraft`, `IgnoreFirstDraft` — ordering knobs. If ordering maps
   onto slot assignment, this needs no FSM surgery at all and is by far the cheapest fix.
   Worth checking first.
2. **Give slot 1 a payment path**, by adding to `DRAFT PLAN 1`'s FSM what plan 2 has. The
   largest option, and it means owning a chunk of the game's UI behaviour.
3. **Refuse at draft time rather than author time** — let a priced outer room exist but
   suppress it when it would land in slot 1. Needs a hook we do not have.

Related and separate: **`Standalone 1` never sends `Open Sesame`**, so picking the first
card never enters the door's dispatch chain at all. That is a second slot-1 gap, unrelated
to cost, and it would also need addressing before slot 1 is usable for custom rooms.

Until one of these lands, the gate stays and the tooltip says plainly that it is a crash
rather than a missing feature.

### Wall configuration should be four dropdowns — DEFERRED, replaces a removed toggle

`BpRoom.DeriveWallsFromDoors` is being REMOVED rather than kept, because unchecking it is
broken in every case rather than an alternative. The exporter's whole false branch is:

```csharp
if (!room.DeriveWallsFromDoors) return "Closed";
```

All four walls Closed — and it bypasses the doorless-dead-end net that otherwise forces
`WallSouth = Door`. The result is exactly what the neighbouring comment warns about: no
entrance, unplaceable, silent. There is no configuration in which `false` is the answer,
so it is a footgun with no upside. Deriving from door markers stays, unconditionally.

What should eventually replace it is **four per-wall dropdowns — Door / Window / Wall** —
one per side, defaulting to the derived value and overridable. That is a real feature
rather than a boolean, and it needs two things first:

1. **Window support** — see *Window support — research first* below. `WallType.Window`
   is accepted by the validator today, but nothing about the window itself is
   established, so offering `Window` in a dropdown would let an author pick a value whose
   in-game consequence we cannot describe.
2. A decision on whether an override that DISAGREES with the door markers is an error or
   a warning. The game's own rooms disagree with themselves in 9 cases, which is the
   reason deriving was chosen in the first place.

Until both land, walls are derived and there is no wall UI.

### The handheld map overlay — DEFERRED, research first

The eight engine texture slots are **four facings x two layers**, not eight images. Both
layers are applied to every map tile: the 512 goes on the tile, the 256 on a
`Textless overlay` child, and `ActivateGameObject` shows the overlay only when an
`isHandheld` bool - set from `FurySdkCheckPlatformId` - is true. On desktop it is off,
which is why a custom room's map tile shows its card art.

Full trace in `games/blue-prince/card-art.md`.

**No authoring field for it, on purpose.** A `SeparateHandheldArt` checkbox plus four
slots was built and then removed: the feature is unverified from a desktop build, and a
setting whose effect nobody can observe is how dead options accumulate - the same shape as
`RARITY OVERRIDE`, `GetDraftList` and the other residue this project keeps finding. A
room's four images serve both slots, which on desktop is indistinguishable from stock.

**Before it becomes a feature, establish:** whether the overlay is reachable outside a
handheld build at all; whether `FurySdkCheckPlatformId` can be satisfied on desktop (or
the overlay object forced active) well enough to verify art end to end; and whether any
stock room's overlay differs from its card by more than the text, which decides whether
authors need separate art or just a smaller export.

`RoomDefinition` still carries `MapN/S/E/W` and resolves an unnamed overlay slot to the
matching facing's card. The exporter never emits them, so they are inert - and they are
where this lands if it is picked up.

## Editor UI refinement

Authoring quality, as distinct from capability. Everything here is something the API can
already express and the editor cannot yet ask for.

### Door ROTATION must be validated at export — ✅ BUILT

The game decides which side a door leads to from its **world Y rotation**, nothing else:
`GetRotation(space: World).yAngle` into an FsmFloat, then `FloatCompare` against 180 / 270
/ 0 / 90 at **tolerance 30** for North / East / South / West. See
[`doors-system.md`](../../Documents/UnityExplorerClaude/games/blue-prince/doors-system.md).

While the API generated doors this could not go wrong — `TryDoorPlacement` set the yaw from
the declared side (N=180, S=0, E=270, W=90, which matches the game exactly). **An AUTHORED
door can get it wrong, and the failure is silent.**

The accepted bands are 330–30, 60–120, 150–210 and 240–300. The gaps between them —
30–60, 120–150, 210–240, 300–330 — match *none* of the four compares, so the FSM falls
through to `CHECK DOORS` or `Outerdraft`. No exception, no log, no visual difference at
authoring time: just a door that is not a door on any side. **45° is squarely in a gap**,
and 45° is what someone reaches for placing a door in a corner.

Done, and the second bullet was resolved by **taking the alternative**. `ExportValidation.DirectionOf`
reads world yaw, snaps it with the game's own ±30 bands, and the export REFUSES a door in
a gap, naming the measured angle and the nearest valid one. Two doors resolving to the
same side is an error too — the manifest would otherwise describe one wall twice.

The declared `Wall` field is gone rather than cross-checked: rotation bands are 90° apart
and cannot overlap, so the ambiguity that justified declaring the side separately does not
exist, and one source of truth beats two that can disagree. `BpDoor` carried that field and
has been deleted outright.

The ±30 tolerance is the game's, not a stricter one — an author eyeballing a rotation lands
inside it easily, and rejecting 89.4° would invent a contract the game does not have.

### Door UI should allow custom tuning, and generate the FSM

The four door traits — `handleRotation`, `handleReturnRotation`, `openVolume`,
`lockedVolume` — were removed entirely because they never reached play: a
templated FSM rebuilds from its template when the room is drafted, discarding anything
written to the instance. Removed rather than deprecated — this is pre-release, and a
field that parses, validates and does nothing is worse than one that is absent.

The capability itself is not gone, it moved. An **untemplated** panel FSM survives Init
untouched, so per-door tuning works the moment the door ships its own document instead of
a template stub. That is a thing the importer supports today; what is missing is a way to
author it without hand-editing 22.6 KB of JSON.

So the editor should:

- expose the traits as door properties again — handle rotation, return angle, open and
  locked volumes, and whatever else the panel FSM exposes;
- **generate the panel FSM document** from them: start from `Basic Door B`, apply the
  values, and export it UNLINKED so no template can overwrite it;
- fall back to a **template stub** when every trait is default, since that is smaller,
  always current with the game, and behaviourally identical.

The stub-versus-document choice is then an implementation detail the author never sees:
they set a handle angle, and the exporter decides whether that needs a real document.

Two things to get right, both learned the hard way:

- the generated document must be **untemplated**. A document that names a template hands
  the graph back on the next Init, which is exactly how the old tuner failed.
- **default detection has to be against the template's values**, not against zero. Four of
  six API-built doors already carried exact `Basic Door B` values while appearing tuned,
  which is what let the failure hide for so long.

### Smaller editor items, none urgent

Collected rather than done. Each is a papercut in authoring, not a gap in capability.

- **Game path should live in a committed settings asset, not `EditorPrefs`.**
  `Blue Prince ▸ Sync Tags and Layers from Game` stores the install folder per-machine, so
  a fresh clone prompts for it on first use. Per-machine is arguably right for a path that
  genuinely differs per install; a settings asset with a per-machine override is the
  version worth building if more tools start needing the game folder.
- **The tag sync should run, or at least check, on export.** Nothing currently stops
  someone exporting against a stale tag table after a game update — the drift report only
  appears if they think to run the sync. An export-time check costs one file read and
  turns a silent mis-tag into a refusal. This is the one here with real teeth.
- ~~The "placeholder slab" door warning is stale~~ — ✅ gone with the marker. It fired when
  a `BpDoor` had no child starting with `Panel`, while authored doors keep their art one
  level deeper at `Door Code/Door Quads/Panel Visual`. The marker-era art checks were
  removed wholesale; what replaced them is `CheckMaterials`, which warns per renderer with
  no material — a condition that IS always wrong, rather than one that fired three times
  per export on a correct room.
- ~~`deploy.ps1` never checked the bundle against the EXPORTER~~ — ✅ fixed (guard 4c).
  Guard 4b compares project → build output → deployed and refuses on drift, which is
  what it was added for. But that chain can be perfectly self-consistent while every
  link is stale, because nothing looked at where the content came from. It demonstrated
  itself on 2026-08-06: the script reported `'bundles' content current` over an
  `example_room` **45 minutes and 8 bytes behind Unity's export**, and all three copies
  agreed with each other the whole time.

  Guard 4c hashes the project's bundles against `$BundleSource` — the Unity project's
  output directory, a machine-specific path like `$GameRoot` — and refuses on drift. It
  SKIPS rather than fails when that directory is absent, since it lives outside the repo
  and will not exist on another machine or in CI. Verified both ways: passes in sync,
  refuses when the exporter is deliberately put ahead.
- ~~`DoorDefinition`'s four dead trait fields~~ — ✅ done, and the entry undercounted twice
  over. The four TRAIT fields had already gone on 2026-08-02; what was actually left was
  **eight ART fields** — `panelMesh`, `placeholderPanel`, `panelMaterial`, `frameMesh`,
  `frameMaterial`, `handleMesh`, `handleMaterial`, `handleOffset`.

  They were not merely unread. They were still **validated**, so a room could be warned
  that `panelMesh` did not resolve in any bundle — about a mesh nothing would ever have
  used. A check that can only produce false alarms is worse than no check, and this one
  had a real cost: `RoomLab`'s two `panelMesh` cases were asserting on that behaviour, so
  the suite was defending it.

  Removed with them: `CheckDoorTemplates`/`CheckTemplate`, which asserted three template
  names the API used when it *built* doors. `FsmImport` already resolves the template each
  FSM document actually names and reports one this build lacks — narrower and wider at
  once, since it checks what rooms really use and runs for every FSM, including a dead-end
  room's `deadendfinder`, which the old check never reached (it was gated on doors > 0).
  Also gone: `RoomBuilder.FindMeshFromBundles` (only the dead validator called it) and the
  `DoorInset` constant.

  `DoorDefinition` is now `direction`, `inset`, `offset` — exactly what the exporter emits.
  The eight-stock-template survey that justified fixing the door model moved to
  `games/blue-prince/doors-system.md`.
- **Refuse an export where a `Door Code` has no FSM entry targeting it.** A door with no
  document is inert, and inert looks exactly like working until someone tries the door.

## Long term

### Custom FSM support — ✅ BUILT

> **DONE, all six goals — see [`FSM-SUPPORT.md`](FSM-SUPPORT.md).** Field read/write,
> array element and whole-array operations, FSM create/destroy/clone/copy, and a
> lossless JSON export/import round trip. Verified against real game content: Nook's
> 26-state `Go Items Random` rig round-trips byte-identically, plus a 37-check
> regression suite.
>
> The paragraphs below are the **original framing, kept as written**. They are no
> longer a plan; they record what was unknown before the work, including the
> then-reasonable belief that this was "a much larger job" of uncertain shape.

Today a custom door borrows one of the game's FSM templates and we tune its values
on the instance. That is enough for hinged doors and nothing else, because ALL door
motion lives in that FSM.

An FSM cannot be authored in a bundle: a `PlayMakerFSM` is a MonoBehaviour and would
need a matching script identity the authoring project does not have - the same
constraint that forces authoring markers to be stripped at export.

The viable shape is **synthesis at runtime from a declarative description**, and we
already do a limited version of it: `CreateEngine` builds a `PlayMakerFSM` from
scratch, including an initialised `Fsm`, empty state array and typed variable arrays.
Extending that to states, actions and transitions is a much larger job but not a new
category of problem.

Worth knowing before starting: `SetFsmTemplate` NREs on a fresh `PlayMakerFSM` unless
an initialised empty `Fsm` is assigned first, and empty arrays are required where null
would seem natural.

### Animated materials — nothing today, and the shape is known

There is no animation support of any kind: no `Animator`, no `AnimationClip`, no
material property driven over time. A room's art is whatever its textures are at load.

The obvious first case is a sprite flipbook — the flames in a pixel-art room, a
flickering lamp — and it does NOT need Unity's animation system. The API already runs a
`ScenePump` MonoBehaviour every frame and already synthesises components at runtime, so
this is a small component that swaps `mainTexture` across N frames at a fixed interval,
plus a manifest block naming the frames and the rate.

Note what CANNOT work, so it is not attempted: shipping the animator in the bundle. A
`MonoBehaviour` needs a matching script identity the authoring project does not have —
the same constraint that forces authoring markers to be stripped at export. Whatever
drives the animation has to be synthesised on our side, exactly as `Room` and
`PlayMakerFSM` are.

Unverified and worth checking first: whether a built-in `Animator` plus an
`AnimationClip` asset survives a bundle round-trip. `Animator` is a Unity component
rather than a game type, so it might — and if it does, it is a much larger capability
than a flipbook for no extra work.

### Item authoring — two menu actions, and what each has to generate

> **Supersedes the `BpItem` marker design.** That entry predates the hierarchy collapse
> and assumed items were manifest records the API rebuilt at import — the same model we
> then removed from doors, which now ship as authored content the exporter passes
> through untouched. A marker stripped into a `placements[]` record would walk that back
> for the one system where authored FSM documents already round-trip losslessly. The
> runtime findings from that entry are kept below; the authoring half is replaced.

Items are authored, not declared. Two menu actions, both of which create real objects in
the room and generate the FSM support the first time it is needed:

| action | creates | goes in |
|---|---|---|
| **Add Item** | `UNTYPED (ITEM)` — a guaranteed spawn | an FSM state with one `PmtSpawn` |
| **Add Random Item Spawn** | `UNTYPED SPWN` — a draw candidate | the rig, plus a candidate entry |

Selecting either marker offers an **item type picker**; choosing a type renames the
marker and rewrites its one entry, replacing whatever the previous type contributed.

#### The two paths are different mechanisms, and the picker's list differs between them

Established in
[`item-spawning.md`](../../Documents/UnityExplorerClaude/games/blue-prince/item-spawning.md):

- **Guaranteed** — an unconditional `PmtSpawn` upstream of the luck handshake, holding
  two direct object references (the pooled item, the marker transform). It never reads
  `PreSpawn`, `Room Pickups` or `TempArray`, and **the `<ITEM> SPWN` naming contract does
  not apply** — the marker is found by reference, so its name is ours to choose. Hence
  `(ITEM)` rather than a suffix the game would read.
- **Random** — the marker name **is** the runtime contract, via
  `GetName` → `BuildString(+" SPWN")` → `FindChild(UseOwner)`. Rename it and the spawn
  silently stops working.

The candidate set for the random draw has **two sources**, and this is what the picker
has to model:

```
TempArray = ArrayListIntersect(PreSpawn, 'Room Pickups')      <- unique items, the proxy
          + a chain of ArrayListAdd states                    <- stackables, IN THE FSM
```

So a **unique** item becomes a `Room Pickups` prefill entry, while a **stackable** —
coins, gems, fruit, `KEY A`-`KEY E` — must become an `ArrayListAdd` state appended after
the intersect, because the proxy cannot express it. One menu action, two different
outputs, chosen by which list the item belongs to. A generated rig that emits only the
proxy can never drop a coin no matter what the picker offers.

Both use `pool:Pickup/<NAME>` references, which resolve to the same objects `PreSpawn`
holds — measured over 223 prefill entries in 40 stock proxies, and the reason our own
`example_items_proxy.json` draws correctly.

#### Generation, and the co-location it has to respect

First item in a room creates `_GAMEPLAY/_Pickup Items` carrying `Go Items Random` and the
`Room Pickups` proxy, and points the root relay at it. Three things are then bound
together by `UseOwner` and must stay together — the generator gets this right for free,
which is most of the argument for generating rather than documenting:

| what | bound by |
|---|---|
| `Room Pickups` proxy | `ArrayListIntersect(gameObjectTwo: UseOwner, …)` |
| `<ITEM> SPWN` markers | `FindChild(UseOwner, …)`, direct children only |

Both fail silently when separated: `PmtSpawn.failEvent = FINISHED` routes a failed spawn
to the next drop state, so the rig still reaches `Complete!` with nothing on the floor.

#### Scoping the passive handler

The editor watches for `(ITEM)` and `SPWN` in transform names, but only inside
`_Pickup Items` — `SPWN` is not exclusive to items (`ROOM TROPHY SPWN`, `ANGEL SPWN`),
and trophies in particular must not look editable, since a half-built trophy marker
causes permanent loss. A **valid item directories** setting lets advanced users add
their own: rooms like Great Hall run 16 spawn nodes on subwall drops, and an author
writing a custom rig should not be blocked by a validator built for the standard shape.
Warn there, do not refuse.

#### `UNTYPED` is an export ERROR, not a warning

`UNTYPED SPWN` matches no pooled name, so `FindChild` returns null, `PmtSpawn` gets a
null transform, and `failEvent = FINISHED` makes it look like a success. Same silent
class as the door-rotation gap above.

#### Preview

Draw the item's mesh and material at the marker, always, not only when selected. Invalid
or unknown → draw nothing, no errors. Mesh and material come from the game install
(`sharedassets2.assets`, `resources.assets`) and are never saved into the project, so
"display only" stays structural rather than a promise.

**No fallback renderer.** If the art is unavailable, show nothing — a parallel
placeholder system is worth more effort than it saves. Validation state is separate and
worth keeping regardless: a marker whose prefix matches no pooled item, or that has
drifted out of a rig directory, should say so, because those are the failures that
actually cost drafts.

#### Prerequisites, in order

1. **A SerializedFile reader.** The art is not in an AssetBundle, so
   `AssetBundle.LoadFromFile` cannot reach it — see
   [`reading-game-bundles-in-unity-editor.md`](../../Documents/UnityExplorerClaude/research/reading-game-bundles-in-unity-editor.md),
   *Not everything is in a bundle*. This gates the preview only, not the generation.
2. **Marker-vs-mesh offset.** The marker's transform is the placement, but an item
   prefab's mesh may sit at a non-identity local offset from its root, which would draw
   the preview visibly off. Measurable from the live pool; belongs in the item catalogue
   beside the mesh name. Research before the UI, not during.
3. **A `rel:` reference scheme.** `FsmImport.TryWalkRelative` already walks owner-relative
   paths with `..` support but is wired only to `copyTo`; `FsmRef` has no relative scheme.
   Generated documents currently need `abs:` paths carrying the room id and the template
   holder name, so renaming a room silently breaks them. Small addition, existing walker.
4. **An item catalogue sync**, same shape as `Blue Prince ▸ Sync Tags and Layers from
   Game`: names, which items are `PreSpawn`-eligible versus stackable, mesh and material
   ids, and the offset above. Hardcoding any of it re-creates the version-coupling
   problem the tag sync exists to solve.

#### Do not assume the rig implies the pipeline

`Go Items Random` is a name, not a contract. `Treasure Trove` carries one with 5 states,
no arrays and no spawn contract, looping coins into numerically-named children off a
visit counter — and nothing reads its 20-entry proxy. Anything that inspects or migrates
an existing rig has to read its states rather than trust its name.

**The runtime half is now established.** Items are **pooled prefabs**, spawned by an
FSM that lives on the room itself, and the pipeline is fully mapped — see
[`item-spawning.md`](../../Documents/UnityExplorerClaude/games/blue-prince/item-spawning.md)
and the measurement summary in [`FSM-SUPPORT.md`](FSM-SUPPORT.md). In short:

- A room's items come from a `Go Items Random` FSM on a `_GAMEPLAY/_Pickup Items` node,
  alongside a `PlayMakerArrayListProxy` named `Room Pickups`.
- Every reference that FSM holds is one of exactly two kinds: the **item**, a pooled
  prefab (`pool:Pickup/KEY A`), and the **placement**, a marker transform inside the
  room's own hierarchy (`KEY A SPWN`). They pair one-to-one on each `PmtSpawn`.
- Everything else — inventories, the Luck Calculator, Metal Detection, Room Text — is
  reached at runtime through two PlayMaker **globals**, so a room prefab needs no
  wiring to the item system at all.
- Guaranteed spawns (Nook's key) are an unconditional `PmtSpawn` upstream of the
  luck-driven draw, which is why luck cannot suppress them.

The item is bound to the pool and never copied, so no `copyTo` is needed, and the
marker is the author's own object. (This paragraph previously concluded that a `BpItem`
marker was the answer; see the superseding entry above for why the authoring half went
a different way.)

> **ITEM SPAWNING WORKS FROM A CUSTOM ROOM — verified in game 2026-08-02.** One FSM
> on `example_room`'s root, three states, one `PmtSpawn`. Drafted twice: the FSM
> reached its terminal state both times, a `KEY A(Clone)` appeared at the room's exact
> world position, and the second one ended up parented under
> `FPSController - Prince/FirstPersonCharacter` after pickup — the player's own carry
> hierarchy confirming a real item, independently of anything the FSM reports.
>
> No C#, no root-FSM copy, no `Room Pickups` proxy. The recipe and the measurements are
> in [`item-spawning.md`](../../Documents/UnityExplorerClaude/games/blue-prince/item-spawning.md).
>
> **The RANDOM draw works too** — verified 2026-08-02 with an authored 11-state FSM:
> three items placed on the floor, `PreSpawn 52 -> 49`, `EstateItems 0 -> 3`. The ledger
> movement is the proof, since only the real mechanism takes items out of circulation
> estate-wide. A room needs a `Room Pickups` proxy and `<ITEM> SPWN` markers on the
> rig's own object, with candidates drawn from `PreSpawn` **by reference**.
>
> Do not depend on luck for a deterministic result: clamp `DropTarget` to `ArrayCount`
> after the handshake, which is what Nook's `State 3` already does. It survives day
> transitions with no re-arming.
>
> What remains is authoring ergonomics, not capability — see the two menu actions above.

**`Begin` delivery is settled and is not a blocker.**
`__SYSTEM/THE DRAFT/PLAN MANAGEMENT`, state `Map Update Code`, sends `Begin` to the
GameObject in its `CurrentRoomPrefab` variable - *the room it just placed*. Not a
registry, not a name match. So a custom room receives `Begin` automatically; it simply
needs an FSM to catch it.

**The root relay is built and verified** (2026-08-03). `example_room` carries one that
forwards `Begin` to `_GAMEPLAY/_Pickup Items` by direct reference — the form all eleven
surveyed stock room roots use, a single `SendEvent` with `sendToChildren: false` and no
name lookup. On the drafted clone the relay reached `Done`, the rig reached `Complete!`,
and three items instantiated at their markers.

### Collapse the room hierarchy - stop wrapping, stop assembling — ✅ DONE 2026-08-03

> **BUILT.** `CreatePrefab` now instantiates the authored prefab AS the room root
> (`db1bc0e`), and `RoomBuilder` went 993 → 585 lines: `AddShell`, `AddDoors`,
> `TryDoorPlacement`, `AddDeadEndMarkers`, `MaybeDeadEnd`, `BuildDoor`, `AttachFsmStub`,
> `ApplyMaterial`, `PrimitiveCube` and `DeadEndTag` are all gone. Doors and dead ends are
> authored content the exporter passes through. Verified live: 11 FSM entries installed
> on the authored hierarchy, all door template stubs rebuilding to full graphs, and the
> game's own shared-door logic pruning a redundant door from the drafted clone.
>
> **One prediction below was wrong, and it is the interesting part.** The plan said
> `Begin` would land on the author's own FSM so "no relay is needed and `example_room`'s
> hand-authored one can go". The relay stayed — because `Go Items Random` moved to
> `_GAMEPLAY/_Pickup Items` to match stock layout, so `Begin` on the root still has to be
> forwarded one level down. Collapsing the wrapper removed the need for a relay to reach
> the *room*; it did not remove the need to reach the *rig*. The relay was rewritten to
> the stock form — one `SendEvent` by direct reference — rather than deleted.
>
> One regression caught during the change, worth keeping: `Instantiate` copies
> `activeSelf`, which the deleted code used to force. It failed only on the SECOND draft
> and was found because the change was reviewed for what it removed, not just tested for
> what it added (`6bbac17`).

`CreatePrefab` builds an empty root and instantiates the authored prefab INTO it as a
child, renamed "Shell". Everything about that is vestigial.

**Measured 2026-08-02: nothing in the game reads `_GAMEPLAY` or `_DOORS` as a path.**
Scanned 254085 actions and 146064 non-empty string parameters; all 191 hits are the
same thing - a `Door Code` FSM calling `GetChild("DeadEndFinder")` on ITS OWN object, a
local relative lookup. The rest are tags and variable names. `CreatePrefab`'s comment
claiming the level is load-bearing was reasoning from resemblance to stock rooms, not
from a measurement.

> Caveat: PlayMaker data only. Compiled C# could still do a `transform.Find` and that is
> unverified. Every door lookup measured is relative and local, so the risk reads low,
> but this is an absence-of-evidence result on that half.
>
> **Update 2026-08-03:** the collapse shipped and rooms draft, place, walk and spawn
> correctly, so the wrapper-removal half of this risk did not materialise. `_GAMEPLAY`
> and `_DOORS` still exist as authored content, so the "does C# read those paths"
> question is untouched — it was simply never the level we removed.

Only two things genuinely cannot ship in a bundle:

- the **`Room`** component, a game type absent from an authoring project
- **doors**, built from the game's own `FsmTemplate` assets, plus their
  `DeadEndFinder` children

The wrapper root, `_GAMEPLAY`, and the dead-end markers are ordinary GameObjects an
author could make in Unity. They exist because the API predates prefab shells: it used
to synthesise rooms entirely from JSON - the floor was removed only recently as "the
last piece of geometry the API synthesised". The assembly is scaffolding for a room
that no longer arrives empty.

**The shape to move to:** instantiate the authored prefab AS the room root, then add
only what cannot ship. That gives the stock shape - one root carrying `Room` and the
room's own FSM, content in named children - and dissolves several problems rather than
working around them:

- `Begin` lands on the same object the author's FSM is on, so no relay is needed and
  `example_room`'s hand-authored one can go
- one root, one coordinate system: the `""` / `"."` target split collapses to a single
  meaning, and no manifest an author already wrote has to change
- components on the authored root survive, because that object BECOMES the room root
  rather than being wrapped or unpacked

Not urgent, and deliberately not bundled with the item work: it changes `CreatePrefab`
for every room, so it needs the full regression re-run - `example_room`, `zelda_cave`
and `scratch_room` all end up one level shallower.

### STRETCH: show real items at their markers, in the Editor

An item marker is an empty transform named `<ITEM NAME> SPWN`. Get the name wrong and
nothing spawns, silently — the exact failure that cost several drafts while proving the
pipeline. Two ways to catch it:

- a validation rule, which needs the game's pool contents and so cannot run in the
  Editor at all; or
- **draw the actual item at the marker**, so a correct name is visible and a wrong one
  is visibly empty.

The second is strictly better. It is self-explaining, needs no error text, and gives an
author the thing they actually want — seeing their room furnished while they build it.
It also makes placement judgeable: an item's real size tells you whether it is inside a
bench.

The groundwork partly exists. [`reading-game-bundles-in-unity-editor.md`](../../Documents/UnityExplorerClaude/research/reading-game-bundles-in-unity-editor.md)
establishes how to keep **display only** a structural property rather than a promise:
reference game assets by string, resolve at Editor load, never `CreateAsset` them into
the project, and strip the reference at export with the same pass that strips authoring
markers.

> **The loading half does NOT work as that document describes it — corrected
> 2026-08-04.** It reads AssetBundles, and item art is not in one. The 61 pickup
> prefabs' 117 meshes are in `sharedassets2.assets` with their vertex data in
> `sharedassets2.resource`, and their materials there and in `resources.assets` — all
> plain SerializedFiles (format 22, `6000.0.58f2`), which `AssetBundle.LoadFromFile`
> rejects outright. A third-party reader is required. See that document's *Not
> everything is in a bundle*.
>
> Also note the two `Bequest_v20` shaders will not resolve outside the game, so previews
> render magenta unless substituted, and meshes ship in base/`OUT_` outline pairs — a
> preview needs only the base half.

This is now folded into *Item authoring* above, where it is prerequisite 1 and gates the
preview only, not the generation. Kept here because the argument for drawing the item
rather than writing a validation rule is the reason the preview is worth building at
all: it is self-explaining, and it makes placement judgeable — an item's real size tells
you whether it is inside a bench.

### Window support — research first

`WallType.Window` already exists and is already handled at the edges: the validator
accepts it, and dead-end markers are created for Window sides as well as Closed ones
(measured on `Parlor`, which declares `NWindow`/`EWindow` and carries `N DeadEnd` and
`E DeadEnd` — the rule is "every side that is not a Door").

What is NOT established is anything about the window itself: whether the game builds
geometry for one, whether an FSM is involved, whether a window affects placement
legality or line-of-sight, and whether the positional pools treat a Window side as open
or closed. None of that is guessable from the wall enum.

So this is a research task before it is a feature, and it should follow the same shape
that worked for doors: survey every stock room declaring a Window, dump the object
hierarchy on that side, and find what differs from a Closed side. Authoring support
(a `_GAMEPLAY/_WINDOWS` container, or a flag on a door object) is the easy part and comes
last.

### Advanced custom doors

**Depends on custom FSM support.** Everything a door does mechanically is in its FSM,
so a door that moves differently needs an FSM we wrote.

What the current design covers, without any of this: hinged doors on the stock
`Basic Door B` template, with no per-door variation at all. The four traits that used to
provide it were removed once measurement showed they never reached play — the survey in
`room-anatomy.md` finding six of the seven hinged templates mechanically identical still
holds, but reproducing that variety now needs an authored UNTEMPLATED panel FSM rather
than trait fields. See *Editor UI refinement*.

What it cannot do, and what this entry is for:

- **Sliding doors** - the stock `Security Door` slides, but its geometry
  (`Door SLide`, `Key Reader`, `Keycard Light Controller`) is per-room Addressables
  content we cannot reference, so it is excluded rather than offered.
- **Blast doors** - two panels parting, which needs two animated children rather than
  one panel plus a handle.
- **Doors that rotate out of the way** - lifting, pivoting overhead, retracting.
- **Panel swing tuning** - angle and duration are `y 88` over `2.5s` on every stock
  model. Deliberately NOT exposed for now: it is the same mechanism as the handle
  values and carries no extra risk, but every stock door agrees on it, and it belongs
  with the wider door work rather than as a lone extra field.
- **Custom interaction** - anything beyond open/locked/knock.

Note the FSM instance data is **per-instance, not shared with the template** - verified
by writing a sentinel into one door's tween and confirming two stock doors on the same
template were unaffected, then restoring. So per-door tuning is safe and does not
retune the game's own doors.

### Additional Room Directory pages for custom rooms — NOT RESEARCHED

Custom rooms currently appear in the Room Directory through the fields already wired up —
`Headline`, `Description` and the type line — which is enough for an entry but says
nothing about where that entry goes. The directory is a paged book, and a mod that adds
more rooms than the shipped layout expects has nowhere to put them.

**Nothing here has been investigated.** What follows is only where a first look would
start, not a plan:

- **The pages themselves.** Whether they are authored objects, generated at runtime from
  the database, or a fixed set with fixed slots. That single answer decides whether this
  is "add a page" or "the layout cannot grow".
- **How an entry is bound to a slot.** `RoomTemplate` carries `Headline`, `Description`
  and the type string, and `__SYSTEM/The Room Engines`' `Directory` proxy holds the
  engines in index order. That index is already load-bearing in one measured place: the
  rarity-shift path derives a `ROOM ID` from it via `ArrayListContains` and hands it to
  the stats logger (see `drafting-pipeline.md`, "Rarity shifts"). Whether the directory
  paginates off that same ordering is unknown, and worth checking early - if it does,
  inserting rooms shifts indices that something else reads.
- **What happens today when the rooms outrun the pages.** Silent truncation, an overflowing
  page, or a wrapped entry - all three look different in game and none has been observed.
  Worth reproducing before designing anything, since it sets the bar.

Related work already done, for orientation: headline colouring is surveyed and automated
(see `RoomTypeLine.AutoHeadline`), and the type line's directory-width limit is measured -
at 41 visible characters the directory wraps and overlaps the cost and rarity fields, which
is the one directory-layout failure we have actually seen.

### Upgrade disk support — several engines, one prefab

The game's mechanism for room variants. An upgrade disk changes what a room DOES without
changing what it looks like, and the way it does that is a shape our model cannot express.

**What is already established**, from two independent directions:

*From the item side* (`games/blue-prince/item-spawning.md`) — a family of **16
`Upgrade <room>` ints** lives on `Global Persitent Manager`, on `PLAN PICKER`, and on the
computer's `UPGRADE - SELECTION` screen. Fifteen name rooms; `Upgrade Tally` is a counter:

```
Aquarium  Billiard  Boudoir  Bunk Room  Cloister  Closet  Courtyard  Guest Bedroom
Hallway  Mail Room  Nook  Nursery  Parlor  Spare Room  Storeroom
```

`UPGRADE DISK` is pooled at **x16**, matching that family exactly. It is save-system
state, not anything a room prefab carries.

*From the room side* (measured 2026-08-09) — 64 of 170 engines have a prefab whose name
differs from their own, and the pattern is that **several ENGINES share one PREFAB**:

```
AQUARIUM (golfish) / (starfish) / (electric eel)   ->  Aquarium
BOUDOIR (walk) / (par) / (obs)                     ->  Boudoir
BUNK ROOM keys                                     ->  Bunk Room
COURTYARD (gems) / (digs) / (corriyard)            ->  Courtyard
MAIL ROOM (sameday) / (nocontact) / (freight)      ->  Mail Room
CLOISTER OF RYNNA / JOYA / DAUJA / VEIA / MILA ...  ->  Cloister
```

Every family there is in the upgrade list. That correspondence is the cross-check: the
variant engines ARE the upgrade variants.

**Why our model cannot express it.** `BpRoom.Id` is simultaneously the API registration
key, the bundle filename AND the synthesised prefab's name, so one `Id` means exactly one
prefab. A variant needs N engines pointing at one prefab. Splitting those roles — a
prefab/shell identity distinct from the registration identity — is the prerequisite, and
it is a schema change, not a UI one.

**Unknown and needed before any of it:** how a disk SELECTS between the variant engines at
draft time (a pool swap, a rarity override, or an engine-level gate), whether the
`Upgrade <room>` int is read by the draft or only by the shop screen, and whether a custom
room can register into the upgrade family at all or whether the 16 are fixed. Research
first, in the shape that worked for doors and for drafting: find the readers of one
`Upgrade <room>` int and follow them.

## Room gameplay containers — three systems our rooms currently opt out of

Stock rooms carry three near-universal `_GAMEPLAY` children that are each a room's half of
a game-wide system. Ours carry none, so a custom room silently opts out of all three. Full
detail in
[`room-anatomy.md`](../../Documents/UnityExplorerClaude/games/blue-prince/room-anatomy.md)
§5c.

### Trophies — the one that can actually break a run

**108 of 108 stock rooms.** A trophy spawn point:

```
_GAMEPLAY / Trophies / ROOM TROPHY SPWN  [PlayMakerFSM]
                       └── _CULL          <- the spawn transform
```

Driven by the **same `Begin` event as item spawning**, which we already send. The FSM makes
the whole decision: `RoomsInHouse >= 45` for Full House, `TCount Explorers >= 110` for
Explorers, each gated on a `Complete` flag on `Global Persistent`.

**Omitting it is safe.** The completion flag is set by that FSM, so no marker means nothing
runs, nothing is written, and the next drafted room that has one spawns the trophy instead.
A custom room is simply not a candidate — no permanent loss, no stuck flag.

> **But a HALF-BUILT marker permanently destroys a trophy.** The flags are set several
> states before `PmtSpawn`. A marker without its `_CULL` child still sets
> `Full House Complete = true`, and `PmtSpawn` falls back to `OrSpawnPosition = (0,0,0)` —
> trophy consumed, spawned at the world origin, unreachable. **So this must be shipped
> whole or not at all**, and the exporter should refuse a `Trophies` node whose
> `ROOM TROPHY SPWN` lacks `_CULL` rather than shipping something that eats a trophy.

The work is small — a marker, a child, and the stock FSM as a document — but it needs a
live test that actually earns a trophy, which is a long-running playthrough rather than a
probe.

### A&A Culling — the ElectroMagnet and Metal Detector trigger — STRETCH

**Every stock room, and the name is a lie.** Despite it, `A&A Culling` has nothing to do
with culling: it is a single `BoxCollider` trigger volume carrying an FSM that runs the
two proximity items.

```
TriggerEvent(collideTag='Player Core')
  -> GetFsmGameObject  Global Manager / 'Inv PickedUp'
  -> ArrayListContains  do you hold the ElectroMagnet? the Metal Detector?
  -> ArrayListFindGameObjectsByTag(tag='metal'), sort by distance
  -> either 'magnet fly' (pull metal toward the player) or light the detector panel
```

So a custom room **silently disables both items inside it**. Walk in holding the
ElectroMagnet and nothing is pulled; the Metal Detector never registers. Nothing errors —
the items simply stop working in that room, which is the kind of bug a player reports as
"the detector is broken" rather than "your room is missing a trigger".

Cheap to add compared with the others: one `BoxCollider` sized to the room and one FSM
document. No markers, no per-room content. Worth doing before X Marks the Spot or ART, and
arguably before Trophies given the cost/benefit — a player carrying a metal detector will
notice immediately, where a trophy spawn simply defers to the next room.

Note the objects it hunts are found **by the `metal` tag**, so any custom room shipping
metal-detectable content has a second dependency on tags surviving the bundle.

### X Marks the Spot — STRETCH

**99 of 108.** The dig site for the treasure-map coffers: `Hole Trigger`, `Dig Trigger`,
`Colliders`, `Hole`, `Floor`, plus a 2-state FSM. Both geometry states are authored and
present, so the FSM is near-certainly swapping `Floor` for `Hole` when the room's drafted
grid position matches the map. Mechanism not traced.

Omitting it means a custom room can never be a dig site — a missing opportunity rather than
a broken system, since the map presumably points elsewhere.

### ART — STRETCH

**52 of 108**, so the most optional of the three. The two-picture word puzzle: a pair of
frames and a 1-state FSM. The puzzle needs each *location in the house* to show specific
images, so the room must load art for **where it was drafted**, not for which room it is.
Mechanism not traced.

Worth noting the dynamic-by-position requirement is unusual and would be the interesting
part to research — most room content is fixed to the room.

## Stretch goals

### Save-aware activation — persist IsActive, per save slot

**The gap.** `RoomHandle.IsActive` lives in a static list in this assembly. It survives
day transitions (same process) but **not quitting the game**. A mod that activates a
room on day 12 loses that the moment the player closes the game.

**And it is worse than "forgets".** The game's own unlocks are **per save slot** — the
flags live in `LOAD 3` / `LOAD 4` FSMs under `UI OVERLAY CAM`, 224 bools each, one
store per slot. A process-global `IsActive` is therefore wrong in a specific, quiet
way: a room unlocked in slot 1 would also be active in slot 2. Silent cross-save
leakage is exactly the failure class this project designs out, so slot-keying is not
optional polish — it is the requirement.

**Do NOT write into the game's store.** It is a fixed, enumerated schema of named
bools that the save serialiser knows about. Adding a 225th variable bets on the save
code round-tripping a name it has never seen. Every way that fails is silent: the flag
is dropped on save, or the save stops loading in vanilla, or a later patch adds a real
flag that collides. We keep our own store; it cannot corrupt anyone's save.

**DO read from it.** Gating a custom room on real player progress —
"activate once `Conservatory Added` is true" — is read-only, needs no schema change,
and is precisely what the deferred/conditional registration API exists for. This is
the half of the game's system worth using.

Rough shape: a JSON sidecar keyed by save slot, written on activation change and read
when a slot is loaded, restoring each handle's `IsActive` and `Override`.

**Unverified, and to check first:** whether the `LOAD n` FSMs are the live run state or
the load menu's copy of it, and how they reach disk. Every flag read `False` while a
permanent-add prompt was on screen, which is consistent with either reading. The test
is cheap — accept a permanent addition, then re-read.

**Rarity shifting belongs here too.** A room's `RARITY` string is not a constant: the
game shifts it at runtime and records each change through `Record_RarityShift` into a
`Rarity Shifts` hashtable that `SAVE SYSTEM` persists. Custom rooms cannot participate
today, and the reason is exactly the gap above — we rebuild the engine object on every
scene load and rewrite `RARITY` from the manifest, so any shift the player earned is
silently reverted the next morning. `RoomDefinition.Rarity` is therefore derived from
`BaseRarity` and not authorable, which makes the broken state unrepresentable rather
than merely undocumented.

Fixing it needs the same machinery as slot-keyed `IsActive`: read the persisted shift
for this room in this slot, and write `RARITY` from that instead of from the manifest —
falling back to `BaseRarity` when no shift is recorded. Do this in the same pass, not
before it; a rarity store that is not slot-keyed leaks across saves the same way.


### Game-asset reference in the editor — VERIFIED, ships with the exporter

**Confirmed working 2026-07-28.** The Unity Editor can read Blue Prince's own
Addressables bundles directly, so an author can align against real geometry instead of
positioning invisible markers. Method and caveats:
[reading-game-bundles-in-unity-editor.md](../../UnityExplorerClaude/research/reading-game-bundles-in-unity-editor.md).

Three things make it work, two of them non-obvious:

- Editor Unity version must equal the game's (`6000.0.58f2`); bundles are plain
  unencrypted `UnityFS`.
- **Load the `*_monoscripts_*.bundle` first.** It reports zero assets and is still
  mandatory — it was the single variable between `null` and a bound container.
- **Stub the container type** (`AddressablesMeshData`) outside any asmdef so it lands
  in `Assembly-CSharp`. Without it every load route returns nothing, silently.

Meshes come back `isReadable=True`, so the GPU-readback path a runtime extractor would
have needed is not required.

**This replaces the runtime mesh-extraction tool** that used to sit here. That plan was
built on premises this disproves: it assumed extraction had to happen live, that
residency limited what was reachable, and that readability would be the hard part.

**Display only, structurally.** Reference assets are held by a component storing
strings, resolved at editor load, never saved into the project, and stripped at export
by the same pass that strips authoring markers — so no game-owned asset can reach a
distributed bundle. The tool ships no game data; it points at the user's own install.

**Known limit:** room meshes are baked per lighting layer, not per prop. Individual
door panels, coins and gems are NOT in the rooms containers.

> ~~Where they live is unverified — the `atelier` / `underground` / `estateterrains`
> bundles and `resources.assets` are the places to look.~~
>
> **ANSWERED 2026-08-04, and it narrows this entry's scope.** They are in **no bundle at
> all**. The 61 pickup prefabs' 117 meshes are in `sharedassets2.assets` (117/117, all
> names checked rather than sampled) with vertex data in `sharedassets2.resource`;
> materials are 17/19 there and 2 in `resources.assets`. Both are plain
> **SerializedFiles** — format 22, `6000.0.58f2`, no `UnityFS` magic — which
> `AssetBundle.LoadFromFile` rejects outright.
>
> So "VERIFIED, ships with the exporter" holds for **Addressables room geometry**, which
> is what was tested, and not for item art. Reaching props needs a third-party
> SerializedFile reader. The guess list above was wrong about the bulk of it because it
> assumed everything ships through Addressables; which container an asset lands in is a
> property of how the game was built, not of what the asset is.

---

## Keeping this file honest

Added 2026-08-04, after a full read turned up nine stale or wrong entries — **five of
them survivors of corrections made elsewhere in the same file.** A correction lands in
one section and the claims that depended on it keep standing: a summary list, a
*Not yet established* bullet, a cross-reference, a conclusion three sections down. The
`BpItem` design outlived its replacement by three sections; `item-spawning.md` still
called `Begin` its largest gap long after the section above it named the sender.

Two practices, and the second matters more than it looks:

- **After writing a correction, grep for the superseded claim's key terms** — in that
  file and its siblings. The wrong copy rarely sits next to the right one, which is
  exactly why reading around the edit does not find it.
- **Fix documentation at the point of use, while the evidence is in hand.** When work
  touches an area, correct what that work disproves, then stop. Do not sweep
  speculatively.

The reason for the second is the failure mode it avoids. A sweep conducted from memory
"corrects" things that were right — and a confidently rewritten wrong claim is worse
than a stale one, because the staleness marker is gone. Every correction in this pass
was anchored to something measured that day; where it was not, the entry was flagged as
scope-limited rather than rewritten. `Doors are described by BEHAVIOUR` was left in
place with a past-tense note for that reason: the survey behind it is still sound, and
rewriting it from recollection would have risked losing a good survey to fix a verb
tense.

## Abandoned

- **Reusing a stock room's Addressables mesh data for a custom room.** Registers fine,
  softlocks on draft. Recorded in `room-loader-design.md` with what was tried.
- **Scene-load hooks and persistent loading inside Bridge.** Out of scope by design —
  Bridge is an investigation tool, and that is what this project is for.
