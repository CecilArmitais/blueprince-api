using System.Collections.Generic;
using System.Text.Json;

namespace BluePrinceAPI
{
    /// <summary>
    /// Finding room manifests inside loaded AssetBundles.
    ///
    /// INTERNAL, unlike the parsing half. A bundle is self-describing - the consumer
    /// hands <see cref="RoomApi.LoadFromBundle"/> a path and the manifest is found for
    /// them - so nothing here is a call an author makes. The half that IS theirs,
    /// turning JSON text into a definition, lives on
    /// <see cref="RoomDefinition.Parse"/>.
    ///
    /// This was <c>RoomDefinitionLoader</c> until 2026-08-14, a public class with five
    /// entry points of which exactly one was ever called from outside it.
    /// </summary>
    internal static class RoomManifests
    {
        /// <summary>Same leniency as <see cref="RoomDefinition.Parse"/>, for raw document peeks.</summary>
        private static readonly JsonDocumentOptions DocumentOptions = new JsonDocumentOptions
        {
            CommentHandling     = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>
        /// Load a definition from a TextAsset inside a loaded AssetBundle.
        ///
        /// This is the intended shipping form: a room travels as ONE file, the bundle
        /// carrying both its manifest and the geometry that manifest names.
        /// </summary>
        internal static RoomDefinition FromBundle(string textAssetName)
        {
            var json = BundleLoader.FindText(textAssetName);
            if (json == null)
            {
                Plugin.Logger?.LogError(
                    $"room manifest '{textAssetName}' not found in any loaded bundle. " +
                    $"Cached text assets: [{string.Join(", ", BundleLoader.TextAssetNames())}]");
                return null;
            }

            var def = RoomDefinition.Parse(json, "bundle:" + textAssetName);
            if (def == null) return null;

            // textAssetName arrives qualified ("myBundle:scratch_room"). Split it: the
            // left half is the room's namespace, the right half its default id.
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
        /// True when a bundled text asset is one of the NON-room documents a room bundle
        /// legitimately carries: an FSM document or an array-list document.
        ///
        /// This has to be a positive test on the intruder, because the room-shaped test
        /// cannot reject them. <see cref="RoomDefinition.PrefabName"/> derives from
        /// <see cref="RoomDefinition.Id"/>, which <see cref="FromBundle"/> defaults to the
        /// text asset's own name - so it is never empty. And
        /// <see cref="RoomDefinition.EngineName"/> derives from Name, which every FSM
        /// document also carries (<c>"name": "FSM"</c>). Both came out non-empty, so an
        /// FSM document passed for a room and was then reported as a failed registration:
        /// five [Error] lines per launch for entirely correct input, saved from
        /// registering a phantom room only by POOLS_EMPTY.
        ///
        /// The families are told apart by their version key, which does not collide: a
        /// room manifest carries <c>schemaVersion</c>, an FSM or array-list document
        /// carries <c>schema</c>.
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
                // Malformed text is not our call to diagnose here - let the room parser
                // report it with its own message.
                return false;
            }
        }

        /// <summary>
        /// Load every room manifest found in loaded bundles. A bundle is self-describing:
        /// the consumer does not need to know the manifest's name in advance.
        /// </summary>
        internal static List<RoomDefinition> FromLoadedBundles()
        {
            var results = new List<RoomDefinition>();
            var names = BundleLoader.TextAssetNames();

            for (var i = 0; i < names.Count; i++)
            {
                // Reject the bundle's FSM and array-list documents BEFORE parsing them as
                // rooms. Done after the fact it is too late: the parse succeeds, the
                // room-shaped test passes, and registration fails loudly on a document
                // that was never a room.
                if (IsNonRoomDocument(BundleLoader.FindText(names[i])))
                {
                    // Say so. Silence here would strand an author whose manifest happens
                    // to carry a 'schema' key with no way to see why their room never
                    // loaded.
                    Plugin.Logger?.LogInfo(
                        $"text asset '{names[i]}' declares 'schema', so it is an FSM or "
                        + "array-list document, not a room manifest; skipped. (A room "
                        + "manifest declares 'schemaVersion'.)");
                    continue;
                }

                var def = FromBundle(names[i]);

                // A TextAsset that is not a room manifest is not an error - a bundle may
                // legitimately carry other text. Require the fields that make it a room
                // before accepting it.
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
    }
}
