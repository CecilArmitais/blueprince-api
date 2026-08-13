using System.Text;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// Reads back what a registration ACTUALLY produced, rather than what it
    /// tried to do.
    ///
    /// This exists because of a concrete gap: the apply step logged "joined 2
    /// pool list(s)", which counted the Add() calls made, not the engine's
    /// presence in those lists afterwards. When a room then failed to appear
    /// over two in-game days, that log could not distinguish bad luck from a
    /// registration that silently did not take - the two look identical.
    ///
    /// Everything here is read-only.
    /// </summary>
    internal static class RoomDiagnostics
    {
        public static void LogAudit(RoomDefinition def, GameObject engine, SceneRefs refs)
        {
            var log = Plugin.Logger;
            if (log == null || engine == null) return;

            var sb = new StringBuilder();
            sb.Append($"audit '{def.Id}':");

            // --- Layer 4: is the database record actually retrievable? --------
            // GetRoomByName matches on SourceGameobject.name, case-insensitively.
            var byName = refs.Database.GetRoomByName(def.EngineName);
            if (byName == null)
            {
                sb.Append($"\n    RoomDatabase.GetRoomByName('{def.EngineName}') -> NOT FOUND");
            }
            else
            {
                sb.Append($"\n    RoomDatabase.GetRoomByName('{def.EngineName}') -> ok " +
                          $"(BaseRarity={byName.BaseRarity}, IsDeadEnd={byName.IsDeadEnd}, " +
                          $"GemCost={byName.GemCost}, SourceFSM={(byName.SourceFSM == null ? "NULL" : "set")})");
            }

            // --- Layer 3: read the pools back --------------------------------
            var totalHits = 0;
            if (def.Pools != null)
            {
                for (var i = 0; i < def.Pools.Count; i++)
                {
                    var poolName = def.Pools[i];
                    var proxies  = SceneRefs.FindPools(poolName);

                    for (var j = 0; j < proxies.Count; j++)
                    {
                        var proxy = proxies[j];

                        // Read back the list the room was actually WRITTEN to. Auditing
                        // the live list of the outer pool would report zero for a room
                        // that is correctly registered in its prefill - a false alarm
                        // indistinguishable from the real failure this audit exists for.
                        var which = PoolAccess.ListName(poolName);
                        var size  = PoolAccess.Size(proxy, poolName);
                        if (size < 0)
                        {
                            sb.Append($"\n    pool '{poolName}' @ {PathOf(proxy.transform)}: " +
                                      $"{which} list is NULL");
                            continue;
                        }

                        var hits = PoolAccess.Count(proxy, poolName, engine);
                        totalHits += hits;
                        sb.Append($"\n    pool '{poolName}' @ {PathOf(proxy.transform)}: " +
                                  $"{size} entries in the {which} list, contains engine x{hits}");
                    }
                }
            }

            // --- The hypothesis: a second draw path through C# decks ----------
            //
            // RoomDraftHelper carries Common/CommonGems/Rare/RareGems proxies
            // matching the RoomDraftType enum, and has CreateDeck/DrawDeck. If
            // the draft builds its deck from these rather than from the position
            // pools, an engine present only in the position pools would never be
            // offered. Reported either way - absence here is only meaningful
            // alongside whether stock rooms are present, which the counts show.
            sb.Append("\n    helper decks: ");
            sb.Append(DeckState("Common",     refs.Helper.Common,     engine));
            sb.Append(DeckState("CommonGems", refs.Helper.CommonGems, engine));
            sb.Append(DeckState("Rare",       refs.Helper.Rare,       engine));
            sb.Append(DeckState("RareGems",   refs.Helper.RareGems,   engine));
            sb.Append(DeckState("DeadEnds",   refs.Helper.DeadEnds,   engine));

            log.LogInfo(sb.ToString());

            if (totalHits == 0)
            {
                log.LogError(
                    $"room '{def.Id}': the engine is in NO pool list after registration. " +
                    "It cannot be drawn. This is a registration failure, not bad luck.");
            }
        }

        /// <summary>
        /// "Name=n/total" - n occurrences of our engine, total entries in the
        /// deck. The total matters: a deck of 0 entries means the deck is not in
        /// use, which is a different conclusion from our room being missing from
        /// a populated one.
        /// </summary>
        private static string DeckState(string name, PlayMakerArrayListProxy proxy, GameObject engine)
        {
            if (proxy == null) return $"{name}=<null proxy> ";

            var list = proxy.arrayList;
            if (list == null) return $"{name}=<null list> ";

            return $"{name}={CountOccurrences(list, engine)}/{list.Count} ";
        }

        /// <summary>
        /// Count entries identical to <paramref name="engine"/>.
        ///
        /// Compares instance IDs rather than references: entries come back as
        /// Il2CppSystem.Object and a managed-side reference comparison would be
        /// comparing wrappers, not the objects they point at.
        /// </summary>
        private static int CountOccurrences(Il2CppSystem.Collections.ArrayList list, GameObject engine)
        {
            var wanted = engine.GetInstanceID();
            var hits   = 0;

            for (var i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                if (entry == null) continue;

                var go = entry.TryCast<GameObject>();
                if (go == null) continue;
                if (go.GetInstanceID() == wanted) hits++;
            }
            return hits;
        }

        private static string PathOf(Transform t)
        {
            var sb = new StringBuilder(t.name);
            var p  = t.parent;
            var guard = 0;

            while (p != null && guard++ < 12)
            {
                sb.Insert(0, p.name + "/");
                p = p.parent;
            }
            return sb.ToString();
        }
    }
}
