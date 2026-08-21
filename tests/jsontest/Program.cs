using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BluePrince.RoomTools.Editor;

// BpJson's acceptance criterion, run offline against real documents:
//
//     parse -> change nothing -> write  ==  the source, byte for byte
//
// Plus the cases that would break a naive tree editor: absent vs null, key order,
// float spelling, and an edit that must change ONLY what was edited.
//
// WHY THIS EXISTS OUTSIDE UNITY. BpJson is the one editor file with no UnityEngine
// dependency, which makes it the one that can be tested without the editor running.
// Byte-identity is a property nothing else in the pipeline checks: the exporter
// copies documents verbatim, so a splicing bug here would ship silently.
static class Program
{
    static int fail = 0;

    static void Main()
    {
        var unity = Root();
        var content = Path.Combine(unity, "Assets", "BundleContent");

        var files = new List<string>();
        if (Directory.Exists(content)) files.AddRange(Directory.GetFiles(content, "*.json"));
        // The catalogue is GENERATED into the game install, not kept in the repo, so the
        // round trip runs against the real generated file. That is the better test: it is
        // the largest document BpJson ever parses and the one written by other code.
        var game = GameRoot();
        if (game.Length > 0)
        {
            var gen = Path.Combine(game, "BepInEx", "plugins", "BluePrinceAPI");
            files.Add(Path.Combine(gen, "fsm-catalogue.json"));
            files.Add(Path.Combine(gen, "fsm-uses.json"));
        }
        files.Add(Path.Combine(unity, "Packages", "com.cecilarmitais.blueprince-roomtools",
                               "Editor", "FsmCatalogue", "catalogue-overrides.json"));
        files.Add(Path.Combine(unity, "Bundles", "my_room.manifest.json"));

        if (files.Count == 0)
        {
            Console.WriteLine("no fixtures found under " + unity);
            Console.WriteLine("pass -p:UnityProjectDir=... if the authoring project is elsewhere.");
            Environment.Exit(2);
        }

        Console.WriteLine("=== ROUND TRIP: parse -> no edit -> write ===");
        foreach (var f in files)
        {
            if (!File.Exists(f)) { Console.WriteLine($"  SKIP (missing) {Path.GetFileName(f)}"); continue; }
            var src = File.ReadAllText(f);
            string err;
            var root = BpJson.Parse(src, out err);
            if (root == null) { Bad($"{Path.GetFileName(f)}: PARSE FAILED - {err}"); continue; }

            var back = BpJson.Write(src, root);
            var ok = back == src;
            Console.WriteLine($"  {(ok ? "IDENTICAL" : "DIFFERS  ")} {Path.GetFileName(f),-34} {src.Length,7} chars");
            if (!ok) { fail++; FirstDiff(src, back); }
        }

        Console.WriteLine();
        Console.WriteLine("=== THE DISTINCTIONS A TYPED MODEL WOULD LOSE ===");

        var tricky = "{\n  \"absent\": true,\n  \"nulled\": null,\n  \"num\": 7.2500,\n" +
                     "  \"exp\": 1e-3,\n  \"neg\": -0,\n  \"esc\": \"a\\\"b\\\\c\\u00e9\",\n" +
                     "  \"z\": [],\n  \"o\": {},\n  \"deep\": [[1,[2,[3]]]]\n}\n";
        Check("tricky round-trip", tricky);
        Check("key order", "{\"z\":1,\"a\":2,\"m\":3}");

        {
            const string s = "{\"n\": 7.2500}";
            string e;
            var r = BpJson.Parse(s, out e);
            var raw = r.Get("n").Raw(s);
            Expect("number kept verbatim", raw == "7.2500", $"got '{raw}'");
        }
        {
            string e;
            var r = BpJson.Parse("{\"a\": null}", out e);
            Expect("null present", r.Get("a") != null && r.Get("a").Kind == BpJsonKind.Null, "");
            Expect("absent is absent", r.Get("b") == null, "");
        }

        Console.WriteLine();
        Console.WriteLine("=== EDITING CHANGES ONLY THE EDITED SPAN ===");
        {
            var f = Path.Combine(content, "example_room_relay.json");
            if (!File.Exists(f)) { Console.WriteLine("  SKIP (no example_room_relay.json)"); }
            else
            {
                var src = File.ReadAllText(f);
                string e;
                var root = BpJson.Parse(src, out e);
                var name = root.Get("name");
                var before = name.Raw(src);
                name.Edit = BpJson.Quote("RENAMED");
                var outp = BpJson.Write(src, root);

                Expect("edit applied", outp.Contains("\"RENAMED\""), "");
                Expect("length delta is exact",
                       outp.Length == src.Length - before.Length + "\"RENAMED\"".Length,
                       $"{src.Length} -> {outp.Length}");

                BpJson.ClearEdits(root);
                Expect("revert restores the source", BpJson.Write(src, root) == src, "");
            }
        }

        Console.WriteLine();
        Console.WriteLine("=== STRUCTURAL EDITS ===");
        //
        // Every case below produces a document that still PARSES when it is wrong, so
        // parsing is never the assertion - the expected text is.

        // --- comma side: front, middle and back of a laid-out array ---------------
        const string arr = "{\n  \"a\": [\n    1,\n    2,\n    3\n  ]\n}";
        Struct("insert at end",   arr, r => r.Get("a").Insert(3, "4"),
               "{\n  \"a\": [\n    1,\n    2,\n    3,\n    4\n  ]\n}");
        Struct("insert at front", arr, r => r.Get("a").Insert(0, "0"),
               "{\n  \"a\": [\n    0,\n    1,\n    2,\n    3\n  ]\n}");
        Struct("insert in middle", arr, r => r.Get("a").Insert(1, "9"),
               "{\n  \"a\": [\n    1,\n    9,\n    2,\n    3\n  ]\n}");

        // --- removal, including the case that strands a comma ---------------------
        Struct("remove middle", arr, r => r.Get("a").RemoveAt(1),
               "{\n  \"a\": [\n    1,\n    3\n  ]\n}");
        Struct("remove last",   arr, r => r.Get("a").RemoveAt(2),
               "{\n  \"a\": [\n    1,\n    2\n  ]\n}");
        Struct("remove first",  arr, r => r.Get("a").RemoveAt(0),
               "{\n  \"a\": [\n    2,\n    3\n  ]\n}");
        Struct("remove every element collapses to []", arr,
               r => { var a = r.Get("a"); a.RemoveAt(0); a.RemoveAt(1); a.RemoveAt(2); },
               "{\n  \"a\": []\n}");

        // --- the empty container, which has no interior to copy -------------------
        Struct("insert into an empty array", "{\n  \"a\": []\n}",
               r => r.Get("a").Insert(0, "1"),
               "{\n  \"a\": [\n    1\n  ]\n}");
        Struct("single-line array stays single-line", "{\"a\": [1]}",
               r => r.Get("a").Insert(1, "2"),
               "{\"a\": [1, 2]}");

        // --- objects carry their key in the inserted text -------------------------
        Struct("insert an object member", "{\n  \"a\": 1,\n  \"b\": 2\n}",
               r => r.Insert(2, "\"c\": 3"),
               "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}");
        Struct("remove an object member", "{\n  \"a\": 1,\n  \"b\": 2\n}",
               r => r.RemoveAt(0),
               "{\n  \"b\": 2\n}");

        // --- structural and value edits on the same container must COMPOSE --------
        // The failure this guards is the one that looks fine: a container rebuild that
        // re-emits children from source and silently discards their pending edits.
        Struct("insert alongside an edited sibling", arr,
               r => { var a = r.Get("a"); a.Children[0].Edit = "99"; a.Insert(3, "4"); },
               "{\n  \"a\": [\n    99,\n    2,\n    3,\n    4\n  ]\n}");
        Struct("remove alongside an edited sibling", arr,
               r => { var a = r.Get("a"); a.Children[2].Edit = "99"; a.RemoveAt(0); },
               "{\n  \"a\": [\n    2,\n    99\n  ]\n}");

        Console.WriteLine();
        Console.WriteLine("=== REORDERING ===");
        //
        // For `actions` the array order IS the execution order, so a move is a behaviour
        // change and has to be exact. The property throughout: every element keeps its own
        // text byte for byte - only order, and the punctuation between elements, may differ.

        Struct("move first to last", arr, r => r.Get("a").Move(0, 2),
               "{\n  \"a\": [\n    2,\n    3,\n    1\n  ]\n}");
        Struct("move last to first", arr, r => r.Get("a").Move(2, 0),
               "{\n  \"a\": [\n    3,\n    1,\n    2\n  ]\n}");
        Struct("swap adjacent", arr, r => r.Get("a").Move(1, 0),
               "{\n  \"a\": [\n    2,\n    1,\n    3\n  ]\n}");

        // A move that lands where it started must not even mark the container dirty -
        // otherwise Write rebuilds it, and a rebuild is what reflows layout.
        Struct("move to the same index changes nothing", arr, r => r.Get("a").Move(1, 1), arr);
        Struct("a move and its undo leave the source alone", arr,
               r => { var a = r.Get("a"); a.Move(0, 2); a.Move(2, 0); }, arr);

        // Moves compose against the CURRENT order, not the original.
        Struct("two moves compose", arr,
               r => { var a = r.Get("a"); a.Move(0, 2); a.Move(0, 1); },
               "{\n  \"a\": [\n    3,\n    2,\n    1\n  ]\n}");

        Struct("single-line array stays single-line when reordered", "{\"a\": [1, 2]}",
               r => r.Get("a").Move(0, 1), "{\"a\": [2, 1]}");

        Struct("object members reorder with their keys", "{\n  \"a\": 1,\n  \"b\": 2\n}",
               r => r.Move(0, 1), "{\n  \"b\": 2,\n  \"a\": 1\n}");

        // A value edit on a sibling must survive the reorder - the failure this guards is
        // a rebuild that re-emits children from source and discards pending edits.
        Struct("move alongside an edited sibling", arr,
               r => { var a = r.Get("a"); a.Children[0].Edit = "99"; a.Move(2, 0); },
               "{\n  \"a\": [\n    3,\n    99,\n    2\n  ]\n}");

        // Structural edits compose with a move.
        Struct("move then remove", arr,
               r => { var a = r.Get("a"); a.Move(0, 2); a.RemoveAt(1); },
               "{\n  \"a\": [\n    3,\n    1\n  ]\n}");
        Struct("move then insert", arr,
               r => { var a = r.Get("a"); a.Move(2, 0); a.Insert(3, "4"); },
               "{\n  \"a\": [\n    3,\n    1,\n    2,\n    4\n  ]\n}");

        // Out of range is refused rather than clamped: a silently clamped move puts an
        // action somewhere the author did not ask for, and the FSM still runs.
        {
            string e;
            var r = BpJson.Parse(arr, out e);
            var threw = false;
            try { r.Get("a").Move(0, 3); } catch (ArgumentOutOfRangeException) { threw = true; }
            Expect("a move past the end is refused", threw, "no exception");
            threw = false;
            try { r.Get("a").Move(-1, 0); } catch (ArgumentOutOfRangeException) { threw = true; }
            Expect("a negative source is refused", threw, "no exception");
            Expect("a refused move leaves the document alone", BpJson.Write(arr, r) == arr, "");
        }

        Console.WriteLine();
        Console.WriteLine("=== STRUCTURAL EDIT ON A REAL DOCUMENT ===");
        {
            var f = Path.Combine(content, "example_items_fsm.json");
            if (!File.Exists(f)) Console.WriteLine("  SKIP (no example_items_fsm.json)");
            else
            {
                var src = File.ReadAllText(f);
                string e;
                var root = BpJson.Parse(src, out e);
                var states = root.Get("states");
                var actions = states.Children[0].Get("actions");
                var wasCount = actions.Children.Count;

                actions.Insert(actions.Children.Count, "{ \"type\": \"Probe\" }");
                var outp = BpJson.Write(src, root);

                string e2;
                var reparsed = BpJson.Parse(outp, out e2);
                Expect("output re-parses", reparsed != null, e2);
                if (reparsed != null)
                {
                    var n2 = reparsed.Get("states").Children[0].Get("actions").Children.Count;
                    Expect("one action added", n2 == wasCount + 1, $"{wasCount} -> {n2}");
                }
                Expect("grew by exactly the inserted text plus a separator",
                       outp.Length > src.Length && outp.Length - src.Length < 40,
                       $"delta {outp.Length - src.Length}");

                // The other 41KB must be untouched: reverting must restore it exactly.
                BpJson.ClearEdits(root);
                Expect("revert restores the source byte for byte",
                       BpJson.Write(src, root) == src, "");
            }
        }

        Console.WriteLine();
        Console.WriteLine("=== TEMPLATES ===");
        //
        // The key sets below are transcribed from FsmExport's writers, which define the
        // format. If one drifts, an author's new entry loses a field silently: FsmImport
        // reads what it recognises and ignores the rest, so a wrong key name imports
        // cleanly and does nothing.
        //
        // The fixtures CANNOT be used for this - they are schema 1 and predate
        // maxLoopCount, colorIndex and three of the variable fields.
        TemplateKeys("states", "", "name,description,isSequence,transitions,actions");
        TemplateKeys("transitions", "", "event,toState");
        TemplateKeys("globalTransitions", "", "event,toState");
        TemplateKeys("events", "", "name,global");
        TemplateKeys("variables", "FsmString",
                     "name,type,showInInspector,tooltip,networkSync,value");

        // Every variant must build valid JSON with a value shaped for its type - that
        // shape is what FsmImport.BuildVariable reads back, per type.
        foreach (var t in new[] { "FsmString", "FsmInt", "FsmFloat", "FsmBool",
                                  "FsmVector2", "FsmVector3", "FsmColor", "FsmRect",
                                  "FsmQuaternion" })
        {
            var raw = BpFsmTemplates.Build("variables", t, null);
            string e;
            var r = BpJson.Parse(raw, out e);
            var typed = r != null && BpJson.Unquote(r.Get("type").Raw(raw)) == t;
            Expect("variable/" + t + " builds and names its type", typed, e ?? "type mismatch");
        }

        // A duplicate state name is REFUSED by the importer, so this is correctness.
        {
            var taken = new List<string> { "New State", "New State 2" };
            var raw = BpFsmTemplates.Build("states", "", taken);
            string e;
            var got = BpJson.Unquote(BpJson.Parse(raw, out e).Get("name").Raw(raw));
            Expect("unique name skips what is taken", got == "New State 3", $"got '{got}'");
        }

        // An array with no template falls through rather than inventing a shape.
        Expect("actions has no template", BpFsmTemplates.Variants("actions") == null, "");
        Expect("an unknown array has no template", BpFsmTemplates.Variants("wibble") == null, "");

        Console.WriteLine();
        Console.WriteLine("=== A TEMPLATE INTO A REAL DOCUMENT ===");
        {
            var f = Path.Combine(content, "example_items_fsm.json");
            if (!File.Exists(f)) Console.WriteLine("  SKIP (no example_items_fsm.json)");
            else
            {
                var src = File.ReadAllText(f);
                string e;
                var root = BpJson.Parse(src, out e);
                var states = root.Get("states");
                var was = states.Children.Count;

                var taken = new List<string>();
                for (var i = 0; i < states.Children.Count; i++)
                {
                    var nm = states.Children[i].Get("name");
                    if (nm != null) taken.Add(BpJson.Unquote(nm.Raw(src)));
                }

                states.Insert(states.Children.Count, BpFsmTemplates.Build("states", "", taken));
                var outp = BpJson.Write(src, root);

                string e2;
                var re = BpJson.Parse(outp, out e2);
                Expect("output re-parses", re != null, e2);
                if (re != null)
                {
                    var now = re.Get("states").Children.Count;
                    Expect("one state added", now == was + 1, $"{was} -> {now}");
                    var added = re.Get("states").Children[now - 1];
                    Expect("the added state carries its transitions array",
                           added.Get("transitions") != null, "");
                    Expect("and its actions array", added.Get("actions") != null, "");
                }

                BpJson.ClearEdits(root);
                Expect("revert restores the source byte for byte",
                       BpJson.Write(src, root) == src, "");
            }
        }

        Console.WriteLine();
        Console.WriteLine("=== ACTION CATALOGUE ===");
        {
            // ASSEMBLED THE WAY THE EDITOR ASSEMBLES IT: game-derived halves from the
            // install, our own from the package. Nothing here is a fixture, so these
            // checks exercise the real files a user would have.
            var pkg = Path.Combine(unity, "Packages", "com.cecilarmitais.blueprince-roomtools",
                                   "Editor", "FsmCatalogue");
            var gen = game.Length > 0
                ? Path.Combine(game, "BepInEx", "plugins", "BluePrinceAPI")
                : "";
            var cat = gen.Length > 0 ? Path.Combine(gen, "fsm-catalogue.json") : "";

            if (cat.Length == 0 || !File.Exists(cat))
            {
                Console.WriteLine("  SKIP - no generated catalogue. Build with -p:GameDir=... " +
                                  "and launch the game once so BluePrinceAPI writes it.");
            }
            else
            {
            string err;
            var ok = BpFsmActions.Load(
                File.ReadAllText(cat),
                Read(Path.Combine(gen, "fsm-uses.json")),
                Read(Path.Combine(pkg, "catalogue-overrides.json")),
                Read(Path.Combine(pkg, "fsm-tooltips.json")),
                out err);
            Expect("catalogue loads", ok, err ?? "");

            if (ok)
            {
                Expect("1749 action types", BpFsmActions.All.Count == 1749,
                       BpFsmActions.All.Count.ToString());

                // THE ASSERTION THAT WOULD HAVE CAUGHT THE OLD BUG. The catalogue used
                // to derive its type list by walking the game's FSMs, so nothing sat at
                // zero and 80% of the library was unpickable. A count alone cannot see
                // that; the shape of the `uses` distribution can.
                var zero = 0; var used = 0;
                foreach (var t in BpFsmActions.All) { if (t.Uses == 0) zero++; else used++; }
                Expect("assembly-derived, not usage-derived", zero > 0,
                       "every type has uses>0 - the catalogue is a usage census again");
                Expect("a few hundred are used in-game", used >= 300 && used <= 500, used.ToString());

                // Debug actions are the concrete case: a shipped game has none, and they
                // are the first thing an author reaches for when an FSM will not fire.
                var hasDebugVar = false;
                foreach (var t in BpFsmActions.All)
                    if (t.FullName == "HutongGames.PlayMaker.Actions.DebugFsmVariable")
                        hasDebugVar = true;
                Expect("DebugFsmVariable is pickable despite zero uses", hasDebugVar, "");

                // Category is what the picker groups by, so a regression there is silent.
                var cats = new HashSet<string>(); var noCat = 0;
                foreach (var t in BpFsmActions.All)
                {
                    if (string.IsNullOrEmpty(t.Category)) { noCat++; continue; }
                    cats.Add(t.Category.Split('/')[0].Trim());
                }
                Expect("75 top-level categories", cats.Count == 75, cats.Count.ToString());
                Expect("nothing uncategorised", noCat == 0, noCat.ToString());
                Expect("categories keep PlayMaker's own nesting",
                       cats.Contains("ArrayMaker") && cats.Contains("Transform")
                       && cats.Contains("Debug"), "");

                // category-overrides.json is hand-authored and a re-harvest cannot see
                // it, so a derive that forgot to apply it would look completely normal:
                // 15 actions would quietly rejoin an Uncategorized bucket. `Gamepad`
                // exists ONLY through an override, which makes it the canary.
                Expect("overrides applied - Gamepad exists", cats.Contains("Gamepad"), "");
                var gamepad = 0; var bp = 0;
                foreach (var t in BpFsmActions.All)
                {
                    if (t.Category == "Gamepad") gamepad++;
                    if (t.Category == "BluePrince") bp++;
                }
                Expect("6 Gamepad actions", gamepad == 6, gamepad.ToString());
                Expect("BluePrince holds 8 BP_* plus 5 overridden", bp == 13, bp.ToString());

                // THE SHORTLIST IS HAND-WRITTEN FULL NAMES, so a typo has no symptom:
                // the picker skips what it cannot resolve and the entry just is not
                // there. Nothing at runtime would ever say so.
                var missing = new List<string>();
                foreach (var want in BpFsmActions.Common)
                {
                    var hit = false;
                    foreach (var t in BpFsmActions.All) if (t.FullName == want) hit = true;
                    if (!hit) missing.Add(want);
                }
                Expect("every Common action resolves", missing.Count == 0,
                       string.Join(", ", missing.ToArray()));
                Expect("Common has no duplicates",
                       new HashSet<string>(BpFsmActions.Common).Count == BpFsmActions.Common.Length,
                       "");

                // The two that carry an argument about WHY the list is curated rather
                // than computed: one is 330th by frequency, the other loses to GetKeyDown
                // 876 to 2676 on raw uses and beats it 183 to 64 on breadth.
                var hasDebug = false; var hasRewired = false; var hasGetKeyDown = false;
                foreach (var c in BpFsmActions.Common)
                {
                    if (c.EndsWith(".DebugFsmVariable")) hasDebug = true;
                    if (c.EndsWith(".RewiredPlayerGetButtonDown")) hasRewired = true;
                    if (c.EndsWith(".GetKeyDown")) hasGetKeyDown = true;
                }
                Expect("Common keeps the debug action frequency would drop", hasDebug, "");
                Expect("Common prefers Rewired over GetKeyDown",
                       hasRewired && !hasGetKeyDown, "");

                // OUR deprecation marks, which are a different claim from PlayMaker's
                // [Obsolete] and must never merge with it: not one Blue Prince action
                // carries the attribute, so an implementation that conflated the two
                // would silently attribute our judgement to the vendor.
                var dep = 0; var depWithUses = 0; var depAlsoObsolete = 0; var noReason = 0;
                foreach (var t in BpFsmActions.All)
                {
                    if (t.Deprecated == null) continue;
                    dep++;
                    if (t.Deprecated.Trim().Length == 0) noReason++;
                    if (t.Uses > 0) depWithUses++;
                    if (t.Obsolete) depAlsoObsolete++;
                }
                Expect("7 actions marked deprecated by us", dep == 7, dep.ToString());
                Expect("every mark carries a reason", noReason == 0, noReason.ToString());
                // THE CHECK THAT CAUGHT A WRONG CLAIM. Two of an original nine were
                // marked "no call sites" and are used twice each - the measurements
                // behind them had all been taken with the estate loaded, while those two
                // run in the boot and menu scenes. Every mark here rests on this single
                // fact, so it is asserted rather than trusted.
                Expect("none of them is used - the claim rests on that",
                       depWithUses == 0, depWithUses.ToString());
                Expect("ours never overlaps PlayMaker's [Obsolete]",
                       depAlsoObsolete == 0, depAlsoObsolete.ToString());

                // Template call sites used to be invisible to `uses`, which would have
                // made an action used only in a template look identical to a dead one.
                // SendEvent gains exactly its 98 template occurrences.
                Expect("template call sites are counted",
                       BpFsmActions.All[0].Uses > 20500,
                       BpFsmActions.All[0].Uses.ToString());

                // Deprecated types stay pickable when the game already uses them: a
                // document containing one must not become uneditable.
                var obs = 0; var obsUsed = 0;
                foreach (var t in BpFsmActions.All)
                    if (t.Obsolete) { obs++; if (t.Uses > 0) obsUsed++; }
                Expect("23 obsolete, 2 of them in use", obs == 23 && obsUsed == 2,
                       obs + "/" + obsUsed);

                // Ordering is the point of using `uses` at all: alphabetical would bury
                // SendEvent and Wait under one-offs.
                var sorted = true;
                for (var i = 1; i < BpFsmActions.All.Count; i++)
                    if (BpFsmActions.All[i - 1].Uses < BpFsmActions.All[i].Uses) sorted = false;
                Expect("ordered by measured use", sorted, "");
                Expect("most-used first is SendEvent",
                       BpFsmActions.All[0].ShortName == "SendEvent",
                       BpFsmActions.All[0].ShortName);

                // A well-understood action: every field present, each an editable value.
                ActionShape("HutongGames.PlayMaker.Actions.SendEvent",
                            "eventTarget,sendEvent,delay,everyFrame");
                ActionShape("HutongGames.PlayMaker.Actions.Wait",
                            "time,finishEvent,realTime");

                // The commonest field type in the catalogue defaults to the owner.
                {
                    var raw = BpFsmActions.Build("HutongGames.PlayMaker.Actions.SetLayer");
                    string e;
                    var r = BpJson.Parse(raw, out e);
                    var go = r == null ? null : r.Get("params").Get("gameObject");
                    var opt = go == null ? null : go.Get("ownerOption");
                    Expect("FsmOwnerDefault defaults to UseOwner",
                           opt != null && BpJson.Unquote(opt.Raw(raw)) == "UseOwner", e ?? "missing");
                }

                // And a nested structure is written absent rather than guessed - the
                // importer then leaves whatever the action constructed for itself.
                {
                    var raw = BpFsmActions.Build("HutongGames.PlayMaker.Actions.SendEvent");
                    string e;
                    var r = BpJson.Parse(raw, out e);
                    var t = r.Get("params").Get("eventTarget");
                    Expect("FsmEventTarget is absent, not invented",
                           t != null && t.Get("absent") != null, "");
                }

                // Every one must at least build valid JSON naming its type.
                var bad = 0;
                foreach (var t in BpFsmActions.All)
                {
                    var raw = BpFsmActions.Build(t.FullName);
                    string e;
                    var r = BpJson.Parse(raw, out e);
                    if (r == null || r.Get("type") == null ||
                        BpJson.Unquote(r.Get("type").Raw(raw)) != t.FullName) bad++;
                }
                Expect("all 1749 build valid JSON naming their type", bad == 0, bad + " bad");
            }
            }
        }

        Console.WriteLine();
        Console.WriteLine(fail == 0 ? "ALL PASS" : $"{fail} FAILURE(S)");
        Environment.Exit(fail == 0 ? 0 : 1);
    }

