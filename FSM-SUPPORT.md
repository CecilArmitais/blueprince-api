# FSM support — roadmap

Full read/write/build support for PlayMaker FSMs in BluePrinceAPI. The motivating
consumer is item placement, but the target is the **general** capability: every field,
every array, every element, plus a lossless JSON round trip.

Ordered by implementation cost, easiest first. Each phase is usable on its own and
unlocks the next; nothing here requires the whole stack to land before it pays off.

Findings this builds on live in
[`games/_shared/playmaker.md`](../../Documents/UnityExplorerClaude/games/_shared/playmaker.md)
and `bridge/NOTES.md` #102.

---

## STATUS: all six goals COMPLETE — 2026-08-01

| phase | goal | state |
|---|---|---|
| 0 | foundations — taxonomy, accessors, commit choke point, edit guard | **done** |
| 1 | variable fields — read, write, replace | **done** |
| 2 | array elements — read, remove, insert, replace | **done** |
| 3 | whole arrays — read, replace, copy across FSMs | **done** |
| 4 | FSM — create, destroy, clone, copy | **done** |
| 5 | JSON export | **done** |
| 6 | JSON import | **done** |

**Acceptance criterion met against real game content**, not a subject built to suit
the encoder: Nook's 26-state `Go Items Random` rig round-trips **byte-identically** —
79170 bytes both ways, 0 problems, 81 actions, 394 parameters. Regression suite is 37
checks across phases 0–4 plus `copyTo`, all green, with a second byte-identical round
trip on a controlled subject.

### Two changes to the plan below, made during Phase 6

**`rel:` was removed entirely.** The roadmap assumed relative paths would be the
common reference scheme. They were a mistake twice over: they encode a dependency the
importer cannot satisfy — the JSON describes an FSM, not a GameObject tree — and they
solve a problem that only exists on a path we do not use, since `Instantiate` already
remaps in-hierarchy references when a room is drafted. Where the object exists,
absolute finds it and relative does not; where it does not, neither works.

**`copyTo` replaced it.** Each reference is now a findable identity plus an optional
instruction: a path relative to the FSM's owner, supporting `..`, naming where to
parent a *copy* of the target. Null means bind to the original, which is the default
and the reason a pooled prefab is never accidentally duplicated. Typical use is
import-then-adjust — bring an object along, then reposition it in the same pass.

### Added after the six: batch import (`FromJsonBatch`)

FSMs reference each other. `FsmEventTarget.fsmComponent` is a direct `PlayMakerFSM`
reference, and an unresolved one is a **problem**, which tears the whole import down —
so a mutually-referencing pair could not be installed in **any** order, and even a
one-way dependency forced the caller to topologically sort documents they did not
write. Measured, not assumed:

```
SOLO IMPORT ok=False  problems=1
  - SendEvent.eventTarget.fsmComponent: no FSM 'XREF B' #0 on 'owner' (0 with that name)
```

`FromJsonBatch` runs two passes across the whole set — reserve a blank, correctly-named
component for every document, then populate each. After pass 1 every component is
findable by name and ordinal, so pass 2 resolves references in any direction.
Populating swaps the `Fsm` on a component that already exists; references point at the
**component**, whose identity never changes, which is why refs taken during pass 2 stay
valid. Rollback is batch-wide: one failure destroys everything the batch created.

`FromJson` is now literally a batch of one, so there is a single code path rather than
two that can drift.

Two limits, both stated in the class comment rather than left implicit: ordinals come
from attach order, which is batch order, and a `fsmComponent` ref carries the ordinal
from the *source* game; and `copyTo` creates its objects during pass 2, so one document
referencing another's `copyTo`-created object is still order-dependent (no measured
content does this, and it is not built on speculation).

> **No existing FSM in the game can exercise this.** A sweep of all 12047 live FSMs
> found 87 real `fsmComponent` references and **zero** of them same-host or mutual —
> every one points across objects, encoding as `abs:…` to a target that already exists.
> The feature is justified by the authoring case, and its test subject has to be
> constructed. That is fine; what is not fine is then asking a constructed subject a
> round-trip question. Byte-identity is asserted on **Nook's real rig only**.

### The wrapper encoding: `absent` vs a null value

A parameter has three states, not two, and the format now says which:

```json
{ "kind": "FsmFloat",  "absent": true }   // no wrapper object at all
{ "kind": "FsmString", "value": null  }   // wrapper exists, holds null
{ "kind": "FsmFloat",  "value": 7.25  }   // wrapper exists, holds a value
```

The first two were both written as `"value": null` until 2026-08-02, because the JSON
writer emits bare `null` for a null string. `FsmFloat`/`FsmInt`/`FsmBool` never
collide — a live wrapper always writes a number or a bool — but **`FsmString` does**,
and a format that cannot express a difference cannot round-trip it however careful the
reader is. Fixing the reader alone would not have been enough.

The importer **refuses** `"value": null` on a kind whose `Value` cannot be null, naming
`absent` as the form the author wanted, rather than silently reading it as `0`.

What happens to each state on the way back in is decided by PlayMaker's loader, since
every commit reloads (see below):

| document says | after import |
|---|---|
| absent `FsmEvent` | **stays absent** — this is what real content relies on |
| absent value wrapper | **materialised** to a default, with a note |
| `"value": null` on a string | **stays null**, byte-identical |

> Two superseded positions, kept because the reasoning matters. The importer first
> *substituted a default* for a missing value wrapper on safety grounds, which was
> wrong: silent mutation in the format people author by hand, and inconsistent between
> events and values. It was then changed to *preserve* the null exactly — also wrong,
> because it made hand-built actions permanently unlike loaded ones, which is what left
> bound parameters dead. The rule that survived is neither: **always reload, and let
> PlayMaker decide.** A committed FSM should be the one the engine would have built.

Only the string case occurs in this game — of 175083 live `FsmString`s none holds null,
and no value wrapper is missing — so the encoding is precision bought ahead of need, on
the principle that a format is the wrong place to be approximately right.

**Nook's round-trip baseline is now 79170 bytes**, up from 79130: its 40 absent
markers each cost one byte more than the old form.

### Every action edit ends in SAVE then RELOAD

`FsmCommit.Commit(state)` is `SaveActions` -> verify -> `LoadActions` -> rewire, and
every path that touches actions goes through it: `AddAction`, `RemoveAction`,
`ReplaceAction`, the three parameter edits in `FsmEdit`, `FsmCopy`, `Clone`, and each
state in the importer.

**Why reload, and not just save.** A hand-built action is not equivalent to a loaded
one. A bound parameter built by hand - `new FsmInt("Count")` - carries the right *name*
and points at nothing, so the action reads and writes a private box while the variable
it names never moves. Measured: the action's wrapper read `1` while the variable it was
nominally bound to read `0`. Roughly one parameter in five is bound, so an FSM built
this way was largely inert.

**A byte-identical round trip cannot see that.** Serialization was correct the whole
time - the document said `"var": "Count"` and read back the same - and only the live
linkage was wrong. Every test written before this compared documents, never behaviour.

> **A round-trip test proves the format, not the machine.** Anything that only ever
> compares documents cannot tell a working FSM from a beautifully serialized dead one.

Reloading through PlayMaker's own loader resolves the bindings, and doing it at the
commit choke point means no caller can forget. Verified end to end rather than by
pointer equality: after a commit, firing a real event moves the **FSM variable**.

#### Consequence: an action reference is single-use

Reload replaces the action objects, so a reference taken before a commit is an orphan
afterwards. Left unguarded this was the worst failure this API can produce - a stale
`ReplaceParam` reported **`Ok=True`** while the state kept its old value. The three
action-level edits now check the action is still installed and **refuse**, naming the
fix: re-fetch from `state.Actions`.

