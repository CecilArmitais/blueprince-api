using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using BepInEx.Logging;
using UnityEngine;

namespace BluePrinceAPI.Catalogue
{
    /// <summary>
    /// How often each action type is actually used, sampled from the loaded game.
    ///
    /// ── A SEPARATE FILE FROM THE CATALOGUE, ON PURPOSE ───────────────────────────
    ///
    /// The catalogue is fixed for a game build. This is an OBSERVATION that improves as
    /// more of the game loads, so folding it in would mean rewriting the whole ~900 KB
    /// catalogue every sample. The editor merges the two at load.
    ///
    /// The editor orders each category by these counts, so the file only ever makes the
    /// action picker better-sorted. Missing or thin, everything sorts alphabetically -
    /// which is why sampling can be best-effort and stop whenever it likes.
    ///
    /// ── COUNTS ONLY EVER GO UP ───────────────────────────────────────────────────
    ///
    /// A sample taken at the main menu sees a fraction of what one taken mid-game does,
    /// and neither is wrong. Keeping the per-type MAXIMUM across every sample and every
    /// session converges toward the true figure instead of letting the last sample - which
    /// might be a title screen - overwrite a good one.
    ///
    /// ── TEMPLATES ARE CALL SITES ─────────────────────────────────────────────────
    ///
    /// FsmTemplates hold actions too. Counting only PlayMakerFSM missed 1104 occurrences
    /// across 94 types, which made an action used solely inside a reusable template
    /// indistinguishable from one nobody ever wrote.
    /// </summary>
    internal static class CatalogueUses
    {
        internal const string FileName = "fsm-uses.json";

        private static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
        private static readonly HashSet<string> Sampled = new HashSet<string>();

        /// <summary>
        /// FSM template names, for the editor's template dropdown.
        ///
        /// Collected HERE rather than in the harvest because templates are ASSETS: nothing
        /// is resident inside BasePlugin.Load(), so harvesting them there produced an empty
        /// list every time. Scene loads are the first moment they exist.
        /// </summary>
        private static readonly SortedSet<string> TemplateNames = new SortedSet<string>();
        private static bool _loaded;
        private static int _samples;

        /// <summary>
        /// Sample the loaded game, at most once per scene name per session.
        ///
        /// ── WHY THE ONCE-PER-SCENE GUARD IS NOT AN OPTIMISATION ──────────────────
        ///
        /// Measured on the first run: 3 ms in `Initialize`, 11 ms in `Main Menu`, and
        /// **about 650 ms in `Mount Holly Estate`**. That scene reloads on EVERY DAY
        /// TRANSITION, and the cost is the walk itself — 12,000-odd FSMs — not the write,
        /// so it is paid again whether or not anything new is found. Sampling it once per
        /// session turns a recurring hitch into a single one.
        ///
        /// A scene sampled once and revisited later may have gained content, but only
        /// INSTANCES; new rooms overwhelmingly reuse action types already counted. Since
        /// counts persist across sessions and only ever rise, the figure keeps converging
        /// anyway — and the whole file only decides sort order.
        /// </summary>
        internal static void Sample(string sceneName, ManualLogSource log)
        {
            try
            {
                // Load FIRST: the file records which scenes were already sampled for this
                // build, and that has to seed the guard before it is consulted. Otherwise
                // every session re-pays the walk to rediscover what it already knows.
                if (!_loaded) { LoadExisting(log); _loaded = true; }
                if (!Sampled.Add(sceneName ?? "")) return;

                var sw = Stopwatch.StartNew();
                var seen = new Dictionary<string, int>();

                foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
                {
                    if (fsm == null) continue;
                    var states = fsm.FsmStates;
                    if (states == null) continue;
                    foreach (var st in states) CountState(seen, st);
                }

                // global::, because PlayMaker puts FsmTemplate and PlayMakerFSM in the
                // GLOBAL namespace while FsmState and FsmStateAction sit in
                // HutongGames.PlayMaker. Qualifying makes the split explicit instead of
                // depending on what this file's own namespace happens not to shadow.
                foreach (var tpl in Resources.FindObjectsOfTypeAll<global::FsmTemplate>())
                {
                    if (tpl == null) continue;
                    if (!string.IsNullOrEmpty(tpl.name)) TemplateNames.Add(tpl.name);
                    if (tpl.fsm == null) continue;
                    var states = tpl.fsm.States;
                    if (states == null) continue;
                    for (var i = 0; i < states.Length; i++) CountState(seen, states[i]);
                }

                var grew = 0;
                foreach (var kv in seen)
                {
                    int have;
                    if (Counts.TryGetValue(kv.Key, out have) && have >= kv.Value) continue;
                    Counts[kv.Key] = kv.Value;
                    grew++;
                }

                _samples++;

                // WRITTEN EVEN WHEN NOTHING GREW. The file records which scenes have been
                // walked for this build, and that fact is the expensive one: the estate
                // sample costs about 650 ms and found nothing new on its second
                // session, having paid full price to learn that. Persisting "already sampled" is what makes
                // it free from then on, so a zero-growth result still has to be saved.
                Write();
                log.LogInfo($"FSM usage sample {_samples} ('{sceneName}'): " +
                            (grew == 0 ? "nothing new" : grew + " type(s) increased") +
                            $", {Counts.Count} known ({sw.ElapsedMilliseconds} ms). " +
                            "Recorded; this scene will not be walked again for this build.");
            }
            catch (Exception ex)
            {
                log.LogWarning($"FSM usage sample failed - {ex.GetType().Name}: {ex.Message}. " +
                               "The action picker will sort alphabetically.");
            }
        }

