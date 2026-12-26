using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.Pathfinding;
using StardewValley.Tools;
using xTile.Dimensions;
using SObject = StardewValley.Object;

namespace MiningBot.Framework
{
    /// <summary>
    /// Runs the bot. Once started, <see cref="Update"/> is called on every game tick (60 times a
    /// second) and decides what the player should be doing right now.
    ///
    /// The loop is: look at the floor, pick the nearest worthwhile target, walk next to it,
    /// swing until it breaks, then look again. Monsters and the stop conditions are checked on
    /// every tick and interrupt whatever step is in progress.
    /// </summary>
    class MiningBotController
    {
        private enum State
        {
            /// <summary>Not running.</summary>
            Idle,

            /// <summary>Looking at the floor and choosing the next target.</summary>
            Planning,

            /// <summary>Walking to the tile next to the target.</summary>
            Walking,

            /// <summary>Swinging the pickaxe at the target.</summary>
            Mining,

            /// <summary>Swinging the weapon at a nearby monster.</summary>
            Fighting,

            /// <summary>Took the ladder; waiting for the next floor to load.</summary>
            ChangingFloor
        }

        /// <summary>Ticks to wait after starting a swing before checking on it.</summary>
        private const int SwingCooldownTicks = 6;

        /// <summary>Give up on a single rock after this many swings.</summary>
        private const int MaxSwingsPerTarget = 30;

        /// <summary>Give up on a rock after this many swings in a row that didn't damage it.</summary>
        private const int MaxMissedSwings = 3;

        /// <summary>Give up on a monster once the swings that did no damage add up to this score.</summary>
        private const int MaxFruitlessSwings = 20;

        /// <summary>Stop the whole bot if nothing at all has happened for this many ticks (10 seconds).</summary>
        private const int NoProgressLimitTicks = 600;

        /// <summary>When digging toward a buried ore node, how far (in tiles) the bot is willing to dig.</summary>
        private const int MaxDigDistanceForResource = 6;

        private readonly IModHelper helper;
        private readonly Func<ModConfig> getConfig;

        private State state = State.Idle;
        private Target? target;

        private int waitTicks;
        private int swingCooldown;
        private int swingsAtTarget;
        private int missedSwings;
        private int lastTargetHealth;
        private int noProgressTicks;

        private Vector2 lastWalkPosition;
        private int stuckTicks;
        private int walkFailures;

        private int currentLevel;
        private int floorsDescended;
        private int changingFloorTicks;
        private Point? knownLadder;
        private readonly HashSet<Point> ignoredTiles = new();

        private Monster? foe;
        private int foeLastHealth;
        private int fruitlessSwings;
        private readonly HashSet<Monster> ignoredMonsters = new();
        private bool swappedToWeapon;

        public MiningBotController(IModHelper helper, Func<ModConfig> getConfig)
        {
            this.helper = helper;
            this.getConfig = getConfig;
        }

        public bool Active => this.state != State.Idle;

        /*********
        ** Starting and stopping
        *********/

        /// <summary>Starts the bot on the current mine floor.</summary>
        public void Start()
        {
            if (this.Active || !Context.IsWorldReady)
            {
                return;
            }

            if (Game1.currentLocation is not MineShaft shaft)
            {
                this.ShowMessage("stop.not_in_mines", HUDMessage.error_type);
                return;
            }

            if (!IsRegularMines(shaft))
            {
                this.ShowMessage("stop.mines_only", HUDMessage.error_type);
                return;
            }

            if (FindOnToolbar<Pickaxe>(Game1.player) < 0)
            {
                this.ShowMessage("stop.no_pickaxe", HUDMessage.error_type);
                return;
            }

            this.floorsDescended = 0;
            this.noProgressTicks = 0;
            this.swingCooldown = 0;
            this.swappedToWeapon = false;
            this.BeginFloor(shaft, settleTicks: 0);

            ModConfig config = this.getConfig();
            string mode = this.helper.Translation.Get("mode." + config.Mode);
            Game1.addHUDMessage(new HUDMessage(this.helper.Translation.Get("process.start", new { mode }), HUDMessage.newQuest_type));
            Logger.Info($"Started on floor {shaft.mineLevel} in mode {config.Mode}.");
        }

        /// <summary>Stops the bot because the player pressed a button.</summary>
        public void Interrupt()
        {
            this.Stop("process.interrupt", HUDMessage.achievement_type);
        }

