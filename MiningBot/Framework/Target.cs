using Microsoft.Xna.Framework;
using StardewValley.TerrainFeatures;

namespace MiningBot.Framework
{
    /// <summary>What kind of thing a <see cref="Target"/> is.</summary>
    enum TargetKind
    {
        /// <summary>An ordinary stone.</summary>
        Rock,

        /// <summary>An ore, gem, geode or other special node.</summary>
        Resource,

        /// <summary>A barrel or crate.</summary>
        Container,

        /// <summary>Something lying on the floor that is picked up by hand: quartz, crystals, mushrooms.</summary>
        Forage,

        /// <summary>A large two-by-two boulder of ordinary rock.</summary>
        Boulder,

        /// <summary>A large two-by-two boulder that holds something valuable: a meteorite, or an ore or gem boulder added by a mod.</summary>
        ResourceBoulder,

        /// <summary>The ladder down.</summary>
        Ladder,

        /// <summary>A hole in Skull Cavern that drops several floors at once.</summary>
        Hole,

        /// <summary>The stairs to the next floor of the Volcano Dungeon.</summary>
        Stairs,

        /// <summary>A floor switch in the Volcano Dungeon. Stepping on all of a gate's switches opens it.</summary>
        Switch,

        /// <summary>An unopened treasure chest in the Volcano Dungeon. Opening it spills its contents on the floor.</summary>
        Chest,

        /// <summary>A tile of Volcano lava. One splash from the watering can cools it into ground that can be walked on.</summary>
        Lava,

        /// <summary>Water the watering can is refilled from: the pools on the Volcano's entrance and dwarf-shop floors.</summary>
        Refill
    }

    /// <summary>
    /// One job for the bot: a tile to stand on and the neighbouring tile to act on.
    /// This is the same idea as WaterBot's ActionableTile.
    /// </summary>
    class Target
    {
        /// <summary>The tile the player stands on.</summary>
        public Point Stand;

        /// <summary>The tile the player acts on (always directly above, below, left or right of <see cref="Stand"/>).</summary>
        public Point Tile;

        public TargetKind Kind;

        /// <summary>How many steps the player has to walk to reach <see cref="Stand"/>.</summary>
        public int WalkDistance;

        public Target(Point stand, Point tile, TargetKind kind, int walkDistance)
        {
            this.Stand = stand;
            this.Tile = tile;
            this.Kind = kind;
            this.WalkDistance = walkDistance;
        }

        /// <summary>The boulder itself, when the target is one.</summary>
        public ResourceClump? Clump;

        public bool IsStone => this.Kind == TargetKind.Rock || this.Kind == TargetKind.Resource;

        public bool IsBoulder => this.Kind == TargetKind.Boulder || this.Kind == TargetKind.ResourceBoulder;

        /// <summary>Whether this is a job for the watering can instead of the pickaxe.</summary>
        public bool UsesWateringCan => this.Kind == TargetKind.Lava || this.Kind == TargetKind.Refill;

        public bool IsExit => this.Kind == TargetKind.Ladder || this.Kind == TargetKind.Hole || this.Kind == TargetKind.Stairs;
    }
}
