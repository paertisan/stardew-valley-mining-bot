using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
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
    /// The loop is: look at the floor, pick the least-effort target, walk next to it, swing until
    /// it breaks, then look again. Monsters and the stop conditions are checked on every tick and
    /// interrupt whatever step is in progress.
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

            /// <summary>Took a ladder or hole; waiting for the next floor to load.</summary>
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

        /// <summary>How long to wait for the next floor before giving up (15 seconds).</summary>
        private const int ChangingFloorLimitTicks = 900;

        /// <summary>First look this far (in effort) for a target; only look farther if nothing turns up.</summary>
        private const int NearbyEffort = 80;

        /// <summary>The most health a fall down a Skull Cavern hole can cost: 15 floors at 3 health each.</summary>
        private const int MaxFallDamage = 45;

        private readonly IModHelper helper;
        private readonly Func<ModConfig> getConfig;

        private State state = State.Idle;
        private Target? target;

        private int waitTicks;
        private int swingCooldown;
        private int swingsAtTarget;
        private int swingLimit;
        private int missedSwings;
        private int lastTargetHealth;
        private int noProgressTicks;
        private int frozenTicks;

        private Vector2 lastWalkPosition;
        private int stuckTicks;
        private int walkFailures;

        private GameLocation? location;
        private AreaKind area;
        private int levelBeforeExit;
        private bool fellDownHole;
        private int floorsDescended;
        private int changingFloorTicks;
        private readonly HashSet<Point> ignoredTiles = new();
        private readonly Dictionary<Point, bool> terrain = new();
        private readonly Dictionary<Point, int> switchAttempts = new();

        private Monster? foe;
        private int foeLastHealth;
        private int fruitlessSwings;
        private readonly HashSet<Monster> ignoredMonsters = new();
        private bool swappedToWeapon;
        private bool tookOutWateringCan;

        private IClickableMenu? stopMenu;
        private string? stopMessageKey;
        private int stopMessageType;

        public MiningBotController(IModHelper helper, Func<ModConfig> getConfig)
        {
            this.helper = helper;
            this.getConfig = getConfig;
        }

        public bool Active => this.state != State.Idle;

        /// <summary>Whether the game's pathfinder is currently walking the player for the bot.</summary>
        public bool IsWalking => this.state == State.Walking && Game1.player?.controller != null;

        /*********
        ** Starting and stopping
        *********/

        /// <summary>Starts the bot in the area the player is standing in.</summary>
        public void Start()
        {
            if (this.Active || !Context.IsWorldReady)
            {
                return;
            }

            GameLocation here = Game1.currentLocation;
            AreaKind? kind = Areas.Identify(here);
            if (kind == null)
            {
                this.ShowMessage("stop.unsupported_area", HUDMessage.error_type);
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
            this.BeginFloor(here, kind.Value, settleTicks: 0);

            ModConfig config = this.getConfig();
            string mode = this.helper.Translation.Get("mode." + GetEffectiveMode(config, kind.Value));
            Game1.addHUDMessage(new HUDMessage(this.helper.Translation.Get("process.start", new { mode }), HUDMessage.newQuest_type));
            Logger.Info($"Started in {here.NameOrUniqueName} ({kind.Value}) in mode {config.Mode}.");
        }

        /// <summary>Stops the bot because the player pressed a button.</summary>
        public void Interrupt()
        {
            this.Stop("process.interrupt", HUDMessage.achievement_type, pause: false);
        }

        /// <summary>
        /// Called when a menu opens or closes. When the player closes the backpack that the bot
        /// opened on stopping, the reason for the stop is shown again so it isn't missed.
        /// </summary>
        public void OnMenuChanged(IClickableMenu? oldMenu, IClickableMenu? newMenu)
        {
            if (this.stopMenu == null || !ReferenceEquals(oldMenu, this.stopMenu))
            {
                return;
            }

            this.stopMenu = null;
            if (newMenu == null && this.stopMessageKey != null)
            {
                this.ShowMessage(this.stopMessageKey, this.stopMessageType);
            }

            this.stopMessageKey = null;
        }

        /// <summary>Stops the bot quietly, e.g. when returning to the title screen.</summary>
        public void Reset()
        {
            this.state = State.Idle;
            this.target = null;
            this.foe = null;
            this.location = null;
            this.stopMenu = null;
            this.stopMessageKey = null;
        }

        /// <param name="pause">Whether to open the backpack, which pauses the game, if the player has that setting on.</param>
        private void Stop(string messageKey, int messageType, bool pause = true)
        {
            if (!this.Active)
            {
                return;
            }

            Logger.Info($"Stopped: {messageKey}.");
            bool stillInArea = ReferenceEquals(Game1.currentLocation, this.location);
            this.state = State.Idle;
            this.target = null;
            this.foe = null;
            this.location = null;

            Farmer player = Game1.player;
            if (player != null)
            {
                if (player.controller != null)
                {
                    player.controller = null;
                    player.Halt();
                }

                // Don't leave the player holding a pour the bot started.
                if (player.UsingTool && player.canReleaseTool && player.CurrentTool is WateringCan)
                {
                    player.EndUsingTool();
                }

                if ((this.swappedToWeapon || this.tookOutWateringCan) && !player.UsingTool)
                {
                    this.SelectPickaxe(player);
                }
            }

            this.swappedToWeapon = false;
            this.tookOutWateringCan = false;
            this.ShowMessage(messageKey, messageType);

            // Open the backpack so the game is paused until the player is ready to take over.
            if (pause && stillInArea && this.getConfig().OpenMenuOnStop && Context.IsPlayerFree && !Game1.fadeToBlack)
            {
                this.stopMenu = new GameMenu();
                this.stopMessageKey = messageKey;
                this.stopMessageType = messageType;
                Game1.activeClickableMenu = this.stopMenu;
            }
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

            GameLocation here = Game1.currentLocation;
            if (!ReferenceEquals(here, this.location))
            {
                // The player is somewhere else: a different floor reached some other way
                // (elevator, another mod), or they have walked out of the area altogether.
                AreaKind? kind = Areas.Identify(here);
                if (kind == null || kind == AreaKind.OpenMap || this.area == AreaKind.OpenMap)
                {
                    this.Stop("stop.left", HUDMessage.error_type, pause: false);
                    return;
                }

                this.BeginFloor(here, kind.Value, settleTicks: 20);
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

            // A watering can keeps pouring for as long as the button is held. The bot has no
            // button to let go of, so it ends the pour itself.
            if (player.UsingTool && player.canReleaseTool && player.CurrentTool is WateringCan && this.swingCooldown == 0)
            {
                player.EndUsingTool();
            }

            if (++this.noProgressTicks > NoProgressLimitTicks)
            {
                this.Stop("stop.stuck", HUDMessage.error_type);
                return;
            }

            if (config.FightMonsters && this.UpdateCombat(here, player, config))
            {
                return;
            }

            switch (this.state)
            {
                case State.Planning:
                    this.UpdatePlanning(here, player, config);
                    break;

                case State.Walking:
                    this.UpdateWalking(here, player, config);
                    break;

                case State.Mining:
                    this.UpdateMining(here, player, config);
                    break;

                case State.Fighting:
                    // Combat was just switched off in the settings.
                    this.EndFight(player);
                    break;
            }
        }

        /// <summary>Resets everything the bot knows about the floor or map it is on.</summary>
        private void BeginFloor(GameLocation here, AreaKind kind, int settleTicks)
        {
            this.location = here;
            this.area = kind;
            this.target = null;
            this.foe = null;
            this.ignoredTiles.Clear();
            this.terrain.Clear();
            this.switchAttempts.Clear();
            this.ignoredMonsters.Clear();
            this.walkFailures = 0;
            this.noProgressTicks = 0;
            this.frozenTicks = 0;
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

        private void UpdatePlanning(GameLocation here, Farmer player, ModConfig config)
        {
            if (this.waitTicks > 0)
            {
                this.waitTicks--;
                return;
            }

            // Let a swing or a pick-up animation finish first.
            if (player.UsingTool)
            {
                return;
            }

            if (!player.CanMove)
            {
                // Nothing on screen is holding the player (that was checked already), so if they
                // stay frozen for two seconds, let them go. This happens after a fall down a hole.
                if (++this.frozenTicks < 120)
                {
                    return;
                }

                Logger.Trace("The player was frozen with nothing on screen; releasing them.");
                player.CanMove = true;
            }

            this.frozenTicks = 0;

            MiningMode mode = GetEffectiveMode(config, this.area);
            Target? next;

            if (here is VolcanoDungeon volcano)
            {
                next = this.PlanVolcano(volcano, player, config, mode, out bool waitForGate, out FloorScan volcanoScan);
                if (waitForGate)
                {
                    this.waitTicks = 20;
                    return;
                }

                if (next == null)
                {
                    this.StopBecauseNothingIsLeft(here, volcanoScan);
                    return;
                }
            }
            else
            {
                bool allowHoles = this.area == AreaKind.SkullCavern && config.UseHoles && CanSurviveFall(player, config);

                // Look nearby first. Only search the whole area when nothing close by fits.
                FloorScan scan = FloorScanner.Scan(here, player, config, this.ignoredTiles, this.terrain, allowHoles, NearbyEffort);
                Reachable? goal = ChooseGoal(scan, mode, this.area);
                if (goal == null && scan.Truncated)
                {
                    scan = FloorScanner.Scan(here, player, config, this.ignoredTiles, this.terrain, allowHoles, int.MaxValue);
                    goal = ChooseGoal(scan, mode, this.area);
                }

                next = goal != null ? scan.FirstStepToward(goal.Value.Tile) : null;
                if (goal == null || next == null)
                {
                    this.StopBecauseNothingIsLeft(here, scan);
                    return;
                }

                Logger.Trace($"{here.NameOrUniqueName}: heading for {goal.Value.Kind} at {goal.Value.Tile} (effort {goal.Value.Effort}; {scan.Reachables.Count} things in reach, {scan.TilesExamined} tiles examined, way down {(!scan.HasExit ? "not found" : scan.Exit == null ? "out of reach" : "in reach")}).");
            }

            Logger.Trace($"{here.NameOrUniqueName}: next is {next.Kind} at {next.Tile}, standing at {next.Stand}, {next.WalkDistance} steps away.");
            this.target = next;
            this.swingsAtTarget = 0;
            this.missedSwings = 0;
            this.BeginWalk(here, player, config);
        }

        /// <summary>
        /// Decides what to do next on a Volcano floor. In order: anything worth doing that can be
        /// walked to; floor switches; things that need lava cooled with the watering can; a
        /// refill for the can; and finally the stairs.
        /// </summary>
        /// <param name="waitForGate">Set when a gate is sliding open and the bot should just wait a moment.</param>
        /// <param name="scan">The look at the floor the decision was based on.</param>
        private Target? PlanVolcano(VolcanoDungeon volcano, Farmer player, ModConfig config, MiningMode mode, out bool waitForGate, out FloorScan scan)
        {
            waitForGate = false;

            WateringCan? can = config.UseWateringCan ? FloorScanner.FindWateringCan(player) : null;
            bool canIsEndless = can != null && (can.IsBottomless || player.hasWateringCanEnchantment);
            int water = can == null ? 0 : canIsEndless ? int.MaxValue / 4 : can.WaterLeft;
            bool wantRefill = can != null && !canIsEndless && can.WaterLeft < can.waterCanMax;

            // First, the floor as it is: no lava crossings.
            scan = FloorScanner.Scan(volcano, player, config, this.ignoredTiles, this.terrain, allowHoles: false, int.MaxValue, allowLava: false, wantRefill);
            Reachable? goal = ChooseGoal(scan, mode, AreaKind.Volcano);
            bool leaving = goal != null && goal.Value.Kind == TargetKind.Stairs;
            bool thorough = mode != MiningMode.LadderFirst;

            // 1. Something worth doing can be walked to.
            if (goal != null && !leaving)
            {
                return scan.FirstStepToward(goal.Value.Tile);
            }

            // 2. Floor switches. Needed when the stairs are gated off; the thorough modes also
            //    open side rooms before leaving.
            if (goal == null || thorough)
            {
                Target? floorSwitch = this.FindSwitch(scan, volcano);
                if (floorSwitch != null)
                {
                    return floorSwitch;
                }

                if (goal == null && IsGateOpening(volcano))
                {
                    waitForGate = true;
                    return null;
                }
            }

            // 3. The watering can, for what can't be reached on foot. It is always used for the
            //    stairs; the thorough modes also use it for valuables, as long as enough water
            //    is left to get out afterwards.
            if (water > 0 && (goal == null || thorough))
            {
                FloorScan wet = FloorScanner.Scan(volcano, player, config, this.ignoredTiles, this.terrain, allowHoles: false, int.MaxValue, allowLava: true, wantRefill: false);
                int waterToLeave = leaving || wet.Exit == null ? 0 : wet.CountOnRoute(wet.Exit.Value.Tile, TargetKind.Lava);

                if (thorough)
                {
                    foreach (Reachable candidate in wet.Reachables)
                    {
                        // Water is too scarce to spend on plain rock.
                        bool valuable = candidate.Kind != TargetKind.Rock && candidate.Kind != TargetKind.Boulder;
                        if (valuable && wet.CountOnRoute(candidate.Tile, TargetKind.Lava) + waterToLeave <= water)
                        {
                            Logger.Trace($"Crossing lava for {candidate.Kind} at {candidate.Tile}.");
                            return wet.FirstStepToward(candidate.Tile);
                        }
                    }
                }

                if (goal == null)
                {
                    if (wet.Exit != null && waterToLeave <= water)
                    {
                        Logger.Trace("Crossing lava to reach the stairs.");
                        scan = wet;
                        return wet.FirstStepToward(wet.Exit.Value.Tile);
                    }

                    // A gate switch on the far side of some lava.
                    Target? farSwitch = this.FindSwitch(wet, volcano);
                    if (farSwitch != null)
                    {
                        scan = wet;
                        return farSwitch;
                    }
                }
            }

            // 4. Top up the can before leaving, on the two floors that have a pool.
            if (leaving && wantRefill && scan.Refill != null)
            {
                return scan.FirstStepToward(scan.Refill.Value.Tile);
            }

            // 5. Leave.
            return goal != null ? scan.FirstStepToward(goal.Value.Tile) : null;
        }

        private void StopBecauseNothingIsLeft(GameLocation here, FloorScan scan)
        {
            if (this.area == AreaKind.OpenMap)
            {
                this.Stop("stop.area_done", HUDMessage.achievement_type);
            }
            else if (this.area == AreaKind.Volcano)
            {
                // The stairs exist but lava, or a gate whose switches can't be reached, is in the way.
                this.Stop(scan.HasExit ? "stop.exit_blocked" : "stop.nothing_left", HUDMessage.error_type);
            }
            else if (here is MineShaft shaft && this.area == AreaKind.Mines && shaft.mineLevel == MineShaft.bottomOfMineLevel)
            {
                this.Stop("stop.bottom", HUDMessage.achievement_type);
            }
            else if (here is MineShaft monsterFloor && monsterFloor.mustKillAllMonstersToAdvance() && monsterFloor.EnemyCount > 0)
            {
                this.Stop("stop.monster_floor", HUDMessage.error_type);
            }
            else if (here is MineShaft cavern && this.area == AreaKind.SkullCavern && this.getConfig().UseHoles && !CanSurviveFall(Game1.player, this.getConfig()) && FloorScanner.HasHole(cavern))
            {
                this.Stop("stop.hole_unsafe", HUDMessage.error_type);
            }
            else
            {
                this.Stop("stop.nothing_left", HUDMessage.error_type);
            }
        }

        /// <summary>
        /// The mode the bot actually follows. An open map has no ladder to look for, so "ladder
        /// first" behaves like "resources first" there.
        /// </summary>
        private static MiningMode GetEffectiveMode(ModConfig config, AreaKind kind)
        {
            return kind == AreaKind.OpenMap && config.Mode == MiningMode.LadderFirst
                ? MiningMode.ResourcesFirst
                : config.Mode;
        }

        /// <summary>
        /// Picks what to go for next according to the mode. The scan lists everything least
        /// effort first, so the first match is always the cheapest one to get.
        /// </summary>
        private static Reachable? ChooseGoal(FloorScan scan, MiningMode mode, AreaKind kind)
        {
            switch (mode)
            {
                case MiningMode.ResourcesFirst:
                    foreach (Reachable candidate in scan.Reachables)
                    {
                        // Everything except plain stone and plain boulders counts as a resource.
                        if (candidate.Kind != TargetKind.Rock && candidate.Kind != TargetKind.Boulder)
                        {
                            return candidate;
                        }
                    }

                    return kind == AreaKind.OpenMap ? null : ExitRule(scan, kind);

                case MiningMode.ClearFloor:
                    if (scan.Reachables.Count > 0)
                    {
                        return scan.Reachables[0];
                    }

                    return scan.Exit;

                default:
                    return ExitRule(scan, kind);
            }
        }

        /// <summary>
        /// "Get to the way out": head for it if there is one, digging through rocks when that is
        /// quicker than walking around. In the Mines and Skull Cavern, with no way down yet, go
        /// for the stone that takes the least effort, since any stone can reveal a ladder.
        /// </summary>
        private static Reachable? ExitRule(FloorScan scan, AreaKind kind)
        {
            if (kind == AreaKind.Volcano)
            {
                // Never walk past a treasure chest, whatever the mode.
                foreach (Reachable candidate in scan.Reachables)
                {
                    if (candidate.Kind == TargetKind.Chest)
                    {
                        return candidate;
                    }
                }

                // The stairs are always there from the start; breaking stones reveals nothing.
                return scan.Exit;
            }

            if (scan.Exit != null)
            {
                return scan.Exit;
            }

            foreach (Reachable candidate in scan.Reachables)
            {
                if (candidate.Kind == TargetKind.Rock || candidate.Kind == TargetKind.Resource)
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Finds the easiest floor switch to step on, among the gates that are still shut. The
        /// result is the next thing to do on the way there, which may be a rock in the way.
        /// </summary>
        private Target? FindSwitch(FloorScan scan, VolcanoDungeon volcano)
        {
            Point? best = null;
            int bestEffort = int.MaxValue;

            foreach (DwarfGate gate in volcano.dwarfGates)
            {
                if (gate.opened.Value)
                {
                    continue;
                }

                foreach (KeyValuePair<Point, bool> floorSwitch in gate.switches.Pairs)
                {
                    bool pressed = floorSwitch.Value;
                    Point tile = floorSwitch.Key;
                    if (pressed || this.ignoredTiles.Contains(tile) || !scan.TryGetEffort(tile, out int effort) || effort >= bestEffort)
                    {
                        continue;
                    }

                    best = tile;
                    bestEffort = effort;
                }
            }

            return best != null ? scan.FirstStepToward(best.Value, standOn: TargetKind.Switch) : null;
        }

        /// <summary>Whether a gate has had all its switches pressed and is about to slide open.</summary>
        private static bool IsGateOpening(VolcanoDungeon volcano)
        {
            foreach (DwarfGate gate in volcano.dwarfGates)
            {
                if (!gate.opened.Value && gate.switches.Count() > 0 && gate.switches.Pairs.All(floorSwitch => floorSwitch.Value))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether the player would still be above the low-health stop after the worst possible fall.</summary>
        private static bool CanSurviveFall(Farmer player, ModConfig config)
        {
            int lowHealth = player.maxHealth * config.StopBelowHealthPercent / 100;
            return player.health - MaxFallDamage > lowHealth;
        }

        /*********
        ** Step 2: walk next to the target
        *********/

        private void BeginWalk(GameLocation here, Farmer player, ModConfig config)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            if (player.TilePoint == this.target.Stand)
            {
                this.OnArrived(here, player, config);
                return;
            }

            // The game's own pathfinder does the walking, exactly as in WaterBot.
            PathFindController walk = new(player, here, this.target.Stand, -1);
            if (walk.pathToEndPoint == null || walk.pathToEndPoint.Count == 0)
            {
                Logger.Trace($"No path to {this.target.Stand}; skipping {this.target.Kind} at {this.target.Tile}.");
                this.Ignore(this.target);
                this.target = null;
                this.state = State.Planning;
                return;
            }

            player.setRunning(true);
            player.controller = walk;
            this.lastWalkPosition = player.Position;
            this.stuckTicks = 0;
            this.state = State.Walking;
        }

        private void UpdateWalking(GameLocation here, Farmer player, ModConfig config)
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
                    this.OnArrived(here, player, config);
                }
                else
                {
                    this.WalkFailed();
                }

                return;
            }

            // Something else broke the target while we were on the way.
            if (!IsTargetStillThere(here, this.target, config))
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
                this.Ignore(this.target);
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

        private void OnArrived(GameLocation here, Farmer player, ModConfig config)
        {
            this.walkFailures = 0;
            this.noProgressTicks = 0;

            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            if (this.target.Kind == TargetKind.Forage)
            {
                this.PickUp(here, player);
                return;
            }

            if (this.target.Kind == TargetKind.Switch)
            {
                this.PressSwitch(here, player);
                return;
            }

            if (this.target.Kind == TargetKind.Chest)
            {
                this.OpenChest(here, player);
                return;
            }

            if (!this.target.IsExit)
            {
                this.swingsAtTarget = 0;
                this.missedSwings = 0;

                // One splash cools a lava tile or fills the can. Allow a couple of retries.
                this.swingLimit = this.target.UsesWateringCan ? 3 : MaxSwingsPerTarget;

                // A big boulder with a weak pickaxe can legitimately take more swings than that.
                if (this.target.Clump != null && Boulders.TryDescribe(this.target.Clump, FloorScanner.FindPickaxe(player), out _, out int swings))
                {
                    this.swingLimit = Math.Max(MaxSwingsPerTarget, swings * 2);
                }

                this.state = State.Mining;
                return;
            }

            if (!config.AutoDescend)
            {
                FaceTile(player, this.target.Tile);
                this.Stop("stop.at_ladder", HUDMessage.achievement_type);
                return;
            }

            this.TakeExit(here, player);
        }

        /// <summary>Stops the bot from going for something again on this floor.</summary>
        private void Ignore(Target skipped)
        {
            if (skipped.Clump != null)
            {
                foreach (Point tile in FloorScanner.GetTiles(skipped.Clump))
                {
                    this.ignoredTiles.Add(tile);
                }
            }

            this.ignoredTiles.Add(skipped.Tile);
        }

        /*********
        ** Step 3: swing until it breaks (or just pick it up)
        *********/

        /// <summary>Picks up a loose item such as quartz, the same way clicking on it does.</summary>
        private void PickUp(GameLocation here, Farmer player)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            Point tile = this.target.Tile;
            player.Halt();
            FaceTile(player, tile);
            here.checkAction(new Location(tile.X, tile.Y), Game1.viewport, player);

            // Still there: the backpack has no room for it, or it can't be picked up. Leave it.
            if (FloorScanner.Classify(here, tile, this.getConfig()) == TargetKind.Forage)
            {
                Logger.Trace($"Couldn't pick up the item at {tile}; skipping it.");
                this.ignoredTiles.Add(tile);
            }

            this.target = null;
            this.noProgressTicks = 0;
            this.waitTicks = 4;
            this.state = State.Planning;
        }

        /// <summary>
        /// Steps on a Volcano floor switch. Walking onto it normally presses it; this makes sure
        /// by sending the same signal the game sends.
        /// </summary>
        private void PressSwitch(GameLocation here, Farmer player)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            Point tile = this.target.Tile;
            here.performTouchAction(new[] { "DwarfSwitch" }, new Vector2(tile.X, tile.Y));

            // If a switch refuses to register three times, stop trying it.
            this.switchAttempts.TryGetValue(tile, out int attempts);
            this.switchAttempts[tile] = attempts + 1;
            if (attempts + 1 >= 3)
            {
                Logger.Trace($"The switch at {tile} isn't responding; skipping it.");
                this.ignoredTiles.Add(tile);
            }

            // A gate takes about half a second to slide open once its last switch is pressed.
            this.target = null;
            this.noProgressTicks = 0;
            this.waitTicks = 45;
            this.state = State.Planning;
        }

        /// <summary>Opens a Volcano treasure chest the way clicking on it does. Its contents drop on the floor.</summary>
        private void OpenChest(GameLocation here, Farmer player)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            Point tile = this.target.Tile;
            player.Halt();
            FaceTile(player, tile);
            here.checkAction(new Location(tile.X, tile.Y), Game1.viewport, player);

            // One try is enough: an opened chest stays where it is, so don't come back to it.
            this.ignoredTiles.Add(tile);
            this.target = null;
            this.noProgressTicks = 0;
            this.waitTicks = 60;
            this.state = State.Planning;
        }

        private void UpdateMining(GameLocation here, Farmer player, ModConfig config)
        {
            if (this.target == null || !IsTargetStillThere(here, this.target, config))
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

            if (this.target.UsesWateringCan)
            {
                int canSlot = FindOnToolbar<WateringCan>(player);
                if (canSlot < 0)
                {
                    this.Ignore(this.target);
                    this.target = null;
                    this.state = State.Planning;
                    return;
                }

                if (player.CurrentToolIndex != canSlot)
                {
                    player.CurrentToolIndex = canSlot;
                    this.tookOutWateringCan = true;
                }
            }
            else if (!this.SelectPickaxe(player))
            {
                this.Stop("stop.no_pickaxe", HUDMessage.error_type);
                return;
            }

            // If the last swings didn't hurt the rock, the bot is missing it; leave it alone
            // rather than waste energy.
            int health = GetTargetHealth(here, this.target);
            if (this.swingsAtTarget > 0 && health >= 0 && health >= this.lastTargetHealth)
            {
                this.missedSwings++;
            }
            else
            {
                this.missedSwings = 0;
            }

            this.lastTargetHealth = health;

            if (++this.swingsAtTarget > this.swingLimit || this.missedSwings >= MaxMissedSwings)
            {
                Logger.Trace($"Giving up on {this.target.Kind} at {this.target.Tile} after {this.swingsAtTarget - 1} swings ({this.missedSwings} missed).");
                this.Ignore(this.target);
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

        /// <summary>How many more hits a stone or boulder needs, or -1 if that can't be told.</summary>
        private static int GetTargetHealth(GameLocation here, Target target)
        {
            if (target.IsBoulder)
            {
                return target.Clump != null ? (int)Math.Ceiling(target.Clump.health.Value) : -1;
            }

            if (target.IsStone && here.Objects.TryGetValue(new Vector2(target.Tile.X, target.Tile.Y), out SObject? obj) && obj != null)
            {
                return obj.MinutesUntilReady;
            }

            return -1;
        }

        /// <summary>Whether the thing the bot is heading for still exists.</summary>
        private static bool IsTargetStillThere(GameLocation here, Target target, ModConfig config)
        {
            if (target.IsExit || target.Kind == TargetKind.Switch)
            {
                return true;
            }

            if (target.Kind == TargetKind.Lava)
            {
                return here is VolcanoDungeon volcano && FloorScanner.IsLava(volcano, target.Tile);
            }

            if (target.Kind == TargetKind.Refill)
            {
                WateringCan? can = FloorScanner.FindWateringCan(Game1.player);
                return can != null && can.WaterLeft < can.waterCanMax;
            }

            if (target.IsBoulder)
            {
                return target.Clump != null && here.resourceClumps.Contains(target.Clump);
            }

            TargetKind? kind = FloorScanner.Classify(here, target.Tile, config);
            if (kind == null)
            {
                return false;
            }

            return target.IsStone
                ? kind == TargetKind.Rock || kind == TargetKind.Resource
                : kind == target.Kind;
        }

        /*********
        ** Step 4: go down
        *********/

        private void TakeExit(GameLocation here, Farmer player)
        {
            if (this.target == null)
            {
                this.state = State.Planning;
                return;
            }

            player.Halt();
            FaceTile(player, this.target.Tile);
            this.fellDownHole = false;
            this.levelBeforeExit = 0;

            if (this.target.Kind == TargetKind.Stairs)
            {
                // Volcano stairs are a doorway: send the player through it, as walking in does.
                Point stairs = this.target.Tile;
                Warp? doorway = here.warps.FirstOrDefault(warp => warp.X == stairs.X && warp.Y == stairs.Y);
                if (doorway == null)
                {
                    this.Ignore(this.target);
                    this.target = null;
                    this.state = State.Planning;
                    return;
                }

                player.warpFarmer(doorway);
            }
            else if (here is not MineShaft shaft)
            {
                this.target = null;
                this.state = State.Planning;
                return;
            }
            else if (this.target.Kind == TargetKind.Hole)
            {
                // Same thing the game does when you answer "jump" at a hole.
                Logger.Trace($"Jumping down the hole at {this.target.Tile}.");
                this.levelBeforeExit = shaft.mineLevel;
                shaft.enterMineShaft();
                this.fellDownHole = true;
            }
            else
            {
                // Same call the game makes when you click the ladder.
                Location ladder = new(this.target.Tile.X, this.target.Tile.Y);
                if (!shaft.checkAction(ladder, Game1.viewport, player))
                {
                    this.Ignore(this.target);
                    this.target = null;
                    this.state = State.Planning;
                    return;
                }

                this.levelBeforeExit = shaft.mineLevel;
            }

            if (this.swappedToWeapon)
            {
                this.SelectPickaxe(player);
                this.swappedToWeapon = false;
            }

            this.target = null;
            this.changingFloorTicks = 0;
            this.state = State.ChangingFloor;
        }

        private void UpdateChangingFloor()
        {
            if (++this.changingFloorTicks > ChangingFloorLimitTicks)
            {
                this.Stop("stop.stuck", HUDMessage.error_type);
                return;
            }

            // After a fall the game shows "You fell N levels" and waits for a click.
            if (this.fellDownHole && Game1.activeClickableMenu is DialogueBox message && this.changingFloorTicks % 30 == 0)
            {
                message.receiveLeftClick(0, 0, playSound: false);
            }

            GameLocation arrived = Game1.currentLocation;
            if (arrived == null || ReferenceEquals(arrived, this.location) || !Context.IsPlayerFree || Game1.fadeToBlack)
            {
                return;
            }

            // After a ladder or stairs, wait for the player to be handed back. After a fall the
            // game can leave them frozen; the planning step deals with that.
            if (!this.fellDownHole && !Game1.player.CanMove)
            {
                return;
            }

            AreaKind? kind = Areas.Identify(arrived);
            if (kind == null)
            {
                bool reachedTop = this.area == AreaKind.Volcano && arrived.Name == "Caldera";
                this.Stop(reachedTop ? "stop.volcano_top" : "stop.left", reachedTop ? HUDMessage.achievement_type : HUDMessage.error_type, pause: false);
                return;
            }

            ModConfig config = this.getConfig();
            this.floorsDescended += arrived is MineShaft shaft ? Math.Max(1, shaft.mineLevel - this.levelBeforeExit) : 1;
            this.BeginFloor(arrived, kind.Value, settleTicks: 20);
            Logger.Info($"Arrived in {arrived.NameOrUniqueName}.");

            if (config.FloorsPerRun > 0 && this.floorsDescended >= config.FloorsPerRun)
            {
                this.Stop("stop.floor_limit", HUDMessage.achievement_type);
            }
            else if (arrived is MineShaft treasureFloor && HasUnopenedChest(treasureFloor))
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
        private bool UpdateCombat(GameLocation here, Farmer player, ModConfig config)
        {
            int weaponSlot = FindBestWeapon(player);
            Monster? nearest = weaponSlot >= 0 ? this.FindNearestMonster(here, player, config) : null;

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

        private Monster? FindNearestMonster(GameLocation here, Farmer player, ModConfig config)
        {
            float range = Math.Max(1, config.MonsterRange) * 64f;
            Vector2 playerPosition = player.getStandingPosition();

            Monster? nearest = null;
            float nearestDistance = float.MaxValue;

            foreach (NPC character in here.characters)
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
            string text = this.helper.Translation.Get(key);
            Game1.hudMessages.RemoveAll(message => message.message == text);
            Game1.addHUDMessage(new HUDMessage(text, type));
        }
    }
}