Nothing in the game holds action references across FSMs - **0** of 1345786 action
fields, against 1245564 non-null - so this is a constraint on *our* callers, not a
compatibility risk.

`AddAction` and `ReplaceAction` therefore hand the replacement back:

```csharp
FsmStateAction live;
FsmStructure.AddAction(state, new SendEvent(), out live);
FsmEdit.ReplaceParam(live, "delay", wrapper);   // no re-fetch
```

Both read it out of the live array rather than assuming it landed where it was put - if
a reload ever reordered anything, the caller gets null instead of the wrong action - and
both leave it null on failure. The old signatures delegate to the new ones, so existing
callers are untouched.

#### Consequence: our tooling can no longer emit a null value wrapper

The loader materialises absent value wrappers, so an API-built FSM has one before it can
ever be exported. Absent **events** are untouched and still round-trip, which is what
real content depends on - Nook's 40 of them re-export byte-identically at 79170. A
`"value": null` string also survives intact, so the `absent` encoding still earns its
place: it is the only way to tell those two apart.

An authored document saying `"absent": true` on a value wrapper imports, gets a default,
and says so in a note.

### Enum parameters - a hole the acceptance subject could not see

`RawEnum` was classified correctly from the start and never actually worked. Export did
`value.Unbox<int>()`, which throws on a boxed il2cpp enum because the boxed type must BE
`Int32` and a boxed `Space` is not; import had no `RawEnum` case at all.

**4248 of 12147 FSMs could not be exported.** It went unnoticed because Phase 6 was
accepted on Nook's rig round-tripping byte-identically - and that rig contains **no enum
parameters at all**. One well-chosen subject read as complete coverage, which is the same
mistake the classifier's own comment records from Phase 0: "a clean small sample reads
exactly like complete coverage."

Fixed both ways, and the format changed:

```json
{ "kind": "RawEnum", "enumType": "iTween+EaseType", "name": "easeInOutCubic", "value": 5 }
```

The **name is the primary identity** - readable for hand-authoring, and it survives an
enum gaining members between game versions. The number is a fallback for values with no
declared name. Import rebuilds against the FIELD's declared type, never the document's
type name: the field is authoritative, and trusting a stale document would produce a
wrong-typed value that writes without complaint.

The read unboxes to the raw pointer rather than through the type check, and **verifies
the underlying type is Int32** instead of assuming it - a byte-backed enum read as four
bytes would take neighbouring memory for the value.

Verified against the whole game, not one subject: **67 distinct enum types, 35166
parameters, 0 read failures**. `Door Code` - 71 states, 241 actions - round-trips
byte-identically at 211069 bytes, and its enum params match the originals by type AND
value read live, not merely by document bytes.

> **Untested: ARRAYS of enums.** The code handles them - export iterates elements,
> import takes the element type - but no measured content exercises one, and
> `IgnoreEvents+EventType[]` exists. Recorded rather than claimed.

### Unity message proxies: PlayMaker wires itself, if you ask it

An FSM does not receive `OnTriggerEnter`. **`PlayMakerFSM` declares no such method** - only
`Update`. The message arrives through a SEPARATE component, `PlayMakerTriggerEnter` and
its siblings, which forwards to the FSMs in its `TargetFSMs` list.

So round-tripping `handleTriggerEnter` was necessary and NOT sufficient, and the earlier
"PRESERVED" verdict was measuring the wrong thing - comparing the flag proved the write
landed, not that anything was connected to it.

The fix is one line, and it is PlayMaker's own machinery rather than ours:

```csharp
component.AddEventHandlerComponents();
```

Measured, in this order, because each step changed the design:

| question | answer |
|---|---|
| do the 206 `PlayMakerTriggerStay` hosts have a matching action? | **0 of 206 have an FSM at all** - dead components, empty `TargetFSMs`. The flag/proxy "mismatch" was noise, not a counterexample. |
| do live proxies sit with their FSM? | yes - 249 of 250 `TriggerEnter` carry their own FSM and target only their own object |
| does PlayMaker rebuild a destroyed proxy? | **no.** Latch reset + `Fsm` reassign, `enabled` toggle and explicit `Fsm.Init` all left it at 0 |
| does `TargetFSMs` self-populate? | **no** - still empty a frame later, against a control reading 1 |
| does `AddEventHandlerComponents()` populate it? | yes, 0 -> 1 |
| does it CREATE missing components? | **yes** - both proxies destroyed, one call brought both back, `TargetFSMs=1` on each |
| on an FSM needing none? | adds nothing |
| called twice? | no duplicates |

That last pair is why the call is unconditional: it is a no-op in every case where it is
not needed.

> **A subject that would have passed for the wrong reason.** Template linking, added
> earlier the same day, incidentally fixed this for TEMPLATED FSMs - `SetFsmTemplate`
> triggers an Init that wires handlers. The first verification picked a templated subject
> and passed *without the fix present*. Split by template, the truth showed:
>
> ```
> TEMPLATED    'Int Zone …'            after import: TriggerEnter, TriggerExit
> UNTEMPLATED  'exiting from outside'  after import: <none>          <- DEAF
> ```
>
> An authored FSM in a custom room is untemplated, so that is exactly the case that
> mattered. Confirmed against the same subject before and after the deploy, changing only
> the build.

Coverage is unchanged by the addition: 245 of 255 sampled still import, 217
byte-identical, the same ten deliberate refusals.

### Round-trip coverage, measured by DOING it: 96%

Every gap in this file was found by censusing a population. A census cannot catch the
next one, because the failure mode is always *the census counted the wrong population*.
So the last pass stopped inferring coverage and actually exported and imported a broad
sample - and immediately found a class four censuses had missed.

```
V1  FSMs blocked by a param kind OR a variable type      0 of 12049
V3  broad sample actually round-tripped                255 FSMs
       imported ok      245   (96%)
       failed            10   - every one a deliberate refusal
       byte-identical   217   (the rest are templated; the copy matches the TEMPLATE)
```

The ten failures are 5 ambiguous asset names and 5 references to objects not currently
present - a prefab pointing at a scene object that exists only once placed. Both are the
"refuse, never first-wins" rule working, not gaps.

#### VARIABLES are a different population from PARAMETERS

`FsmArray` was expected to be the last blocker. It was not, and the reason is instructive:
the census counted action PARAMETERS, and FSM VARIABLES go through a different switch
entirely (`BuildVariable`). **661 FSMs - 5% - could not import** because of a variable
type, and none of it appeared in any parameter census:

| variable type | variables | FSMs |
|---|---|---|
| `FsmTexture` | 2318 | 368 |
| `FsmArray` | 216 | 29 |
| `FsmObject` | 170 | 116 |
| `FsmMaterial` | 151 | 151 |
| `FsmEnum` | 10 | 6 |

All five now rebuild **through `BuildValue`**, not by hand: these are the same wrapper
classes a parameter uses, and the exporter writes them with the same keys. A parallel set
of builders would drift from the parameter ones exactly as the two `template` paths began
to. Export needed `FsmEnum` and `FsmArray` added too; the other three already wrote `ref`.

This also corrects a claim made one section earlier. The unbound `FsmArray` path was
described as unexercised by any measured content - but a VARIABLE of type `FsmArray` is
unbound by definition, and there are 216 of them. It is real content, not speculation.

#### `FsmArray` parameters: all 307 are BOUND

Which makes them references, not values - nothing to serialize. The exporter already
handled them via its `var` short-circuit and never reached the `unsupported` default, so
the blocker was import-only: `BuildValue` fell to `default:` even though a bound array
needs nothing rebuilt but its name.

