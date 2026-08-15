using System;
using System.Collections.Generic;
using System.Text.Json;

namespace BluePrinceAPI
{
    /// <summary>
    /// Everything needed to make one custom room draftable: what it is called, how
    /// often it is drawn, which pools it belongs to, and the geometry, doors, FSMs
    /// and card art it ships with.
    ///
    /// Usually loaded from a bundle's manifest rather than built by hand. Only
    /// <see cref="Id"/>, <see cref="Name"/>, <see cref="RotatorTarget"/> and one entry
    /// in <see cref="Pools"/> are required; everything else has a working default.
    /// Check it with <see cref="RoomApi.Validate"/> before shipping.
    ///
    /// Why these fields and not others, and the measurements behind the defaults:
    /// docs/API-NOTES.md.
    /// </summary>
    public sealed class RoomDefinition
    {
        /// <summary>Lenient: property names are case-insensitive, and comments and
        /// trailing commas are allowed.</summary>
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling         = JsonCommentHandling.Skip,
            AllowTrailingCommas         = true,
        };

        /// <summary>
        /// Parse a definition from JSON text. Returns null and logs the reason on
        /// failure; it never throws.
        ///
        /// To supply your own manifest, three calls:
        /// <code>
        /// BundleLoader.Load(bundlePath);            // geometry
        /// var def = RoomDefinition.Parse(myJson);   // manifest, however you got it
        /// RoomApi.Load(def);                        // register
        /// </code>
        /// </summary>
        public static RoomDefinition Parse(string json, string sourceLabel = "<string>")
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

        /// <summary>Field-for-field copy, used when applying a
        /// <see cref="RoomOverride"/>.</summary>
        internal RoomDefinition ShallowCopy()
        {
            return (RoomDefinition)MemberwiseClone();
        }

        /// <summary>Schema version of this document. Current is 3. Older manifests are
        /// refused rather than half-applied, so re-export rather than editing this
        /// number.</summary>
        public int SchemaVersion { get; set; } = 3;

        /// <summary>
        /// Which bundle this manifest came from — the room's asset namespace. Set by
        /// the loader, never by the author. Unqualified asset names resolve against
        /// this bundle first, then globally; null for a loose JSON definition, which
        /// resolves globally only.
        /// </summary>
        internal string SourceBundle { get; set; }

        /// <summary>
        /// REQUIRED. Stable identifier, never shown to the player. Treat it like a
        /// package name — lowercase, no spaces, and distinctive enough that another
        /// mod will not pick the same one.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// REQUIRED. The room's display name, as the player sees it.
        ///
        /// <see cref="EngineName"/>, <see cref="RoomName"/> and the card title are all
        /// derived from this, so there is one name to get right rather than four. Set
        /// <see cref="Headline"/> only if the card needs rich-text styling.
        /// </summary>
        public string Name { get; set; }

        // --- REQUIRED: the engine ------------------------------------------

        /// <summary>Name of the engine GameObject. Derived: <see cref="Name"/>
        /// uppercased.</summary>
        public string EngineName =>
            string.IsNullOrWhiteSpace(Name) ? null : Name.Trim().ToUpperInvariant();

        /// <summary>Name for the synthesised prefab GameObject. Derived from
        /// <see cref="Id"/>. It has to be unique in the scene — which is why the id
        /// must be distinctive, and the validator checks it.</summary>
        public string PrefabName => string.IsNullOrWhiteSpace(Id) ? null : Id.Trim();

        /// <summary>
        /// The engine's RARITY string. Derived from <see cref="BaseRarity"/>, never
        /// authored — the two cannot disagree.
        ///
        /// NOT SUPPORTED: rarity shifting on a custom room. The engine is rebuilt on
        /// every scene load and this value re-written, which may clobber a shift the
        /// player earned.
        /// </summary>
        public string Rarity => BaseRarity.ToString();

