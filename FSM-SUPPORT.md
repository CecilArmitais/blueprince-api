# FSM support

Read/write/build support for PlayMaker FSMs in BluePrinceAPI: every field, every array,
every element, plus a JSON round trip. The motivating consumer was item placement; what
shipped is the general capability.

**This file describes the CURRENT state.** It was a phase-by-phase roadmap while the work
was in flight; all six goals are complete, and the planning material and the findings that
were later superseded have been removed rather than left standing with markers. What is
kept from them is the measured evidence behind decisions still in force, and the
methodological lessons — collected under *Lessons* at the end, because each one was paid
for by a defect that shipped.

Findings this builds on live in
[`games/_shared/playmaker.md`](../../Documents/UnityExplorerClaude/games/_shared/playmaker.md)
and `bridge/NOTES.md` #102.

---

## The surface

| file | owns |
|---|---|
| `FsmParam` | the parameter taxonomy — kind, band, array-ness |
| `FsmReflect` | field access by reflection, `Unbox<T>`, wrapper indirection |
| `FsmCommit` | the commit choke point: `SaveActions` → verify → `LoadActions` → rewire |
| `FsmGuard` | how strictly an edit refuses a running FSM — `FsmEditPolicy {Refuse, Warn}` |
| `FsmStructure` | states, transitions, events — add, remove, change |
| `FsmEdit` | scalar and parameter edits |
| `FsmArrays` | `Il2CppReferenceArray<T>` allocate-copy-assign helpers |
| `FsmCopy` | deep copy across FSMs |
| `FsmLifecycle` | create, destroy, clone |
| `FsmIntegrity` | referential integrity, `FsmIntegrityPolicy {Refuse, Force}` |
| `FsmRef` | reference encoding and resolution |
| `Json` | a hand-rolled deterministic JSON writer — determinism is what makes the byte-identity criterion meaningful |
| `FsmExport` / `FsmImport` | the JSON round trip |

Entry points: `FsmExport.ToJson(component)`, `FsmImport.FromJson(json, host)`, and
`FsmImport.FromJsonBatch(items)` — which `FromJson` is now literally a batch of one of, so
there is a single code path rather than two that can drift.

The room-level consumer is `Rooms/RoomFsmInstaller`.

### Principles anything added here should hold to

1. **Persist-on-write.** Any mutation reaching `actions[]` is provisional until
   `SaveActions()`. `FsmCommit` owns this so no call site can forget.
2. **Inactive by default.** Mutating a running FSM is a diagnostic technique, not a shipping
   one; the API refuses by default.
3. **Read back, always.** Silent failure is this game's dominant mode. Every mutating call
   verifies and reports.
4. **Never silently drop.** An unresolvable reference or unsupported parameter is a reported
   failure or an explicit placeholder — never an omitted field.

## Coverage — measured by DOING it, not inferred

Every gap in this subsystem's history was found by censusing a population, and a census
cannot catch the next one, because the failure mode is always *the census counted the wrong
population*. So coverage is asserted by actually exporting and importing a broad sample:

```
V1  FSMs blocked by a param kind OR a variable type      0 of 12049
V3  broad sample actually round-tripped                255 FSMs
       imported ok      245   (96%)
       failed            10   - every one a deliberate refusal
       byte-identical   217   (the rest are templated; the copy matches the TEMPLATE)
```

The ten failures are 5 ambiguous asset names and 5 references to objects not currently
present — a prefab pointing at a scene object that exists only once placed. Both are the
"refuse, never first-wins" rule working, not gaps.

> *Why the FSM totals below do not all match.* Figures quoted here were taken on different
> days against a live scene — 12047, 12049, 12147, 12276 all appear — and `__SYSTEM` is
> destroyed and rebuilt per day, so the population is whatever was loaded at the time. Each
> number is reported as measured rather than reconciled to a house figure; treat them as
> ~12k and do not read the differences as significant.

**Three parameter kinds remain unimplemented — `FsmTemplateControl`, `FunctionCall` and
`LayoutOption` — and all three are 0 occurrences in this game.** Every kind that actually
occurs, in both parameters and variables, is implemented in both directions.

---

## The format — schema 2

### The component tier

`PlayMakerFSM` members are not reachable from an `Fsm`, so the document carries a separate
`component` object rather than flattening them beside the graph's own fields:

```json
"component": { "enabled": true, "template": "doorfsm-new" }
```

