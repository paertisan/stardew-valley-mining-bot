using Microsoft.Xna.Framework;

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

        /// <summary>The ladder down.</summary>
        Ladder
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

        public bool IsStone => this.Kind == TargetKind.Rock || this.Kind == TargetKind.Resource;
    }
}
