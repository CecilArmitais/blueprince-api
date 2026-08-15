using System;
using System.Collections.Generic;
using System.Text.Json;

namespace BluePrinceAPI
{
    /// <summary>
    /// Everything needed to make one custom room draftable.
    ///
    /// The field set is deliberately close to the empirically determined
    /// MINIMUM VIABLE ROOM rather than to the full room anatomy. Each element
    /// below was established by single-variable ablation, one in-game day per
    /// test, by stripping a real room until it stopped working. Fields marked
    /// REQUIRED are the ones whose removal broke it; everything else was proven
    /// removable and is therefore optional here too.
    ///
    /// This is the vertical-slice shape: a synthesised room with no mesh. Asset
    /// bundle fields (meshes, materials, doors, FSM attachments, map tiles) are
    /// not here yet, but the pipeline they will feed is.
    /// </summary>
    public sealed class RoomDefinition
    {
        /// <summary>
        /// Lenient on purpose. Case-insensitivity costs nothing and removes a whole
        /// class of "why is my room not loading" caused by `baseRarity` vs `BaseRarity`;
        /// comments and trailing commas are for the hand-edited case, where a manifest
        /// is a working file rather than a wire format.
        /// </summary>
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling         = JsonCommentHandling.Skip,
            AllowTrailingCommas         = true,
        };

        /// <summary>
        /// Parse a definition from JSON text. Returns null and logs on failure - a
        /// malformed definition is an authoring mistake to report, not an exception to
        /// propagate into the game's frame loop.
        ///
        /// PUBLIC BECAUSE THE HAND-AUTHORED PATH RUNS THROUGH IT. A consumer that wants
        /// to supply its own manifest - from disk, from a config, from anywhere - needs
        /// three calls and no more:
        ///
        ///   BundleLoader.Load(bundlePath);                  // geometry
        ///   var def = RoomDefinition.Parse(myJson);         // manifest, however obtained
        ///   RoomApi.Load(def);                              // register
        ///
        /// The API deliberately ships no file loader of its own. It had one - FromFile
        /// and FromDirectory - and deleted it in 2026-08-14's organisation pass: reading
        /// a file is a line of consumer code, while getting the leniency and the error
        /// reporting right is not, so this is the half worth keeping public.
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

        /// <summary>
        /// Field-for-field copy, used when applying a <see cref="RoomOverride"/>.
        ///
        /// The collections that an override can REPLACE (Pools) are copied so a
        /// patched definition cannot write back into the packaged one. Doors are
        /// shared by reference deliberately: they describe geometry that is
        /// already built and that no override may touch, so copying them would
        /// imply a mutability that does not exist.
        /// </summary>
        internal RoomDefinition ShallowCopy()
        {
            return (RoomDefinition)MemberwiseClone();
        }

        /// <summary>Schema version of this document. Bumped when the shape changes
        /// incompatibly, so an old definition fails loudly instead of subtly.
        ///
        /// VERSION 2 dropped four author-facing fields and renamed a fifth:
        /// `engineName` and `prefabName` are now derived from <see cref="Name"/>
        /// and <see cref="Id"/>; `rarity` from <see cref="BaseRarity"/>;
        /// `doorFsm`, `doorModel` and `deadEndFinder` are fixed internally;
        /// `poolWeight` became <see cref="RoomCount"/>; and the whole `floor`
        /// block is gone. A version-1 manifest names things that no longer
        /// exist, so it is REFUSED rather than silently half-applied - the
        /// dropped fields would be ignored and the room would ship with default
        /// names colliding against every other v1 room.
        /// </summary>
        public int SchemaVersion { get; set; } = 3;

        /// <summary>
        /// Which bundle this manifest came from. Set by the loader, never by the
        /// author - it is the room's NAMESPACE, so letting a manifest declare it
        /// would let a mod claim another mod's assets.
        ///
        /// Unqualified asset names in this definition resolve against this
        /// bundle first, then globally. Null for a loose JSON definition, which
        /// therefore resolves globally only.
        /// </summary>
        internal string SourceBundle { get; set; }