`enabled` matters: **113 components in this game ship disabled**, and import creates them
with `AddComponent`, which is enabled — every one would have come back running. It is
applied LAST in `Populate`, after actions are installed and saved; disabling earlier would
mean building the rest of the FSM on an already-off component. The `Fsm`-only export
overload records `true`, the state a rebuilt component will actually have, rather than
inventing a claim about a source it never saw.

The rest of the chain was walked rather than assumed, and the tier is complete:

| level | member | disposition |
|---|---|---|
| `PlayMakerFSM` | `fsm`, `fsmTemplate` | the document; **exported** |
| | `eventHandlerComponentsAdded`, the three delegates | runtime / not serializable |
| `MonoBehaviour` | `useGUILayout` | **inert** — `PlayMakerFSM` declares no `OnGUI` |
| `Behaviour` | `enabled` | **exported** |
| `Component` | `tag`, and `Object.name` | passthroughs to the GameObject, which the caller owns |
| `Object` | `hideFlags` | editor metadata; 0 of 12049 non-None |

### The `settings` block

`WriteSettings` carries the FSM-level flags that decide **which Unity messages the FSM
responds to** — `handleTriggerEnter`/`Exit`/`Stay`, the collision and 2D equivalents,
`mouseEvents`, `handleLevelLoaded`, plus `restartOnEnable`, `resetVariablesOnEnable`,
`manualUpdate`, `keepDelayedEventsOnStateExit` and `showStateLabel`.

PlayMaker does **not** recompute these from the actions, so they have to be carried, and
carrying them is still not sufficient on its own — see *Unity message proxies* below.

**Every flag is written even when it holds PlayMaker's default.** A settings block that
omits its defaults cannot distinguish "false" from "not recorded", which is the same failure
the `absent` marker exists to prevent.

### `absent` versus a null value

A parameter has three states, not two, and the format says which:

```json
{ "kind": "FsmFloat",  "absent": true }   // no wrapper object at all
{ "kind": "FsmString", "value": null  }   // wrapper exists, holds null
{ "kind": "FsmFloat",  "value": 7.25  }   // wrapper exists, holds a value
```

`FsmFloat`/`FsmInt`/`FsmBool` never collide — a live wrapper always writes a number or a
bool — but **`FsmString` does**, and a format that cannot express a difference cannot
round-trip it however careful the reader is.

The importer **refuses** `"value": null` on a kind whose `Value` cannot be null, naming
`absent` as the form the author wanted, rather than silently reading it as `0`.

What happens to each state on the way back in is decided by PlayMaker's loader, since every
commit reloads:

| document says | after import |
|---|---|
| absent `FsmEvent` | **stays absent** — this is what real content relies on |
| absent value wrapper | **materialised** to a default, with a note |
| `"value": null` on a string | **stays null**, byte-identical |

Only the string case occurs here — of 175083 live `FsmString`s none holds null, and no
value wrapper is missing — so the encoding is precision bought ahead of need, on the
principle that a format is the wrong place to be approximately right.

### Enum parameters

```json
{ "kind": "RawEnum", "enumType": "iTween+EaseType", "name": "easeInOutCubic", "value": 5 }
```

The **name is the primary identity** — readable for hand-authoring, and it survives an enum
gaining members between game versions. The number is a fallback for values with no declared
name. Import rebuilds against the FIELD's declared type, never the document's type name:
the field is authoritative, and trusting a stale document would produce a wrong-typed value
that writes without complaint.

The read unboxes to the raw pointer rather than through the type check, and **verifies the
underlying type is `Int32`** instead of assuming it — a byte-backed enum read as four bytes
would take neighbouring memory for the value.

Verified across the whole game: **67 distinct enum types, 35166 parameters, 0 read
failures.** `Door Code` — 71 states, 241 actions — round-trips byte-identically at 211069
bytes, its enum params matching by type AND value read live, not merely by document bytes.

### Object references — five schemes

```
owner                      the FSM's own GameObject
abs:Root/A/B               full scene path
pool:Pickup/KEY A          a prefab registered with a PathologicalGames pool
asset:Room/Path/DeadEnd1   a non-scene object WITH a transform, by full path
uobj:<TypeFullName>:<name> an asset with NO transform, by type and name
unresolved:<reason>        encodable identity not found — never silent
```

Each carries an optional `copyTo`: a path relative to the FSM's owner, supporting `..`,
naming where to parent a *copy* of the target. Null means bind to the original, which is
the default and the reason a pooled prefab is never accidentally duplicated. `copyTo` is
**refused** on an asset reference rather than ignored — the general path would clone the
AudioClip, fail to find a transform on the clone, and leave the duplicate behind.

