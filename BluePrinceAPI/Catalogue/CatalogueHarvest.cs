using System;
using System.Diagnostics;
using System.Text;
using BepInEx.Logging;
using UnityEngine;

namespace BluePrinceAPI.Catalogue
{
    /// <summary>
    /// Writes the FSM action catalogue the Unity editor package reads.
    ///
    /// ── WHY THE GAME GENERATES THIS AND WE DO NOT SHIP IT ────────────────────────
    ///
    /// The catalogue describes PlayMaker's action types — 1749 of them, with 10,342
    /// fields. That is derived from a commercial asset, so rather than distribute it,
    /// every author generates their own from the copy of the game they already own.
    /// Nothing derived is redistributed and there is no manual step.
    ///
    /// PlayMaker's own tooltip PROSE is never written here at all. Earlier tooling wrote
    /// it and stripped it afterwards; not writing it is strictly safer than removing it.
    ///
    /// ── WHAT IS AND IS NOT IN THIS FILE ──────────────────────────────────────────
    ///
    /// Game-derived FACT only. Our own content — the category overrides, the hand-written
    /// tooltips, our deprecation notes — is applied by the editor when it loads, not baked
    /// in here. That way this file is disposable: regenerating it can never destroy
    /// authoring work, so it needs no merge-forward or refuse-to-write protection.
    ///
    /// `uses` is NOT here either. It has a different lifetime — the structure is fixed for
    /// a given game build, while usage counts accumulate as scenes load — and folding it in
    /// would mean rewriting the whole ~900 KB file every time. See <see cref="CatalogueUses"/>.
    ///
    /// ── MEASURED, 2026-08-15 (Phase 0 spike) ─────────────────────────────────────
    ///
    /// Inside <c>BasePlugin.Load()</c> all 87 assemblies are already visible and the sweep
    /// returns its full result — 1749 types, 1734 categorised, 23 obsolete, 10,342 fields
    /// — identical to the same sweep run mid-game. The sweep itself is 342 ms; a full
    /// harvest including writing the file has measured 350-620 ms. That is why this runs
    /// inline at load rather than being deferred to a scene hook or spread over frames.
    ///
    /// TEMPLATE NAMES ARE NOT HERE. They are assets, and nothing is resident this early -
    /// harvesting them from Load() produced an empty list every time. CatalogueUses
    /// collects them on scene loads instead.
    /// </summary>
    internal static class CatalogueHarvest
    {
        /// <summary>
        /// OUR schema version, bumped whenever the shape below changes. It is part of the
        /// stamp, so bumping it forces a re-harvest on the next launch even when the game
        /// has not changed.
        /// </summary>
        // 6: `templates` actually WRITTEN into fsm-uses.json. 5 moved the collection there
        //    but the write was a scripted edit that silently did not match, so the field
        //    was gathered and then dropped on the floor. Bumped because nothing else would
        //    make the sampler walk again - every scene was already recorded as done.
        // 5: `templates` moved to fsm-uses.json - see CatalogueHarvest, they are assets
        //    and are not resident at Load() time.
        // 4: `templates` restored. Bumped BECAUSE THE GATE WOULD OTHERWISE NOT NOTICE -
        //    the game has not changed, so buildGUID and version still match and a catalogue
        //    written by schema 3 would be treated as current forever. This is what the
        //    schema field is for.
        internal const int SchemaVersion = 6;

        internal const string FileName = "fsm-catalogue.json";

        internal static void RunIfNeeded(ManualLogSource log)
        {
            try
            {
                var dir = CatalogueIO.Directory();
                var path = System.IO.Path.Combine(dir, FileName);
                var stamp = Stamp.Current();

                if (Stamp.MatchesHeadOf(path, stamp))
                {
                    log.LogInfo($"FSM catalogue is current for build {stamp.GameVersion} " +
                                $"({stamp.BuildGuid}); not re-harvesting.");
                    return;
                }

                var sw = Stopwatch.StartNew();
                var json = Build(stamp, out var types, out var fields);
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(path, json);

                log.LogInfo($"FSM catalogue harvested in {sw.ElapsedMilliseconds} ms: " +
                            $"{types} action types, {fields} fields -> {path}");

                // The stamp is echoed because it is only useful if it is POPULATED at load
                // time, and that was never measured - Phase 0 timed the sweep, not
                // Application's properties. An empty buildGuid here means the run-once gate
                // can never match and this will re-harvest every launch.
                log.LogInfo($"  stamp: schema={stamp.Schema} version='{stamp.GameVersion}' " +
                            $"buildGuid='{stamp.BuildGuid}' unity='{stamp.UnityVersion}' " +
                            $"gameAssembly={stamp.GameAssemblyBytes} bytes @ {stamp.GameAssemblyUtc}");
                log.LogInfo("This runs once per game build. Point the Unity Room Tools " +
                            "package at this install to pick it up.");
            }
            catch (Exception ex)
            {
                // Authoring data is not worth failing a load over. A missing catalogue
                // costs the editor its action picker and nothing else.
                log.LogWarning($"FSM catalogue not written - {ex.GetType().Name}: {ex.Message}. " +
                               "The Unity package's action picker will be unavailable.");
            }
        }

