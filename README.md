# BluePrinceAPI

A BepInEx 6 IL2CPP plugin that lets a mod add custom rooms to
[Blue Prince](https://store.steampowered.com/app/1569580/Blue_Prince/), and read,
edit and install the game's PlayMaker FSMs.

> **Published to be read, not to be supported.** This is a working tool the author
> uses, shared so the approach is inspectable. There is no release, no versioning
> promise, and no commitment to answer issues. It will break when the game updates.

Companion Unity tooling for authoring rooms:
[blueprince-roomtools](https://github.com/cecilarmitais/blueprince-roomtools).

## What it does

**Rooms.** Register a room from an AssetBundle or synthesise one at runtime, and it
is registered across all four layers the game's drafting system reads, offered in the
draft, and placed. `RoomApi` is the entry point.

**FSMs.** `FsmTools` exports a live PlayMaker FSM to JSON, imports one back, and
installs it on an object. The JSON is a faithful round trip, including the
distinctions a typed model would lose — a missing wrapper is not the same as a
wrapper holding null, and both are preserved.

**Authoring data.** On first launch it writes an FSM action catalogue into its own
plugin folder for the Unity package to read. See below.

## Building

Requires the game, because the project references assemblies out of your install.

```
dotnet build BluePrinceAPI.sln -c Debug
```

`GameDir` defaults to the usual Steam path. Override it for one build with
`-p:GameDir="D:\Games\Blue Prince"`, or set it once in a `Local.props` beside
`Directory.Build.props` — that file is gitignored and is where per-machine paths
belong.

Deploy with `deploy.ps1` rather than by hand. It refuses to copy over a newer build,
refuses while the game holds the DLL, and checks that deployed bundles match what the
exporter last wrote — every one of those guards exists because the corresponding
mistake was made.

## The action catalogue is generated, not shipped

The Unity package's action picker needs the field lists of 1749 PlayMaker action
types. That is derived from a commercial asset, so **this repository does not contain
it**. Instead the plugin writes it from your own installed game on first launch:

- `BepInEx/plugins/BluePrinceAPI/fsm-catalogue.json` — types, fields, categories
- `BepInEx/plugins/BluePrinceAPI/fsm-uses.json` — usage counts and template names,
  sampled as scenes load

Both are stamped with the build they came from, so the editor can tell you when they
are stale without launching anything. It runs once per game build — roughly 350 ms —
and is gated behind the `HarvestCatalogue` config entry, which someone who installed
this only to *play* a room mod can turn off.

## Tests

`tests/jsontest` is an offline harness for the span-preserving JSON layer, run on
demand:

```
cd tests/jsontest
dotnet run -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\Blue Prince"
```

It is deliberately not in the solution: it compiles files out of the Unity package by
path, and a machine without that package must still be able to build and deploy the
plugin. It skips whatever fixtures it cannot find.

## Licence

MIT — see [LICENSE.md](LICENSE.md), which also sets out what the grant does not
cover.
