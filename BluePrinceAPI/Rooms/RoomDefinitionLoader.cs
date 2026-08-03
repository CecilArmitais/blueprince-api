using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace BluePrinceAPI
{
    /// <summary>
    /// Reads <see cref="RoomDefinition"/>s from JSON on disk.
    ///
    /// Definitions live outside the assembly on purpose. During the
    /// investigation each single-variable change cost an in-game day to
    /// evaluate; if a rarity tweak also required a rebuild, a redeploy and a
    /// game restart, iteration would be impractical. A room author should be
    /// able to edit a file and reload.
    /// </summary>
    public static class RoomDefinitionLoader
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling         = JsonCommentHandling.Skip,
            AllowTrailingCommas         = true,
        };

        /// <summary>Same leniency as <see cref="Options"/>, for raw document peeks.</summary>
        private static readonly JsonDocumentOptions DocumentOptions = new JsonDocumentOptions
        {
            CommentHandling     = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>
        /// Parse a definition from JSON text. Returns null and logs on failure -
        /// a malformed definition is an authoring mistake to report, not an
        /// exception to propagate into the game's frame loop.
        /// </summary>
        public static RoomDefinition FromJson(string json, string sourceLabel = "<string>")
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                Plugin.Logger?.LogError($"room definition {sourceLabel}: empty.");
                return null;
            }

            try
            {
                var def = JsonSerializer.Deserialize<RoomDefinition>(json, Options);
                if (def == null)
                    Plugin.Logger?.LogError($"room definition {sourceLabel}: parsed to null.");
                return def;
            }
            catch (JsonException ex)
            {
                Plugin.Logger?.LogError($"room definition {sourceLabel}: invalid JSON - {ex.Message}");
                return null;
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError($"room definition {sourceLabel}: {ex.GetType().Name} - {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Load one definition from a file. The file name (without extension)
        /// becomes the room id when the document does not set one.
        /// </summary>
        public static RoomDefinition FromFile(string path)
        {
            if (!File.Exists(path))
            {
                Plugin.Logger?.LogError($"room definition '{path}': file not found.");
                return null;
            }

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError($"room definition '{path}': cannot read - {ex.Message}");
                return null;
            }

            var def = FromJson(text, Path.GetFileName(path));
            if (def == null) return null;

            if (string.IsNullOrWhiteSpace(def.Id))
                def.Id = Path.GetFileNameWithoutExtension(path);

            return def;
        }

        /// <summary>
        /// Load a definition from a TextAsset inside a loaded AssetBundle.
        ///
        /// This is the intended shipping form: a room travels as ONE file, the
        /// bundle carrying both its manifest and the geometry that manifest
        /// names. A loose JSON beside the DLL stays supported for iteration,
        /// because editing a file beats rebuilding a bundle when you are only
        /// changing a rarity.
        /// </summary>
        public static RoomDefinition FromBundle(string textAssetName)
        {
            var json = BundleLoader.FindText(textAssetName);
            if (json == null)
            {
                Plugin.Logger?.LogError(
                    $"room manifest '{textAssetName}' not found in any loaded bundle. " +
                    $"Cached text assets: [{string.Join(", ", BundleLoader.TextAssetNames())}]");
                return null;
            }

            var def = FromJson(json, "bundle:" + textAssetName);
            if (def == null) return null;

            // textAssetName arrives qualified ("myBundle:scratch_room"). Split
            // it: the left half is the room's namespace, the right half its
            // default id.
            var bare = textAssetName;
            var cut  = textAssetName.IndexOf(BundleLoader.Separator);
            if (cut > 0)
            {
                def.SourceBundle = textAssetName.Substring(0, cut);
                bare = textAssetName.Substring(cut + 1);
            }

            if (string.IsNullOrWhiteSpace(def.Id))
                def.Id = bare;

            return def;
        }

        /// <summary>
        /// True when a bundled text asset is one of the NON-room documents a room
        /// bundle legitimately carries: an FSM document or an array-list document.
        ///
        /// This has to be a positive test on the intruder, because the room-shaped
        /// test cannot reject them. <see cref="RoomDefinition.PrefabName"/> derives
        /// from <see cref="RoomDefinition.Id"/>, which <see cref="FromBundle"/>
        /// defaults to the text asset's own name - so it is never empty. And
        /// <see cref="RoomDefinition.EngineName"/> derives from Name, which every
        /// FSM document also carries (<c>"name": "FSM"</c>). Both came out
        /// non-empty, so an FSM document passed for a room and was then reported as
        /// a failed registration: five [Error] lines per launch for entirely correct
        /// input, saved from registering a phantom room only by POOLS_EMPTY.
        ///
        /// The families are told apart by their version key, which does not
        /// collide: a room manifest carries <c>schemaVersion</c>, an FSM or
        /// array-list document carries <c>schema</c>.
        /// </summary>
        private static bool IsNonRoomDocument(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;

            try
            {
                using (var doc = JsonDocument.Parse(json, DocumentOptions))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return false;

                    // An explicit room manifest wins, whatever else it carries.
                    if (root.TryGetProperty("schemaVersion", out _)) return false;
                    return root.TryGetProperty("schema", out _);
                }
            }
            catch
            {
                // Malformed text is not our call to diagnose here - let the room
                // parser report it with its own message.
                return false;
            }
        }

        /// <summary>
        /// Load every room manifest found in loaded bundles. A bundle is
        /// self-describing: the consumer does not need to know the manifest's
        /// name in advance.
        /// </summary>
        public static List<RoomDefinition> FromLoadedBundles()
        {
            var results = new List<RoomDefinition>();
            var names = BundleLoader.TextAssetNames();

            for (var i = 0; i < names.Count; i++)
            {
                // Reject the bundle's FSM and array-list documents BEFORE parsing
                // them as rooms. Done after the fact it is too late: the parse
                // succeeds, the room-shaped test passes, and registration fails
                // loudly on a document that was never a room.
                if (IsNonRoomDocument(BundleLoader.FindText(names[i])))
                {
                    // Say so. Silence here would strand an author whose manifest
                    // happens to carry a 'schema' key with no way to see why their
                    // room never loaded.
                    Plugin.Logger?.LogInfo(
                        $"text asset '{names[i]}' declares 'schema', so it is an FSM or "
                        + "array-list document, not a room manifest; skipped. (A room "
                        + "manifest declares 'schemaVersion'.)");
                    continue;
                }

                var def = FromBundle(names[i]);

                // A TextAsset that is not a room manifest is not an error - a
                // bundle may legitimately carry other text. Require the fields
                // that make it a room before accepting it.
                if (def == null) continue;
                if (string.IsNullOrWhiteSpace(def.EngineName) || string.IsNullOrWhiteSpace(def.PrefabName))
                {
                    Plugin.Logger?.LogInfo(
                        $"text asset '{names[i]}' is not a room manifest (no engineName/prefabName); skipped.");
                    continue;
                }
                results.Add(def);
            }

            Plugin.Logger?.LogInfo(
                $"found {results.Count} room manifest(s) in {names.Count} bundled text asset(s).");
            return results;
        }

        /// <summary>
        /// Load every *.json in a directory. Bad files are reported and skipped
        /// rather than aborting the batch: one malformed room should not stop
        /// the others from loading.
        /// </summary>
        public static List<RoomDefinition> FromDirectory(string directory)
        {
            var results = new List<RoomDefinition>();

            if (!Directory.Exists(directory))
            {
                Plugin.Logger?.LogWarning($"room definition directory '{directory}' does not exist.");
                return results;
            }

            var files = Directory.GetFiles(directory, "*.json");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);   // deterministic order

            for (var i = 0; i < files.Length; i++)
            {
                var def = FromFile(files[i]);
                if (def != null) results.Add(def);
            }

            Plugin.Logger?.LogInfo(
                $"loaded {results.Count}/{files.Length} room definition(s) from '{directory}'.");
            return results;
        }
    }
}