        /// <summary>
        /// REQUIRED. Name of the rotator object the engine points at. It decides where
        /// the game may legally place the room, so it MUST match the door layout.
        ///
        /// Getting it wrong or leaving it null softlocks the game when a draft is
        /// opened while the player stands in the room, with nothing in the log.
        ///
        /// COPY A WHOLE ROW — rotator, walls and doors are one decision, not three:
        /// <code>
        /// shape     rotator             walls N/S/E/W              doors
        /// --------  ------------------  -------------------------  -------
        /// dead end  Dead End Rotator    Closed/Door/Closed/Closed  none
        /// straight  Straight Rotator    Door/Door/Closed/Closed    N,S
        /// corner    Corner Rotator      Closed/Door/Closed/Door    S,W
        /// T         T Rotator           Closed/Door/Door/Door      S,E,W
        /// 4-way     4way Rotator        Door/Door/Door/Door        N,S,E,W
        /// </code>
        /// A dead end declares WallSouth = Door but leaves <see cref="Doors"/> empty:
        /// Room.Wall* describes OPENINGS, not door objects.
        /// </summary>
        public string RotatorTarget { get; set; } = "Dead End Rotator";

        // --- REQUIRED: the database record ----------------------------------

        /// <summary>How rare the room is. 1-4 are the draftable tiers; 0 appears to
        /// mean "not draftable" and the validator warns on it.</summary>
        public int BaseRarity { get; set; } = 1;

        // --- REQUIRED: pool membership ---------------------------------------

        /// <summary>Names of the picker lists this room can be drawn from. At
        /// least one is required. Both the UntouchedPickers baseline and the
        /// live PLAN PICKER copy are matched by name, so naming a pool joins
        /// every list that carries that name.</summary>
        public List<string> Pools { get; set; } = new List<string>();

        /// <summary>
        /// How many COPIES of this room to put in each pool it joins. Ship at 1; the
        /// validator warns above that.
        ///
        /// Raising it is a testing aid — more copies means better odds, so a room that
        /// still never appears is real evidence rather than bad luck. Harmless to
        /// change, since pools are rebuilt from scratch on every scene load.
        /// </summary>
        public int RoomCount { get; set; } = 1;

        // --- Optional: cosmetic and behavioural ------------------------------

        /// <summary>Display name on the draft card. Optional: unset, the card
        /// shows <see cref="Name"/>. It exists separately only because the card
        /// accepts rich text, so a room can style its title without that styling
        /// leaking into the engine object's name. Proven removable outright —
        /// with neither this nor a Name the card just renders blank white.</summary>
        public string Headline { get; set; }

        /// <summary>What actually goes on the card: <see cref="Headline"/> where
        /// one is given, otherwise the room's name.</summary>
        public string HeadlineText =>
            string.IsNullOrWhiteSpace(Headline) ? Name : Headline;

        /// <summary>Draft-card flavour text. Optional.</summary>
        public string Description { get; set; }

        /// <summary>Rich-text type line on the card, e.g.
        /// "&lt;color=#0093ec&gt;Blueprint&lt;/color&gt;". Optional.</summary>
        public string TypeText { get; set; }

        /// <summary>The engine's ROOM NAME variable. DERIVED from
        /// <see cref="Name"/>, which is what keeps the game's own
        /// "upper(ROOM NAME) == object name" invariant true by construction.
        /// That invariant is a convention the game maintains and does not
        /// enforce, so nothing would have caught us breaking it.</summary>
        public string RoomName => Name;

        /// <summary>RoomTemplate.GemCost.</summary>
        public int GemCost { get; set; }

        /// <summary>RoomTemplate.IsDeadEnd. Note the game derives this from
        /// DeadEnds pool membership rather than from wall configuration, so
        /// setting it here without the matching pool is inconsistent.</summary>
        public bool IsDeadEnd { get; set; }

