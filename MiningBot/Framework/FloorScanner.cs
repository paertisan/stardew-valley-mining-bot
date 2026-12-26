using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Objects;
using StardewValley.Tools;
using xTile.Layers;
using xTile.Tiles;
using SObject = StardewValley.Object;

namespace MiningBot.Framework
{
    /// <summary>Something on the floor the bot could go for, and how much effort it takes to get it.</summary>
    readonly struct Reachable
    {
        public readonly Point Tile;
        public readonly TargetKind Kind;

        /// <summary>
        /// Total effort to get this, counted in walking steps: one per tile walked, plus the
        /// cost of every rock that has to be broken on the way (including this one).
        /// </summary>
        public readonly int Effort;

        public Reachable(Point tile, TargetKind kind, int effort)
        {
            this.Tile = tile;
            this.Kind = kind;
            this.Effort = effort;
        }
    }

    /// <summary>What the bot learned from one look at the floor.</summary>
    class FloorScan
    {
        private readonly Point start;
        private readonly Dictionary<Point, Point> cameFrom;
        private readonly Dictionary<Point, TargetKind> kinds;

        /// <summary>Everything breakable or collectable the bot can get to, least effort first.</summary>
        public readonly List<Reachable> Reachables;

        /// <summary>Where the ladder is on the map, if there is one.</summary>
        public readonly Point? LadderTile;

        /// <summary>The ladder, if the bot can get to it (possibly by digging).</summary>
        public readonly Reachable? Ladder;

        /// <summary>How many tiles the scan looked at.</summary>
        public readonly int TilesExamined;

        public FloorScan(Point start, Dictionary<Point, Point> cameFrom, Dictionary<Point, TargetKind> kinds, List<Reachable> reachables, Point? ladderTile, Reachable? ladder, int tilesExamined)
        {
            this.start = start;
            this.cameFrom = cameFrom;
            this.kinds = kinds;
            this.Reachables = reachables;
            this.LadderTile = ladderTile;
            this.Ladder = ladder;
            this.TilesExamined = tilesExamined;
        }