        /// <summary>
        /// Stable identifier for this room, and one of the only two names an
        /// author writes. Never shown to the player.
        ///
        /// It is the room's key everywhere the API needs one: double-registration
        /// detection, log output, and <see cref="PrefabName"/>. Treat it like a
        /// package name - lowercase, no spaces, and distinctive enough that
        /// another mod will not pick the same one.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// The room's name, and the other name an author writes. This is what a
        /// player sees.
        ///
        /// WHY ONE FIELD AND NOT FOUR. The game keeps this name in four places -
        /// the engine object's name, the engine's ROOM NAME variable, the card
        /// HEADLINE, and (by convention) the prefab - and maintains an invariant
        /// between two of them that nothing enforces: `upper(ROOM NAME)` equals
        /// the object name. Every one of those was an author-facing field here,
        /// which meant four chances to write four different names and one silent
        /// failure mode per pair. Deriving them from a single value reproduces
        /// the game's convention by construction.
        ///
        /// <see cref="Headline"/> stays separate ONLY because the card accepts
        /// rich text and a room may legitimately want styling there. Left unset
        /// it falls back to this.
        /// </summary>
        public string Name { get; set; }

        // --- REQUIRED: the engine ------------------------------------------

        /// <summary>
        /// Name of the engine GameObject. DERIVED: <see cref="Name"/> uppercased.
        ///
        /// This is load-bearing beyond cosmetics: <c>RoomDatabase.GetRoomByName</c>
        /// matches on <c>SourceGameobject.name</c> (case-insensitively) — NOT on
        /// Headline and NOT on the engine's ROOM NAME variable. Uppercase is the
        /// game's own convention across all 158 engines.
        /// </summary>
        public string EngineName =>
            string.IsNullOrWhiteSpace(Name) ? null : Name.Trim().ToUpperInvariant();

        /// <summary>
        /// Name for the synthesised prefab GameObject. DERIVED from
        /// <see cref="Id"/> rather than from <see cref="Name"/>, deliberately.
        ///
        /// PlayMaker resolves GameObjects by name and takes an arbitrary first
        /// match, so this name must not collide with anything in the scene. Two
        /// mods that both ship a "Library" would collide on a display name; they
        /// are far less likely to collide on an id, which is the one value an
        /// author is already told to keep distinctive. The validator still
        /// checks, because "less likely" is not "cannot".
        /// </summary>
        public string PrefabName => string.IsNullOrWhiteSpace(Id) ? null : Id.Trim();

        /// <summary>
        /// The engine's RARITY string. DERIVED from <see cref="BaseRarity"/> and
        /// never authored.
        ///
        /// Static analysis of every FSM touching RARITY shows what it actually
        /// is: the room's CURRENT rarity, mutable at runtime. It is READ in only
        /// three places - `ROOM INFO` to print on the card, `FLOORPLAN` and
        /// `Wrench Gear Animated` to branch before changing it - and WRITTEN by
        /// the rarity-shift mechanic, which records each change through
        /// `Record_RarityShift` into a `Rarity Shifts` hashtable that SAVE SYSTEM
        /// persists. `RARITY OVERRIDE` is a third thing again, an int written
        /// from ~30 sites in PLAN PICKER for day and character adjustments.
        ///
        /// No FSM reads BaseRarity at all - that is C#-side. Measured, not
        /// assumed: 12,050 FSMs serialised, zero name it, with three positive
        /// controls hitting and 1,939 Get/SetProperty actions proving a C# field
        /// read would have been visible.
        ///
        /// CORRECTED: this comment used to add "and it is what decides which
        /// tier's pools a room belongs to". It does not. Pool membership is
        /// authored and static - no ArrayListAdd/Remove anywhere is gated on a
        /// rarity value. BaseRarity feeds the DRAW: RoomDeckMixer.
        /// ShuffleDeckByRarity against a week x slot x rank probability table,
        /// plus RoomDraftHelper's DeckMixThresholdByRarity_Free/_Gems. Changing a
        /// room's rarity reweights it inside every pool it is already in and
        /// moves it into none.
        ///
        /// So these are the AUTHORED TIER and its CURRENT VALUE. Letting an
        /// author set them independently only creates the possibility of a card
        /// displaying one rarity while the room draws from another tier's pools.
        /// Deriving makes that unrepresentable rather than merely checked.
        ///
        /// NOT SUPPORTED: rarity shifting on a custom room. The engine is rebuilt
        /// every scene load and this value re-written, which may clobber a shift
        /// the player earned. See the save-system entry in the roadmap.
        /// </summary>
        public string Rarity => BaseRarity.ToString();

