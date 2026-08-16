using System;
using System.Text;
using UnityEngine;

namespace BluePrinceAPI.Catalogue
{
    /// <summary>
    /// What build a generated file was made from — and the answer to "is this stale?".
    ///
    /// ── THE STAMP TRAVELS INSIDE THE ARTIFACT ────────────────────────────────────
    ///
    /// Written as the FIRST key of each generated file, never as a sidecar and never into
    /// the log. A sidecar can drift from the file it describes; the log is worse still,
    /// because BepInEx keeps one <c>LogOutput.log</c> with no rotation and rewrites it
    /// every launch — one run without this plugin and the fact is gone. Being first also
    /// means the staleness check reads a couple of kilobytes rather than parsing ~900 KB.
    ///
    /// ── WHAT IDENTIFIES A BUILD ──────────────────────────────────────────────────
    ///
    /// <c>buildGuid</c> is the discriminator, not the version string: it changes on every
    /// build, so it catches a patch that ships without moving the version. The version is
    /// carried anyway because it is the only part a human recognises.
    ///
    /// The editor cannot read either at rest — they are runtime values — so
    /// <c>gameAssemblyBytes</c> and <c>gameAssemblyUtc</c> are recorded for it. Those it
    /// CAN check against the install without launching the game, alongside the version
    /// string that sits in <c>globalgamemanagers</c>.
    ///
    /// <c>BLUE PRINCE.exe</c> is deliberately not used. Its FileVersion is the UNITY
    /// version (6000.0.58.9625317) and its timestamp is months older than
    /// GameAssembly.dll — it does not move when the game patches. It looks exactly like
    /// the right file and is not.
    /// </summary>
    internal sealed class Stamp
    {
        internal int Schema;
        internal string GameVersion;
        internal string BuildGuid;
        internal string UnityVersion;
        internal long GameAssemblyBytes;
        internal string GameAssemblyUtc;

        internal static Stamp Current()
        {
            var s = new Stamp
            {
                Schema = CatalogueHarvest.SchemaVersion,
                GameVersion = Application.version,
                BuildGuid = Application.buildGUID,
                UnityVersion = Application.unityVersion,
                GameAssemblyBytes = -1,
                GameAssemblyUtc = null,
            };

            try
            {
                var root = System.IO.Directory.GetParent(Application.dataPath).FullName;
                var ga = new System.IO.FileInfo(System.IO.Path.Combine(root, "GameAssembly.dll"));
                if (ga.Exists)
                {
                    s.GameAssemblyBytes = ga.Length;
                    s.GameAssemblyUtc = ga.LastWriteTimeUtc.ToString("O");
                }
            }
            catch (Exception) { /* the editor falls back to buildGuid comparison */ }

            return s;
        }

        internal void WriteTo(StringBuilder sb)
        {
            sb.Append("  \"_meta\": {\n");
            sb.Append("    \"schema\": ").Append(Schema).Append(",\n");
            sb.Append("    \"gameVersion\": ").Append(Json.Str(GameVersion)).Append(",\n");
            sb.Append("    \"buildGuid\": ").Append(Json.Str(BuildGuid)).Append(",\n");
            sb.Append("    \"unityVersion\": ").Append(Json.Str(UnityVersion)).Append(",\n");
            sb.Append("    \"gameAssemblyBytes\": ").Append(GameAssemblyBytes).Append(",\n");
            sb.Append("    \"gameAssemblyUtc\": ").Append(Json.Str(GameAssemblyUtc)).Append(",\n");
            sb.Append("    \"generatedBy\": ").Append(Json.Str(PluginInfo.Name + " " + PluginInfo.Version)).Append(",\n");
            sb.Append("    \"note\": ").Append(Json.Str(
                "Generated from this install. Game-derived facts only - our own overrides " +
                "and tooltips are applied by the editor at load, so this file is disposable " +
                "and regenerating it cannot destroy authoring work.")).Append("\n");
            sb.Append("  }");
        }

        /// <summary>
        /// Does the file at <paramref name="path"/> already carry this stamp?
        ///
        /// Reads only the head. ANY doubt returns false and costs a re-harvest, which is
        /// a few hundred milliseconds — far cheaper than the failure in the other direction,
        /// where a stale
        /// catalogue describes a build the player is no longer running and nothing says so.
        /// </summary>
        internal static bool MatchesHeadOf(string path, Stamp current)
        {
            try
            {
                if (!System.IO.File.Exists(path)) return false;

                string head;
                using (var fs = System.IO.File.OpenRead(path))
                using (var sr = new System.IO.StreamReader(fs, Encoding.UTF8))
                {
                    var buf = new char[2048];
                    var n = sr.Read(buf, 0, buf.Length);
                    if (n <= 0) return false;
                    head = new string(buf, 0, n);
                }

                return Find(head, "schema") == current.Schema.ToString()
                    && Find(head, "buildGuid") == current.BuildGuid
                    && Find(head, "gameVersion") == current.GameVersion;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The value of <paramref name="key"/> in a JSON head, quoted or bare. Deliberately
        /// not a parser: this reads a fixed 2 KB prefix of a file this code wrote itself,
        /// and pulling in a real parse for that would be the more fragile choice.
        /// </summary>
        private static string Find(string head, string key)
        {
            var at = head.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (at < 0) return null;
            var colon = head.IndexOf(':', at);
            if (colon < 0) return null;

            var i = colon + 1;
            while (i < head.Length && (head[i] == ' ' || head[i] == '\t')) i++;
            if (i >= head.Length) return null;

            if (head[i] == '"')
            {
                var end = head.IndexOf('"', i + 1);
                return end < 0 ? null : head.Substring(i + 1, end - i - 1);
            }

            var stop = i;
            while (stop < head.Length && head[stop] != ',' && head[stop] != '\n' && head[stop] != '}') stop++;
            return head.Substring(i, stop - i).Trim();
        }
    }
}