        private static void CountState(Dictionary<string, int> seen, HutongGames.PlayMaker.FsmState st)
        {
            if (st == null) return;
            var actions = st.Actions;
            if (actions == null) return;
            for (var i = 0; i < actions.Length; i++)
            {
                if (actions[i] == null) continue;
                Il2CppSystem.Type t;
                try { t = actions[i].GetIl2CppType(); } catch (Exception) { continue; }
                if (t == null) continue;
                var n = t.FullName;
                if (string.IsNullOrEmpty(n)) continue;
                int c;
                seen[n] = seen.TryGetValue(n, out c) ? c + 1 : 1;
            }
        }

        // ── disk ─────────────────────────────────────────────────────────────────

        private static void LoadExisting(ManualLogSource log)
        {
            try
            {
                var path = System.IO.Path.Combine(CatalogueIO.Directory(), FileName);
                if (!System.IO.File.Exists(path)) return;

                // A FILE FROM ANOTHER BUILD IS NOT EVIDENCE ABOUT THIS ONE. Same stamp
                // check the catalogue uses; on a mismatch both the counts and the
                // already-sampled list are discarded and the game is observed afresh.
                if (!Stamp.MatchesHeadOf(path, Stamp.Current()))
                {
                    log.LogInfo("FSM usage data is from a different game build; re-sampling.");
                    return;
                }

                // Deliberately forgiving: this file only affects sort order, so a partial
                // or damaged read costs nothing worth guarding against. Anything it fails
                // to recover is re-observed by the next sample.
                // SECTION-AWARE, and it has to be. `_meta` carries "schema": 3 and
                // "gameAssemblyBytes": 65211392, which a bare "any quoted key with an int
                // value" reader ingests as action counts - then writes them back out as
                // fake actions. Only lines inside the `uses` object are counts.
                var inScenes = false;
                var inUses = false;
                foreach (var line in System.IO.File.ReadAllLines(path))
                {
                    if (line.IndexOf("\"_scenes\"", StringComparison.Ordinal) >= 0) { inScenes = true; continue; }
                    if (inScenes)
                    {
                        if (line.IndexOf(']') >= 0) { inScenes = false; continue; }
                        var s1 = line.IndexOf('"');
                        if (s1 < 0) continue;
                        var s2 = line.IndexOf('"', s1 + 1);
                        if (s2 > s1) Sampled.Add(line.Substring(s1 + 1, s2 - s1 - 1));
                        continue;
                    }
                    if (line.IndexOf("\"templates\"", StringComparison.Ordinal) >= 0)
                    {
                        // One line, so it is read here rather than with a section flag.
                        var open = line.IndexOf('[');
                        var close = line.LastIndexOf(']');
                        if (open >= 0 && close > open)
                            foreach (var part in line.Substring(open + 1, close - open - 1).Split(','))
                            {
                                var q = part.Trim().Trim('"');
                                if (q.Length > 0) TemplateNames.Add(q);
                            }
                        continue;
                    }
                    if (line.IndexOf("\"uses\"", StringComparison.Ordinal) >= 0) { inUses = true; continue; }
                    if (!inUses) continue;

                    var q1 = line.IndexOf('"');
                    if (q1 < 0) continue;
                    var q2 = line.IndexOf('"', q1 + 1);
                    if (q2 < 0) continue;
                    var name = line.Substring(q1 + 1, q2 - q1 - 1);
                    if (name.Length == 0 || name[0] == '_') continue;

                    var colon = line.IndexOf(':', q2);
                    if (colon < 0) continue;
                    var tail = line.Substring(colon + 1).Trim().TrimEnd(',', ' ');
                    int v;
                    if (int.TryParse(tail, out v) && v > 0) Counts[name] = v;
                }

                if (Sampled.Count > 0)
                    log.LogInfo($"FSM usage data carried forward: {Counts.Count} type(s), " +
                                $"{Sampled.Count} scene(s) already sampled for this build " +
                                "- those will not be walked again.");
            }
            catch (Exception) { /* a fresh start is a valid outcome here */ }
        }

        private static void Write()
        {
            var dir = CatalogueIO.Directory();
            System.IO.Directory.CreateDirectory(dir);

            var sb = new StringBuilder(Counts.Count * 48 + 512);
            sb.Append("{\n");
            Stamp.Current().WriteTo(sb);

            // Which scenes have already been walked for this build. Reloaded next session
            // so their cost is paid once per build rather than once per launch.
            sb.Append(",\n  \"_scenes\": [\n");
            var firstScene = true;
            foreach (var s in Sampled)
            {
                if (!firstScene) sb.Append(",\n");
                firstScene = false;
                sb.Append("    ").Append(Json.Str(s));
            }
            sb.Append("\n  ],\n");

            // FSM template names, for the editor's template dropdown. They live in this
            // file rather than the catalogue because they are ASSETS - not resident inside
            // BasePlugin.Load(), so the harvest can only ever write an empty list. One
            // line, which is what LoadExisting expects.
            sb.Append("  \"templates\": [");
            var firstTpl = true;
            foreach (var n in TemplateNames)
            {
                if (!firstTpl) sb.Append(", ");
                firstTpl = false;
                sb.Append(Json.Str(n));
            }
            sb.Append("],\n  \"uses\": {\n");

            // One key per line, because LoadExisting reads it line by line.
            var first = true;
            foreach (var kv in Counts)
            {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("    ").Append(Json.Str(kv.Key)).Append(": ").Append(kv.Value);
            }
            sb.Append("\n  }\n}\n");

            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, FileName), sb.ToString());
        }
    }
}
