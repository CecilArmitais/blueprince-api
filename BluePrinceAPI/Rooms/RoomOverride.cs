using System.Collections.Generic;

namespace BluePrinceAPI
{
    /// <summary>
    /// A partial patch over a room's packaged manifest, applied at ACTIVATION.
    ///
    /// Every field is nullable and means "leave the packaged value alone" when
    /// unset. A mod that only wants to change draw odds sets
    /// <see cref="RoomCount"/> and nothing else, rather than restating a room it
    /// did not author.
    ///
    /// WHAT CAN BE OVERRIDDEN, AND WHY THE LINE IS WHERE IT IS
    ///
    /// Only the layers the API rebuilds on every scene load: the engine, the
    /// RoomDatabase record and pool membership. Geometry cannot be overridden -
    /// the prefab is built ONCE when the room is loaded and then survives every
    /// day transition under the inactive holder, so by the time an override is
    /// supplied the doors, floor and shell already exist as objects.
    ///
    /// That is not an arbitrary restriction; it is the same persistence split the
    /// whole design rests on. Anything rebuilt nightly is overridable, anything
    /// built once is not. If a mod needs different geometry it needs a different
    /// room.
    /// </summary>
    public sealed class RoomOverride
    {
        // Rarity is deliberately NOT overridable: it is derived from
        // BaseRarity, so overriding BaseRarity moves both together. Exposing
        // both would reintroduce the possibility of them disagreeing.

        /// <summary>RoomTemplate.BaseRarity, 1-4.</summary>
        public int? BaseRarity { get; set; }

        /// <summary>Replaces the pool list wholesale. Null leaves it alone; an
        /// EMPTY list is a real instruction meaning "join nothing", which makes
        /// the room unreachable - the validator will say so.</summary>
        public List<string> Pools { get; set; }

        /// <summary>How many copies of the engine go into each pool.</summary>
        public int? RoomCount { get; set; }

        /// <summary>Rotator object name. Overridable because the engine is
        /// rebuilt nightly - but it must still match the room's DOOR layout,
        /// which is baked into the prefab and cannot change. Setting this to
        /// something inconsistent offers the room in positions it cannot
        /// occupy; the validator warns.</summary>
        public string RotatorTarget { get; set; }

        // --- card and record text, all rebuilt with the engine ---------------

        public string Headline { get; set; }
        public string Description { get; set; }
        public string TypeText { get; set; }
        /// <summary>The room's name. Moves the engine object name, ROOM NAME and
        /// (absent a Headline) the card together, exactly as authoring it does.</summary>
        public string Name { get; set; }
        public int? GemCost { get; set; }
        public bool? IsDeadEnd { get; set; }

        /// <summary>
        /// Bundled Texture2D name for the north card, which is also the room's database
        /// icon. The other seven facings are not overridable - an override exists to
        /// retune a room at runtime, and swapping one facing out of eight would leave a
        /// room whose art disagrees with itself.
        /// </summary>
        public string CardNorth { get; set; }

        /// <summary>
        /// Produce the definition to actually apply: the packaged one where this
        /// says nothing, this one where it does.
        ///
        /// Returns a COPY. Mutating the packaged definition would make an
        /// override permanent and leak into every later day, which is precisely
        /// the bug an override is supposed to avoid.
        /// </summary>
        internal RoomDefinition ApplyTo(RoomDefinition packaged)
        {
            var d = packaged.ShallowCopy();

            if (BaseRarity.HasValue)                       d.BaseRarity    = BaseRarity.Value;
            if (Pools != null)                             d.Pools         = new List<string>(Pools);
            if (RoomCount.HasValue)                        d.RoomCount     = RoomCount.Value;
            if (!string.IsNullOrWhiteSpace(RotatorTarget)) d.RotatorTarget = RotatorTarget;

            if (!string.IsNullOrWhiteSpace(Headline))    d.Headline    = Headline;
            if (!string.IsNullOrWhiteSpace(Description)) d.Description = Description;
            if (!string.IsNullOrWhiteSpace(TypeText))    d.TypeText    = TypeText;
            if (!string.IsNullOrWhiteSpace(Name))        d.Name        = Name;
            if (GemCost.HasValue)                        d.GemCost     = GemCost.Value;
            if (IsDeadEnd.HasValue)                      d.IsDeadEnd   = IsDeadEnd.Value;
            if (!string.IsNullOrWhiteSpace(CardNorth))   d.CardNorth   = CardNorth;

            return d;
        }

        /// <summary>Human-readable summary of what this actually changes, for
        /// the log. An override that silently does nothing is worth seeing.</summary>
        public override string ToString()
        {
            var parts = new List<string>();
            if (BaseRarity.HasValue)                       parts.Add("baseRarity=" + BaseRarity.Value);
            if (Pools != null)                             parts.Add("pools=" + Pools.Count);
            if (RoomCount.HasValue)                        parts.Add("roomCount=" + RoomCount.Value);
            if (!string.IsNullOrWhiteSpace(RotatorTarget)) parts.Add("rotator=" + RotatorTarget);
            if (!string.IsNullOrWhiteSpace(Headline))      parts.Add("headline");
            if (!string.IsNullOrWhiteSpace(Description))   parts.Add("description");
            if (!string.IsNullOrWhiteSpace(TypeText))      parts.Add("typeText");
            if (!string.IsNullOrWhiteSpace(Name))          parts.Add("name=" + Name);
            if (GemCost.HasValue)                          parts.Add("gemCost=" + GemCost.Value);
            if (IsDeadEnd.HasValue)                        parts.Add("isDeadEnd=" + IsDeadEnd.Value);
            if (!string.IsNullOrWhiteSpace(CardNorth))     parts.Add("cardNorth=" + CardNorth);
            return parts.Count == 0 ? "<no changes>" : string.Join(", ", parts);
        }
    }
}
