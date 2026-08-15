# API notes — the evidence behind the surface

## Why the toolkit lives in `BluePrinceAPI.FsmTools`

**Corrected 2026-08-15.** `FsmParam.cs` used to record a namespace split as tried and
rejected, on the argument that a namespace inside one assembly buys no portability, real
separability needs its own project, and so a namespace carries the cost of a split with none
of the benefit.

That reasoning was not wrong — it answered a different question. The split happened anyway
because it is not made for portability but for **discoverability**, and on that question the
old note's load-bearing premise had expired: *"code in one assembly has one reader."*

It has two. `PluginInfo` is public precisely so third-party mods can declare a load-order
dependency, so a room-mod author reads this assembly — and separately, the Bridge console
drives the toolkit through Mono.CSharp, which compiles into a dynamic assembly and therefore
cannot see `internal`. **Every type in `FsmTools` must stay public for the console**, so a
namespace is the only instrument left for keeping 25 toolkit types out of a room author's way.
Before the split, typing `BluePrinceAPI.` offered 43 types to someone who needed 11.

The old note's second objection is void under nesting. It held that the split was "already
violated on arrival, since `FsmCommit` and `FsmGuard` log through `BluePrinceAPI.Plugin`" —
true of a *sibling* namespace, meaningless for a *nested* one, where unqualified `Plugin`
resolves by walking up. Nothing needed qualifying.

**The project split is still not happening.** It keeps its stated trigger — a second PlayMaker
game — and the reasoning for waiting is unchanged: doing it then, with a concrete second
consumer in hand, produces a better boundary than guessing now.

---

Why the API looks the way it does. This is the material that used to live in XML `<summary>`
comments and does not belong there: measured censuses, design reasoning, and the record of
things that were tried and rejected.

**The split.** A `<summary>` answers *what does this do and what do I pass it* — it is what a
consumer reads in IntelliSense, and it should fit on a screen. Everything that answers *why is
it like this* or *how do we know* lives here, keyed by type and member.

Implementation comments (`//`) inside method bodies are **not** covered by this split and stay
where they are. Several exist specifically to stop a future edit — `ScenePump`'s constructor
visibility, `TransformPath.Absolute`'s output format, `RoomBuilder`'s measured constants — and
moving those out of the line of sight is how they stop working.

---

## `FsmImport` — the order is the whole design

The graph is cyclic (transitions name states that may not exist yet) and `Fsm.Init` destroys
hand-installed actions, so the passes are not stylistic:

```
1  create the Fsm and EVERY state by name, so transitions have targets
2  events, then transitions and globalTransitions
3  variables
4  ASSIGN to the component — Fsm.Init runs here and clears actions[]
5  install actions and resolve their parameters      <- must be after 4
6  SaveActions, or the next Init throws step 5 away
7  read back and verify
```

Steps 4–6 are the ordering trap that appeared in every phase of this work. The importer is the
one place it must be impossible to get wrong.

### And one order above that: reserve, then populate

FSMs reference each other. `FsmEventTarget.fsmComponent` is a direct `PlayMakerFSM` reference,
encoded as `<objectRef>#<fsmName>#<ordinal>` and resolved by walking
`GetComponents<PlayMakerFSM>()` on the target. If the FSM it names has not been attached yet,
that lookup does not merely return null — it reports a problem, and a problem tears the import
down. So a set of mutually-referencing FSMs cannot be installed one at a time in **any** order,
and even a one-way dependency would force the caller to topologically sort documents they did
not write.

The batch importer runs two passes across the whole set: **pass 1** attaches a blank,
correctly-named component per document; **pass 2** populates each. After pass 1 every component
is findable by name and ordinal, so pass 2 resolves references in any direction. Populating
replaces the blank `Fsm` on a component that already exists — the *component* identity is what
references point at, and that never changes.

Ordinals are assigned by attach order, which is batch order. Two documents naming the same FSM
on the same host land as `#0` and `#1` in the order given — and a `fsmComponent` ref carries the
ordinal from the **source** game, so it only resolves if the destination arrangement matches.