        // ── the sweep ────────────────────────────────────────────────────────────

        private static string Build(Stamp stamp, out int typeCount, out int fieldCount)
        {
            typeCount = 0;
            fieldCount = 0;

            var sb = new StringBuilder(1 << 20);
            sb.Append("{\n");
            stamp.WriteTo(sb);

            // FSM TEMPLATE NAMES ARE NOT HERE, and the attempt to put them here is worth
            // recording. They were written from this method and came out as an EMPTY array
            // every time: FsmTemplates are ASSETS, and nothing is loaded yet inside
            // BasePlugin.Load().
            //
            // Phase 0 measured that all 87 ASSEMBLIES are visible this early, which is true
            // and says nothing about assets. Reflection over types works because the
            // metadata is in the binary; Resources.FindObjectsOfTypeAll finds only what is
            // resident, and at load time that is nothing.
            //
            // So they are collected by CatalogueUses, which runs on scene loads for exactly
            // that reason, and land in fsm-uses.json alongside the counts.
            sb.Append(",\n  \"actions\": {\n");

            // FILTER ON THE BASE TYPE AND NOTHING ELSE. An earlier draft of this plan
            // filtered by assembly name and was wrong: `ES3PlayMaker` and
            // `Rewired.Integration.PlayMaker` are NAMESPACES, and the types actually live
            // in Assembly-CSharp-firstpass. Filtering by assembly would have silently
            // dropped 438 of the 1749.
            var baseT = Il2CppInterop.Runtime.Il2CppType.Of<HutongGames.PlayMaker.FsmStateAction>();
            var first = true;

            foreach (var asm in Il2CppSystem.AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm == null) continue;

                // BELT AND BRACES. Assembly.GetTypes() on the ClassInjector-created
                // assembly HARD-CRASHES the process (bridge/NOTES.md #104). It is not in
                // GetAssemblies() - measured at load and at first scene load - so this
                // never fires, and it costs one string compare to keep it that way.
                string asmName = null;
                try { asmName = asm.GetName().Name; } catch (Exception) { }
                if (asmName == "InjectedMonoTypes") continue;

                Il2CppSystem.Type[] types;
                try { types = asm.GetTypes(); } catch (Exception) { continue; }
                if (types == null) continue;

                for (var i = 0; i < types.Length; i++)
                {
                    var t = types[i];
                    if (t == null || t.IsAbstract || t == baseT) continue;
                    try { if (!baseT.IsAssignableFrom(t)) continue; } catch (Exception) { continue; }

                    var full = t.FullName;
                    if (string.IsNullOrEmpty(full)) continue;

                    if (!first) sb.Append(",\n");
                    first = false;
                    typeCount++;

                    sb.Append("    ").Append(Json.Str(full)).Append(": {\n");
                    WriteTypeAttributes(sb, t);
                    // An action with no fields gets "fields": [] rather than brackets
                    // wrapped around a blank line. WaitForRoomLoaded is one.
                    var mark = sb.Length;
                    sb.Append("      \"fields\": [\n");
                    var written = WriteFields(sb, t);
                    fieldCount += written;
                    if (written == 0)
                    {
                        sb.Length = mark;
                        sb.Append("      \"fields\": []\n    }");
                    }
                    else sb.Append("\n      ]\n    }");
                }
            }

            sb.Append("\n  }\n}\n");
            return sb.ToString();
        }

