# Tests

These are **not** a compiled test project. They exercise a live game through the Bridge
plugin's `eval` op, because that is the only place a `PlayMakerFSM` can actually be built,
imported and read back.

## Running

**`jsontest` is the exception** — it needs no game and no Unity, and is an ordinary
console project:

```bash
dotnet run --project tests/jsontest
```

It compiles `BpJson.cs` **out of the Unity project rather than copying it**, because a
copy would drift and the point is to test the file the editor ships. That path comes from
`UnityProjectDir` in `Directory.Build.props`, overridable with `-p:` like `GameDir`.
It is deliberately **not in the solution**: it would fail to build on a machine without
the authoring project, and that must never be able to break the plugin build or a deploy.

Everything else needs the game. The game must be running **and focused** — Unity stops ticking unfocused and the
main-thread dispatcher stops draining, so a hang here usually means the window lost focus
rather than that anything is wrong.

Send the file's contents through Bridge's `eval` op. The suite returns a single string;
split it on `|` for one line per check. It ends with either `ALL CHECKS PASSED` or
`FAILURES: n` followed by one line per failure.

The suite needs only the **`BluePrinceAPI Room Templates`** holder to exist. It creates
its own bare host object under it and destroys that at the end, so it depends on no
fixture room. It also cleans up per check: every component it adds is destroyed before
the next one runs.

> It used to borrow `scratch_room`, which was wrong in two ways. It tied the suite to a
> test room's continued existence — and `wipe(host)` destroys every PlayMaker component
> on the host, so aiming it at a real room would have deleted that room's FSMs.
> `example_room` now carries 11.

## What is here

| file | covers |
|---|---|
| `fsm_regression.cs` | FSM export/import round-trip: coverage, proxies, `enabled`, template link, byte-identity control |
| `jsontest/` | `BpJson`: byte-identical round-trip over 8 real documents, the distinctions a typed model loses, and structural insert/remove |

**Why `jsontest` earns its place.** Byte-identity is a property nothing else in the
pipeline checks — the exporter copies FSM documents verbatim, so a splicing bug would
ship silently and only surface as a diff nobody was looking at. And every structural
failure mode produces a document that still *parses*: a stranded comma, a reflowed
container, a dropped trailing newline. Parsing the result proves nothing, so the
assertions are exact text.

It has already earned it twice, both on the same change. Rebuilding a container from one
representative separator reflowed any container with irregular whitespace; and emitting
only the root's span dropped the trailing newline every document ends with, on any edit.
Neither is visible without comparing bytes.

## Why it looks like this

Until 2026-08-02 there was no suite in the repo at all — verification lived in scratchpad
snippets that died with the session, so each pass re-derived its own checks and nothing
accumulated. Every check in `fsm_regression.cs` exists because a specific bug shipped.

**Byte-identity does most of the work.** Export, import, re-export, compare: that polices
every field the format carries, which is why the suite does not separately re-verify
`maxLoopCount`, `showInInspector`, the settings block or the enum and asset encodings.
Drop any of them in a refactor and R6 goes red by itself.

**R3–R5 exist because byte-identity is blind to exactly three things:**

- **Unity message proxies.** They live on the GameObject and are deliberately not in the
  document, since PlayMaker owns them. `AddEventHandlerComponents()` could regress and the
  document would still round-trip perfectly.
- **`component.enabled`**, on any subject that happens to be enabled anyway.
- **the template link**, which is excluded from byte-identity by design — a linked copy
  matches the *template*, while the document recorded the *source*.

**Subjects are pinned by the property under test, never taken first-come.** R3 requires an
*untemplated* trigger FSM: `SetFsmTemplate` triggers an Init that wires handlers, so a
templated subject passes that check whether or not the code works. It did exactly that
once, passing before the fix existed.

## What no test here can catch

If the **exporter** loses a field, the importer reads back the same wrong thing and every
check agrees — that is how `RawEnum` survived six phases and 4248 unexportable FSMs. The
defence is a periodic audit of the object model against the format (see
[`../FSM-SUPPORT.md`](../FSM-SUPPORT.md), *The fidelity audit*), repeated when the game
updates. That is a review, not a test, and it is the one that has found the most.