        /// <summary>Stops the bot quietly, e.g. when returning to the title screen.</summary>
        public void Reset()
        {
            this.state = State.Idle;
            this.target = null;
            this.foe = null;
        }

        private void Stop(string messageKey, int messageType)
        {
            if (!this.Active)
            {
                return;
            }

            Logger.Info($"Stopped: {messageKey}.");
            this.state = State.Idle;
            this.target = null;
            this.foe = null;

            Farmer player = Game1.player;
            if (player != null)
            {
                if (player.controller != null)
                {
                    player.controller = null;
                    player.Halt();
                }

                if (this.swappedToWeapon && !player.UsingTool)
                {
                    this.SelectPickaxe(player);
                }
            }

            this.swappedToWeapon = false;
            this.ShowMessage(messageKey, messageType);
        }

        /*********
        ** The loop
        *********/

        /// <summary>Called on every game tick while a save is loaded.</summary>
        public void Update()
        {
            if (!this.Active)
            {
                return;
            }

            Farmer player = Game1.player;
            ModConfig config = this.getConfig();

            if (this.state == State.ChangingFloor)
            {
                this.UpdateChangingFloor();
                return;
            }

            if (Game1.currentLocation is not MineShaft shaft)
            {
                this.Stop("stop.left", HUDMessage.error_type);
                return;
            }

            // Arrived on a different floor some other way (elevator, falling, another mod).
            if (shaft.mineLevel != this.currentLevel)
            {
                if (!IsRegularMines(shaft))
                {
                    this.Stop("stop.mines_only", HUDMessage.error_type);
                    return;
                }

                this.BeginFloor(shaft, settleTicks: 20);
            }

            // Do nothing while a menu, dialogue or cutscene is on screen.
            if (!Context.IsPlayerFree || Game1.fadeToBlack)
            {
                return;
            }

            if (this.CheckStopConditions(player, config))
            {
                return;
            }

            if (this.swingCooldown > 0)
            {
                this.swingCooldown--;
            }

            if (++this.noProgressTicks > NoProgressLimitTicks)
            {
                this.Stop("stop.stuck", HUDMessage.error_type);
                return;
            }

            if (config.FightMonsters && this.UpdateCombat(shaft, player, config))
            {
                return;
            }

            switch (this.state)
            {
                case State.Planning:
                    this.UpdatePlanning(shaft, player, config);
                    break;

                case State.Walking:
                    this.UpdateWalking(shaft, player, config);
                    break;

                case State.Mining:
                    this.UpdateMining(shaft, player, config);
                    break;

                case State.Fighting:
                    // Combat was just switched off in the settings.
                    this.EndFight(player);
                    break;
            }
        }

        /// <summary>Resets everything the bot knows about the floor it is on.</summary>
        private void BeginFloor(MineShaft shaft, int settleTicks)
        {
            this.currentLevel = shaft.mineLevel;
            this.target = null;
            this.foe = null;
            this.knownLadder = null;
            this.ignoredTiles.Clear();
            this.ignoredMonsters.Clear();
            this.walkFailures = 0;
            this.noProgressTicks = 0;
            this.waitTicks = settleTicks;
            this.state = State.Planning;
        }

        /// <summary>The safety checks. Returns true if the bot stopped.</summary>
        private bool CheckStopConditions(Farmer player, ModConfig config)
        {
            if (player.health <= 0)
            {
                this.Reset();
                return true;
            }

            if (player.health * 100 < player.maxHealth * config.StopBelowHealthPercent)
            {
                this.Stop("stop.health", HUDMessage.error_type);
                return true;
            }

            if (player.Stamina <= config.StopBelowStamina)
            {
                this.Stop("stop.stamina", HUDMessage.error_type);
                return true;
            }

            if (Game1.timeOfDay >= config.StopAtTime)
            {
                this.Stop("stop.time", HUDMessage.error_type);
                return true;
            }

            if (config.StopWhenInventoryFull && player.isInventoryFull())
            {
                this.Stop("stop.inventory", HUDMessage.error_type);
                return true;
            }

            return false;
        }

        /*********
        ** Step 1: look at the floor and pick a target
        *********/