For the literal path, `Values` is the runtime view while six typed parallel arrays are
what serializes, and **`SaveChanges()` is what reconciles them**. Skipping it leaves an
array that reads correctly immediately and comes back empty later - a bug a round-trip
test performed in one pass would not catch.

#### The importer was STRICTER THAN THE RUNTIME

The dominant sample failure - 24 of 34 - was `transition targets missing state`. The
source is genuinely dangling:

```
transitions             113533
matches a state exactly 111759
matches nothing           1774     across 1472 of 12049 FSMs  (12%)
case-only mismatches          0
```

`toFsmState` is null on every one, so PlayMaker never resolved them either and simply
never takes those transitions. The game ships them and works.

The code comment had always read *"Reported, not refused"* while the code called
`Problems.Add`, and `Ok` is `Problems.Count == 0` - so it refused, and made 12% of the
game unimportable over content that runs fine. Now a Note, with the transition kept and
its `ToState` string intact so the copy dangles exactly where the source does. **Fidelity
to the source includes its defects.**

> A first reading of the message blamed a case mismatch - `'click'` versus `'Click'`.
> There are ZERO case-only mismatches; the quoted name is the EVENT, not the state. The
> measurement corrected the diagnosis before it reached the code.

### Templates are LINKED when the document asks - and a 220-byte stub builds a door

The importer first refused to ever re-link a template, on the grounds that a templated
FSM rebuilds from its template on Init and would discard everything the document built.
That reasoning was backwards, and the argument against it is decisive:

> If you do not want the link, you simply omit the field - a one-line edit. If the
> importer refuses to link, there is **no way at all** to express the linked case.

One behaviour supports both; the refusal supported one and silently removed the other. It
was the same paternalism this importer already got wrong once, substituting a default "on
safety grounds". **The author decides, and the document is how they say so.**

| `component.template` | result |
|---|---|
| a resolvable name | LINKED - graph governed by the template from its next Init |
| absent or null | self-contained snapshot, immune to any later Init |
| a name this build lacks | **Problem** - never a silent unlinked FSM |

#### The payoff: ship a stub, not a graph

Because a linked FSM rebuilds from its template, the document does not need to carry the
graph **at all**:

```json
{ "schema": 2, "name": "FSM", "startState": null, "description": null,
  "component": { "enabled": true, "template": "doorfsm-new" },
  "events": [], "variables": [], "globalTransitions": [], "states": [] }
```

**220 bytes in; 77 states and 270 actions out** - the complete door brain, re-exporting at
247722 bytes. Against 221085 bytes for the full document, that is a thousandfold
reduction, and it is *better* rather than merely smaller: a stub follows the game's own
template, whereas a full export bakes in the prefab's **71-state stale bake that no live
door in this game runs**.

So the two modes match the two real cases:

- **reuse the game's behaviour** -> stub plus a template link. Tiny, always current,
  requires the host game to have that template.
- **custom behaviour** -> full document, no template. Self-contained, ships in a bundle,
  cannot be overwritten by an Init.

#### Both sides warn, neither blocks

Export logs when the subject is templated: the document captures the TEMPLATE's current
content rather than data stored on the object, and will not follow later changes to it.

Import warns - in `result.Notes` and the log - that a linked graph SUPERSEDES the
document's states, actions and variables on the next Init, and names the escape hatch.
Verified: templated subjects warn on both sides and neither refuses; an untemplated
control stays silent.

> **Byte-identity is the wrong assertion for a LINKED import.** The copy matches the
> TEMPLATE; the document recorded the SOURCE. Where those have drifted the two differ by
> design - the Gift Shop door exports 71 states and comes back 77. It holds only where
> the source's own graph already matches its template, as with `deadendfinder` at 3286
> bytes. Nothing to fix; the assertion just does not apply.

### The COMPONENT tier - and how a one-field exception hid a defect

`template` first went in as a flat top-level key beside the graph's own fields. That was
an exception, not a tier, and it conflated two objects in one namespace. The real cost
was not tidiness: bolting on one field meant nobody asked what ELSE lives on the
component.

The answer was **`enabled`**. It is inherited from `Behaviour`, so a dump filtered to
members DECLARED on `PlayMakerFSM` never showed it - the same filtered-sample mistake
that produced the RawEnum, asset-reference and trigger-flag gaps. **113 components in
this game ship disabled**, and import creates them with `AddComponent`, which is enabled.
Every one would have come back RUNNING.

```json
"component": { "enabled": true, "template": "doorfsm-new" }
```

`enabled` is applied LAST in `Populate`, after actions are installed and saved -
disabling earlier would mean building the rest of the FSM on an already-off component.
The `Fsm`-only overload records `true`, the state a rebuilt component will actually have,
rather than inventing a claim about a source it never saw.

The whole chain was then walked rather than asserted, and the tier is complete:

| level | member | disposition |
|---|---|---|
| `PlayMakerFSM` | `fsm`, `fsmTemplate` | the document; **exported** |
| | `eventHandlerComponentsAdded`, the three delegates | runtime / not serializable |
| `MonoBehaviour` | `useGUILayout` | **inert** - see below |
| `Behaviour` | `enabled` | **exported** |
| `Component` | `tag`, and `Object.name` | passthroughs to the **GameObject**, which the caller owns |
| `Object` | `hideFlags` | editor/serialization metadata; 0 of 12049 non-None |

`useGUILayout` only affects a component that runs `OnGUI`, and **`PlayMakerFSM` declares
no `OnGUI`** - only `Update`. It is inert by construction rather than merely unused here,
so neither it nor `hideFlags` is carried.

Verified with a disabled source as the positive control: `False -> False` preserved and
byte-identical at 8925 bytes, against an enabled control that stays enabled.

> **Byte-identity, third precondition.** A templated source re-exports with
> `component.template: null`, because the copy genuinely has none. Shown to be the ONLY
> difference on two subjects - Gift Shop door identical at 221032 and DeadEndFinder at
> 3275 once that one value is normalised.

### KNOWN INCOMPLETE: the trigger flags are set but nothing listens

`Fsm.handleTriggerEnter` now round-trips. **That is not sufficient, and the earlier
"PRESERVED" verdict was measuring the wrong thing.**

`PlayMakerFSM` declares no `OnTriggerEnter` either. Unity messages reach PlayMaker through
SEPARATE proxy components, and import creates only a `PlayMakerFSM`:

```
source host    PlayMakerFSM · PlayMakerTriggerEnter · PlayMakerTriggerExit
imported host  PlayMakerFSM
proxy present after import = False
```

So an imported trigger-driven FSM carries `handleTriggerEnter = true` and still never
hears `OnTriggerEnter`. 1110 + 1021 FSMs remain effectively inert - now more quietly,
because the flag looks right. Comparing the flag proved the write landed, not that it was
connected to anything, which is exactly the caveat `bridge/NOTES.md` records.

The fix is mechanical rather than another serialization tier. The six message proxies -
`TriggerEnter`, `TriggerExit`, `TriggerStay`, `FixedUpdate`, `LateUpdate`, `MouseEvents` -
all derive from `PlayMakerProxyBase` and are structurally IDENTICAL across 2764
instances: one `TargetFSMs` list plus six delegate slots, no authored configuration, none
disabled. So add-if-absent per true flag, with nothing to serialize and nothing another
FSM on the same host could lose. (`PlayMakerGUI` has real configuration but there is
exactly one, a global singleton, never a per-FSM proxy.)

