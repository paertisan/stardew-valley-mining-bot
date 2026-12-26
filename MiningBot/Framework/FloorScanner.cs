using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Objects;
using xTile.Layers;
using xTile.Tiles;
using SObject = StardewValley.Object;

namespace MiningBot.Framework
{
    /// <summary>What the bot learned from one look at the floor.</summary>
    class FloorScan
    {
        /// <summary>Breakable things touching the area the player can walk to, nearest first.</summary>
        public readonly List<Target> Frontier = new();

        /// <summary>The ladder, if the player can walk right up to it.</summary>
        public Target? Ladder;

        /// <summary>Where the ladder is on the map, whether or not it can be reached yet.</summary>
        public Point? LadderTile;

        /// <summary>Ore and gem nodes that exist on the floor but are still walled in by other rocks.</summary>
        public readonly List<Point> BuriedResources = new();

        /// <summary>How many tiles the player can currently walk to.</summary>
        public int ReachableTiles;
    }

    /// <summary>
    /// Looks at a mine floor and works out what the player can reach.
    /// It spreads outward from the player one tile at a time (a breadth-first search, the same
    /// technique WaterBot uses to find the nearest water), so everything it finds comes out
    /// ordered from nearest to farthest.
    /// </summary>
    static class FloorScanner
    {
        /// <summary>Tile number of the ladder down on the mine tilesheet.</summary>
        public const int LadderTileIndex = 173;

        /// <summary>Safety cap on how many walkable tiles one scan will visit.</summary>
        private const int MaxReachableTiles = 6000;

        private static readonly Point[] Directions = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };

        /// <summary>Stones that are just stone. Any other breakable stone counts as a resource node.</summary>
        private static readonly HashSet<string> PlainStoneIds = new()
        {
            "32", "34", "36", "38", "40", "42", "48", "50", "52", "54", "56", "58",
            "343", "450", "668", "670", "760", "762", "845", "846", "847"
        };

        public static FloorScan Scan(MineShaft shaft, Farmer player, ModConfig config, HashSet<Point> ignoredTiles, Point? knownLadder)
        {
            FloorScan scan = new();
            scan.LadderTile = knownLadder ?? FindLadder(shaft);

            int width = shaft.map.Layers[0].LayerWidth;
            int height = shaft.map.Layers[0].LayerHeight;

            Point start = player.TilePoint;
            Dictionary<Point, int> distance = new() { [start] = 0 };
            Queue<Point> queue = new();
            queue.Enqueue(start);
            HashSet<Point> seenTargets = new();

            // Standing on the ladder tile itself (the game briefly allows this right after a ladder appears).
            if (scan.LadderTile == start)
            {
                scan.Ladder = new Target(start, start, TargetKind.Ladder, 0);
            }

            while (queue.Count > 0 && distance.Count < MaxReachableTiles)
            {
                Point current = queue.Dequeue();
                int steps = distance[current];

                foreach (Point direction in Directions)
                {
                    Point next = new(current.X + direction.X, current.Y + direction.Y);
                    if (next.X < 0 || next.Y < 0 || next.X >= width || next.Y >= height || distance.ContainsKey(next))
                    {
                        continue;
                    }

                    if (scan.LadderTile == next)
                    {
                        scan.Ladder ??= new Target(current, next, TargetKind.Ladder, steps);
                        continue;
                    }

                    TargetKind? kind = Classify(shaft, next, config);
                    if (kind != null)
                    {
                        if (!ignoredTiles.Contains(next) && seenTargets.Add(next))
                        {
                            scan.Frontier.Add(new Target(current, next, kind.Value, steps));
                        }
                        continue;
                    }

                    if (IsBlocked(shaft, player, next))
                    {
                        continue;
                    }

                    distance[next] = steps + 1;
                    queue.Enqueue(next);
                }
            }

            scan.ReachableTiles = distance.Count;

            foreach (KeyValuePair<Vector2, SObject> pair in shaft.Objects.Pairs)
            {
                Point tile = new((int)pair.Key.X, (int)pair.Key.Y);
                if (IsResourceNode(pair.Value) && !seenTargets.Contains(tile) && !ignoredTiles.Contains(tile))
                {
                    scan.BuriedResources.Add(tile);
                }
            }

            return scan;
        }

        /// <summary>Whether the thing on a tile is something the bot breaks, and what kind.</summary>
        public static TargetKind? Classify(MineShaft shaft, Point tile, ModConfig config)
        {
            if (!shaft.Objects.TryGetValue(new Vector2(tile.X, tile.Y), out SObject? obj) || obj == null)
            {
                return null;
            }

            if (obj.IsBreakableStone())
            {
                return IsResourceNode(obj) ? TargetKind.Resource : TargetKind.Rock;
            }

            if (config.BreakContainers && obj is BreakableContainer)
            {
                return TargetKind.Container;
            }

            return null;
        }

        public static bool IsResourceNode(SObject obj)
        {
            return obj.IsBreakableStone() && !PlainStoneIds.Contains(obj.ItemId);
        }

        /// <summary>Searches the whole map for the ladder down.</summary>
        public static Point? FindLadder(MineShaft shaft)
        {
            Layer? buildings = shaft.map.GetLayer("Buildings");
            if (buildings == null)
            {
                return null;
            }

            for (int y = 0; y < buildings.LayerHeight; y++)
            {
                for (int x = 0; x < buildings.LayerWidth; x++)
                {
                    Tile? tile = buildings.Tiles[x, y];
                    if (tile != null && tile.TileIndex == LadderTileIndex && tile.TileSheet?.Id == "mine")
                    {
                        return new Point(x, y);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Whether the player can't stand on a tile. This is the same test the game's own
        /// pathfinder uses, so the bot and the pathfinder always agree about what is walkable.
        /// </summary>
        private static bool IsBlocked(GameLocation location, Farmer player, Point tile)
        {
            return location.isCollidingPosition(
                new Rectangle(tile.X * 64 + 1, tile.Y * 64 + 1, 62, 62),
                Game1.viewport,
                isFarmer: true,
                damagesFarmer: 0,
                glider: false,
                character: player,
                pathfinding: true
            );
        }
    }
}