        private void UpdatePlanning(MineShaft shaft, Farmer player, ModConfig config)
        {
            if (this.waitTicks > 0)
            {
                this.waitTicks--;
                return;
            }

            if (player.UsingTool)
            {
                return;
            }

            FloorScan scan = FloorScanner.Scan(shaft, player, config, this.ignoredTiles, this.knownLadder);
            this.knownLadder = scan.LadderTile;

            Target? next = this.ChooseTarget(scan, config);
            if (next == null)
            {
                if (shaft.mineLevel == MineShaft.bottomOfMineLevel)
                {
                    this.Stop("stop.bottom", HUDMessage.achievement_type);
                }
                else if (shaft.mustKillAllMonstersToAdvance() && shaft.EnemyCount > 0)
                {
                    this.Stop("stop.monster_floor", HUDMessage.error_type);
                }
                else
                {
                    this.Stop("stop.nothing_left", HUDMessage.error_type);
                }

                return;
            }

            Logger.Trace($"Floor {shaft.mineLevel}: next is {next.Kind} at {next.Tile}, standing at {next.Stand}, {next.WalkDistance} steps away ({scan.Frontier.Count} breakables in reach, {scan.ReachableTiles} walkable tiles, ladder {(scan.LadderTile == null ? "not found" : scan.Ladder == null ? "walled in" : "reachable")}).");
            this.target = next;
            this.swingsAtTarget = 0;
            this.missedSwings = 0;
            this.BeginWalk(shaft, player, config);
        }

        /// <summary>Picks the next target according to the chosen mode.</summary>
        private Target? ChooseTarget(FloorScan scan, ModConfig config)
        {
            switch (config.Mode)
            {
                case MiningMode.ResourcesFirst:
                    {
                        // The scan lists things nearest first, so the first match is the nearest.
                        Target? resource = scan.Frontier.FirstOrDefault(p => p.Kind == TargetKind.Resource);
                        if (resource != null)
                        {
                            return resource;
                        }

                        Target? container = scan.Frontier.FirstOrDefault(p => p.Kind == TargetKind.Container);
                        if (container != null)
                        {
                            return container;
                        }

                        Target? dig = DigToward(scan.Frontier, scan.BuriedResources, MaxDigDistanceForResource);
                        if (dig != null)
                        {
                            return dig;
                        }

                        return this.LadderRule(scan);
                    }

                case MiningMode.ClearFloor:
                    return scan.Frontier.FirstOrDefault() ?? scan.Ladder;

                default:
                    return this.LadderRule(scan);
            }
        }

        /// <summary>
        /// "Get to the ladder": take it if it can be reached, dig toward it if it's walled in,
        /// and otherwise break the nearest stone, since any stone can reveal the ladder.
        /// </summary>
        private Target? LadderRule(FloorScan scan)
        {
            if (scan.Ladder != null)
            {
                return scan.Ladder;
            }

            if (scan.LadderTile != null)
            {
                return DigToward(scan.Frontier, new List<Point> { scan.LadderTile.Value }, int.MaxValue);
            }

            return scan.Frontier.FirstOrDefault(p => p.IsStone);
        }

        /// <summary>
        /// Picks the stone to break in order to tunnel toward something that is walled in.
        /// It balances how far the player has to walk against how close the stone is to the goal.
        /// </summary>
        private static Target? DigToward(List<Target> frontier, List<Point> goals, int maxGap)
        {
            Target? best = null;
            int bestScore = int.MaxValue;

            foreach (Target candidate in frontier)
            {
                if (!candidate.IsStone)
                {
                    continue;
                }

                foreach (Point goal in goals)
                {
                    int gap = Math.Abs(candidate.Tile.X - goal.X) + Math.Abs(candidate.Tile.Y - goal.Y);
                    if (gap > maxGap)
                    {
                        continue;
                    }

                    int score = candidate.WalkDistance + gap * 3;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = candidate;
                    }
                }
            }

            return best;
        }

        /*********
        ** Step 2: walk next to the target
        *********/

        private void BeginWalk(MineShaft shaft, Farmer player, ModConfig config)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            if (player.TilePoint == this.target.Stand)
            {
                this.OnArrived(shaft, player, config);
                return;
            }

            // The game's own pathfinder does the walking, exactly as in WaterBot.
            PathFindController walk = new(player, shaft, this.target.Stand, -1);
            if (walk.pathToEndPoint == null || walk.pathToEndPoint.Count == 0)
            {
                Logger.Trace($"No path to {this.target.Stand}; skipping {this.target.Kind} at {this.target.Tile}.");
                this.ignoredTiles.Add(this.target.Tile);
                this.target = null;
                this.state = State.Planning;
                return;
            }