One unknown to settle when implementing: `TargetFSMs` is non-null on all 2764 instances,
but it has not been shown to SELF-populate. If PlayMaker fills it, `AddComponent` is all
that is needed; if the editor fills it, the importer must add the FSM to the list.

### Schema 2 - the audit's gaps closed

Verified live 2026-08-02, every check carrying a positive control:

```
T1  FSMs containing an unimplemented kind   2775 -> 15      (FsmArray only)
T2  handleTriggerEnter / Exit               True -> True    PRESERVED
T3  FsmState.maxLoopCount                   3 non-default states, 3 preserved
T4  NamedVariable.showInInspector           1 non-default variable, preserved
T5  FsmProperty subject                     imports, byte-identical (24761)
T6  AnimationCurve subject                  imports, byte-identical (38518)
T7  CONTROL Nook rig                        byte-identical (83246)
T7  CONTROL Gift Shop door                  identical except `template` (221032)
```

**`FsmProperty` drove a refactor rather than a special case.** `BuildValue` now takes
`(kind, declaredType, ...)` instead of an `FsmParam`, so FsmProperty's fifteen nested
wrappers rebuild through the SAME path as a top-level parameter - variable binding,
object references, absent markers - rather than a parallel set of builders that would
drift from it. `declaredType` is consulted only by RawEnum, where the field is
authoritative; nested callers pass null because they have no field.

Two interop details that the compiler caught and are worth keeping: a Unity struct boxes
with `BoxIl2CppObject()` and a plain `int` does not - it needs the implicit conversion.
And `FsmState.maxLoopCount` has **no setter at all**, so it is reached by reflection on
its auto-property backing field in both directions.

`AnimationCurve` carries the keyframe WEIGHTS and `weightedMode` explicitly. The 4-argument
`Keyframe` constructor takes tangents only, and the weights silently reset to Unity's 1/3
default - which changes the curve's shape without changing its key count.

#### Byte-identity now has a second precondition: an UNTEMPLATED source

A templated FSM no longer round-trips byte-identically, and that is correct rather than a
regression. The document records `template` as provenance, the import deliberately does
not re-link, so the copy re-exports with `"template": null`. It is not lying - the copy
genuinely has no template.

Confirmed to be the ONLY difference rather than assumed: normalising that single field
makes the Gift Shop door identical at 221032 bytes both ways. Any suite asserting
byte-identity on a templated source must normalise `template`, and must not widen that
exemption to anything else.

Nook's baseline moves 79170 -> 83246, the cost of the settings block and the new
per-state and per-variable keys.

#### Still open: `FsmArray`

15 FSMs, 315 parameters - deliberately not implemented in this pass. Its element storage
is six parallel typed arrays behind private `type`/`objectType` fields, and writing
against them without probing the accessors first is the kind of guess this file exists to
discourage.

### The fidelity audit - what the format does NOT carry

Prompted by the template question, every type the document describes was enumerated
against what the writers actually emit. The answer is that the format was built outward
from what the item pipeline needed and never checked against the object model.

**Byte-identity cannot detect any of this, ever.** Exporter and importer share one blind
spot, so a field NEITHER reads round-trips perfectly. The criterion proves
`export(import(export(x))) == export(x)` - self-consistency of the format, silent about
everything the format ignores. That is precisely why these accumulated: `RawEnum`, the
asset references, and now three more tiers, none of which the suite could have caught.

> A fidelity test must compare the LIVE OBJECT against the rebuilt one, field by field.
> Comparing two documents only ever tests the document.

Every verdict below was taken by round-tripping a subject **that actually sets the
field**. The first pass reported `colorIndex`, `showInInspector` and `isSystemEvent` as
"preserved" - all three were all-default subjects, and all three flipped to LOST once a
real one was used. A field comparison without a positive control is not evidence.

#### Tier 1 - parameters that block import outright

**2775 of 12276 FSMs (22.6%) cannot be imported at all.** One unimplemented kind is a
`Problem`, and one problem tears the whole import down.

| kind | FSMs | params |
|---|---|---|
| `FsmProperty` | 1955 | 8215 |
| `AnimationCurve` | 1083 | 3219 |
| `FsmEnum` | 210 | 1439 |
| `FsmArray` | 16 | 315 |
| `RawColor` | 15 | 26 |

`RawVector2/3`, `RawRect`, `RawQuaternion`, `FunctionCall`, `LayoutOption` and
`FsmTemplateControl` are classified but unused in this game - 0 occurrences each.

#### Tier 2 - silently dropped: import succeeds, behaviour changes

| member | population | verdict |
|---|---|---|
| `Fsm.handleTriggerEnter` | 1110 FSMs | **LOST** - behavioural |
| `Fsm.handleTriggerExit` | 1021 FSMs | **LOST** - behavioural |
| `FsmState.maxLoopCount` | 3880 states | **LOST** - behavioural |
| `NamedVariable.showInInspector` | 6124 vars | **LOST** - template/inspector exposure |
| `FsmState.colorIndex` | 4888 states | **LOST** - cosmetic |
| `PlayMakerFSM.fsmTemplate` | every templated FSM | **LOST** - see above |

The trigger flags are the sharp end: PlayMaker does **not** recompute them from the
actions. Measured on three subjects (`Hole Trigger`, `Camera Target 2`, `Camera Target
3`), every one imported with `ok=True`, produced a byte-identical document, and came back
deaf to `OnTriggerEnter`. A room designer authoring a trigger-driven FSM currently gets a
dead one out of the loader.

#### Tier 3 - checked, and genuinely fine

`FsmStateAction.blocksFinish` (258117 of 258121 actions set it) and `autoName` both
survive - `LoadActions` reconstructs them. And these are **0 across the entire game**, so
there is nothing to lose: `action.name`, `NamedVariable.tooltip`, `networkSync`,
`FsmTransition.linkStyle`, `Fsm.manualUpdate`, `Fsm.maxLoopCount`, `locked`, `watermark`,
`outputVariables`, and every collision handler.

#### Untested

Recorded rather than assumed: `FsmEvent.isSystemEvent` (9550 - its subject was blocked by
`FsmProperty`), `Fsm.RestartOnEnable` (883 set it False), `FsmState.HandlesOnEvent` (4),
`isBreakpoint` (17), `hideUnused` (15), `FsmTransition.colorIndex` (10),
`outVariableIndices` (49), `_defaultVariableValues` (1), `FsmVariables.categories`.

### Templates are NOT handled, and byte-identity has a precondition

**`PlayMakerFSM.FsmTemplate` is not exported, not imported, and not represented.**
`FsmTemplate` appears in the codebase only as an action *parameter* kind
(`FsmTemplateControl`); the component's own template field is untouched. Measured:

```
SOURCE    Dining Room(Clone) door   states=77   FsmTemplate='doorfsm-new'
IMPORTED  same document             states=77   FsmTemplate=<null>
```

What this means is better than it sounds, and worth being deliberate about rather than
leaving as an accident. A templated FSM **rebuilds from its template on Init**, so:

- the export captures the **template's** content, because that is what the live component
  holds - the document describes what runs, which is right;
- the import produces a **baked, self-contained snapshot with no template link**, which is
  what a shipped room needs, since a custom bundle cannot supply `doorfsm-new`;
- and an untemplated FSM **cannot be overwritten by a later Init**, so imported FSMs are
  immune to the rebuild that makes runtime edits to templated FSMs precarious.

The gap is that the difference is **unexpressible**. By the same standard applied to the
`absent` wrapper - a format that cannot state a difference cannot round-trip it - the
document should carry the template it came from, even if the importer keeps declining to
re-link. Re-linking must never become the default: assigning a template to an imported
component would hand the graph back to the template on the next Init and discard
everything the document said.