        /// <summary>
        /// Name of the rotator object the engine points at. This is what decides
        /// where the game may legally place the room, so it MUST match the room's
        /// door layout.
        ///
        /// A null RotatorTarget is the second silent killer: the game softlocks
        /// when a draft is opened while standing in the room, with no log output.
        ///
        /// CANONICAL CONFIGURATIONS. Copy a whole row - rotator, walls and doors
        /// are one decision, not three. Measured over 158 stock room engines,
        /// reached through each engine's own `RotatorTarget` and `Room Prefab`
        /// PlayMaker variables, and classified by door TOPOLOGY (how many, and
        /// opposite vs adjacent) rather than by compass direction, because
        /// topology is invariant under the room's rotation:
        ///
        ///   shape     rotator              walls N/S/E/W        doors    stock
        ///   --------  -------------------  -------------------  -------  -----
        ///   dead end  "Dead End Rotator"   Closed/Door/Closed/Closed  NONE   47
        ///   straight  "Straight Rotator"   Door/Door/Closed/Closed    N,S    25
        ///   corner    "Corner Rotator"     Closed/Door/Closed/Door    S,W    33
        ///   T         "T Rotator"          Closed/Door/Door/Door      S,E,W  27
        ///   4-way     "4way Rotator"       Door/Door/Door/Door        N,S,E,W 15
        ///
        /// Stock examples: Corridor (straight); Bedroom, Billiard Room, Bookshop
        /// (corner); Aquarium, Chapel (T); Archives, Chamber of Mirrors, Cloister
        /// (4-way). Eight one-off exceptions exist across 158 engines; they are
        /// not a second convention worth copying.
        ///
        /// NOTE THE DEAD END ROW: 47 of the 49 dead-end templates contain NO door
        /// object at all, while still declaring WallSouth = Door. Room.Wall*
        /// describes OPENINGS, not door objects. A dead-end room should therefore
        /// leave <see cref="Doors"/> empty.
        /// </summary>
        public string RotatorTarget { get; set; } = "Dead End Rotator";

        // --- REQUIRED: the database record ----------------------------------

        /// <summary>RoomTemplate.BaseRarity. 1-4 are the draftable tiers.
        ///
        /// 0 appears to mean "not draftable" — inferred from the only three
        /// entries at 0 across 169 being the two scene-authored starting rooms
        /// and a secret room. Inferred, never ablated, so the validator warns
        /// rather than errors on 0.
        /// </summary>
        public int BaseRarity { get; set; } = 1;

        // --- REQUIRED: pool membership ---------------------------------------

        /// <summary>Names of the picker lists this room can be drawn from. At
        /// least one is required. Both the UntouchedPickers baseline and the
        /// live PLAN PICKER copy are matched by name, so naming a pool joins
        /// every list that carries that name.</summary>
        public List<string> Pools { get; set; } = new List<string>();

        /// <summary>
        /// How many COPIES of this room to put in each pool it joins. 1 is
        /// normal.
        ///
        /// Named for what it literally is rather than for its effect. A pool is
        /// an ArrayList and joining it N times puts N entries in that list, so
        /// this is a count of rooms, not an abstract weight - and the difference
        /// matters when reasoning about a pool's size or reading one back.
        ///
        /// A TESTING AID, and a documented one: more copies means better odds,
        /// and it is trivially undone because pools are rebuilt from scratch on
        /// every scene load. Its purpose is to make absence meaningful — at 1,
        /// not seeing a room over two in-game days is entirely consistent with
        /// bad luck, so a no-show proves nothing. Raise it to make "still not
        /// offered" real evidence.
        ///
        /// Ship at 1. The validator warns above that.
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
        // Schema 2 named only `Icon` and found the other seven BY FILENAME
        // CONVENTION (`foo-n` -> `foo-e`, `foo-n-textless`, ...). That still works
        // and is still the fallback — see RoomBuilder — because bundles built
        // against schema 2 depend on it entirely and must keep working untouched.
        // It is a legacy path, not the intended one: a filename typo degrades it to
        // the fallback silently, which is exactly what naming these fixes.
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
        // FALLBACK for anything left null: a map tile takes its own facing's card, then
        // the filename convention off Icon, then Icon. Card-first is a sensible
        // degradation - a scaled titled card beats the wrong facing - not an imitation
        // of the game, which supplies real art for all eight.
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

