using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Tools;
using StardewValley.Pathfinding;

namespace WaterBot.Framework
{
    /// <summary>
    /// Defines the process of the Bot being active.
    /// </summary>
    class WaterBotController
    {
        private readonly IModHelper helper;
        public bool active;
        public Map map;
        public int currentGroup;
        public List<Group> path;
        public int currentTile;
        public List<ActionableTile> order;
        private ActionableTile? refillStation;
        public console? console;

        // Pausing after the bot stops by itself. The bot's own steps can run on a background
        // timer thread, so they only raise a flag here; the menu is opened from update(),
        // which the game calls on its main thread.
        private volatile bool pauseRequested;
        private int pauseWaitTicks;
        private IClickableMenu? stopMenu;
        private string? stopMessage;
        private int stopMessageType;

        public WaterBotController(IModHelper helper)
        {
            this.helper = helper;
            this.active = false;
            this.map = new Map();
            this.path = new List<Group>();
            this.order = new List<ActionableTile>();
        }

        /// <summary>
        /// Starts the bot up.
        /// </summary>
        /// 
        /// <param name="console">Function for printing to debug console.</param>
        public void start(console console, bool showMessage = true)
        {
            this.console = console;
            this.active = true;

            // Load map data
            this.map.loadMap();

            if (!this.active) return;

            // Group waterable tiles
            List<Group> groupings;
            if (WaterBot.config.UseSmallGrouping)
            {
                groupings = this.map.getMinimalCoverGroups();
            }
            else
            {
                groupings = this.map.findGroupings(this.console);
            }

            if (!this.active) return;

            this.currentGroup = 0;
            this.currentTile = 0;

            this.path = this.map.findGroupPath(this.console, groupings);

            if (path.Count == 0)
            {
                this.active = false;
                return;
            }

            if (showMessage)
            {
                this.displayMessage(this.helper.Translation.Get("process.start"), 2);
            }

            if (!this.active) return;

            this.order = this.map.findFillPath(this.path[this.currentGroup], this.console);

            if (!this.active) return;

            if (((WateringCan)Game1.player.CurrentTool).WaterLeft <= 0)
            {
                this.refillWater();
                return;
            }

            Game1.player.controller = new PathFindController(Game1.player, Game1.currentLocation, this.order[this.currentTile].getStand(), 2, this.startWatering);
        }

        /// <summary>
        /// Begins the process of watering current actionable tile
        /// </summary>
        /// 
        /// <param name="c">Character object of player.</param>
        /// <param name="location">Location of character.</param>
        public void startWatering(Character c, GameLocation location)
        {
            Game1.player.controller = null;

            if (!this.active) return;

            if (Game1.player.Stamina <= 2f)
            {
                this.exhausted();
                return;
            }

            if (((WateringCan)Game1.player.CurrentTool).WaterLeft <= 0)
            {
                this.refillWater();
                return;
            }

            Point point = this.order[this.currentTile].Pop();

            if (point.X != -1)
            {
                this.water(point);
                Task.Delay(800).ContinueWith(o => { this.startWatering(c, location); });
            }
            else
            {
                this.navigate();
            }
        }