### Byte-identity only holds for FSMs that have NEVER RUN

Every acceptance subject so far - Nook's rig, the Gift Shop door prefab - is an asset. A
**running** FSM does not round-trip byte-exact, and that is not a failure:

```
live Dining Room door -> import -> re-export     237410 vs 237423 bytes, 11 params differ
  Lock Check/ArrayListContains  variable  var='target tile'  int: 0 -> 11
  State 8/ArrayListAdd          variable  var='me'           objectRef: null -> "owner"
```

Every one is an `FsmVar` cached slot with `useVariable: true`, and in every case the
round trip made the cache **agree with the variable it names** - the document declares
`target tile = 11` on both sides. The source was carrying stale caches because it had
been running; the imported copy is freshly resolved by the mandatory reload. The action
reads the variable, not the cache, so the copy is semantically identical and strictly
less stale.

> State the precondition when claiming byte-identity: it is a property of **unrun**
> FSMs. Asserting it of a live subject would fail for a reason that is not a defect.

### Asset references - the gap that was filed as "small"

Both bullets that used to sit here were wrong, and wrongly sized:

> - `FsmObject` / `FsmMaterial` / `FsmTexture` **rebuild** on import. Each needs its own
>   typed constructor; **no measured FSM has required one**, so they report rather than
>   guess.
> - Materials and textures have no transform, so `asset:<name>` is their only identity
>   and **two could collide**.

Nothing had been measured. **7229 of the 9942 non-null object references in the game -
73% - could not import**, and the collisions were not hypothetical.

The deeper of the two faults was in `Encode`, not in the missing rebuild. An asset with
no transform fell through to `asset:<name>`, and the `asset:` READER matches a transform
PATH against `Resources.FindObjectsOfTypeAll<Transform>()`. An AudioClip cannot appear in
that population. The encoding was not weak, it was addressed to the wrong index - so
every one of these references was unresolvable by construction, and no amount of care on
the reader's side would have helped.

`uobj:<TypeFullName>:<name>` replaces it, resolving through
`Resources.FindObjectsOfTypeAll(type)`. Split on the FIRST colon: a type name never
contains one, an asset name might. A separate scheme rather than a smarter `asset:`
reader, because the two search different populations and the prefix is what tells the
importer which.

Identity strength is per-type, and measured rather than assumed:

| type | refs | resolve uniquely | ambiguous |
|---|---|---|---|
| AudioClip | 3036 | 3033 | 3 |
| Material | 2879 | 2839 | 40 |
| Mesh | 752 | 374 | **378** |
| Texture2D | 415 | 24 | **391** |
| ActionButtonPairData | 121 | 121 | 0 |
| AudioMixer | 26 | 26 | 0 |

**6417 of 7229 resolve; 812 are refused.** Refused, never first-wins - `Letter A` names
two Meshes and `Outline` two Materials, and picking one would wire an FSM to a plausible
wrong asset that nothing downstream would catch. Texture2D is bad enough (24 of 415)
that a document relying on one should expect refusal; bundle provenance is the real fix
there and belongs to the manifest layer, not to `FsmRef`.

**`NOT FOUND` was 0 for every type**, which is what makes the scheme viable at all: an
asset an FSM holds a live reference to is by definition loaded, so it is in the
population when another document asks for it by name.

`copyTo` is refused on an asset reference rather than ignored. The general path would
clone the AudioClip, fail to find a transform on the clone, report a confusing error and
leave the duplicate behind.

Verified on a stock door: 3 FSMs, all byte-identical (211069, 21148, 2007), the three
AudioClip refs resolving to the **same instance IDs** as the originals rather than
merely the same names, Nook's rig unaffected at 79170 as a control, and an FSM
referencing the ambiguous `Outline` Material **refused** - without that last one, the
successes would not distinguish resolution from guessing.

### What the item pipeline actually needs — measured, not assumed

Mapping Nook's rig showed every reference is one of exactly two kinds, pairing
one-to-one: `pool:Pickup/KEY A` is the item to spawn, `asset:<room>/…/KEY A SPWN` is
the placement marker. Everything else the rig touches — inventories, Luck Calculator,
Metal Detection, Room Text — it reaches at runtime through two PlayMaker GLOBALS
(`Global Manager`, `Global Persistent`).

**So a room prefab needs no wiring to the item system at all.** A custom room needs
only: the rig FSM plus a `Room Pickups` proxy on the same node, `<ITEM> SPWN` markers
as children, and something to send `Begin`. That last one is the sole remaining
blocker and is a game-side question, not an FSM-support one.

`copyTo` is therefore NOT on the item pipeline's critical path. Its case is porting
functional machinery — Nook's `Servant Spread` and `Metal Drops` sub-rigs are the
shape of it. A copied placement marker arrives carrying its source room's coordinates,
so `copyTo` is not a placement mechanism by itself; the expected pattern is copy then
fix up, with the caller repositioning the copy immediately after import.

---

## What is already established

Not to be re-derived:

- The graph is plain serialized data, readable and writable by reflection at every level.
- **Every PlayMaker type constructs from code** — `Fsm`, `FsmState(fsm)`, `FsmTransition`,
  `FsmEvent(name)`, and any concrete action. The IL2CPP constructor wall is confined to
  `UnityEngine.Object` subclasses.
- `GetFields(Instance|Public|NonPublic)` reaches private members; `Unbox<T>()` is
  mandatory for primitives coming back from reflection.
- **The ordering rule.** `Fsm.Init` runs when `PlayMakerFSM.Fsm` is assigned — active
  state is irrelevant — and calls `LoadActions()` unconditionally, rebuilding `actions[]`
  from `actionData`. Actions must be installed *after* attach, then persisted with
  `FsmState.SaveActions()`.
- `ActionsLoaded` is not a guard; it derives from `actions != null` and reads `True` on
  both sides of a wipe.
- `FsmStateAction.Reset()` is not an initialiser. `Init(state)` sets `State`/`Fsm` but not
  `Owner`; a real `Fsm.Init` sets all three.
- Authoring on an inactive host is safe and complete, and on a template it is the only
  route that reaches future clones. `Instantiate` remaps in-hierarchy references.

## Prior art, and what it changes

Surveyed 2026-08-01; details and licence table in
[`games/_shared/playmaker.md`](../../Documents/UnityExplorerClaude/games/_shared/playmaker.md).

**FSMs are not runtime-only.** The graph is serialized MonoBehaviour data in scenes,
prefabs and bundles, and offline viewers have existed for years — `FSMExpress` (current,
with a Silksong branch, i.e. IL2CPP/Unity 6), its predecessors, and runtime helper
libraries `HK.Core.FsmUtil` (MIT) and `Silksong.FsmUtil` (EUPL-1.2).

Three things follow:

1. **Phase 5 is easier than scoped.** `ActionData` has two encodings, and on **v2** the
   `byteData` blob is bypassed entirely — a parameter index is an index into the parallel
   typed lists. Our own states serialize as v2 (`fsmGameObjectParams=3`,
   `fsmStringParams=1` for a 3-object/1-string action), so parameter decoding is lookups,
   not binary parsing. Use `ActionData.UsesDataVersion2()` to discriminate.
2. **Phase 2 has a reference implementation to read.** `FsmUtil` covers much of the
   get/add/remove surface. Worth a day before writing it.
3. **Nothing implements a lossless JSON round trip.** Goals 5 and 6 are unbuilt
   elsewhere, so there is nothing to port and the reversibility problem is ours.

### Why JSON is still the primary goal

An offline reader and a JSON round trip solve **different problems**, and the reader does
not subsume the exporter:

- **JSON export/import is an AUTHORING format.** The point is that someone builds an FSM
  in a room in the Unity editor and ports it into the game. That needs a format we can
  *write back*, and no existing tool imports.
- **An offline direct reader is a follow-up, and its real value is verification.** The
  project's standing rule is that a tool confirming its own output proves little. A
  second, independent reader turns `export → import → export` self-consistency into a
  genuine cross-check against ground truth.

So: JSON first, reader second. The reader is not on the critical path.

### DECIDED: build from scratch, borrow nothing

**We copy no third-party code, so no licence decision is forced.** Recorded because the
alternative was considered and rejected on merit, not overlooked.

`FsmUtil`'s documented surface is four thin wrappers over the same arrays we already
manipulate — `GetState(name)`, `AddAction`, `InsertAction`, `RemoveAction` — plus
variable access that calls **PlayMaker's own** `FsmVariables.FindFsmFloat`. There is no
hidden machinery to inherit, and three reasons copying would cost more than it saves:

1. **Hollow Knight is Mono; we are IL2CPP.** Their plain `FsmStateAction[]` and direct
   type references become `Il2CppReferenceArray<T>`, `TryCast<T>`, `Unbox<T>` and the
   binding-gap workarounds here. Every line would be rewritten.
2. **Their model is the opposite of ours, on exactly the hard part.** They edit a LIVE,
   already-initialised FSM and re-apply on every scene load, so they never meet
   `Fsm.Init` clearing `actions[]` and never need `SaveActions()`. Our durable-template
   model is what forced that discovery. Their code could not have taught us the thing
   that cost the most.
3. **They modify existing FSMs; we build from nothing**, and neither has a JSON round
   trip. The two goals with real design content have no prior art at all.

**Taken as ideas, not code** (free of any licence): the operation checklist and by-name
convenience overloads as an ergonomics cue, naming that will feel familiar to modders
arriving from HK/Silksong, and one concrete technical prompt — **`FsmVariables` already
ships PlayMaker's own finders**, so enumerate its method surface at Phase 1 before
writing accessors that already exist.

**Consequences.** The clean-room position on the unlicensed viewers is free: we need
their *output* as an optional cross-check, never their source. EUPL-1.2 never comes near
the project. And the licence question stays open until something actually requires it.

For reference, the status if that ever changes:

| source | licence | what it would permit |
|---|---|---|
| FSMExpress / FSMViewAvalonia / HollowKnightFSMView | **none declared** | run as a tool freely; **no copying at all** — no licence means all rights reserved |
| HK.Core.FsmUtil | **MIT** | copying with attribution and licence retention |
| Silksong.FsmUtil | **EUPL-1.2** | copyleft; propagates to the combined work |

> **Still true and still unsettled: BluePrinceAPI has no LICENCE file** (only `bridge/`
> in the research repo does, GPL-3.0 only). That is independent of the borrowing
> question — it is about whether *others* may use this API, and for a project whose whole
> purpose is that people build mods against it, no licence means no permission to use,
> copy or distribute. Deferred by policy, not resolved; it becomes urgent at first
> release rather than at Phase 1.
>
> Keep Bridge's GPL-3.0 out of this project regardless. Ingesting GPL-3 code would make
> the API GPL-3, which is the wrong licence for a library other mods link against.

## Principles

1. **Persist-on-write.** Any mutation reaching `actions[]` is provisional until
   `SaveActions()`. A single choke point should own this so no call site can forget.
2. **Inactive by default.** Mutating a running FSM is a diagnostic technique, not a
   shipping one. The API should refuse, or loudly warn, on a started FSM.
3. **Read back, always.** Silent failure is this game's dominant mode — three separate
   passes produced "it doesn't work" conclusions from unverified writes. Every mutating
   call verifies and reports.
4. **Never silently drop.** An unresolvable reference or unsupported parameter is a
   reported failure or an explicit opaque placeholder — never an omitted field.

---

## Phase 0 — Foundations  ✅ DONE

Everything else assumes these. Small, and pure plumbing.

**0.1 Parameter taxonomy.** `ActionData` enumerates exactly what PlayMaker can
serialize, and it is the authoritative list for both the accessor layer and the JSON
schema:

```
string · fsmFloat · fsmInt · fsmBool · fsmVector2 · fsmVector3 · fsmColor · fsmRect
fsmQuaternion · fsmString · fsmObject · fsmGameObject · fsmOwnerDefault · fsmEnum
fsmVar · fsmArray · fsmProperty · fsmEventTarget · fsmTemplateControl · functionCall
animationCurve · layoutOption · unityObject   (+ fsmMaterial / fsmTexture accessors)
```

Split these into three bands up front, because they have different costs and the split
decides the shape of every later phase:

- **Value types** (`int`, `float`, `bool`, `string`, `Vector2/3`, `Color`, `Rect`,
  `Quaternion`, enum) — trivial in every phase.
- **Object references** (`GameObject`, `Object`, `Material`, `Texture`) — trivial to
  read/write in memory, and **the hard problem for JSON** (Phase 5).
- **Exotic** (`FsmVar`, `FsmArray`, `FsmProperty`, `FunctionCall`, `FsmTemplateControl`,
  `LayoutOption`, `AnimationCurve`, `FsmEventTarget`) — rare, structurally nested. Plan
  an opaque escape hatch rather than blocking on them.

**0.2 Accessor layer.** One place that gets/sets any field on any FSM object by
reflection, handling `Unbox<T>`, the `Fsm*` wrapper indirection, and the
literal-vs-variable distinction (`NamedVariable.Name` empty = literal; non-empty =
reference to an FSM variable).

**0.3 Commit/verify helper.** `Commit(fsm)` — calls `SaveActions()` on affected states,
re-reads, reports. Principle 1 lives here.

**0.4 Guard.** Detect a started/running FSM and refuse or warn.

---

## Phase 1 — Scalar fields: read, write, replace  *(goal 1)*  ✅ DONE

The easiest tier: no array surgery, no referential integrity.

| target | fields |
|---|---|
| `Fsm` | `name`, `StartState`, `description`, `docUrl`, `maxLoopCount`, the handler flags |
| `FsmState` | `Name`, `Description`, `ColorIndex`, `IsSequence`, `Position` |
| `FsmStateAction` | `Name`, `Enabled`, `IsOpen`, `BlocksFinish` |
| `FsmTransition` | `EventName`, `ToState` |
| variables | each `NamedVariable`'s `Name`, `Value`, `UseVariable` |
| action parameters | the `.Value` inside each `Fsm*` wrapper |

**"Replacement"** means swapping the wrapper object itself, not just its value — which is
also how a parameter is switched between a literal and a variable reference. Worth
treating as a first-class operation rather than an afterthought.

**Hazards.** Writing `Fsm.StartState` to a name no state has is a silent break. Action
parameter writes need `Commit`. Renaming a variable orphans every parameter referencing
it by name — Phase 1 should *detect and report* this, with repair arriving in Phase 2.

**Done when** every field above round-trips through a read-back on a real FSM, and the
orphan-reference case is reported rather than silently accepted.

---

## Phase 2 — Array elements: read, remove, insert, replace  *(goal 2)*  ✅ DONE

Harder for one reason: **referential integrity**, not the array mechanics.

Targets: `fsm.states`, `state.actions`, `state.transitions`, `fsm.events`,
`fsm.globalTransitions`, and each typed array inside `FsmVariables`.

**Mechanics are uniform and dull.** `Il2CppReferenceArray<T>` is fixed-size, so every
operation is allocate-copy-assign. One generic helper covers all of them.

**Integrity is the real work.** Each removal or insertion can invalidate something else:

| operation | what breaks |
|---|---|
| remove a state | transitions whose `ToState` names it; `Fsm.StartState`; the cached `toFsmState` |
| remove an event | transitions referencing it; `SendEvent`-family action parameters |
| remove a variable | every action parameter bound to it by name |
| insert/replace an action | `actionData` is now stale — `Commit` required |
| replace a state | the action back-references and the `fsm` field on the new state |

**Design call to make early:** does the API *refuse* an operation that would break a
reference, *cascade* the repair, or *report* and proceed? A `policy` argument is probably
right, defaulting to refuse — the failure modes here are all silent at runtime.

**Done when** each op works on each array type, and a deliberate integrity-violating
call on each row of the table above is caught. That table doubles as the test matrix.

---

## Phase 3 — Whole arrays: read, replace, copy across FSMs  *(goal 3)*  ✅ DONE

Read and replace are trivial once Phase 2 exists. **Cross-FSM copy is the new problem**,
and it is about ownership rather than data.

- `FsmState` holds a back-reference to its owning `Fsm`; actions hold `Fsm`, `State` and
  `Owner`. Copying a state into another FSM means re-parenting all of it, not just
  moving the array element.
- **`FsmState.CopyActionData(FsmState)` and `ActionData.Copy()` already exist** and are
  the obvious first thing to evaluate — the engine may hand us most of this. *Unverified;
  check before writing a deep-copier.*
- Deep vs shallow must be explicit. A shallow array copy leaves two FSMs sharing action
  instances, so editing one silently edits the other. Default to deep.
- Copying variables between FSMs is comparatively safe; copying *states* drags
  transitions and events along, so the sane unit of copy may be "state + its event
  closure", not a bare state.

**Done when** a state with actions can be copied into a different FSM on a different
GameObject and runs there, and a sentinel write to the copy leaves the original
untouched. (That control matters — the same one settled per-instance FSM data for doors.)

---

## Phase 4 — FSM lifecycle: create, destroy, clone, copy  *(goal 4)*  ✅ DONE

Creation is **done and proven**. The rest is mostly composition of Phases 2–3.

- **Create** — established recipe; formalise it as `FsmBuilder`.
- **Destroy** — `DestroyImmediate` on the component. Open questions worth checking
  before shipping: delayed events, `subFsmList`/`host`/`rootFsm` links, and whether a
  running FSM needs `StopAndReset()` first.
- **Clone** — deep-copy a whole `Fsm` onto a new component. Two candidate routes:
  compose Phase 3 copies, or round-trip through Phase 5/6 JSON. **The JSON route is
  strictly better if it works**, because it makes export/import self-testing — clone
  correctness and round-trip fidelity become the same property. Prefer it, and keep the
  direct copier only if JSON proves lossy.
- **Copy onto another host** — clone plus reference re-resolution, which is where
  in-hierarchy references need rebasing. `Instantiate` gets this free; a manual copy does
  not, and that asymmetry is the main hazard in this phase.

---

## Phase 5 — JSON export  *(goal 5)*  ✅ DONE

The first genuinely hard phase. Requirement is **reversibility**, not readability, and
where they conflict reversibility wins.

**5.1 Structural schema** mirrors the graph — fsm → states → actions → parameters, plus
events, globalTransitions and variables. Mechanical.

> **CENSUS, 2026-08-01 — 1500 FSMs, 48022 actions, 247527 parameters.** Measured
> before designing the schema, and it moved two decisions. Numbers below are from
> that sweep unless stated.
>
> | band | count | share |
> |---|---|---|
> | Value | 193175 | 78% |
> | ObjectRef | 46564 | 19% |
> | Exotic | 7780 | 3.1% |
> | Unknown | 8 | — |
>
> **Literal vs variable-bound: 97819 literal, 23745 bound — one parameter in five is
> a REFERENCE.** Flattening those into their current values would silently freeze a
> fifth of every FSM's dynamic behaviour, so the distinction is load-bearing rather
> than a nicety.
>
> **Where `FsmGameObject` references point** (12771 unset, 3460 set):
>
> | target | count | share of set |
> |---|---|---|
> | elsewhere in the scene | 1675 | 48% |
> | a descendant of the owner | 1354 | 39% |
> | the owner itself | 283 | 8% |
> | an ancestor of the owner | 148 | 4% |
> | no transform (pure asset) | 0 | — |
>
> **In-hierarchy is only about half.** The proposed order below put it first as "the
> common case" and that is wrong — it is 52%, near a coin flip. The other half is
> dominated by POOLED PREFABS: the sampled targets are `KEY D`, `KEY E`, `COMPASS`,
> `TREASURE MAP` and `DeadEnd1`, i.e. exactly the `Pickup:KEY A` scheme. That scheme
> is not a fallback, it is co-equal, and it must be as well built as the path one.
>
> **The exotic band is not what it looked like:**
>
> | type | fields | verdict |
> |---|---|---|
> | `FsmEventTarget` | 4303 | **common — decode properly** |
> | `FsmVar` | 2953 | **common — decode properly** |
> | `FsmProperty` | 324 | rare — blob |
> | `AnimationCurve` | 198 | rare — blob |
> | `FsmArray` | 2 | rare — blob |
> | `FunctionCall`, `FsmTemplateControl`, `LayoutOption` | **0** | absent in this game |
>
> Those two are 93% of the band, and both turn out to be structurally trivial:
>
> ```
> FsmEventTarget : EventTarget target · FsmBool excludeSelf · FsmOwnerDefault gameObject
>                  FsmString fsmName · FsmBool sendToChildren · PlayMakerFSM fsmComponent
> FsmVar         : string variableName/objectType · bool useVariable · float/int/bool/string
>                  /Vector4 values · Object objectReference · FsmArray arrayValue
> ```
>
> Flat structs of primitives plus one object reference each. **The opaque-blob plan
> is unnecessary for the two that actually matter** and stays only for the genuinely
> rare three.
>
> Two structural facts the schema must handle, both found here: `FsmEventTarget`
> NESTS an `FsmOwnerDefault` (so wrappers contain wrappers), and it holds a
> `PlayMakerFSM` — a reference to a COMPONENT, not a GameObject, which is a
> reference category the proposed order did not cover.
>
> **The 8 unknowns were `UnityEngine.Camera` on `CutToCamera.camera`** — a bare Unity
> object with no PlayMaker wrapper. Phase 0's 400-FSM sweep reported zero unknowns,
> which is how a taxonomy gap hides: a clean small sample is indistinguishable from
> complete coverage. Fixed by matching the `UnityEngine.Object` FAMILY via the base
> chain rather than by name, since no list of Unity types could be complete.

**5.2 The hard problem: object references.** A `GameObject`, `Material` or `Texture`
cannot be written as a value, and this is what decides whether the format is genuinely
reversible.

> **AMBIGUITY CENSUS, 2026-08-01.** Both proposed schemes assumed they identify
> something uniquely. Measured:
>
> **Transform paths are unambiguous where they apply.** 377 scene roots with 377
> distinct names — zero collisions — and zero same-named siblings anywhere along the
> paths of the 1772 non-root targets. Unity permits duplicate sibling names and this
> game does not use them.
>
> **But 43% of references do not point at scene objects at all.** Of 1317 root-level
> targets, **2** belong to a scene and **1315 are prefab ASSETS** — `DeadEnd1`,
> `KEY D`, `KEY E`. For those a transform path is not ambiguous, it is meaningless.
>
> **Component references need one tiebreak.** Of 11999 objects carrying an FSM, 48
> carry more than one and **14 have two sharing a name** (0.12%) — always the
> PlayMaker default `'FSM'`, on `_Lights` and `ROOM TROPHY SPWN`. Max on any object
> is 2.
>
> *Correction worth recording: the first pass reported "all 3089 paths unique". It
> had counted the 1317 root-level targets as clean without checking them — the loop
> broke on a null parent before the sibling test. 43% of the population waved through
> by the shape of the code rather than by evidence.*