            player.controller = walk;
            this.lastWalkPosition = player.Position;
            this.stuckTicks = 0;
            this.state = State.Walking;
        }

        private void UpdateWalking(MineShaft shaft, Farmer player, ModConfig config)
        {
            if (this.target == null)
            {
                this.CancelWalk(player);
                this.state = State.Planning;
                return;
            }

            // The pathfinder clears itself when it arrives or gives up.
            if (player.controller == null)
            {
                if (player.TilePoint == this.target.Stand)
                {
                    this.OnArrived(shaft, player, config);
                }
                else
                {
                    this.WalkFailed();
                }

                return;
            }

            // Something else broke the target while we were on the way.
            if (!IsTargetStillThere(shaft, this.target, config))
            {
                this.CancelWalk(player);
                this.target = null;
                this.state = State.Planning;
                return;
            }

            if (player.Position == this.lastWalkPosition)
            {
                if (++this.stuckTicks > 90)
                {
                    this.CancelWalk(player);
                    this.WalkFailed();
                }
            }
            else
            {
                this.lastWalkPosition = player.Position;
                this.stuckTicks = 0;
                this.noProgressTicks = 0;
            }
        }

        private void WalkFailed()
        {
            if (this.target != null && ++this.walkFailures >= 2)
            {
                this.ignoredTiles.Add(this.target.Tile);
                this.walkFailures = 0;
            }

            this.target = null;
            this.waitTicks = 2;
            this.state = State.Planning;
        }

        private void CancelWalk(Farmer player)
        {
            if (player.controller != null)
            {
                player.controller = null;
                player.Halt();
            }
        }

        private void OnArrived(MineShaft shaft, Farmer player, ModConfig config)
        {
            this.walkFailures = 0;
            this.noProgressTicks = 0;

            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            if (this.target.Kind != TargetKind.Ladder)
            {
                this.swingsAtTarget = 0;
                this.missedSwings = 0;
                this.state = State.Mining;
                return;
            }

            if (!config.AutoDescend)
            {
                FaceTile(player, this.target.Tile);
                this.Stop("stop.at_ladder", HUDMessage.achievement_type);
                return;
            }

            this.TakeLadder(shaft, player);
        }

        /*********
        ** Step 3: swing until it breaks
        *********/

        private void UpdateMining(MineShaft shaft, Farmer player, ModConfig config)
        {
            if (this.target == null || !IsTargetStillThere(shaft, this.target, config))
            {
                // Broken. Wait a moment so a ladder revealed underneath has time to appear.
                this.target = null;
                this.noProgressTicks = 0;
                this.waitTicks = 8;
                this.state = State.Planning;
                return;
            }

            if (player.UsingTool || this.swingCooldown > 0 || !player.CanMove)
            {
                return;
            }

            // A monster may have knocked the player away from the rock.
            if (player.TilePoint != this.target.Stand)
            {
                this.target = null;
                this.state = State.Planning;
                return;
            }

            if (!this.SelectPickaxe(player))
            {
                this.Stop("stop.no_pickaxe", HUDMessage.error_type);
                return;
            }

            // If the last swings didn't hurt the rock, the bot is missing it; leave it alone
            // rather than waste energy.
            int health = GetStoneHealth(shaft, this.target);
            if (this.swingsAtTarget > 0 && health >= 0 && health >= this.lastTargetHealth)
            {
                this.missedSwings++;
            }
            else
            {
                this.missedSwings = 0;
            }

            this.lastTargetHealth = health;

            if (++this.swingsAtTarget > MaxSwingsPerTarget || this.missedSwings >= MaxMissedSwings)
            {
                Logger.Trace($"Giving up on {this.target.Kind} at {this.target.Tile} after {this.swingsAtTarget - 1} swings ({this.missedSwings} missed).");
                this.ignoredTiles.Add(this.target.Tile);
                this.target = null;
                this.state = State.Planning;
                return;
            }

            // This is what the game itself does when you click: face the tile, record the
            // clicked spot, and begin the swing.
            FaceTile(player, this.target.Tile);
            player.lastClick = TileCenter(this.target.Tile);
            player.BeginUsingTool();
            this.swingCooldown = SwingCooldownTicks;
            this.noProgressTicks = 0;
        }

        /// <summary>How many more hits a stone needs, or -1 if the target isn't a stone.</summary>
        private static int GetStoneHealth(MineShaft shaft, Target target)
        {
            if (target.IsStone && shaft.Objects.TryGetValue(new Vector2(target.Tile.X, target.Tile.Y), out SObject? obj) && obj != null)
            {
                return obj.MinutesUntilReady;
            }

            return -1;
        }

        /// <summary>Whether the thing the bot is heading for still exists.</summary>
        private static bool IsTargetStillThere(MineShaft shaft, Target target, ModConfig config)
        {
            if (target.Kind == TargetKind.Ladder)
            {
                return true;
            }

            TargetKind? kind = FloorScanner.Classify(shaft, target.Tile, config);
            if (kind == null)
            {
                return false;
            }

            return target.Kind == TargetKind.Container
                ? kind == TargetKind.Container
                : kind != TargetKind.Container;
        }

        /*********
        ** Step 4: take the ladder
        *********/

        private void TakeLadder(MineShaft shaft, Farmer player)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            player.Halt();
            FaceTile(player, this.target.Tile);

            // Same call the game makes when you click the ladder.
            Location ladder = new(this.target.Tile.X, this.target.Tile.Y);
            if (!shaft.checkAction(ladder, Game1.viewport, player))
            {
                this.ignoredTiles.Add(this.target.Tile);
                this.knownLadder = null;
                this.target = null;
                this.state = State.Planning;
                return;
            }

            if (this.swappedToWeapon)
            {
                this.SelectPickaxe(player);
                this.swappedToWeapon = false;
            }

            this.floorsDescended++;
            this.target = null;
            this.changingFloorTicks = 0;
            this.state = State.ChangingFloor;
        }

        private void UpdateChangingFloor()
        {
            if (++this.changingFloorTicks > NoProgressLimitTicks)
            {
                this.Stop("stop.stuck", HUDMessage.error_type);
                return;
            }

            if (Game1.currentLocation is not MineShaft shaft || shaft.mineLevel == this.currentLevel || !Context.CanPlayerMove || Game1.fadeToBlack)
            {
                return;
            }

            if (!IsRegularMines(shaft))
            {
                this.Stop("stop.mines_only", HUDMessage.error_type);
                return;
            }

            ModConfig config = this.getConfig();
            this.BeginFloor(shaft, settleTicks: 20);
            Logger.Info($"Arrived on floor {shaft.mineLevel}.");

            if (config.FloorsPerRun > 0 && this.floorsDescended >= config.FloorsPerRun)
            {
                this.Stop("stop.floor_limit", HUDMessage.achievement_type);
            }
            else if (HasUnopenedChest(shaft))
            {
                // Don't run straight past a reward chest.
                this.Stop("stop.treasure", HUDMessage.achievement_type);
            }
        }

        /*********
        ** Monsters
        *********/

        /// <summary>
        /// Fights a monster that has come within range. Returns true while the bot is busy
        /// fighting, which pauses the mining loop.
        /// </summary>
        private bool UpdateCombat(MineShaft shaft, Farmer player, ModConfig config)
        {
            int weaponSlot = FindBestWeapon(player);
            Monster? nearest = weaponSlot >= 0 ? this.FindNearestMonster(shaft, player, config) : null;

            if (nearest == null)
            {
                if (this.state == State.Fighting)
                {
                    if (player.UsingTool)
                    {
                        return true;
                    }

                    this.EndFight(player);
                }

                return false;
            }

            if (this.state != State.Fighting)
            {
                this.CancelWalk(player);
                this.target = null;
                this.state = State.Fighting;
            }

            if (!ReferenceEquals(nearest, this.foe))
            {
                Logger.Trace($"Fighting {nearest.Name}.");
                this.foe = nearest;
                this.foeLastHealth = nearest.Health;
                this.fruitlessSwings = 0;
            }

            if (player.UsingTool || this.swingCooldown > 0 || !player.CanMove)
            {
                return true;
            }

            // Don't flail forever at something a weapon can't hurt (a hiding rock crab, say) or
            // can't reach (a monster on the other side of a wall). Misses at point-blank range
            // count double.
            float distance = Vector2.Distance(player.getStandingPosition(), nearest.getStandingPosition());
            if (nearest.Health < this.foeLastHealth)
            {
                this.fruitlessSwings = 0;
            }
            else
            {
                this.fruitlessSwings += distance <= 96f ? 2 : 1;
                if (this.fruitlessSwings > MaxFruitlessSwings)
                {
                    this.ignoredMonsters.Add(nearest);
                    this.foe = null;
                    return true;
                }
            }

            this.foeLastHealth = nearest.Health;

            if (player.CurrentToolIndex != weaponSlot)
            {
                player.CurrentToolIndex = weaponSlot;
                this.swappedToWeapon = true;
            }

            Vector2 monsterPosition = nearest.getStandingPosition();
            player.faceDirection(player.getGeneralDirectionTowards(monsterPosition));
            player.lastClick = monsterPosition;
            player.BeginUsingTool();
            this.swingCooldown = SwingCooldownTicks;
            this.noProgressTicks = 0;
            return true;
        }

        private void EndFight(Farmer player)
        {
            this.foe = null;
            this.fruitlessSwings = 0;

            if (this.swappedToWeapon)
            {
                this.SelectPickaxe(player);
                this.swappedToWeapon = false;
            }

            this.target = null;
            this.waitTicks = 4;
            this.noProgressTicks = 0;
            this.state = State.Planning;
        }

        private Monster? FindNearestMonster(MineShaft shaft, Farmer player, ModConfig config)
        {
            float range = Math.Max(1, config.MonsterRange) * 64f;
            Vector2 playerPosition = player.getStandingPosition();

            Monster? nearest = null;
            float nearestDistance = float.MaxValue;

            foreach (NPC character in shaft.characters)
            {
                if (character is not Monster monster || monster.Health <= 0 || monster.IsInvisible || this.ignoredMonsters.Contains(monster))
                {
                    continue;
                }

                float distance = Vector2.Distance(playerPosition, monster.getStandingPosition());
                if (distance <= range && distance < nearestDistance)
                {
                    nearest = monster;
                    nearestDistance = distance;
                }
            }

            return nearest;
        }

        /*********
        ** Tools
        *********/

        /// <summary>Selects the pickaxe on the toolbar. Returns false if there isn't one.</summary>
        private bool SelectPickaxe(Farmer player)
        {
            int slot = FindOnToolbar<Pickaxe>(player);
            if (slot < 0)
            {
                return false;
            }

            if (player.CurrentToolIndex != slot)
            {
                player.CurrentToolIndex = slot;
            }

            return true;
        }

        /// <summary>Finds the first tool of a given type on the toolbar (the top row of the backpack).</summary>
        private static int FindOnToolbar<TTool>(Farmer player) where TTool : Tool
        {
            int slots = Math.Min(12, player.Items.Count);
            for (int i = 0; i < slots; i++)
            {
                if (player.Items[i] is TTool)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Finds the hardest-hitting weapon on the toolbar, ignoring scythes.</summary>
        private static int FindBestWeapon(Farmer player)
        {
            int best = -1;
            int bestDamage = -1;

            int slots = Math.Min(12, player.Items.Count);
            for (int i = 0; i < slots; i++)
            {
                if (player.Items[i] is MeleeWeapon weapon && !weapon.isScythe() && weapon.maxDamage.Value > bestDamage)
                {
                    best = i;
                    bestDamage = weapon.maxDamage.Value;
                }
            }

            return best;
        }

        /*********
        ** Small helpers
        *********/

        /// <summary>Whether this is floor 1-120 of the regular Mines (not Skull Cavern or the Quarry Mine).</summary>
        private static bool IsRegularMines(MineShaft shaft)
        {
            return shaft.mineLevel >= 1 && shaft.mineLevel <= MineShaft.bottomOfMineLevel;
        }

        /// <summary>Whether the floor has a treasure chest that still has something in it.</summary>
        private static bool HasUnopenedChest(MineShaft shaft)
        {
            foreach (SObject obj in shaft.overlayObjects.Values)
            {
                if (obj is Chest chest && chest.Items.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static Vector2 TileCenter(Point tile)
        {
            return new Vector2(tile.X * 64 + 32, tile.Y * 64 + 32);
        }

        /// <summary>Turns the player toward a neighbouring tile. 0 = up, 1 = right, 2 = down, 3 = left.</summary>
        private static void FaceTile(Farmer player, Point tile)
        {
            Point here = player.TilePoint;
            if (tile.Y < here.Y)
            {
                player.faceDirection(0);
            }
            else if (tile.Y > here.Y)
            {
                player.faceDirection(2);
            }
            else if (tile.X > here.X)
            {
                player.faceDirection(1);
            }
            else if (tile.X < here.X)
            {
                player.faceDirection(3);
            }
        }

        private void ShowMessage(string key, int type)
        {
            Game1.addHUDMessage(new HUDMessage(this.helper.Translation.Get(key), type));
        }
    }
}