        /// <summary>
        /// Works out the next thing to do on the way to a goal. The route to the goal may run
        /// through rocks; this returns the first thing in the way (or the goal itself when the
        /// way is clear), together with the tile to stand on to deal with it.
        /// </summary>
        public Target? FirstStepToward(Point goal)
        {
            if (goal == this.start)
            {
                return this.kinds.TryGetValue(goal, out TargetKind here) ? new Target(goal, goal, here, 0) : null;
            }

            List<Point> route = new() { goal };
            Point current = goal;
            while (current != this.start)
            {
                if (!this.cameFrom.TryGetValue(current, out Point previous) || route.Count > 10000)
                {
                    return null;
                }

                route.Add(previous);
                current = previous;
            }

            route.Reverse();

            for (int i = 1; i < route.Count; i++)
            {
                if (this.kinds.TryGetValue(route[i], out TargetKind kind))
                {
                    return new Target(route[i - 1], route[i], kind, i - 1);
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Looks at a mine floor and works out the least-effort way to everything on it.
    ///
    /// It spreads outward from the player like WaterBot's search for the nearest water, with one
    /// difference: rocks don't stop it. A rock can be passed at a price, the time it takes to
    /// break. So the scan knows whether walking around a wall of rocks or digging straight
    /// through it is quicker, the way a person would judge it. (This is Dijkstra's algorithm.)
    /// </summary>
    static class FloorScanner
    {
        /// <summary>Tile number of the ladder down on the mine tilesheet.</summary>
        public const int LadderTileIndex = 173;

        /// <summary>Safety cap on how many tiles one scan will look at.</summary>
        private const int MaxTiles = 12000;

        /// <summary>One pickaxe swing takes about as long as running this many tiles.</summary>
        private const int StepsPerSwing = 2;

        /// <summary>Extra steps charged for stopping and turning to deal with something.</summary>
        private const int StopCost = 2;

        private static readonly Point[] Directions = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };

        /// <summary>Stones that are just stone. Any other breakable stone counts as a resource node.</summary>
        private static readonly HashSet<string> PlainStoneIds = new()
        {
            "32", "34", "36", "38", "40", "42", "48", "50", "52", "54", "56", "58",
            "343", "450", "668", "670", "760", "762", "845", "846", "847"
        };

        /// <param name="terrain">
        /// What the bot has already learned about this floor's bare ground (true = walkable,
        /// false = solid wall). Reused between scans so each one is quick; cleared on a new floor.
        /// </param>
        public static FloorScan Scan(MineShaft shaft, Farmer player, ModConfig config, HashSet<Point> ignoredTiles, Point? knownLadder, Dictionary<Point, bool> terrain)
        {
            Point? ladderTile = knownLadder ?? FindLadder(shaft);
            if (ladderTile != null && ignoredTiles.Contains(ladderTile.Value))
            {
                ladderTile = null;
            }

            int width = shaft.map.Layers[0].LayerWidth;
            int height = shaft.map.Layers[0].LayerHeight;
            int pickaxePower = GetPickaxePower(player);

            Point start = player.TilePoint;
            Dictionary<Point, int> effort = new() { [start] = 0 };
            Dictionary<Point, Point> cameFrom = new();
            Dictionary<Point, TargetKind> kinds = new();
            PriorityQueue<Point, int> queue = new();
            queue.Enqueue(start, 0);

            // Standing on the ladder tile itself (the game briefly allows this right after a ladder appears).
            if (ladderTile == start)
            {
                kinds[start] = TargetKind.Ladder;
            }

            while (queue.TryDequeue(out Point current, out int currentEffort) && effort.Count < MaxTiles)
            {
                if (currentEffort > effort[current])
                {
                    continue;
                }

                foreach (Point direction in Directions)
                {
                    Point next = new(current.X + direction.X, current.Y + direction.Y);
                    if (next.X < 0 || next.Y < 0 || next.X >= width || next.Y >= height)
                    {
                        continue;
                    }

                    TargetKind? kind;
                    int price;

                    if (ladderTile == next)
                    {
                        kind = TargetKind.Ladder;
                        price = 1;
                    }
                    else
                    {
                        kind = Classify(shaft, next, config, out SObject? obj);
                        if (kind != null)
                        {
                            if (ignoredTiles.Contains(next))
                            {
                                continue;
                            }

                            price = GetPrice(kind.Value, obj, pickaxePower);
                        }
                        else if (IsWalkable(shaft, player, next, terrain))
                        {
                            price = 1;
                        }
                        else
                        {
                            continue;
                        }
                    }

                    int nextEffort = currentEffort + price;
                    if (effort.TryGetValue(next, out int known) && known <= nextEffort)
                    {
                        continue;
                    }

                    effort[next] = nextEffort;
                    cameFrom[next] = current;
                    if (kind != null)
                    {
                        kinds[next] = kind.Value;
                    }

                    // The ladder is a destination, not something to walk through.
                    if (kind != TargetKind.Ladder)
                    {
                        queue.Enqueue(next, nextEffort);
                    }
                }
            }

            List<Reachable> reachables = new();
            Reachable? ladder = null;
            foreach (KeyValuePair<Point, TargetKind> pair in kinds)
            {
                Reachable found = new(pair.Key, pair.Value, effort[pair.Key]);
                if (pair.Value == TargetKind.Ladder)
                {
                    ladder = found;
                }
                else
                {
                    reachables.Add(found);
                }
            }

            reachables.Sort((a, b) => a.Effort.CompareTo(b.Effort));
            return new FloorScan(start, cameFrom, kinds, reachables, ladderTile, ladder, effort.Count);
        }

        /// <summary>Whether the thing on a tile is something the bot deals with, and what kind.</summary>
        public static TargetKind? Classify(MineShaft shaft, Point tile, ModConfig config, out SObject? obj)
        {
            if (!shaft.Objects.TryGetValue(new Vector2(tile.X, tile.Y), out obj) || obj == null)
            {
                return null;
            }

            if (obj.IsBreakableStone())
            {
                return IsResourceNode(obj) ? TargetKind.Resource : TargetKind.Rock;
            }

            if (obj is BreakableContainer)
            {
                return config.BreakContainers ? TargetKind.Container : null;
            }

            // Quartz, crystals, mushrooms and anything else the game lets you pick up by hand.
            if (config.CollectItems && obj.IsSpawnedObject && obj is not Chest && obj.Type != "Crafting" && obj.Type != "interactive")
            {
                return TargetKind.Forage;
            }

            return null;
        }

        public static TargetKind? Classify(MineShaft shaft, Point tile, ModConfig config)
        {
            return Classify(shaft, tile, config, out _);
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

        /// <summary>How much damage one swing of the player's pickaxe does to a stone.</summary>
        private static int GetPickaxePower(Farmer player)
        {
            foreach (Item item in player.Items)
            {
                if (item is Pickaxe pickaxe)
                {
                    return Math.Max(1, pickaxe.UpgradeLevel + 1) + pickaxe.additionalPower.Value;
                }
            }

            return 1;
        }

        /// <summary>What it costs, in walking steps, to clear something out of the way.</summary>
        private static int GetPrice(TargetKind kind, SObject? obj, int pickaxePower)
        {
            switch (kind)
            {
                case TargetKind.Forage:
                    return StopCost + 1;

                case TargetKind.Container:
                    return StopCost + 3 * StepsPerSwing;

                default:
                    int health = Math.Max(1, obj?.MinutesUntilReady ?? 1);
                    int swings = (health + pickaxePower - 1) / pickaxePower;
                    return StopCost + swings * StepsPerSwing;
            }
        }

        /// <summary>
        /// Whether the player can stand on a tile that has nothing breakable on it. This uses the
        /// same test as the game's own pathfinder, so the two always agree.
        /// </summary>
        private static bool IsWalkable(MineShaft shaft, Farmer player, Point tile, Dictionary<Point, bool> terrain)
        {
            if (terrain.TryGetValue(tile, out bool known))
            {
                return known;
            }

            bool blocked = shaft.isCollidingPosition(
                new Rectangle(tile.X * 64 + 1, tile.Y * 64 + 1, 62, 62),
                Game1.viewport,
                isFarmer: true,
                damagesFarmer: 0,
                glider: false,
                character: player,
                pathfinding: true
            );

            if (!blocked)
            {
                terrain[tile] = true;
            }
            else if (IsSolidWall(shaft, tile))
            {
                // Only remember "blocked" for real walls. A tile blocked by a monster or some
                // other object might open up later, so that gets checked again next time.
                terrain[tile] = false;
            }

            return !blocked;
        }

        /// <summary>Whether the map itself makes a tile impassable.</summary>
        private static bool IsSolidWall(MineShaft shaft, Point tile)
        {
            Layer? back = shaft.map.GetLayer("Back");
            if (back == null || back.Tiles[tile.X, tile.Y] == null)
            {
                return true;
            }

            return !shaft.isTilePassable(new Vector2(tile.X, tile.Y));
        }
    }
}