**Known limit:** `copyTo` creates its objects during pass 2, so one document referencing
another's copyTo-created object is still order-dependent. No measured content does this; it
would need a third pass, which is not built on speculation.

### Partial imports are worse than none

A half-built FSM looks installed and misbehaves. On any failure every component the batch
created is destroyed — the caller gets nothing and a list of reasons, rather than something
that will fail later somewhere else. A single import is a batch of one.

The parser is `System.Text.Json` rather than another hand-rolled thing: the writer was
hand-rolled for output determinism, which is not a concern when reading, and parsers are where
subtle bugs live.

## `FsmReflect` — IL2CPP reflection produces wrong answers that look right

Not a theoretical hazard. Three findings in `bridge/NOTES.md` were caused by it, and in each
case the wrong value was well-formed and confident.

**#94** — `ToString()` on a boxed primitive returned `"True"` for all 16 values tested,
including the six that were genuinely false. `Unbox<T>()` matched ground truth on all 16. This
produced an entirely wrong pre-state snapshot that was briefly acted on, caught only by an
unrelated cross-check. *So there is deliberately no `ReadAsString` here. Ever.*

**#92** — `GetType()` returns the **declared** type, so every action reports `FsmStateAction`
and any type-based scan matches nothing. Two scans shipped a plausible `hits=0` before a
positive control caught it. *So `GetIl2CppType()` everywhere, and classification is by field
type.*

**#95** — a boxed value type is a **detached copy**. Writing through the box succeeds, and
reading back *through the same box* confirms the write, while the real object is unchanged.
Every success signal fired on a write that did nothing. *So raw value writes go through
`SetValue` with a fresh box, and verification re-reads with a fresh `GetValue`.*

### One distinction worth being explicit about

Much of what `NOTES.md` records is about **eval** — Mono.CSharp compiling against il2cpp
metadata at runtime — where whole types fail to bind (`GameObject`'s members, CS0584 on
`Animator`) and Bridge's string-coercion layer cannot express Unity math types. **None of that
applies to compiled plugin code**, which references the interop assemblies directly and has
real types. What does carry over is everything above: boxing semantics, declared-vs-actual
type, and verifying a write through an independent read. Those are properties of IL2CPP, not of
the evaluator.

## `FsmGuard` — why it is a guard and not advice

Editing a running FSM works, and that is the problem: it works well enough to be tempting and
carries hazards the API cannot see. Testing an edit on a live machine means re-entering a state
that is already active, which no game does — actions re-run mid-frame, `OnEnter` fires against
a state that never exited, and any action holding per-entry bookkeeping is now wrong.

The alternative costs nothing. Building on an inactive host produces an identical result:
`Fsm.Init` runs when `PlayMakerFSM.Fsm` is assigned regardless of active state, so the whole
graph initialises normally while `Started` stays false and nothing can execute half-configured.
Authoring on a template is better again, because it is the only route that reaches clones the
game has not created yet.

So the guard is not conservatism about a risky operation — it is a nudge towards the route that
is both safer and more useful.

---

## `BundleLoader` — why it is a state machine rather than a function call

Most of the AssetBundle API is unusable on this stack, in two distinct ways:

| call | result |
|---|---|
| `LoadFromFile` / `LoadAllAssets` / `LoadAsset` | `MissingMethodException` on `ReadOnlySpan.GetPinnableRef` |
| `LoadAllAssetsAsync` | `ExecutionEngineException`, "Invalid call to method" |
| `LoadFromFileAsync` | **works** |
| `LoadAssetAsync(name)` | **works** |
| `GetAllAssetNames` | **works** |

`LoadAllAssetsAsync` fails *differently* from the synchronous calls: the method exists but is
not callable. "It is async so it will work" was assumed once and shipped once; it is not a safe
generalisation. The only viable sequence is:

```
LoadFromFileAsync -> wait -> .assetBundle
    -> GetAllAssetNames
    -> per name: LoadAssetAsync -> wait -> cache by asset.name
```

Requests are held in fields because an unreferenced request is silently abandoned — measured,
not theorised: three load attempts were lost that way before the reference was kept.