        // THE EIGHT PER-FACING TEXTURES, named explicitly (schema 3).
        //
        // The engine carries eight Texture variables and picks one by the room's
        // drafted orientation: a titled CARD per facing, and a smaller name-only
        // variant per facing that the game uses as the MAP TILE. The engine's own
        // variable names for the latter end in `_textless`, which describes the art
        // rather than the job — "map tile" is what it is for, and what these fields
        // are called.
        //
        // Schema 2 named only `Icon` and found the other seven BY FILENAME CONVENTION
        // (`foo-n` -> `foo-e`, `foo-n-textless`, ...).
        //
        // > **CORRECTED 2026-08-15. That resolver is GONE, and this comment claimed
        // > otherwise.** It said the convention "still works and is still the fallback
        // > — see RoomBuilder — because bundles built against schema 2 depend on it".
        // > None of that is true now: RoomBuilder resolves only through
        // > ExplicitTextureFor, and RoomValidator REFUSES a schema 2 manifest outright
        // > rather than loading it. The claim survived the schema 3 change because
        // > nothing checks prose. An author who believed it would ship one texture,
        // > expect eight, and get blank map tiles.
        //
        // A ROOM NEEDS EIGHT IMAGES to match a stock one. Measured over all 172 engines
        // carrying texture variables: 124 use 8 fully distinct textures, and 675 of 688
        // <DIR> / <DIR>_textless pairs hold DIFFERENT objects. Cards are 512x512, map
        // tiles 256x256.
        //
        // THE TWO SHARE A NAME IN STOCK DATA. 'aquarium-n' is both the 512 card and the
        // 256 map tile - different assets, same string. Nothing here can reproduce that:
        // BundleLoader resolves by name and keeps the first match, so a custom bundle
        // MUST give its cards and map tiles distinct filenames. That is the practical
        // reason these are eight named fields rather than a convention.
        //
        // FALLBACK for anything left null: a map tile takes its own facing's CARD, and
        // that is the whole of it. Card-first is a sensible degradation - a scaled
        // titled card beats the wrong facing - not an imitation of the game, which
        // supplies real art for all eight. A card left null resolves to nothing, and
        // the builder warns that the room will render blank.
        public string CardNorth { get; set; }
        public string CardSouth { get; set; }
        public string CardEast  { get; set; }
        public string CardWest  { get; set; }

        public string MapNorth  { get; set; }
        public string MapSouth  { get; set; }
        public string MapEast   { get; set; }
        public string MapWest   { get; set; }

        /// <summary>
        /// The explicit name for one engine texture variable, or null if this room
        /// does not name it. `variable` is the ENGINE's name — `NORTH`, `WEST`,
        /// `SOUTH_textless` and so on — so the mapping from the game's vocabulary to
        /// ours lives in exactly one place.
        /// </summary>
        public string ExplicitTextureFor(string variable)
        {
            switch (variable)
            {
                case "NORTH":          return CardNorth;
                case "SOUTH":          return CardSouth;
                case "EAST":           return CardEast;
                case "WEST":           return CardWest;
                case "NORTH_textless": return MapNorth;
                case "SOUTH_textless": return MapSouth;
                case "EAST_textless":  return MapEast;
                case "WEST_textless":  return MapWest;
            }
            return null;
        }

        /// <summary>The room's icon in RoomDatabase, which is the north card rather
        /// than a separate image — there is no ninth picture to supply.</summary>
        public string PrimaryIcon
        {
            get { return CardNorth; }
        }

        /// <summary>
        /// Name of a PREFAB from a loaded bundle, instantiated as the room's static
        /// contents. This is how authored layout reaches the game — a prefab keeps its
        /// whole hierarchy and transforms, where loose meshes would lose them.
        ///
        /// Instantiated at identity under the room root, so author it in place.
        ///
        /// BUILT-IN COMPONENTS ONLY. Transform, MeshFilter, MeshRenderer, colliders,
        /// Light and AudioSource are fine. Do NOT include game MonoBehaviours such as
        /// Room or PlayMakerFSM; the API synthesises those at runtime.
        /// </summary>
        public string Shell { get; set; }

        /// <summary>Material applied to every renderer in the shell that has none.
        /// Resolved by name, bundle first then the game, so a room can name its own or
        /// borrow a stock one.
        ///
        /// The default is a game atlas: on a mesh whose UVs were not authored for it
        /// the result is obviously wrong at a glance, which is what a fallback should
        /// be.</summary>
        public string ShellMaterial { get; set; } = "Bequest__MasterMaterial";

        // NO FLOOR FIELD. It was removed in schema 2, and the reason is worth
        // stating because "make the floor optional" would have been the obvious
        // smaller change.
        //
        // A synthesised floor is the API guessing at geometry. It only ever
        // helped a room with NO contents - and a room with no contents is a
        // scaffolding stage, not something anyone ships. The moment a room has
        // its own floor mesh, the generated slab is either redundant or fighting
        // it, and an author with a floor baked into one room-shell mesh should
        // not have to name part of that mesh "floor" to satisfy us.
        //
        // What actually mattered was never the slab; it was COLLISION. A room
        // you fall through drops you straight into the next day. So the exporter
        // measures walkability directly - it grid-samples the footprint and
        // casts downward against the room's own colliders - and refuses a room
        // the player would fall through. That checks the real property instead of
        // substituting for it.