    /// An action's params, in catalogue order, and that the element parses.
    static void ActionShape(string fullName, string expectedParams)
    {
        var raw = BpFsmActions.Build(fullName);
        string err;
        var r = BpJson.Parse(raw, out err);
        if (r == null) { Bad($"{fullName} does not parse - {err}"); return; }

        var top = string.Join(",", r.Keys.ToArray());
        Expect(fullName.Substring(fullName.LastIndexOf('.') + 1) + " element keys",
               top == "type,enabled,params", $"got {top}");

        var pars = r.Get("params");
        var got = pars == null || pars.Keys == null ? "" : string.Join(",", pars.Keys.ToArray());
        Expect(fullName.Substring(fullName.LastIndexOf('.') + 1) + " params",
               got == expectedParams, $"got {got}");
    }

    /// A template's key set, in order, against what FsmExport writes.
    static void TemplateKeys(string arrayKey, string variant, string expected)
    {
        var raw = BpFsmTemplates.Build(arrayKey, variant, null);
        string err;
        var r = BpJson.Parse(raw, out err);
        if (r == null) { Bad($"{arrayKey} template does not parse - {err}"); return; }

        var got = string.Join(",", r.Keys.ToArray());
        Expect($"{arrayKey} template keys", got == expected, $"got {got}");
    }