Bundle failures are reported in Unity's `Player.log`, **not** the BepInEx log, which is why
this logs its own outcome at every step rather than leaving a silent gap.

## `RoomOverride` — where the line is

Only the layers the API rebuilds on every scene load can be overridden: the engine, the
`RoomDatabase` record and pool membership. Geometry cannot be — the prefab is built **once**
when the room is loaded and then survives every day transition under the inactive holder, so by
the time an override is supplied the doors, floor and shell already exist as objects.

That is the same persistence split the whole design rests on. Anything rebuilt nightly is
overridable; anything built once is not.

## `FsmExport` — three things the format refuses to collapse

Each because collapsing it produces a file that imports cleanly and is quietly wrong.

**Literal vs variable.** A parameter with a non-empty `NamedVariable.Name` is a *reference* to
an FSM variable, not the value it currently holds. Measured: 23,745 of 121,564 single wrappers
are bound — one in five. Writing the current value would freeze a fifth of every FSM's dynamic
behaviour while looking perfectly correct.

**Object identity.** 43% of GameObject references point at prefab **assets** rather than scene
objects, so the scheme prefix is part of the data. See `FsmRef` above.

**Unrecognised fields.** Anything the taxonomy cannot classify is emitted with an explicit
`unsupported` marker rather than skipped. A missing field is indistinguishable from a field
that was never there, which is how an exporter loses behaviour silently.

Nested wrappers are real and are handled: `FsmEventTarget` contains an `FsmOwnerDefault` and a
`PlayMakerFSM`, so parameters are not uniformly flat.

## `FsmArrays`

`Il2CppReferenceArray<T>` has no Insert or Remove because il2cpp arrays are fixed length, so
every structural edit is "build a new array and assign it". That is dull, identical for states,
actions, transitions and events, and easy to get subtly wrong by hand — an off-by-one in the
second copy loop produces an array of the right **length** with one element duplicated and one
lost, which reads as a corrupted FSM rather than as a bad index.

Out-of-range indices are refused rather than clamped, because clamping turns a caller's
arithmetic bug into a silently misplaced action.

---

## `FsmStructure` — each collection has its own rule

The mechanics are uniform (see `FsmArrays`) but what has to happen *after* an edit differs per
collection, and generalising from one to another produces silent breakage. Every method ends
with the right follow-up for its own collection so callers do not have to remember four rules.

| collection | rule |
|---|---|
| `states` | `GetState`/`HasState` read `fsm.states` directly. **No re-init.** Verified: removing a state made `GetState` return null at once; adding one made it resolve at once. |
| `events` | `HasEvent` and `FindEvent` are FSM-local and correct. **`GetEvent` is not** — it consults PlayMaker's global event registry and still returned a removed event, even after `InitEvents()`. |
| `variables` | `FsmVariables` keeps a cached name index that add and remove both leave stale. `Init()` rebuilds it and preserves values. |
| `actions` | Live in `actions[]` **and** in the serialized `actionData` blob. An edit is provisional until `FsmCommit` persists it, or the next `Fsm.Init` throws it away. |

### A transition names its destination twice, and only one is read

`FsmTransition` holds the target twice: `ToState` (+0x18, a name) and `ToFsmState` (+0x28, a
resolved `FsmState`). Read off the decompiled binary, `Fsm.DoTransition` uses **only** the
reference and gives up when it is null:

```
lVar3 = *(transition + 0x28);   // ToFsmState
if (lVar3 == 0) return 0;       // no fallback to the name. It just stops.
```

A freshly constructed `FsmTransition` has that reference null, and `set_ToState` is a plain
field store with no side effect — so setting only the name builds a transition that is visible
everywhere, exports correctly, and **can never fire**. `Fsm.InitData` would fill it in, but
nothing in `FsmStructure` re-inits the FSM.

Both `AddTransition` and `ChangeTransition` shipped exactly that bug. Measured after the fact:

```
ToState    = Cavern Room      <- what we wrote, and what we read back
ToFsmState = FsmState 'Tomb'  <- what the FSM actually used
```