        /// <summary>
        /// The room's entry in RoomDatabase — which is the NORTH CARD, not a separate
        /// image. Measured across all 172 stock engines with texture variables:
        /// RoomTemplate.Icon is one of the eight in 172 of 172, always the 512x512 north
        /// card. There was never a ninth picture, so there is no ninth field.
        /// </summary>
        public string PrimaryIcon
        {
            get { return CardNorth; }
        }

        /// <summary>
        /// Name of a PREFAB from a loaded bundle, instantiated as the room's
        /// static contents.
        ///
        /// This is how authored LAYOUT reaches the game. A mesh carries only
        /// vertices, so bundling loose meshes loses any arrangement between
        /// them; a prefab serialises the whole hierarchy with its transforms, so
        /// what you lay out in Unity is what appears in the room.
        ///
        /// Instantiated at identity under the room root — author it in place.
        ///
        /// BUILT-IN COMPONENTS ONLY. Transform / MeshFilter / MeshRenderer /
        /// colliders / Light / AudioSource are fine. Do NOT put game
        /// MonoBehaviours (Room, PlayMakerFSM) in it: those need matching script
        /// identities in the authoring project, and the API synthesises them at
        /// runtime instead.
        /// </summary>
        public string Shell { get; set; }

        /// <summary>Material applied to every renderer in the shell that has
        /// none. Resolved by name - the BUNDLE is tried first, then the game -
        /// so a room can name its own material or borrow a stock one.
        ///
        /// The default is a GAME material, and deliberately so. It is an atlas,
        /// so on a mesh whose UVs were not authored against it the result is a
        /// jumble of unrelated symbols - obviously wrong at a glance, which is
        /// what a fallback should be. An untextured surface reads as
        /// intentional, and that is the worse failure.</summary>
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
        /// Optional Room component on the prefab root, carrying placement
        /// metadata: wall configuration, room type, size and rotation flags.
        ///
        /// NULL MEANS "do not add it", and that is a working configuration — a
        /// room with no Room component at all drafts and places fine, it is
        /// simply a featureless void that any pool accepts. Keeping this
        /// optional means a Room component that misbehaves can be switched off
        /// by deleting one block from the JSON, with no rebuild.
        /// </summary>
        public RoomComponentDefinition Room { get; set; }

        /// <summary>
        /// Doors to graft onto the room, cloned from a stock room that already
        /// has one on that side.
        ///
        /// Empty means no door objects, which is a working configuration: 30 of
        /// the 101 stock rooms have no door container at all, and the entrance
        /// door is frequently owned by the neighbouring room or the grid rather
        /// than by the room being entered.
        /// </summary>
        public List<DoorDefinition> Doors { get; set; } = new List<DoorDefinition>();

        /// <summary>
        /// PlayMaker FSMs to install on the built room, each a TextAsset in the
        /// same bundle holding a document this API's own exporter produced.
        ///
        /// Neither this nor <see cref="ArrayLists"/> assumes anything about the
        /// other. A proxy can serve several FSMs, an FSM can address proxies it
        /// does not own — Blue Prince's own item rig reads inventory lists that
        /// live on a global object — and either can appear alone. The TARGET is
        /// what places them; nothing here is paired.
        /// </summary>
        public List<FsmDefinition> Fsms { get; set; } = new List<FsmDefinition>();