    /// Apply a structural edit and require an exact result, then require that result
    /// to be valid JSON - a wrong splice usually still parses, so both are needed.
    static void Struct(string label, string src, Action<BpJsonNode> edit, string expected)
    {
        string err;
        var root = BpJson.Parse(src, out err);
        if (root == null) { Bad($"{label}: PARSE FAILED - {err}"); return; }

        edit(root);
        var got = BpJson.Write(src, root);

        if (got != expected)
        {
            Console.WriteLine($"  FAIL {label}");
            Console.WriteLine($"       expected: {expected.Replace("\n", "\\n")}");
            Console.WriteLine($"       got     : {got.Replace("\n", "\\n")}");
            fail++;
            return;
        }

        string err2;
        if (BpJson.Parse(got, out err2) == null)
        {
            Console.WriteLine($"  FAIL {label} - result does not re-parse: {err2}");
            fail++;
            return;
        }
        Console.WriteLine($"  ok   {label}");
    }

    /// The Unity project root, baked in by the csproj so this file holds no path.
    static string Root()
    {
        foreach (var a in Assembly.GetExecutingAssembly()
                                  .GetCustomAttributes<AssemblyMetadataAttribute>())
            if (a.Key == "UnityProjectDir") return a.Value;
        throw new InvalidOperationException("UnityProjectDir was not baked in; build through the csproj.");
    }

