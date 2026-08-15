# API notes — the evidence behind the surface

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