        /// <summary>
        /// PlayMaker ArrayList proxies to build on the room.
        ///
        /// These CANNOT ship in the bundle. `PlayMakerArrayListProxy` is a game
        /// type absent from an authoring project, and a GameObject list points at
        /// objects that do not exist until the game runs. So the document names
        /// its contents and this API resolves them live.
        /// </summary>
        public List<ArrayListDefinition> ArrayLists { get; set; } = new List<ArrayListDefinition>();
    }

    /// <summary>
    /// One FSM document and where it goes.
    ///
    /// The document says what the FSM IS; this says where it BELONGS. Keeping
    /// them apart is deliberate: the FSM format is a faithful serialisation that
    /// round-trips byte-identically, and a target baked into it would be
    /// deployment data riding inside a data format, binding every document to one
    /// room's hierarchy.
    /// </summary>
    public sealed class FsmDefinition
    {
        /// <summary>Name of the TextAsset in this room's bundle.</summary>
        public string Document { get; set; }

        /// <summary>
        /// Path from the ROOM ROOT to the object that should carry the FSM.
        /// Empty or "." means the root itself.
        ///
        /// Relative, not absolute, so it survives the room being renamed and does
        /// not depend on what the builder happens to call the prefab.
        ///
        /// ORDER IS SIGNIFICANT when two FSMs share a target: a `fsmComponent`
        /// reference encodes `#name#ordinal`, and the ordinal comes from attach
        /// order. Two same-named FSMs on one object resolve by the order they
        /// appear here.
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
        /// Path from the ROOM ROOT to the object that should carry the proxy.
        /// Empty or "." means the root itself.
        ///
        /// A proxy is addressed by its `referenceName` and the object it sits on,
        /// so an FSM using `UseOwner` needs its proxy on the SAME object. Order
        /// among proxies does not matter — unlike FSMs, they are found by name
        /// rather than by position.
        /// </summary>
        public string Target { get; set; }
    }

    /// <summary>
    /// One door, built from the game's own FSM templates on a hierarchy this API
    /// constructs.
    ///
    /// THE STRUCTURE IS THE CONTRACT, NOT THE GEOMETRY. The three door FSMs are
    /// ordinary FsmTemplate assets and attach with SetFsmTemplate to any
    /// hierarchy of matching shape — including meshes that have never existed in
    /// the game. PlayMaker resolves its targets by name and position within that
    /// structure, so what must match is the layout and naming, not the art.
    ///
    /// That is why this type names templates and a mesh source separately: the
    /// skeleton and the wiring are ours, and only the visuals are borrowed.
    /// Swapping <see cref="MeshDonorRoom"/> for an asset-bundle mesh later
    /// changes nothing else.
    /// </summary>
    public sealed class DoorDefinition
    {
        /// <summary>N, S, E or W. Determines which wall the door is on, and its
        /// rotation. Position along that wall is set by
        /// <see cref="Inset"/> and <see cref="Offset"/>.</summary>
        public string Direction { get; set; }

        /// <summary>
        /// Distance from the room's centre to the door, perpendicular to its
        /// wall. Default 4.326.
        ///
        /// The stock rooms do NOT agree on one value. Measured over 185 door
        /// objects, 4.326 is the mode at ~64%, but distinct values recur across
        /// unrelated rooms - 4.140, 4.523/4.528, 4.828, 4.902/4.935 - which
        /// reads as a handful of shared wall/door families rather than one
        /// convention. `Room.RoomSize` is 10.0 on all of them, so it is not a
        /// room-size effect. `Vestibule`'s N door sits at 2.272, well inside the
        /// room, and still connects normally.
        ///
        /// So this is a real authoring dimension, not a constant to be matched.
        /// Values past 5 leave the 10x10 footprint entirely and land in the
        /// neighbouring room; the validator warns, and does not refuse.
        ///
        /// Unlike the direction conventions, this number is frame-independent -
        /// a rotation about Y preserves distance in the XZ plane - so it is the
        /// one door measurement that means the same thing in every room.
        /// </summary>
        public float Inset { get; set; } = 4.326f;

        /// <summary>
        /// Shift along the wall, sideways. Default 0, which centres the door.
        ///
        /// Positive moves the door TO YOUR RIGHT when you stand in the middle of
        /// the room and face it - equivalently, clockwise around the room seen
        /// from above. That holds for all four walls, so a single sign rule
        /// covers every direction.
        ///
        /// No stock room needs this; every door surveyed was centred on its wall
        /// to within 0.02. It exists so a custom room can put two doors on one
        /// wall, or line a door up with geometry that is not centred. Past 5 the
        /// door has left its own wall and is around the corner; the validator
        /// warns.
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
    /// Values for the prefab root's Room component. Wall configuration is what
    /// makes a room legal at a given grid position, and it is why the same room
    /// appears in several position pools.
    /// </summary>
    public sealed class RoomComponentDefinition
    {
        /// <summary>One of: Generic, Garage, Entrance, Border_buster, Moving,
        /// Secret_Garden, Terrace, Clock_tower, Patio, Veranda.
        /// Generic covers 92 of the 101 stock rooms.</summary>
        public string RoomType { get; set; } = "Generic";

        /// <summary>Closed, Door or Window.</summary>
        public string WallNorth { get; set; } = "Closed";

        /// <summary>
        /// Closed, Door or Window — but in practice Door.
        ///
        /// ALL 101 stock rooms declare WallSouth = Door. It is the single
        /// strongest structural fact in the room census: rooms are authored
        /// facing one way and rotated into place, so south is the entrance side.
        /// Anything else is untested territory and the validator says so.
        /// </summary>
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