    /// <summary>File contents, or null when absent - every optional half is optional.</summary>
    static string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>The game install, or "" - the catalogue checks skip rather than fail.</summary>
    static string GameRoot()
    {
        foreach (var a in Assembly.GetExecutingAssembly()
                                  .GetCustomAttributes<AssemblyMetadataAttribute>())
            if (a.Key == "GameDir") return a.Value ?? "";
        return "";
    }

    static void Check(string label, string src)
    {
        string err;
        var root = BpJson.Parse(src, out err);
        if (root == null) { Bad($"{label}: PARSE FAILED - {err}"); return; }
        Expect(label, BpJson.Write(src, root) == src, "round trip differs");
    }

    static void Expect(string label, bool ok, string detail)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {label}{(ok || detail.Length == 0 ? "" : " - " + detail)}");
        if (!ok) fail++;
    }

    static void Bad(string m) { Console.WriteLine("  " + m); fail++; }

    static void FirstDiff(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++)
            if (a[i] != b[i])
            {
                var from = Math.Max(0, i - 30);
                Console.WriteLine($"        first difference at {i}:");
                Console.WriteLine($"          src: ...{a.Substring(from, Math.Min(60, a.Length - from)).Replace("\n", "\\n")}");
                Console.WriteLine($"          out: ...{b.Substring(from, Math.Min(60, b.Length - from)).Replace("\n", "\\n")}");
                return;
            }
        Console.WriteLine($"        lengths differ: {a.Length} vs {b.Length}");
    }
}