        /// <summary>
        /// Waters a tile
        /// </summary>
        /// 
        /// <param name="tile">Tile to water.</param>
        public void water(Point tile)
        {
            if (Game1.player.TilePoint.Y > tile.Y)
            {
                Game1.player.FacingDirection = 0;
            }
            else if (Game1.player.TilePoint.Y < tile.Y)
            {
                Game1.player.FacingDirection = 2;
            }
            else if (Game1.player.TilePoint.X > tile.X)
            {
                Game1.player.FacingDirection = 3;
            }
            else if (Game1.player.TilePoint.X < tile.X)
            {
                Game1.player.FacingDirection = 1;
            }

            if (Game1.player.isEmoteAnimating)
            {
                Game1.player.EndEmoteAnimation();
            }

            Game1.player.FarmerSprite.SetOwner(Game1.player);
            Game1.player.CanMove = false;
            Game1.player.UsingTool = true;
            Game1.player.canReleaseTool = true;

            Game1.player.Halt();
            Game1.player.CurrentTool.Update(Game1.player.FacingDirection, 0, Game1.player);

            Game1.player.stopJittering();
            Game1.player.canReleaseTool = false;

            int addedAnimationMultiplayer = ((!(Game1.player.Stamina <= 0f)) ? 1 : 2);
            if (Game1.isAnyGamePadButtonBeingPressed() || !Game1.player.IsLocalPlayer)
            {
                Game1.player.lastClick = Game1.player.GetToolLocation();
            }

            if (((WateringCan)Game1.player.CurrentTool).WaterLeft > 0 && Game1.player.ShouldHandleAnimationSound())
            {
                Game1.player.currentLocation.localSound("wateringCan");
            }

            Game1.player.lastClick = new Vector2(tile.X * Game1.tileSize, tile.Y * Game1.tileSize);

            switch (Game1.player.FacingDirection)
            {
                case 2:
                    ((FarmerSprite)Game1.player.Sprite).animateOnce(164, 125f * (float)addedAnimationMultiplayer, 3);
                    break;
                case 1:
                    ((FarmerSprite)Game1.player.Sprite).animateOnce(172, 125f * (float)addedAnimationMultiplayer, 3);
                    break;
                case 0:
                    ((FarmerSprite)Game1.player.Sprite).animateOnce(180, 125f * (float)addedAnimationMultiplayer, 3);
                    break;
                case 3:
                    ((FarmerSprite)Game1.player.Sprite).animateOnce(188, 125f * (float)addedAnimationMultiplayer, 3);
                    break;
            }

            this.map.map[tile.Y][tile.X].waterable = false;
        }

        /// <summary>
        /// Navigates to a point
        /// </summary>
        public void navigate()
        {
            if (!this.active) return;

            this.currentTile += 1;

            if (this.currentTile >= this.order.Count)
            {
                this.currentGroup += 1;
                this.currentTile = 0;

                if (this.currentGroup >= this.path.Count)
                {
                    if (WaterBot.config.RefillOnFinish && WaterBot.config.RefillIfLower * 0.01 > (float)((WateringCan)Game1.player.CurrentTool).WaterLeft / (float)((WateringCan)Game1.player.CurrentTool).waterCanMax)
                    {
                        this.refillWater();
                        return;
                    }
                    this.end();
                    return;
                }

                if (console != null)
                {
                    this.order = this.map.findFillPath(this.path[this.currentGroup], console);
                }
                else
                {
                    this.console?.Invoke("Console is null. Ending process.");
                    this.active = false;
                    return;
                }
            }

            Game1.player.controller = new PathFindController(Game1.player, Game1.currentLocation, this.order[this.currentTile].getStand(), 2, this.startWatering);
        }

        public void navigateNoUpdate()
        {
            Game1.player.controller = new PathFindController(Game1.player, Game1.currentLocation, this.order[this.currentTile].getStand(), 2, this.startWatering);
        }

        public void refillWater()
        {
            if (!this.active) return;

            Tile playerLocation = this.map.map[Game1.player.TilePoint.Y][Game1.player.TilePoint.X];

            if (console != null)
            {
                this.refillStation = this.map.getClosestRefill(playerLocation, console);
            }
            else
            {
                this.console?.Invoke("Console is null. Ending process.");
                this.active = false;
                return;
            }

            if (!this.active) return;

            if (this.refillStation != null)
            {
                Game1.player.controller = new PathFindController(Game1.player, Game1.currentLocation, refillStation.getStand(), 2, this.startRefilling);
            }
            else
            {
                this.noWater();
            }
        }

        public void startRefilling(Character c, GameLocation location)
        {
            Game1.player.controller = null;

            if (!this.active) return;

            if (Game1.player.Stamina <= 2f)
            {
                this.exhausted();
                return;
            }

            Point point = this.refillStation?.Pop() ?? new Point(-1, -1);

            if (point.X != -1)
            {
                this.water(point);
                Task.Delay(800).ContinueWith(o => {
                    if (WaterBot.config.RedoPathOnRefill)
                    {
                        this.start(console, false);
                    }
                    else
                    {
                        this.navigateNoUpdate();
                    }
                });
            }
        }