        private static void WriteTypeAttributes(StringBuilder sb, Il2CppSystem.Type t)
        {
            string category = null;
            var obsolete = false;
            try
            {
                var attrs = t.GetCustomAttributes(false);
                if (attrs != null)
                    for (var a = 0; a < attrs.Length; a++)
                    {
                        if (attrs[a] == null) continue;
                        var at = attrs[a].GetIl2CppType();
                        var an = at.Name;
                        if (an.IndexOf("Obsolete", StringComparison.Ordinal) >= 0) { obsolete = true; continue; }
                        if (an.IndexOf("ActionCategory", StringComparison.Ordinal) < 0) continue;

                        var prop = at.GetProperty("Category");
                        if (prop != null)
                        {
                            var raw = prop.GetValue(attrs[a], null);
                            if (raw != null) category = Il2CppSystem.Convert.ToString(raw);
                        }
                        if (category == null)
                        {
                            var backing = at.GetFields(Flags);
                            for (var q = 0; q < backing.Length && category == null; q++)
                            {
                                var raw2 = backing[q].GetValue(attrs[a]);
                                if (raw2 != null) category = Il2CppSystem.Convert.ToString(raw2);
                            }
                        }
                    }
            }
            catch (Exception) { }

            if (category != null) sb.Append("      \"category\": ").Append(Json.Str(category)).Append(",\n");
            if (obsolete) sb.Append("      \"obsolete\": true,\n");
        }

        private static int WriteFields(StringBuilder sb, Il2CppSystem.Type t)
        {
            Il2CppSystem.Reflection.FieldInfo[] fields;
            try { fields = t.GetFields(); } catch (Exception) { return 0; }
            if (fields == null) return 0;

            var written = 0;
            for (var k = 0; k < fields.Length; k++)
            {
                string uiHint = null, objectType = null;
                var required = false;
                var slider = false;

                try
                {
                    var attrs = fields[k].GetCustomAttributes(false);
                    if (attrs != null)
                        for (var a = 0; a < attrs.Length; a++)
                        {
                            if (attrs[a] == null) continue;
                            var at = attrs[a].GetIl2CppType();
                            var an = at.Name;

                            if (an.IndexOf("RequiredField", StringComparison.Ordinal) >= 0) { required = true; continue; }
                            if (an.IndexOf("HasFloatSlider", StringComparison.Ordinal) >= 0) { slider = true; continue; }

                            // TOOLTIP IS DELIBERATELY NOT READ. It is HutongGames' prose and
                            // has no business being written to disk by us at all.
                            var isHint = an.IndexOf("UIHint", StringComparison.Ordinal) >= 0;
                            var isObj = an.IndexOf("ObjectType", StringComparison.Ordinal) >= 0;
                            if (!isHint && !isObj) continue;

                            var backing = at.GetFields(Flags);
                            for (var q = 0; q < backing.Length; q++)
                            {
                                var raw = backing[q].GetValue(attrs[a]);
                                if (raw == null) continue;
                                var val = Il2CppSystem.Convert.ToString(raw);
                                if (isHint && uiHint == null) uiHint = val;
                                else if (isObj && objectType == null) objectType = val;
                            }
                        }
                }
                catch (Exception) { }

                if (written > 0) sb.Append(",\n");
                written++;

                sb.Append("        { \"name\": ").Append(Json.Str(fields[k].Name));
                sb.Append(", \"type\": ").Append(Json.Str(fields[k].FieldType.Name));
                if (required) sb.Append(", \"required\": true");
                if (slider) sb.Append(", \"slider\": true");
                if (uiHint != null) sb.Append(", \"uiHint\": ").Append(Json.Str(uiHint));
                if (objectType != null) sb.Append(", \"objectType\": ").Append(Json.Str(objectType));
                sb.Append(" }");
            }
            return written;
        }

        /// <summary>
        /// Attribute backing fields are non-public, so reading a category or a UIHint out
        /// of one needs NonPublic in the flags.
        ///
        /// ── AND THE VALUE NEEDS Il2CppSystem.Convert.ToString ────────────────────
        ///
        /// That is not a stylistic choice; it cost three attempts to find. Both obvious
        /// routes fail on an attribute's string value: <c>.ToString()</c> returns the
        /// literal "Il2CppSystem.Object", and <c>TryCast&lt;Il2CppSystem.String&gt;()</c>
        /// throws "is not an Il2Cpp reference type". Neither fails loudly enough to be
        /// obvious - the first quietly produces a catalogue in which every category is the
        /// same wrong string.
        /// </summary>
        private static readonly Il2CppSystem.Reflection.BindingFlags Flags =
              Il2CppSystem.Reflection.BindingFlags.Instance
            | Il2CppSystem.Reflection.BindingFlags.Public
            | Il2CppSystem.Reflection.BindingFlags.NonPublic;
    }
}