**Asset identity is co-equal, not a fallback.** Of 1317 root-level reference targets, 2
belong to a scene and **1315 are prefab assets**. `scene.IsValid()` on the target is the
discriminator, asked first: it decides which family of identity applies, and emitting a
path for an asset resolves to nothing.

`uobj:` exists because `asset:` was addressed to the wrong index — its reader matches a
transform PATH against `Resources.FindObjectsOfTypeAll<Transform>()`, and an AudioClip
cannot appear in that population, so every such reference was unresolvable by construction.
A separate scheme rather than a smarter reader, because the two search different
populations and the prefix is what tells the importer which. Split on the FIRST colon: a
type name never contains one, an asset name might.

**Component references** (`FsmEventTarget.fsmComponent`) encode as object reference + FSM
name + ordinal among same-named FSMs on that object. Of 11999 objects carrying an FSM, 48
carry more than one and 14 have two sharing a name (0.12%) — always the PlayMaker default
`'FSM'`. The ordinal is needed by that 0.12% and costs one integer, so it is always emitted
rather than conditionally.

**No name-only matching anywhere.** A path that does not resolve exactly, or resolves more
than once, warns and skips. Every leniency tried here became a false-positive generator;
three separate bugs of that shape shipped and were caught before the rule was adopted.

### Literal versus variable-bound

A parameter with a non-empty `Name` references a variable rather than holding a value, and
the document preserves the distinction. **97819 literal against 23745 bound — one parameter
in five is a reference.** Flattening those into their current values would silently freeze
a fifth of every FSM's dynamic behaviour.

---

## Import

### Batch by default

FSMs reference each other, and an unresolved `fsmComponent` is a problem that tears the
whole import down — so a mutually-referencing pair could not be installed in **any** order.
`FromJsonBatch` runs two passes: reserve a blank, correctly-named component for every
document, then populate each. After pass 1 every component is findable by name and ordinal,
so pass 2 resolves references in any direction. Populating swaps the `Fsm` on a component
that already exists; references point at the **component**, whose identity never changes,
which is why refs taken during pass 2 stay valid.

Rollback is batch-wide: one failure destroys everything the batch created.

Two limits, stated in the class comment rather than left implicit: ordinals come from
attach order, which is batch order, and a `fsmComponent` ref carries the ordinal from the
*source* game; and `copyTo` creates its objects during pass 2, so one document referencing
another's `copyTo`-created object is order-dependent.

> No existing FSM in the game exercises this. A sweep of all 12047 live FSMs found 87 real
> `fsmComponent` references and **zero** same-host or mutual. The feature is justified by
> the authoring case, and its test subject has to be constructed — which is fine; what is
> not fine is then asking a constructed subject a round-trip question. Byte-identity is
> asserted on real content only.

### Templates are honoured, not refused

| `component.template` | result |
|---|---|
| absent or null | self-contained snapshot, immune to any later `Init` |
| a resolvable name, document carries a graph | **linked** — graph governed by the template from its next `Init`. Note + log warning that the document's states, actions and variables are SUPERSEDED, naming the escape hatch |
| a resolvable name, no graph (a **stub**) | **linked**, informational note only |
| a name this build lacks | **Problem** — never a silent unlinked FSM |

The argument that settled it: if you do not want the link you omit the field, a one-line
edit; if the importer refuses to link, there is **no way at all** to express the linked
case. One behaviour supports both; refusing supported one and silently removed the other.

**The payoff is that a linked document need not carry the graph at all:**

```json
{ "schema": 2, "name": "FSM", "startState": null, "description": null,
  "component": { "enabled": true, "template": "doorfsm-new" },
  "events": [], "variables": [], "globalTransitions": [], "states": [] }
```

**220 bytes in; 77 states and 270 actions out** — the complete door brain, re-exporting at
247722 bytes, against 221085 for the full document. It is *better* than merely smaller: a
stub follows the game's own template, whereas a full export bakes in the prefab's 71-state
stale bake that no live door in this game runs.

So the two modes match the two real cases:

- **reuse the game's behaviour** → stub plus a template link. Tiny, always current, requires
  the host game to have that template.
- **custom behaviour** → full document, no template. Self-contained, ships in a bundle,
  cannot be overwritten by an `Init`.

The test that separates the two is `CarriesGraph`, true when any of `states`, `variables`,
`events` or `globalTransitions` is non-empty; a stub is a document where it is false, and
only a document that carries a graph gets the SUPERSEDED warning. Warning that a stub's
zero states are superseded, then
advising removal of the very field the stub exists for, points the author the wrong way;
nine of those fired on one room's three doors.