**Step 0 is a discriminator, not a fallback.** Ask `scene.IsValid()` on the target
first: it decides which FAMILY of identity applies, and it is cheap and decisive.
Getting this wrong means emitting a path for an asset, which resolves to nothing.

Revised resolution order, with measured shares:

| # | scheme | applies to | share |
|---|---|---|---|
| 1 | **Asset identity** — pool name + prefab name (`Pickup:KEY A`), or `bundle:asset` | not in a scene | **~43%** |
| 2 | **Relative path** from the FSM's owner | scene object, in-hierarchy | ~30% |
| 3 | **Absolute scene path** | scene object, elsewhere | ~27% |
| 4 | **Explicit null + recorded reason** | unresolvable | — |

Asset identity is **first and co-equal in importance**, not a fallback — the original
ordering had it third behind in-hierarchy paths, which cover half of the scene cases
and none of the asset ones.

**Component references** (`PlayMakerFSM`, e.g. `FsmEventTarget.fsmComponent`) encode
as *object reference + FSM name + ordinal among same-named FSMs on that object*. The
ordinal is needed by 0.12% of cases and costs one integer, so it is always emitted
rather than conditionally.

Every reference records *which* scheme resolved it, so an importer can fail precisely
instead of guessing.

**5.3 Literal vs variable.** A parameter with a non-empty `Name` references a variable;
the JSON must preserve the distinction, not flatten to the current value.

**5.4 Exotic parameters.** `FsmVar`, `FsmArray`, `FsmProperty`, `FunctionCall`,
`FsmTemplateControl` are nested structures. Encode what is understood; otherwise emit an
opaque blob flagged `unsupported` that import can restore verbatim. **An FSM containing
one must still round-trip**, even if the field is not human-editable.

**5.5 Acceptance criterion.** `export → import → export` produces byte-identical JSON,
over a corpus of real game FSMs (a trivial one, Nook's 26-state rig, a Luck-Calculator-
sized graph, and one with each exotic parameter). Anything less is not reversible, and
the corpus is the deliverable as much as the code.

Note the limit of that test: it proves **self-consistency**, not correctness. An
exporter that misreads a field the same way twice passes it. Cross-checking the same FSM
against an independent offline viewer is what closes that gap — the argument for the
follow-up reader, and the reason it is worth building even though nothing depends on it.

---

## Phase 6 — JSON import  *(goal 6)*  ✅ DONE

Depends on everything above. Mostly ordering discipline.

**Multi-pass, because the graph is cyclic:**

1. Create the `Fsm` shell and all `FsmState`s by name — so transitions have something to
   resolve against.
2. Create/resolve events; wire transitions and globalTransitions.
3. Build variables.
4. Attach to the host — **`Fsm.Init` runs here and clears actions**.
5. Install actions, resolve their references, wire `Init(state)` + `Owner`.
6. `SaveActions()`.
7. Read back and verify against the source JSON.

Steps 4–6 are the ordering rule; the importer is the one place it must be impossible to
get wrong.

**Failure policy.** A partially-imported FSM is worse than none — it looks installed and
misbehaves. Build into a detached graph and attach only on full success, or tear down on
failure.

**Reference resolution** is the mirror of 5.2 and needs the same precision: report which
scheme was attempted and why it failed, per reference.

---

## Cross-cutting

- **Validation** — a `Validate(fsm)` mirroring `RoomValidator`: start state exists,
  transitions resolve, no orphaned variable references, no null actions, `actionData`
  consistent with `actions[]`. Cheap once Phase 2's integrity table exists.
- **Diagnostics** — every mutation reports before/after. Non-negotiable given the silent
  failure record.
- **Test suite with negative controls** — the room validator suite is the model, and it
  caught real errors every time. Each integrity rule needs a case that *should* fail and
  one that *should not*.

## Open decisions

- ~~**Where does this live?**~~ **DECIDED: inside BluePrinceAPI**, namespace and all,
  with `Fsm/` as an organising folder like `Rooms/`. Phase 0 shipped briefly in a
  separate `PlayMakerKit` namespace on portability grounds; that was wrong. A namespace
  inside one assembly buys no portability — real separability needs its own project — so
  it carried the cost of a split with none of the benefit, and the split was already
  violated by `FsmCommit`/`FsmGuard` logging through `BluePrinceAPI.Plugin`. The
  documentation split it was copied from works because those files have different
  readers; code in one assembly has one. If a second PlayMaker game ever appears,
  extracting it then — with a real second consumer to shape the boundary — beats guessing
  the boundary now.
- ~~**Our JSON schema or PlayMaker-editor-compatible?**~~ **DECIDED: ours.** Shipped,
  and it round-trips real content byte-identically. Compatibility was never priced
  because no consumer asked for it.
- ~~**Integrity policy default**~~ **DECIDED: refuse, with an explicit override** that
  proceeds and leaves the reference hanging. `FsmIntegrityPolicy {Refuse, Force}`.
- ~~**Reference encoding**~~ **DECIDED:** `owner`, `abs:`, `pool:`, `asset:`,
  `unresolved:`, each with an optional `copyTo`. No name-only matching anywhere — a
  path that does not resolve exactly, or resolves more than once, warns and skips.
  Every leniency tried here became a false-positive generator; three separate bugs of
  that shape were shipped and caught before the rule was adopted.
- **Do we need `FsmTemplate` support?** Still deferred; it did not resolve in eval, and
  nothing built since has needed it.

## Phase 7 (follow-up) — Offline direct reader

Not on the critical path, and deliberately last. Reads FSMs straight from the game's
asset files with no game running.

**Its value is verification, not capability** — see 5.5. A secondary benefit is that it
works on assets we cannot easily reach live.

Known obstacles, none investigated yet:
- IL2CPP builds strip type trees, so MonoBehaviour deserialization needs reconstructed
  type information (the usual route is Il2CppDumper output feeding an asset tool). Our
  existing UnityPy workflow in `research/extracting-game-assets-offline.md` handled
  textures, which need no type tree — FSMs are a strictly harder case.
- v1 vs v2 `ActionData` must both be handled if any stock FSM turns out to be v1.
- Whether `FSMExpress` already opens Blue Prince's assets is **unverified**, and worth
  ten minutes before writing anything: if it does, the verification benefit is available
  immediately with no code at all.

## Explicitly deferred

- **Defining new action *classes*** — needs `ClassInjector.RegisterTypeInIl2Cpp`, a
  different capability with its own risks. Everything here uses *existing* action types.
- **Editor-only concerns** — `InitEditorData`, layout/`Position`/`ColorIndex` fidelity
  beyond round-tripping the values.
- **Sub-FSMs** (`host`, `rootFsm`, `subFsmList`) until something needs them.

## Note on sequencing vs the item goal

**Item support was never blocked by any of this.** A guaranteed item spawn already
worked end to end from a hand-built FSM before Phase 1 landed. Phases 2–6 are the
general capability, built deliberately rather than as the minimum for items — stated
plainly at the time so a slip in Phase 5 would never be mistaken for a slip in item
support, and worth keeping now that it reads as a prediction that held.

**What remains for items is not FSM work.** The rig is fully expressible in JSON and
self-bootstraps its outside world from PlayMaker globals. The open question is who
sends `Begin` to a room the API built. That is a game-integration question and it
belongs to the item roadmap, not here.
