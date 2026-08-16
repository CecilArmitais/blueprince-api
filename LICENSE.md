MIT License

Copyright (c) 2026 CecilArmitais

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

## What this covers, and what it does not

The MIT grant above applies to **the source in this repository**. MIT was chosen
deliberately: this is a library other people's mods link against, and a copyleft
licence here would force itself onto every one of them.

It grants nothing over the following, none of which is distributed here:

**Blue Prince** is © Dogubomb. This plugin describes its internals — room
structures, FSM layouts, pool names, magic numbers — in order to interoperate with
it. That is what a mod API is. The game is not included and is required to build:
the project references assemblies out of your own install.

**PlayMaker** is © HutongGames. The FSM action catalogue this plugin writes is
generated at runtime from the game you own, into your own install, and is not
distributed by this repository. PlayMaker's own tooltip prose is never read, never
written to disk, and never redistributed — the harvester does not look at the
attribute at all.

**BepInEx** (LGPL-2.1) and **Il2CppInterop** (LGPL-2.1) are referenced, not
vendored or redistributed.

Nothing in this repository derives from Bridge, the author's separate
investigation tool, which is GPL-3.0 because it vendors UnityExplorer. That
boundary is deliberate and is why the two are not in one repository.