        /// <summary>
        /// Cancels the bot's progress.
        /// </summary>
        public void stop()
        {
            this.active = false;
            Game1.player.controller = null;
            this.displayMessage(this.helper.Translation.Get("process.interrupt"), 1);
        }

        /// <summary>
        /// Cancels the bot's progress.
        /// </summary>
        public void exhausted()
        {
            this.console?.Invoke("Bot interrupted by lack of stamina. Ending process.");
            this.active = false;
            Game1.player.controller = null;
            this.displayMessage(this.helper.Translation.Get("process.exhausted"), 3);
            this.requestPause(this.helper.Translation.Get("process.exhausted"), 3);
        }

        /// <summary>
        /// Cancels the bot's progress.
        /// </summary>
        public void noWater()
        {
            this.console?.Invoke("Bot could not find suitable refill tile. Ending process.");
            this.active = false;
            Game1.player.controller = null;
            this.displayMessage(this.helper.Translation.Get("process.waterless"), 3);
            this.requestPause(this.helper.Translation.Get("process.waterless"), 3);
        }

        /// <summary>
        /// Cancels the bot's progress.
        /// </summary>
        public void end()
        {
            this.console?.Invoke("Bot finished watering accessible crops. Ending process.");
            this.active = false;
            Game1.player.controller = null;
            this.displayMessage(this.helper.Translation.Get("process.end"), 1);
            this.requestPause(this.helper.Translation.Get("process.end"), 1);
        }

        /// <summary>
        /// Asks for the backpack to be opened, which pauses the game, now that the bot has
        /// stopped by itself. Does nothing if the player turned the setting off.
        /// </summary>
        ///
        /// <param name="message">Banner text to show again when the backpack is closed.</param>
        /// <param name="type">Banner type.</param>
        private void requestPause(string message, int type)
        {
            if (WaterBot.config?.OpenMenuOnStop != true) return;

            this.stopMessage = message;
            this.stopMessageType = type;
            this.pauseWaitTicks = 0;
            this.pauseRequested = true;
        }

        /// <summary>
        /// Called on every game tick, on the game's main thread. Opens the backpack if the bot
        /// asked for a pause.
        /// </summary>
        public void update()
        {
            if (!this.pauseRequested) return;

            // The player already started the bot again.
            if (this.active)
            {
                this.pauseRequested = false;
                return;
            }

            // Wait for a watering animation, cutscene or other menu to finish first.
            if (!Context.IsPlayerFree || Game1.fadeToBlack || Game1.player.UsingTool)
            {
                if (++this.pauseWaitTicks > 300)
                {
                    this.pauseRequested = false;
                }
                return;
            }

            this.pauseRequested = false;
            this.stopMenu = new GameMenu();
            Game1.activeClickableMenu = this.stopMenu;
        }

        /// <summary>
        /// Called when a menu opens or closes. When the player closes the backpack the bot
        /// opened, the reason it stopped is shown again so it isn't missed.
        /// </summary>
        public void onMenuChanged(IClickableMenu? oldMenu, IClickableMenu? newMenu)
        {
            if (this.stopMenu == null || !ReferenceEquals(oldMenu, this.stopMenu)) return;

            this.stopMenu = null;
            if (newMenu == null && this.stopMessage != null)
            {
                string message = this.stopMessage;
                Game1.hudMessages.RemoveAll(shown => shown.message == message);
                this.displayMessage(message, this.stopMessageType);
            }

            this.stopMessage = null;
        }

        /// <summary>
        /// Displays banner message.
        /// </summary>
        /// 
        /// <param name="message">Banner text.</param>
        /// <param name="type">Banner type.</param>
        public void displayMessage(string message, int type)
        {
            Game1.addHUDMessage(new HUDMessage(message, type));
        }
    }
}