### Every action edit ends in SAVE then RELOAD

`FsmCommit.Commit(state)` is `SaveActions` → verify → `LoadActions` → rewire, and every
path that touches actions goes through it: `AddAction`, `RemoveAction`, `ReplaceAction`,
the three parameter edits in `FsmEdit`, `FsmCopy`, `Clone`, and each state in the importer.

**Why reload, and not just save.** A hand-built action is not equivalent to a loaded one. A
bound parameter built by hand — `new FsmInt("Count")` — carries the right *name* and points
at nothing, so the action reads and writes a private box while the variable it names never
moves. Measured: the action's wrapper read `1` while the variable it was nominally bound to
read `0`. Roughly one parameter in five is bound, so an FSM built this way was largely
inert. Reloading through PlayMaker's own loader resolves the bindings; doing it at the
commit choke point means no caller can forget.

Verified by behaviour rather than pointer equality: after a commit, firing a real event
moves the **FSM variable**.

#### An action reference is single-use

Reload replaces the action objects, so a reference taken before a commit is an orphan
afterwards. Left unguarded this was the worst failure this API can produce — a stale
`ReplaceParam` reported **`Ok=True`** while the state kept its old value. The three
action-level edits now check the action is still installed and **refuse**, naming the fix:
re-fetch from `state.Actions`.

`AddAction` and `ReplaceAction` therefore hand the replacement back:

```csharp
FsmStateAction live;
FsmStructure.AddAction(state, new SendEvent(), out live);
FsmEdit.ReplaceParam(live, "delay", wrapper);   // no re-fetch
```

Both read it out of the live array rather than assuming it landed where it was put — if a
reload ever reordered anything, the caller gets null instead of the wrong action — and both
leave it null on failure.

Nothing in the game holds action references across FSMs — **0** of 1345786 action fields,
against 1245564 non-null — so this is a constraint on *our* callers, not a compatibility
risk.

### Unity message proxies are created, because PlayMaker will not

An FSM does not receive `OnTriggerEnter`. **`PlayMakerFSM` declares no such method** — only
`Update`. The message arrives through a SEPARATE component, `PlayMakerTriggerEnter` and its
siblings, forwarding to the FSMs in its `TargetFSMs` list. So round-tripping
`handleTriggerEnter` is necessary and **not sufficient**.

The fix is one line, and it is PlayMaker's own machinery rather than ours:

```csharp
component.AddEventHandlerComponents();
```

Measured, in this order, because each step changed the design:

| question | answer |
|---|---|
| do the 206 `PlayMakerTriggerStay` hosts have a matching action? | **0 of 206 have an FSM at all** — dead components, empty `TargetFSMs` |
| do live proxies sit with their FSM? | yes — 249 of 250 `TriggerEnter` carry their own FSM and target only their own object |
| does PlayMaker rebuild a destroyed proxy? | **no** — latch reset + `Fsm` reassign, `enabled` toggle and explicit `Fsm.Init` all left it at 0 |
| does `TargetFSMs` self-populate? | **no** — still empty a frame later, against a control reading 1 |
| does `AddEventHandlerComponents()` populate it? | yes, 0 → 1 |
| does it CREATE missing components? | **yes** — both proxies destroyed, one call brought both back |
| on an FSM needing none? | adds nothing |
| called twice? | no duplicates |

That last pair is why the call is unconditional: it is a no-op in every case where it is not
needed.

The six proxies — `TriggerEnter`, `TriggerExit`, `TriggerStay`, `FixedUpdate`,
`LateUpdate`, `MouseEvents` — all derive from `PlayMakerProxyBase` and are structurally
identical across 2764 instances: one `TargetFSMs` list plus six delegate slots, no authored
configuration, none disabled. So there is nothing to serialize and nothing another FSM on
the same host could lose.

### Dangling transitions are kept

The importer was once **stricter than the runtime**, and it made 12% of the game
unimportable over content that runs fine:

```
transitions             113533
matches a state exactly 111759
matches nothing           1774     across 1472 of 12049 FSMs  (12%)
case-only mismatches          0
```

`toFsmState` is null on every one, so PlayMaker never resolved them either and simply never
takes those transitions. The game ships them and works. Now a Note, with the transition kept
and its `ToState` string intact so the copy dangles exactly where the source does.
**Fidelity to the source includes its defects.**