Both halves are now written, and verification reads the **reference** rather than the string.
Re-reading the field you just wrote is not a check.

> An earlier version of this note excused `AddTransition` from the same treatment on the
> grounds that "init fills the reference in". That was invented, not measured, and it was
> wrong.

**No commit is needed, though.** `FsmCommit` persists actions into the serialized `actionData`
blob; transitions have no blob, so once both halves agree there is nothing further to persist.

`ChangeTransition` is deliberately not remove-then-add: two transitions on one event leaves
which wins undefined, and remove/add reorders the array — PlayMaker evaluates transitions in
order, so reordering is a behaviour change even when the set is identical.

## `FsmCommit` — the trap it exists to close

`FsmState` stores actions twice: the live `actions[]` array, and a serialized `actionData`
blob. `Fsm.Init` calls `LoadActions()` **unconditionally** and rebuilds `actions[]` from
`actionData`. So any action installed by hand is provisional — it works until something
re-inits the FSM (a clone's Awake, a scene load, a reassignment of `PlayMakerFSM.Fsm`) and is
then silently replaced by whatever the blob says.

A freshly constructed `FsmState` has a non-null but **empty** `actionData`, so the rebuild
produces a zero-length array. The state still enters, `Active` is still true, and nothing
happens. No exception, no log line.

`FsmState.SaveActions()` is the inverse of `LoadActions` and is public and functional in a
shipped build, so writing `actions[]` back into the blob makes every later `Init` reconstruct
the right thing.

**Why `ActionsLoaded` is not used as a check.** It derives from `actions != null`, and a
zero-length array is non-null, so it reads true both before and after a wipe. It looks exactly
like the guard you want and detects nothing. Verification compares **counts** instead.

## `FsmLifecycle`

**Clone is a built-in.** `new Fsm(source, overrideVariables)` is a genuine deep copy — measured
by pointer identity, not contents: name, StartState, description, states, events and variables
all come across, and the states, actions and variable set are independent objects. One thing is
left wrong, the same gap as `new FsmState(existing)`: every copied state's `Fsm` still points
at the **source** machine. Re-parenting that is the whole job.

This is why `Clone` does not route through a JSON round trip, which was the other candidate. A
one-call built-in beats a serializer, and it leaves the JSON work an *independent* reference to
check against rather than something that shares a fate with clone correctness.

**What `Destroy` has to worry about.** A census of 12,047 live FSMs found **zero** using
PlayMaker's sub-FSM machinery — no host, no `rootFsm` pointing elsewhere, no `subFsmList`
entries. So tearing down a parent cannot orphan a child *here*. That is a fact about this game,
not about PlayMaker, so `Destroy` refuses when it meets one rather than guessing: untested is
not the same as impossible.

`PlayMakerFSM` declares its own `OnDestroy`, so Unity's destroy path runs PlayMaker's teardown.
The work before it is stopping a running machine and clearing anything queued against it.

---

## `FsmCopy` — what PlayMaker already does

Most of the deep-copy work is already written; the job here is ownership and integrity, not
data. Established by probing before any of it was designed:

| call | what it actually does |
|---|---|
| `new FsmState(existing)` | a genuine **deep** copy — actions, transitions and actionData all come back independent. But its `Fsm` back-reference still points at the **source** machine, which is the whole problem. |
| `CopyActionData(other)` | works across FSMs and preserves parameter values. Leaves `Actions` empty until `LoadActions()`, and the rebuilt actions come back unwired (`State` null). |
| `NamedVariable.Clone()` | independent copy, name and value preserved. |
| `ApplyVariableValues()` | **not a copy.** It threw `NullReferenceException` against an empty target — it overwrites values across a *matching* variable set (template-override semantics) and cannot introduce variables. Do not reach for it because the name sounds right. |

---

## `FsmReflect`

### `TryReadEnumInt` — why `Unbox<int>()` is not an option

il2cpp requires the boxed type to **be** `Int32`, and a boxed `Space` is not, so it throws
*"Can't cast object of type Space to type System.Int32"*. That threw on export for every FSM
carrying an enum — 4,248 of 12,147 in this game.

Unboxing to the raw pointer and reading the payload sidesteps the type check. Every enum
measured here is Int32-backed (68 distinct types, 0 exceptions), so a 4-byte read is correct —
and the underlying type is checked rather than assumed, because a byte- or long-backed enum
would otherwise read neighbouring memory as if it were the value.

### `TryWriteRaw` — why verification re-reads

The verification deliberately re-reads with a fresh `GetValue` rather than inspecting the
object it just wrote. `bridge/NOTES.md` #95 is the reason: a write into a detached box reports
success and re-reading that same box confirms it, while the real object never changed.
Confirming a write by asking the thing you wrote is not verification.

### `GetStateMaxLoopCount`

`MaxLoopCount` is not a declared property on `FsmState`, only a private auto-property backing
field, so it is reached by reflection both ways. 3,880 states in this game set it.

> `TryWriteRaw`, `TryReadEnumInt` and `GetStateMaxLoopCount` were all **undocumented** until
> 2026-08-15 — their three `<summary>` blocks had been hoisted off them and stacked above a
> private field, where C# attributed all three to that field and none to the methods. Found by
> scanning for `</summary>` immediately followed by `<summary>`.

---

## `FsmRef`

### Why the encoding order is what it is

A census of 3,089 live GameObject references decided it: 43% are not scene objects at all but
prefab **assets** (`DeadEnd1`, `KEY D`, `COMPASS`) — a transform path for one of those is not
ambiguous, it is meaningless; ~30% are the owner or a descendant of it; ~27% are scene objects
elsewhere. Targeting a prefab is normal for this game's item pipeline, so it is never warned
about. The only thing worth reporting is a reference that cannot be encoded at all.

### Scene and asset paths are one scheme

There used to be a separate `abs:` for scene objects, removed 2026-08-13; documents carrying it
must be re-exported. Both encoded the same absolute path and differed only in which population
the reader searched — and that split disambiguated nothing: 375 root-level transforms, 375
distinct names, zero collisions. What it did carry was a policy gap, the scene reader taking
the first match while the asset reader refused on more than one.

> **Do not restore the claim that this game has no duplicate sibling names.** An earlier
> comment said exactly that. Measured: 1,428 parents have same-named children, 5,108 objects
> are involved, and it is real content rather than tooling —
> `TERRAIN/EAST SECTOR/_CAMPSITE/.../TREE B MASTER (61)` names two objects. Paths are safe at
> the **root**, not everywhere, which is why refusal is the policy rather than an edge case.

### No leaf-name fallback, and the collision that settled it

Leaf names are heavily duplicated among assets — 37 prefabs contain a `KEY A SPWN`, 56 a
`TRUNK SPWN` — the opposite of the scene-root population where 375 names were 375 distinct. Two
different populations; measuring one told us nothing about the other.

An earlier version matched by leaf when the identity contained no slash, meaning to support
JSON written before paths were encoded. That guess is what made `DETECTOR SHOVEL` — a prefab
root, whose full path *is* just its name — collide with
`Workshop/_GAMEPLAY/.../DETECTOR SHOVEL`. The identity was precise; the fallback threw the
precision away. A fallback that resolves the **wrong** object is worse than no resolution: the
import succeeds and the FSM points somewhere plausible.

> Two superseded copies of this reasoning survived as orphaned `<summary>` blocks stacked above
> `FindType`, documenting a method that had been rewritten beneath them — and contradicting
> each other, one claiming leaf names were still accepted and the next that they were not.
> Removed 2026-08-15.

### `FindType`

Plain `Type.GetType` works for every action type measured, so it is tried first; the AppDomain
walk is the fallback that also succeeds and costs only the first lookup per type. Both were
verified against `HutongGames.PlayMaker.Actions.PmtSpawn`, which lives in `Assembly-CSharp`
**despite** its PlayMaker namespace — a reminder that guessing the assembly from the namespace
would be wrong. Lookups are cached including misses.

`FsmImport` carried a second copy as `ResolveType`, with its own cache and no guard around
`Type.GetType`, until 2026-08-15.

---

## `ValidationFinding.Symptom` — why findings carry two strings

`Symptom` is the point of the type. Every failure mode in the drafting system is silent —
across the entire investigation the game produced **zero** diagnostic exceptions for a
functional break. A validator that says *"RotatorTarget is null"* is only half useful; one that
also says *"the game will softlock when you open a draft while standing in this room, and
nothing will be logged"* is what saves the day of play it would otherwise take to work that
out.

---

## `RoomApi`

### `DraftSystemReady` — why the API hands you a plain `Action<string>`

Subscribing to a Unity event from a mod requires constructing an Il2Cpp delegate, which drags
`UnityEngine` and `Il2Cppmscorlib` into a project that otherwise needs neither. Exposing a
plain `Action<string>` is not a convenience — it is what keeps a room mod free of interop
references entirely, which is why `RoomLab` compiles against nothing but this API and BepInEx.

### `LoadFromBundle` — why it returns void

Bundle loading is inherently multi-frame on this stack: only the async `AssetBundle` APIs are
reachable, so there is no point at which a handle could be returned. Rooms are registered once
the load completes, which is why the call returns immediately and the caller watches the log or
polls `Rooms`.

The bundle is the unit of distribution — manifest as a TextAsset plus the meshes and textures
that manifest names — so a room ships as one file with no sidecar.

### `AddImmediately` — why it is not "Add, then apply"

If today's apply has not run yet, it behaves exactly like `Add`: the room is listed and the
normal daily apply picks it up. That is what stops it registering twice, which would double its
pool entries and quietly double its draw odds.

### The six activation methods

`Add`, `AddImmediately`, `AddToday` and their `Remove` counterparts are one implementation
behind two booleans — `SetActive(active, immediate, todayOnly)`. The fourth combination
(`immediate: false, todayOnly: true`) is unreachable and deliberately not exposed. Collapsing
the six into one call plus an enum was considered in the 2026-08-14 organisation pass and
rejected: it would make the unreachable combination unrepresentable rather than merely
unexposed, at a real cost in discoverability.

### `CountLivePoolEntries` vs `RoomHandle.PoolEntries`

`PoolEntries` records what the API asked for; `CountLivePoolEntries` walks the live lists and
reports what is actually there. The two disagreeing is the whole point — an add that silently
did nothing looks identical to a successful one from the caller's side.

---

## `RoomDefinition`

### The type

The field set is deliberately close to the empirically determined **minimum viable room**
rather than to the full room anatomy. Each element was established by single-variable ablation,
one in-game day per test, by stripping a real room until it stopped working. Fields documented
as required are the ones whose removal broke it; everything else was proven removable.

> An earlier version of this type's summary ended *"This is the vertical-slice shape: a
> synthesised room with no mesh. Asset bundle fields (meshes, materials, doors, FSM
> attachments, map tiles) are not here yet."* That stopped being true well before it was
> removed on 2026-08-15 — `Shell`, `ShellMaterial`, `Doors`, `Fsms`, `ArrayLists` and the eight
> card/map fields are all on the type. Corrected on evidence, not memory.

### `Parse`

Public because the hand-authored path runs through it. A consumer supplying its own manifest —
from disk, a config, anywhere — needs three calls:

```csharp
BundleLoader.Load(bundlePath);                  // geometry
var def = RoomDefinition.Parse(myJson);         // manifest, however obtained
RoomApi.Load(def);                              // register
```

The API ships no file loader of its own. It had one — `FromFile` and `FromDirectory` — deleted
in the 2026-08-14 organisation pass: reading a file is a line of consumer code, while getting
the leniency and the error reporting right is not, so this is the half worth keeping public.

The parser is lenient on purpose. Case-insensitivity removes a whole class of "why is my room
not loading" caused by `baseRarity` vs `BaseRarity`; comments and trailing commas are for the
hand-edited case, where a manifest is a working file rather than a wire format.

### `SchemaVersion`

Version 2 dropped four author-facing fields and renamed a fifth: `engineName` and `prefabName`
became derived from `Name` and `Id`; `rarity` from `BaseRarity`; `doorFsm`, `doorModel` and
`deadEndFinder` are fixed internally; `poolWeight` became `RoomCount`; and the whole `floor`
block went. A version-1 manifest names things that no longer exist, so it is refused rather
than silently half-applied — the dropped fields would be ignored and the room would ship with
default names colliding against every other v1 room.

### `Name`, and why it is one field rather than four

The game keeps this name in four places — the engine object's name, the engine's `ROOM NAME`
variable, the card `HEADLINE`, and by convention the prefab — and maintains an invariant
between two of them that nothing enforces: `upper(ROOM NAME)` equals the object name. Every one
of those was an author-facing field here, which meant four chances to write four different
names and one silent failure mode per pair. Deriving them from a single value reproduces the
game's convention by construction.

`EngineName` is load-bearing beyond cosmetics: `RoomDatabase.GetRoomByName` matches on
`SourceGameobject.name` case-insensitively — **not** on `Headline` and **not** on the engine's
`ROOM NAME`. Uppercase is the game's own convention across all 158 engines.

`PrefabName` derives from `Id` rather than `Name`, deliberately. PlayMaker resolves GameObjects
by name and takes an arbitrary first match, so this must not collide with anything in the
scene. Two mods that both ship a "Library" collide on a display name; they are far less likely
to collide on an id, which is the one value an author is already told to keep distinctive. The
validator still checks, because "less likely" is not "cannot".

### `Rarity` and `BaseRarity`

Static analysis of every FSM touching `RARITY` shows what it is: the room's **current** rarity,
mutable at runtime. It is read in only three places — `ROOM INFO` to print on the card,
`FLOORPLAN` and `Wrench Gear Animated` to branch before changing it — and written by the
rarity-shift mechanic, which records each change through `Record_RarityShift` into a
`Rarity Shifts` hashtable that `SAVE SYSTEM` persists. `RARITY OVERRIDE` is a third thing
again, an int written from ~30 sites in `PLAN PICKER` for day and character adjustments.

No FSM reads `BaseRarity` at all — that is C#-side. Measured, not assumed: 12,050 FSMs
serialised, zero name it, with three positive controls hitting and 1,939 `Get`/`SetProperty`
actions proving a C# field read would have been visible.

> **CORRECTED.** This once claimed `BaseRarity` "decides which tier's pools a room belongs to".
> It does not. Pool membership is authored and static — no `ArrayListAdd`/`Remove` anywhere is
> gated on a rarity value. `BaseRarity` feeds the **draw**: `RoomDeckMixer.ShuffleDeckByRarity`
> against a week × slot × rank probability table, plus `RoomDraftHelper`'s
> `DeckMixThresholdByRarity_Free/_Gems`. Changing a room's rarity reweights it inside every
> pool it is already in and moves it into none.

So these are the authored tier and its current value. Letting an author set them independently
only creates the possibility of a card displaying one rarity while the room draws from another
tier's pools. Deriving makes that unrepresentable rather than merely checked.

`BaseRarity = 0` appears to mean "not draftable" — inferred from the only three entries at 0
across 169 being the two scene-authored starting rooms and a secret room. Inferred, never
ablated, which is why the validator warns rather than errors.

### `RotatorTarget` — how the canonical table was built

The configurations in the summary were measured over 158 stock room engines, reached through
each engine's own `RotatorTarget` and `Room Prefab` PlayMaker variables, and classified by door
**topology** (how many, and opposite vs adjacent) rather than by compass direction, because
topology is invariant under the room's rotation.

Stock examples: Corridor (straight); Bedroom, Billiard Room, Bookshop (corner); Aquarium,
Chapel (T); Archives, Chamber of Mirrors, Cloister (4-way). Eight one-off exceptions exist
across 158 engines; they are not a second convention worth copying.

47 of the 49 dead-end templates contain **no door object at all** while still declaring
`WallSouth = Door`. `Room.Wall*` describes openings, not door objects.

### `RoomCount`

Named for what it literally is rather than for its effect. A pool is an ArrayList and joining
it N times puts N entries in that list, so this is a count of rooms, not an abstract weight —
and the difference matters when reasoning about a pool's size or reading one back.

Its purpose as a testing aid is to make absence meaningful. At 1, not seeing a room over two
in-game days is entirely consistent with bad luck, so a no-show proves nothing. Raise it to
make "still not offered" real evidence. Trivially undone, because pools are rebuilt from
scratch on every scene load.

### `Room` (the component block)

Null means "do not add it", and that is a working configuration — a room with no `Room`
component at all drafts and places fine, it is simply a featureless void that any pool accepts.
Keeping it optional means a `Room` component that misbehaves can be switched off by deleting
one block from the JSON, with no rebuild.

`WallSouth = Door` on all 101 stock rooms is the single strongest structural fact in the room
census: rooms are authored facing one way and rotated into place, so south is the entrance
side. `RoomSize` is 10 on 100 of 101, the sole exception being Conservatory at 15.
`CornerCase` is set on 32 of 101.

### `Doors`

Empty means no door objects, which is a working configuration: 30 of the 101 stock rooms have
no door container at all, and the entrance door is frequently owned by the neighbouring room or
the grid rather than by the room being entered.

### `Shell` and `ShellMaterial`

A mesh carries only vertices, so bundling loose meshes loses any arrangement between them; a
prefab serialises the whole hierarchy with its transforms, so what is laid out in Unity is what
appears in the room.

The default material is a **game** material, deliberately. It is an atlas, so on a mesh whose
UVs were not authored against it the result is a jumble of unrelated symbols — obviously wrong
at a glance, which is what a fallback should be. An untextured surface reads as intentional,
and that is the worse failure.

### `Fsms` and `ArrayLists`

Neither assumes anything about the other. A proxy can serve several FSMs, an FSM can address
proxies it does not own — Blue Prince's own item rig reads inventory lists that live on a
global object — and either can appear alone. The target is what places them; nothing is paired.

Proxies cannot ship in a bundle at all. `PlayMakerArrayListProxy` is a game type absent from an
authoring project, and a GameObject list points at objects that do not exist until the game
runs, so the document names its contents and the API resolves them live.

### `PrimaryIcon`

The room's entry in `RoomDatabase` is the **north card**, not a separate image. Measured across
all 172 stock engines with texture variables: `RoomTemplate.Icon` is one of the eight in 172 of
172, always the 512×512 north card. There was never a ninth picture, so there is no ninth
field.

### `DoorDefinition`

> An earlier summary on this type described it as naming "templates and a mesh source
> separately" and cross-referenced a `MeshDonorRoom` member. Neither survived the 2026-08-06
> collapse that made doors authored content — the type is `Direction`, `Inset`, `Offset` and
> nothing else, so the prose described a shape that no longer existed and the `<see cref>`
> pointed at nothing. Corrected 2026-08-15.

**`Inset`.** The stock rooms do not agree on one value. Measured over 185 door objects, 4.326
is the mode at ~64%, but distinct values recur across unrelated rooms — 4.140, 4.523/4.528,
4.828, 4.902/4.935 — which reads as a handful of shared wall/door families rather than one
convention. `Room.RoomSize` is 10.0 on all of them, so it is not a room-size effect.
`Vestibule`'s north door sits at 2.272, well inside the room, and still connects normally.

Unlike the direction conventions, this number is frame-independent — a rotation about Y
preserves distance in the XZ plane — so it is the one door measurement that means the same
thing in every room.

**`Offset`.** No stock room needs it; every door surveyed was centred on its wall to within
0.02.

### `FsmDefinition.Target`

The target is kept out of the FSM document deliberately. The format is a faithful
serialisation that round-trips byte-identically, and a target baked into it would be
deployment data riding inside a data format, binding every document to one room's hierarchy.

Room-relative paths are relative rather than absolute so they survive the room being renamed
and do not depend on what the builder happens to call the prefab.

### `ShallowCopy`

The collections an override can replace (`Pools`) are copied so a patched definition cannot
write back into the packaged one. `Doors` are shared by reference deliberately: they describe
geometry that is already built and that no override may touch, so copying them would imply a
mutability that does not exist.