        /// <summary>
        /// Optional Room component on the prefab root: wall configuration, room type,
        /// size and rotation flags.
        ///
        /// Null means "do not add it", which is a working configuration — the room
        /// drafts and places fine, it is simply a featureless void that any pool
        /// accepts.
        /// </summary>
        public RoomComponentDefinition Room { get; set; }

        /// <summary>
        /// Doors to graft onto the room, cloned from a stock room that already has one
        /// on that side. Empty is a working configuration — many stock rooms have no
        /// door objects, the neighbouring room or the grid owning them instead.
        /// </summary>
        public List<DoorDefinition> Doors { get; set; } = new List<DoorDefinition>();

        /// <summary>
        /// FSMs to install on the built room, each a TextAsset in the same bundle
        /// holding a document the exporter produced.
        ///
        /// Independent of <see cref="ArrayLists"/> — either can appear alone, and a
        /// proxy can serve several FSMs. Each entry's Target is what places it.
        /// </summary>
        public List<FsmDefinition> Fsms { get; set; } = new List<FsmDefinition>();

        /// <summary>
        /// ArrayList proxies to build on the room. These cannot ship in a bundle — the
        /// component is a game type and its contents point at objects that only exist
        /// at runtime — so each document names its contents and the API resolves them
        /// live.
        /// </summary>
        public List<ArrayListDefinition> ArrayLists { get; set; } = new List<ArrayListDefinition>();
    }

    /// <summary>
    /// One FSM document and where it goes. The document says what the FSM is; this
    /// says where it belongs, so the same document can be reused on another room.
    /// </summary>
    public sealed class FsmDefinition
    {
        /// <summary>Name of the TextAsset in this room's bundle.</summary>
        public string Document { get; set; }

        /// <summary>
        /// Where the FSM goes. Either a path from the ROOM ROOT — empty or "." meaning
        /// the root itself — or a reference to something outside the room:
        /// <c>asset:Full/Path</c>, <c>pool:Pool/Prefab</c> or <c>uobj:Type:name</c>.
        ///
        /// An external target is re-applied on every scene load, since most such hosts
        /// are rebuilt with the scene; a room-relative one is installed once.
        ///
        /// Order matters when two FSMs share a target and a name: references encode an
        /// ordinal taken from attach order, which is the order they appear here.
        /// </summary>
        public string Target { get; set; }
    }

    /// <summary>
    /// One ArrayList proxy and where it goes.
    /// </summary>
    public sealed class ArrayListDefinition
    {
        /// <summary>Name of the TextAsset in this room's bundle.</summary>
        public string Document { get; set; }

        /// <summary>
        /// Where the proxy goes — same forms as <see cref="FsmDefinition.Target"/>.
        ///
        /// A proxy is addressed by its referenceName and the object it sits on, so an
        /// FSM using UseOwner needs its proxy on the SAME object. Order does not
        /// matter here; proxies are found by name rather than by position.
        /// </summary>
        public string Target { get; set; }
    }

    /// <summary>
    /// Where one door sits on the room. Direction picks the wall;
    /// <see cref="Inset"/> and <see cref="Offset"/> position it along that wall.
    ///
    /// The door's geometry is not described here — doors are authored content and
    /// ship inside the room prefab. This record only says where to put one.
    ///
    /// Measured stock values for both distances: docs/API-NOTES.md.
    /// </summary>
    public sealed class DoorDefinition
    {
        /// <summary>N, S, E or W. Determines which wall the door is on, and its
        /// rotation. Position along that wall is set by
        /// <see cref="Inset"/> and <see cref="Offset"/>.</summary>
        public string Direction { get; set; }

        /// <summary>
        /// Distance from the room's centre to the door, perpendicular to its wall.
        /// Default 4.326, the most common stock value — but stock rooms genuinely
        /// vary, so this is an authoring dimension rather than a constant to match.
        ///
        /// Past 5 the door leaves the 10x10 footprint and lands in the neighbouring
        /// room; the validator warns rather than refusing.
        /// </summary>
        public float Inset { get; set; } = 4.326f;

        /// <summary>
        /// Shift along the wall, sideways. Default 0 centres the door, which is what
        /// every stock room does; set it to put two doors on one wall, or to line one
        /// up with off-centre geometry.
        ///
        /// Positive moves the door to your right as you stand in the room facing it —
        /// the same rule on all four walls. Past 5 it is around the corner and the
        /// validator warns.
        /// </summary>
        public float Offset { get; set; }

        // --- WHAT A DOOR RECORD NO LONGER CARRIES ---------------------------
        //
        // Direction, Inset and Offset above are the whole type. Everything else was
        // removed once doors became AUTHORED CONTENT: they ship inside the room prefab
        // like the floor does, so nothing at runtime constructs a door and there is
        // nothing for these to configure.
        //
        // Removed 2026-08-06, after the hierarchy collapse:
        //
        //   panelMesh, placeholderPanel, panelMaterial     art for a panel we no
        //   frameMesh,  frameMaterial                      longer build; the author's
        //   handleMesh, handleMaterial, handleOffset       own meshes ship in the prefab
        //
        // These were not merely unread - they were still VALIDATED, so a room could be
        // warned that `panelMesh` did not resolve in any bundle, about a mesh nothing
        // would ever have used. A check that can only produce false alarms is worse than
        // no check.
        //
        // Removed 2026-08-02, earlier and for a different reason - handleRotation,
        // handleReturnRotation, openVolume and lockedVolume. They fed DoorTuner and never
        // reached play at all: a templated FSM rebuilds from its template when the room is
        // drafted, discarding anything written to the instance. That capability returns as
        // an authored, UNTEMPLATED panel FSM generated by the editor - see ROADMAP,
        // "Editor UI refinement".
        //
        // Also gone: the DoorFsmTemplate / DoorModelTemplate / DeadEndFinderTemplate
        // constants. The three names are unchanged - `doorfsm-new`, `Basic Door B`,
        // `deadendfinder` - but they now live where they are actually used, in the
        // component.template field of the FSM documents the room ships, and FsmImport
        // reports a template this build lacks. Validating our own constants checked
        // something no room depended on, and missed the templates rooms DO name.
        //
        // The survey behind the fixed door-model choice - six of seven hinged templates
        // being mechanically identical - moved to
        // games/blue-prince/doors-system.md, "Choosing between the panel templates".
    }

    /// <summary>
    /// Values for the prefab root's Room component. Wall configuration is what makes a
    /// room legal at a given grid position, and it is why the same room appears in
    /// several position pools.
    ///
    /// Stock-room distributions for each field: docs/API-NOTES.md.
    /// </summary>
    public sealed class RoomComponentDefinition
    {
        /// <summary>One of: Generic, Garage, Entrance, Border_buster, Moving,
        /// Secret_Garden, Terrace, Clock_tower, Patio, Veranda.
        /// Generic covers 92 of the 101 stock rooms.</summary>
        public string RoomType { get; set; } = "Generic";

        /// <summary>Closed, Door or Window.</summary>
        public string WallNorth { get; set; } = "Closed";

        /// <summary>Closed, Door or Window — but in practice Door. Every stock room
        /// declares Door here, because rooms are authored facing one way and rotated
        /// into place, so south is the entrance side. The validator warns
        /// otherwise.</summary>
        public string WallSouth { get; set; } = "Door";

        public string WallEast { get; set; } = "Closed";
        public string WallWest { get; set; } = "Closed";

        /// <summary>Grid footprint. 10 on 100 of the 101 stock rooms; the sole
        /// exception is Conservatory at 15.</summary>
        public float RoomSize { get; set; } = 10f;

        /// <summary>Whether the room may sit in a corner. 32 of 101 set it.</summary>
        public bool CornerCase { get; set; }

        /// <summary>Whether the room is rotated to fit its position. Set on
        /// every stock room; the rotation itself is driven by the rotator the
        /// engine's RotatorTarget names.</summary>
        public bool RandomRotation { get; set; } = true;

        public bool AlwaysOffExterior { get; set; }
        public bool IndirectOffExterior { get; set; }

        /// <summary>Audio falloff radius. Corridor uses 3, Closet 2. Left at 0
        /// the room is silent rather than broken, but matching stock costs
        /// nothing.</summary>
        public float EntranceRadius { get; set; } = 3f;
    }

}