### Failure policy

A partially-imported FSM is worse than none — it looks installed and misbehaves. Problems
tear the import down; **Notes are things the importer CHANGED**, never silent and never
fatal.

At the room level (`RoomFsmInstaller`) any problem refuses the whole room rather than
registering a half-wired one. A room whose rig silently does nothing is the most expensive
failure in this domain: it looks drafted, looks healthy, and yields nothing.

---

## Export

Export **warns, never refuses**, when the subject is templated: the document captures the
TEMPLATE's current content rather than data stored on the object, so it is a snapshot that
will not follow later changes to that template.

The `Fsm`-only overload cannot see the component tier and records `enabled: true`,
`template: null` — the state a rebuilt component will actually have.

## Byte-identity has two preconditions

Both are properties of the SOURCE, and asserting byte-identity without them fails for
reasons that are not defects:

1. **The source must never have run.** A running FSM carries stale `FsmVar` caches; the
   round trip makes each cache agree with the variable it names, because the imported copy
   is freshly resolved by the mandatory reload. Measured on a live Dining Room door: 237410
   vs 237423 bytes, 11 params differing, every one a `useVariable: true` cache. The action
   reads the variable, not the cache, so the copy is semantically identical and strictly
   less stale.
2. **The source must be untemplated**, or `template` must be normalised. A templated source
   re-exports with `component.template: null` because the copy genuinely has none. Shown to
   be the ONLY difference on two subjects — Gift Shop door identical at 221032 and
   DeadEndFinder at 3275 once that one value is normalised. Do not widen that exemption to
   anything else.

For a LINKED import, byte-identity is simply the wrong assertion: the copy matches the
TEMPLATE, the document recorded the SOURCE, and where those have drifted they differ by
design — the Gift Shop door exports 71 states and comes back 77.

Current baselines: Nook's 26-state rig at **83246 bytes** (79170 under schema 1; the
difference is the settings block and the new per-state and per-variable keys).

---

## Known limits

### Ambiguous asset names are refused

**6417 of 7229 asset references resolve; 812 are refused** — on ambiguity, never absence:

| type | refs | resolve uniquely | ambiguous |
|---|---|---|---|
| AudioClip | 3036 | 3033 | 3 |
| Material | 2879 | 2839 | 40 |
| Mesh | 752 | 374 | **378** |
| Texture2D | 415 | 24 | **391** |
| ActionButtonPairData | 121 | 121 | 0 |
| AudioMixer | 26 | 26 | 0 |

Refused, never first-wins — `Letter A` names two Meshes and `Outline` two Materials, and
picking one would wire an FSM to a plausible wrong asset that nothing downstream would
catch. Texture2D is bad enough (24 of 415) that a document relying on one should expect
refusal; **bundle provenance is the real fix there and belongs to the manifest layer, not
to `FsmRef`.**

**`NOT FOUND` was 0 for every type**, which is what makes the scheme viable at all: an asset
an FSM holds a live reference to is by definition loaded, so it is in the population when
another document asks for it by name.

### Untested

Recorded rather than assumed: **arrays of enums** — the code handles them, export iterates
elements and import takes the element type, but no measured content exercises one and
`IgnoreEvents+EventType[]` exists.

Also **carried but never verified against a non-default subject** — which, per the lesson
below about positive controls, is not the same as known-good: `FsmEvent.isSystemEvent`
(9550), `Fsm.RestartOnEnable` (883 set it False), `FsmState.HandlesOnEvent` (4),
`isBreakpoint` (17), `hideUnused` (15), `FsmTransition.colorIndex` (10),
`outVariableIndices` (49), `_defaultVariableValues` (1), `FsmVariables.categories`.

### Deferred

- **Defining new action *classes*** — needs `ClassInjector.RegisterTypeInIl2Cpp`, a
  different capability with its own risks. Everything here uses *existing* action types.
- **Editor-only concerns** — `InitEditorData`, layout fidelity beyond round-tripping values.
- **Sub-FSMs** (`host`, `rootFsm`, `subFsmList`) until something needs them.

---

## Lessons

Each of these was paid for by a defect that shipped. They are the reason the sections above
read the way they do, and they generalise past this subsystem.

**A round-trip test proves the format, not the machine.** Exporter and importer share one
blind spot, so a field NEITHER reads round-trips perfectly. `export(import(export(x))) ==
export(x)` is self-consistency, silent about everything the format ignores. It cannot tell a
working FSM from a beautifully serialized dead one — the hand-built binding bug serialized
correctly the whole time and was inert. **A fidelity test must compare the LIVE OBJECT
against the rebuilt one, field by field.**

