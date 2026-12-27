using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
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
        private readonly Dictionary<Point, int> effort;
        private readonly Dictionary<Point, Point> cameFrom;
        private readonly Dictionary<Point, TargetKind> kinds;
        private readonly Dictionary<Point, ResourceClump> boulderAt;

        /// <summary>Everything breakable or collectable the bot can get to, least effort first.</summary>
        public readonly List<Reachable> Reachables;

        /// <summary>The way down that takes the least effort to get to (possibly by digging), if there is one.</summary>
        public readonly Reachable? Exit;

        /// <summary>Whether the floor has a way down at all, reachable or not.</summary>
        public readonly bool HasExit;

        /// <summary>The nearest place to refill the watering can, if the scan was asked to look for one.</summary>
        public readonly Reachable? Refill;

        /// <summary>How many tiles the scan looked at.</summary>
        public readonly int TilesExamined;

        /// <summary>Whether the scan stopped early at its effort limit, so there may be more farther away.</summary>
        public readonly bool Truncated;

        public FloorScan(Point start, Dictionary<Point, int> effort, Dictionary<Point, Point> cameFrom, Dictionary<Point, TargetKind> kinds, Dictionary<Point, ResourceClump> boulderAt, List<Reachable> reachables, Reachable? exit, bool hasExit, Reachable? refill, int tilesExamined, bool truncated)
        {
            this.Refill = refill;
            this.start = start;
            this.effort = effort;
            this.cameFrom = cameFrom;
            this.kinds = kinds;
            this.boulderAt = boulderAt;
            this.Reachables = reachables;
            this.Exit = exit;
            this.HasExit = hasExit;
            this.TilesExamined = tilesExamined;
            this.Truncated = truncated;
        }

        /// <summary>How much effort it takes to get to a tile, if the scan reached it.</summary>
        public bool TryGetEffort(Point tile, out int effort)
        {
            return this.effort.TryGetValue(tile, out effort);
        }

        /// <summary>Counts how many tiles of one kind (lava, say) lie on the route to a goal, the goal included.</summary>
        public int CountOnRoute(Point goal, TargetKind kind)
        {
            int count = 0;
            Point current = goal;
            for (int guard = 0; guard < 40000; guard++)
            {
                if (this.kinds.TryGetValue(current, out TargetKind found) && found == kind)
                {
                    count++;
                }

                if (current == this.start || !this.cameFrom.TryGetValue(current, out current))
                {
                    break;
                }
            }

            return count;
        }

        /// <summary>
        /// Works out the next thing to do on the way to a goal. The route to the goal may run
        /// through rocks; this returns the first thing in the way (or the goal itself when the
        /// way is clear), together with the tile to stand on to deal with it.
        /// </summary>
        /// <param name="standOn">
        /// For a goal that is a plain floor tile to stand on (a switch): what to call it once
        /// nothing is in the way.
        /// </param>
        public Target? FirstStepToward(Point goal, TargetKind? standOn = null)
        {
            if (goal == this.start)
            {
                if (standOn != null)
                {
                    return new Target(goal, goal, standOn.Value, 0);
                }

                return this.kinds.TryGetValue(goal, out TargetKind here) ? new Target(goal, goal, here, 0) : null;
            }

            List<Point> route = new() { goal };
            Point current = goal;
            while (current != this.start)
            {
                if (!this.cameFrom.TryGetValue(current, out Point previous) || route.Count > 40000)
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
                    Target step = new(route[i - 1], route[i], kind, i - 1);
                    this.boulderAt.TryGetValue(route[i], out step.Clump);
                    return step;
                }
            }

            return standOn != null ? new Target(goal, goal, standOn.Value, route.Count - 1) : null;
        }
    }

    /// <summary>
    /// Looks at a mining area and works out the least-effort way to everything in it.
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

        /// <summary>Tile number of a Skull Cavern drop-down hole on the mine tilesheet.</summary>
        public const int HoleTileIndex = 174;

        /// <summary>Safety cap on how many tiles one scan will look at.</summary>
        private const int MaxTiles = 40000;

        /// <summary>One pickaxe swing takes about as long as running this many tiles.</summary>
        private const int StepsPerSwing = 2;

        /// <summary>Extra steps charged for stopping and turning to deal with something.</summary>
        private const int StopCost = 2;

        /// <summary>
        /// What cooling one tile of lava costs. Set high on purpose: water is limited, so a route
        /// should cross as little lava as it can even if that means a longer walk.
        /// </summary>
        private const int LavaPrice = 12;

        /// <summary>The tag Farm Type Manager puts on spawned items that are not meant to be picked up.</summary>
        private const string NotForPickupKey = "Esca.FarmTypeManager/CanBePickedUp";

        private static readonly Point[] Directions = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };

        /// <summary>The upgrade level of the player's pickaxe as of the latest scan.</summary>
        private static int pickaxeLevel;

        /// <summary>Stones that are just stone. Any other breakable stone counts as a resource node.</summary>
        private static readonly HashSet<string> PlainStoneIds = new()
        {
            "32", "34", "36", "38", "40", "42", "48", "50", "52", "54", "56", "58",
            "343", "450", "668", "670", "760", "762", "845", "846", "847"
        };

        /// <param name="terrain">
        /// What the bot has already learned about this area's bare ground (true = walkable,
        /// false = solid wall). Reused between scans so each one is quick; cleared on a new floor.
        /// </param>
        /// <param name="allowHoles">Whether Skull Cavern holes count as a way down right now.</param>
        /// <param name="maxEffort">Don't look farther than this much effort away.</param>
        /// <param name="allowLava">Whether Volcano lava may be crossed by cooling it with the watering can.</param>
        /// <param name="wantRefill">Whether to look for somewhere to refill the watering can.</param>
        public static FloorScan Scan(GameLocation location, Farmer player, ModConfig config, HashSet<Point> ignoredTiles, Dictionary<Point, bool> terrain, bool allowHoles, int maxEffort, bool allowLava = false, bool wantRefill = false)
        {
            VolcanoDungeon? lavaFloor = allowLava ? location as VolcanoDungeon : null;

            Dictionary<Point, TargetKind> exits = location switch
            {
                MineShaft shaft => FindExits(shaft, allowHoles),
                VolcanoDungeon volcano => FindStairs(volcano),
                _ => new Dictionary<Point, TargetKind>()
            };
            foreach (Point ignored in ignoredTiles)
            {
                exits.Remove(ignored);
            }

            // Stepping on a warp tile would walk the player out of the area.
            HashSet<Point> warpTiles = new();
            foreach (Warp warp in location.warps)
            {
                warpTiles.Add(new Point(warp.X, warp.Y));
            }

            Dictionary<Point, ResourceClump> boulderAt = MapBoulders(location);
            Pickaxe? pickaxe = FindPickaxe(player);
            int pickaxePower = pickaxe != null ? Math.Max(1, pickaxe.UpgradeLevel + 1) + pickaxe.additionalPower.Value : 1;
            pickaxeLevel = pickaxe?.UpgradeLevel ?? 0;

            int width = location.map.Layers[0].LayerWidth;
            int height = location.map.Layers[0].LayerHeight;

            Point start = player.TilePoint;
            Dictionary<Point, int> effort = new() { [start] = 0 };
            Dictionary<Point, Point> cameFrom = new();
            Dictionary<Point, TargetKind> kinds = new();
            PriorityQueue<Point, int> queue = new();
            queue.Enqueue(start, 0);
            bool truncated = false;

            // Standing on the ladder tile itself (the game briefly allows this right after a ladder appears).
            if (exits.TryGetValue(start, out TargetKind underfoot))
            {
                kinds[start] = underfoot;
            }

            while (queue.TryDequeue(out Point current, out int currentEffort))
            {
                if (currentEffort > effort[current])
                {
                    continue;
                }

                // Everything still waiting is at least this far away, so the scan can stop here.
                if (currentEffort > maxEffort || effort.Count >= MaxTiles)
                {
                    truncated = true;
                    break;
                }

                boulderAt.TryGetValue(current, out ResourceClump? currentBoulder);

                foreach (Point direction in Directions)
                {
                    Point next = new(current.X + direction.X, current.Y + direction.Y);
                    if (next.X < 0 || next.Y < 0 || next.X >= width || next.Y >= height)
                    {
                        continue;
                    }

                    TargetKind? kind;
                    int price;

                    if (exits.TryGetValue(next, out TargetKind exitKind))
                    {
                        kind = exitKind;
                        price = 1;
                    }
                    else
                    {
                        kind = Classify(location, next, config, out SObject? obj);
                        if (kind != null)
                        {
                            if (ignoredTiles.Contains(next))
                            {
                                continue;
                            }

                            price = GetPrice(kind.Value, obj, pickaxePower);
                        }
                        else if (boulderAt.TryGetValue(next, out ResourceClump? boulder))
                        {
                            if (ignoredTiles.Contains(next) || !Boulders.TryDescribe(boulder, pickaxe, out TargetKind boulderKind, out int swings))
                            {
                                continue;
                            }

                            kind = boulderKind;

                            // A boulder covers four tiles but only has to be broken once.
                            price = ReferenceEquals(boulder, currentBoulder) ? 1 : StopCost + swings * StepsPerSwing;
                        }
                        else if (warpTiles.Contains(next))
                        {
                            continue;
                        }
                        else if (IsWalkable(location, player, next, terrain))
                        {
                            price = 1;
                        }
                        else if (lavaFloor != null && !ignoredTiles.Contains(next) && IsLava(lavaFloor, next))
                        {
                            kind = TargetKind.Lava;
                            price = LavaPrice;
                        }
                        else if (wantRefill && location.CanRefillWateringCanOnTile(next.X, next.Y))
                        {
                            kind = TargetKind.Refill;
                            price = StopCost + StepsPerSwing;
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

                    // A way out, a chest or a pool is a destination, not something to walk through.
                    if (kind != TargetKind.Ladder && kind != TargetKind.Hole && kind != TargetKind.Stairs && kind != TargetKind.Chest && kind != TargetKind.Refill)
                    {
                        queue.Enqueue(next, nextEffort);
                    }
                }
            }

            List<Reachable> reachables = new();
            Dictionary<ResourceClump, Reachable> boulders = new();
            Reachable? exit = null;
            Reachable? refill = null;

            foreach (KeyValuePair<Point, TargetKind> pair in kinds)
            {
                Reachable found = new(pair.Key, pair.Value, effort[pair.Key]);

                // Past the limit the effort figures aren't final yet, so leave those for a full scan.
                if (truncated && found.Effort > maxEffort)
                {
                    continue;
                }

                switch (pair.Value)
                {
                    case TargetKind.Ladder:
                    case TargetKind.Hole:
                    case TargetKind.Stairs:
                        if (exit == null || found.Effort < exit.Value.Effort)
                        {
                            exit = found;
                        }
                        break;

                    case TargetKind.Refill:
                        if (refill == null || found.Effort < refill.Value.Effort)
                        {
                            refill = found;
                        }
                        break;

                    // Lava is only ever something in the way, never something to go for.
                    case TargetKind.Lava:
                        break;

                    case TargetKind.Boulder:
                    case TargetKind.ResourceBoulder:
                        // List each boulder once, by whichever of its tiles is easiest to get to.
                        if (boulderAt.TryGetValue(pair.Key, out ResourceClump? clump) && (!boulders.TryGetValue(clump, out Reachable best) || found.Effort < best.Effort))
                        {
                            boulders[clump] = found;
                        }
                        break;

                    default:
                        reachables.Add(found);
                        break;
                }
            }

            reachables.AddRange(boulders.Values);
            reachables.Sort((a, b) => a.Effort.CompareTo(b.Effort));
            return new FloorScan(start, effort, cameFrom, kinds, boulderAt, reachables, exit, exits.Count > 0, refill, effort.Count, truncated);
        }

        /// <summary>Whether the object on a tile is something the bot deals with, and what kind.</summary>
        public static TargetKind? Classify(GameLocation location, Point tile, ModConfig config, out SObject? obj)
        {
            if (!location.Objects.TryGetValue(new Vector2(tile.X, tile.Y), out obj) || obj == null)
            {
                return null;
            }

            if (obj.IsBreakableStone())
            {
                // A node from a content pack that this pickaxe can't break is left alone.
                if (!Boulders.CanBreakNode(obj, pickaxeLevel))
                {
                    return null;
                }

                return IsResourceNode(obj) ? TargetKind.Resource : TargetKind.Rock;
            }

            if (obj is BreakableContainer)
            {
                return config.BreakContainers ? TargetKind.Container : null;
            }

            // Volcano chests spill their contents on the floor when opened, so the bot can open them.
            if (obj is Chest chest)
            {
                return location is VolcanoDungeon && !chest.playerChest.Value && chest.Items.Count > 0 ? TargetKind.Chest : null;
            }

            // Quartz, crystals, mushrooms and anything else the game lets you pick up by hand.
            if (config.CollectItems && obj.IsSpawnedObject && obj is not Chest && obj.Type != "Crafting" && obj.Type != "interactive" && !obj.modData.ContainsKey(NotForPickupKey))
            {
                return TargetKind.Forage;
            }

            return null;
        }

        public static TargetKind? Classify(GameLocation location, Point tile, ModConfig config)
        {
            return Classify(location, tile, config, out _);
        }

        public static bool IsResourceNode(SObject obj)
        {
            return obj.IsBreakableStone() && !PlainStoneIds.Contains(obj.ItemId);
        }

        /// <summary>Whether a Volcano tile is lava that hasn't been cooled yet.</summary>
        public static bool IsLava(VolcanoDungeon volcano, Point tile)
        {
            // Floor 5 is the dwarf's shop; the pool there is water, not lava.
            if (volcano.level.Value == 5 || volcano.waterTiles == null || !volcano.isTileOnMap(new Vector2(tile.X, tile.Y)))
            {
                return false;
            }

            // The pool by the entrance refills the can; it isn't lava either.
            return volcano.waterTiles[tile.X, tile.Y]
                && !volcano.IsCooledLava(tile.X, tile.Y)
                && !volcano.CanRefillWateringCanOnTile(tile.X, tile.Y);
        }

        /// <summary>The watering can on the player's toolbar (the top row of the backpack), if there is one.</summary>
        public static WateringCan? FindWateringCan(Farmer player)
        {
            int slots = Math.Min(12, player.Items.Count);
            for (int i = 0; i < slots; i++)
            {
                if (player.Items[i] is WateringCan can)
                {
                    return can;
                }
            }

            return null;
        }

        /// <summary>Whether a Skull Cavern floor has a drop-down hole on it.</summary>
        public static bool HasHole(MineShaft shaft)
        {
            return FindExits(shaft, allowHoles: true).ContainsValue(TargetKind.Hole);
        }

        /// <summary>Finds the boulder covering a tile, if any.</summary>
        public static ResourceClump? GetBoulderAt(GameLocation location, Point tile)
        {
            foreach (ResourceClump clump in location.resourceClumps)
            {
                if (clump != null && clump.occupiesTile(tile.X, tile.Y))
                {
                    return clump;
                }
            }

            return null;
        }

        /// <summary>Lists every tile covered by a boulder.</summary>
        public static IEnumerable<Point> GetTiles(ResourceClump clump)
        {
            int left = (int)clump.Tile.X;
            int top = (int)clump.Tile.Y;
            for (int x = 0; x < clump.width.Value; x++)
            {
                for (int y = 0; y < clump.height.Value; y++)
                {
                    yield return new Point(left + x, top + y);
                }
            }
        }

        /// <summary>The pickaxe on the player's toolbar (the top row of the backpack), if there is one.</summary>
        public static Pickaxe? FindPickaxe(Farmer player)
        {
            int slots = Math.Min(12, player.Items.Count);
            for (int i = 0; i < slots; i++)
            {
                if (player.Items[i] is Pickaxe pickaxe)
                {
                    return pickaxe;
                }
            }

            return null;
        }

        private static Dictionary<Point, ResourceClump> MapBoulders(GameLocation location)
        {
            Dictionary<Point, ResourceClump> map = new();
            foreach (ResourceClump clump in location.resourceClumps)
            {
                if (clump == null)
                {
                    continue;
                }

                foreach (Point tile in GetTiles(clump))
                {
                    map[tile] = clump;
                }
            }

            return map;
        }

        /// <summary>Searches the whole floor for ways down: ladders, and holes if they are allowed.</summary>
        private static Dictionary<Point, TargetKind> FindExits(MineShaft shaft, bool allowHoles)
        {
            Dictionary<Point, TargetKind> exits = new();
            Layer? buildings = shaft.map.GetLayer("Buildings");
            if (buildings == null)
            {
                return exits;
            }

            for (int y = 0; y < buildings.LayerHeight; y++)
            {
                for (int x = 0; x < buildings.LayerWidth; x++)
                {
                    Tile? tile = buildings.Tiles[x, y];
                    if (tile == null || tile.TileSheet?.Id != "mine")
                    {
                        continue;
                    }

                    if (tile.TileIndex == LadderTileIndex)
                    {
                        exits[new Point(x, y)] = TargetKind.Ladder;
                    }
                    else if (tile.TileIndex == HoleTileIndex && allowHoles)
                    {
                        exits[new Point(x, y)] = TargetKind.Hole;
                    }
                }
            }

            return exits;
        }

        /// <summary>Finds the stairs to the next floor of the Volcano Dungeon.</summary>
        private static Dictionary<Point, TargetKind> FindStairs(VolcanoDungeon volcano)
        {
            Dictionary<Point, TargetKind> stairs = new();
            int level = volcano.level.Value;
            string nextFloor = VolcanoDungeon.GetLevelName(level + 1);

            foreach (Warp warp in volcano.warps)
            {
                // The last floor leads out to the caldera, where the forge is.
                if (warp.TargetName == nextFloor || (level == 9 && warp.TargetName == "Caldera"))
                {
                    stairs[new Point(warp.X, warp.Y)] = TargetKind.Stairs;
                }
            }

            return stairs;
        }

        /// <summary>What it costs, in walking steps, to clear something out of the way.</summary>
        private static int GetPrice(TargetKind kind, SObject? obj, int pickaxePower)
        {
            switch (kind)
            {
                case TargetKind.Forage:
                case TargetKind.Chest:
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
        private static bool IsWalkable(GameLocation location, Farmer player, Point tile, Dictionary<Point, bool> terrain)
        {
            if (terrain.TryGetValue(tile, out bool known))
            {
                return known;
            }

            bool blocked = location.isCollidingPosition(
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
            else if (location is not VolcanoDungeon && IsSolidWall(location, tile))
            {
                // Only remember "blocked" for real walls. A tile blocked by a monster or some
                // other object might open up later, so that gets checked again next time. In
                // the Volcano nothing blocked is remembered, because gates open and lava can
                // be cooled.
                terrain[tile] = false;
            }

            return !blocked;
        }

        /// <summary>Whether the map itself makes a tile impassable.</summary>
        private static bool IsSolidWall(GameLocation location, Point tile)
        {
            Layer? back = location.map.GetLayer("Back");
            if (back == null || back.Tiles[tile.X, tile.Y] == null)
            {
                return true;
            }

            return location.isWaterTile(tile.X, tile.Y) || !location.isTilePassable(new Vector2(tile.X, tile.Y));
        }
    }
}