**A clean small sample is indistinguishable from complete coverage.** This produced four
separate gaps: `RawEnum` (Nook's rig contains no enum parameters, so 4248 of 12147 FSMs
could not export), the asset references (7229 of them, "no measured FSM has required one"),
the trigger flags, and `enabled` — which a dump filtered to members DECLARED on
`PlayMakerFSM` never showed, because it is inherited from `Behaviour`.

**A field comparison without a positive control is not evidence.** The first fidelity pass
reported `colorIndex`, `showInInspector` and `isSystemEvent` as preserved. All three were
all-default subjects, and all three flipped to LOST once a subject that actually sets the
field was used.

**A verification can pass for the wrong reason.** Template linking, added earlier the same
day, incidentally fixed the trigger proxies for TEMPLATED FSMs — `SetFsmTemplate` triggers
an `Init` that wires handlers. The first verification picked a templated subject and passed
*without the fix present*. Split by template, the truth showed: templated came back with
`TriggerEnter`/`TriggerExit`, untemplated came back deaf. An authored FSM in a custom room
is untemplated, so that was exactly the case that mattered.

**A census counts one population, and the next gap is in another.** `FsmArray` was expected
to be the last parameter blocker. It was not: FSM *variables* go through a different switch
entirely (`BuildVariable`), and **661 FSMs — 5% — could not import** for a variable type
that appeared in no parameter census:

| variable type | variables | FSMs |
|---|---|---|
| `FsmTexture` | 2318 | 368 |
| `FsmArray` | 216 | 29 |
| `FsmObject` | 170 | 116 |
| `FsmMaterial` | 151 | 151 |
| `FsmEnum` | 10 | 6 |

All five now rebuild through the same `BuildValue` a parameter uses — they are the same
wrapper classes and the exporter writes them with the same keys — rather than by hand,
because a parallel set of builders would drift from the parameter ones exactly as the two
`template` paths began to.

**Do not be paternalistic in a format people author by hand.** Twice: substituting a default
for a missing value wrapper "on safety grounds", and refusing to ever link a template. Both
silently removed a case the author could otherwise have expressed. The rule that survived
for wrappers is neither preserve nor substitute — **always reload, and let PlayMaker
decide**, so a committed FSM is the one the engine would have built.

**Measure before diagnosing.** A first reading of the dangling-transition message blamed a
case mismatch — `'click'` versus `'Click'`. There are ZERO case-only mismatches; the quoted
name is the EVENT, not the state. The measurement corrected the diagnosis before it reached
the code.

---

## Still open

**BluePrinceAPI has no LICENCE file.** Independent of any borrowing question — it is about
whether *others* may use this API, and for a project whose whole purpose is that people
build mods against it, no licence means no permission to use, copy or distribute. Deferred
by policy, not resolved; it becomes urgent at first release.

> We copy no third-party code, so no licence decision is forced. Keep Bridge's GPL-3.0 out
> of this project regardless: ingesting GPL-3 code would make the API GPL-3, which is the
> wrong licence for a library other mods link against.

**An offline direct reader** — reads FSMs straight from the game's asset files with no game
running. Not on the critical path; **its value is verification**, turning
export→import→export self-consistency into a genuine cross-check against ground truth.
Known obstacles, none investigated: IL2CPP strips type trees, so MonoBehaviour
deserialization needs reconstructed type information; v1 and v2 `ActionData` must both be
handled if any stock FSM turns out to be v1. Worth ten minutes first: whether `FSMExpress`
already opens Blue Prince's assets is **unverified**, and if it does the verification
benefit is available with no code at all.

**What items still need is not FSM work.** Nook's rig is fully expressible in JSON and
self-bootstraps its outside world from two PlayMaker globals (`Global Manager`,
`Global Persistent`), so a room prefab needs no wiring to the item system at all — only the
rig FSM plus a `Room Pickups` proxy on the same node, `<ITEM> SPWN` markers as children,
and something to send `Begin`. That last one is the sole remaining blocker and is a
game-integration question; it belongs to the item roadmap, not here.

**Authoring is still hand-edited JSON.** Unity cannot see inside a document — the editor has
no PlayMaker types, so `BpRoom.Fsms` holds an opaque `TextAsset` and validation can check
only that it exists, ships, and has a resolvable target. The only way to produce one is to
export from the running game and edit the JSON. Nothing here is broken; it is the part with
no design yet.
