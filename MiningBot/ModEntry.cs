using Microsoft.Xna.Framework;
using MiningBot.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace MiningBot
{
    /// <summary>
    /// The mod entry point. Forked from WaterBot by andyruwruw: the trigger, the "any button
    /// stops it" rule, the pathfinder-driven movement and the settings menu follow that mod.
    /// </summary>
    public class ModEntry : Mod
    {
        private ModConfig config = new();
        private MiningBotController? bot;

        /// <summary>
        /// The mod entry point, called after the mod is first loaded.
        /// </summary>
        ///
        /// <param name="helper">Provides simplified APIs for writing mods.</param>
        public override void Entry(IModHelper helper)
        {
            this.config = helper.ReadConfig<ModConfig>();
            Logger.SetMonitor(this.Monitor);
            this.bot = new MiningBotController(helper, () => this.config);
            WalkAnimationFix.Apply(this.ModManifest.UniqueID, () => this.bot?.IsWalking == true);

            helper.Events.Input.ButtonPressed += this.OnButtonPressed;
            helper.Events.GameLoop.UpdateTicked += this.OnUpdateTicked;
            helper.Events.Display.MenuChanged += (s, e) => this.bot?.OnMenuChanged(e.OldMenu, e.NewMenu);
            helper.Events.GameLoop.DayEnding += (s, e) => this.bot?.Reset();
            helper.Events.GameLoop.ReturnedToTitle += (s, e) => this.bot?.Reset();
            helper.Events.GameLoop.GameLaunched += (s, e) => this.OnGameLaunched();
        }

        /// <summary>
        /// Raised after the player presses a button on the keyboard, controller, or mouse.
        /// </summary>
        ///
        /// <param name="sender">The event sender.</param>
        /// <param name="e">The event data.</param>
        private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
        {
            // ignore if player hasn't loaded a save yet
            if (!Context.IsWorldReady || this.bot == null)
                return;

            if (this.bot.Active)
            {
                // Any button hands control back to the player, as in WaterBot.
                Logger.Log("Player provided interrupt signal. Process stopped.");
                this.bot.Interrupt();
            }
            else if (!Context.IsPlayerFree)
            {
                return;
            }
            else if (e.Button == this.config.ToggleKey)
            {
                this.bot.Start();
            }
            else if (e.Button.IsActionButton() && this.IsAimingPickaxeAtRock(e.Cursor))
            {
                Logger.Log("Player provided trigger to begin bot.");
                this.bot.Start();
            }
        }

        /// <summary>
        /// Raised after the game state is updated (60 times a second).
        /// </summary>
        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (Context.IsWorldReady)
            {
                this.bot?.Update();
            }
        }

        /// <summary>
        /// Whether the player is in an area the bot works in, holding a pickaxe, with the cursor
        /// on a rock or boulder.
        /// </summary>
        private bool IsAimingPickaxeAtRock(ICursorPosition cursor)
        {
            GameLocation here = Game1.currentLocation;
            if (Areas.Identify(here) == null || Game1.player?.CurrentTool is not Pickaxe)
                return false;

            return IsRock(here, cursor.GrabTile) || IsRock(here, cursor.Tile);
        }

        private static bool IsRock(GameLocation here, Vector2 tile)
        {
            if (here.Objects.TryGetValue(tile, out SObject? obj) && obj != null && obj.IsBreakableStone())
                return true;

            return FloorScanner.GetBoulderAt(here, new Point((int)tile.X, (int)tile.Y)) != null;
        }

        /// <summary>
        /// Raised once after the game and all mods have loaded, which is when other mods' APIs
        /// become available.
        /// </summary>
        private void OnGameLaunched()
        {
            // Item Extensions is the mod behind content-pack boulders such as Lumisteria's.
            try
            {
                Boulders.ItemExtensions = this.Helper.ModRegistry.GetApi<IItemExtensionsApi>("mistyspring.ItemExtensions");
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Couldn't connect to Item Extensions; boulders added by content packs will be left alone.\n{ex}", LogLevel.Warn);
            }

            this.SetUpConfigMenu();
        }

        private void SetUpConfigMenu()
        {
            // get Generic Mod Config Menu's API (if it's installed)
            var configMenu = this.Helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
            if (configMenu is null)
                return;

            ITranslationHelper i18n = this.Helper.Translation;

            // register mod
            configMenu.Register(
                mod: this.ModManifest,
                reset: () => this.config = new ModConfig(),
                save: () => this.Helper.WriteConfig(this.config)
            );

            // mining
            configMenu.AddSectionTitle(this.ModManifest, () => i18n.Get("config.section.mining"));
            configMenu.AddTextOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.mode.name"),
                tooltip: () => i18n.Get("config.mode.desc"),
                getValue: () => this.config.Mode.ToString(),
                setValue: value => this.config.Mode = Enum.TryParse(value, out MiningMode mode) ? mode : MiningMode.LadderFirst,
                allowedValues: Enum.GetNames(typeof(MiningMode)),
                formatAllowedValue: value => i18n.Get("mode." + value)
            );
            configMenu.AddKeybind(
                mod: this.ModManifest,
                name: () => i18n.Get("config.toggle_key.name"),
                tooltip: () => i18n.Get("config.toggle_key.desc"),
                getValue: () => this.config.ToggleKey,
                setValue: value => this.config.ToggleKey = value
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.auto_descend.name"),
                tooltip: () => i18n.Get("config.auto_descend.desc"),
                getValue: () => this.config.AutoDescend,
                setValue: value => this.config.AutoDescend = value
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.use_holes.name"),
                tooltip: () => i18n.Get("config.use_holes.desc"),
                getValue: () => this.config.UseHoles,
                setValue: value => this.config.UseHoles = value
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.use_watering_can.name"),
                tooltip: () => i18n.Get("config.use_watering_can.desc"),
                getValue: () => this.config.UseWateringCan,
                setValue: value => this.config.UseWateringCan = value
            );
            configMenu.AddNumberOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.floors_per_run.name"),
                tooltip: () => i18n.Get("config.floors_per_run.desc"),
                getValue: () => this.config.FloorsPerRun,
                setValue: value => this.config.FloorsPerRun = value,
                min: 0,
                max: 120
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.break_containers.name"),
                tooltip: () => i18n.Get("config.break_containers.desc"),
                getValue: () => this.config.BreakContainers,
                setValue: value => this.config.BreakContainers = value
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.collect_items.name"),
                tooltip: () => i18n.Get("config.collect_items.desc"),
                getValue: () => this.config.CollectItems,
                setValue: value => this.config.CollectItems = value
            );

            // monsters
            configMenu.AddSectionTitle(this.ModManifest, () => i18n.Get("config.section.combat"));
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.fight.name"),
                tooltip: () => i18n.Get("config.fight.desc"),
                getValue: () => this.config.FightMonsters,
                setValue: value => this.config.FightMonsters = value
            );
            configMenu.AddNumberOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.monster_range.name"),
                tooltip: () => i18n.Get("config.monster_range.desc"),
                getValue: () => this.config.MonsterRange,
                setValue: value => this.config.MonsterRange = value,
                min: 1,
                max: 5
            );

            // when to stop
            configMenu.AddSectionTitle(this.ModManifest, () => i18n.Get("config.section.safety"));
            configMenu.AddNumberOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.stop_health.name"),
                tooltip: () => i18n.Get("config.stop_health.desc"),
                getValue: () => this.config.StopBelowHealthPercent,
                setValue: value => this.config.StopBelowHealthPercent = value,
                min: 0,
                max: 90,
                interval: 5
            );
            configMenu.AddNumberOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.stop_stamina.name"),
                tooltip: () => i18n.Get("config.stop_stamina.desc"),
                getValue: () => this.config.StopBelowStamina,
                setValue: value => this.config.StopBelowStamina = value,
                min: 2,
                max: 100
            );
            configMenu.AddNumberOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.stop_time.name"),
                tooltip: () => i18n.Get("config.stop_time.desc"),
                getValue: () => this.config.StopAtTime,
                setValue: value => this.config.StopAtTime = value,
                min: 700,
                max: 2600,
                interval: 100
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.stop_inventory.name"),
                tooltip: () => i18n.Get("config.stop_inventory.desc"),
                getValue: () => this.config.StopWhenInventoryFull,
                setValue: value => this.config.StopWhenInventoryFull = value
            );
            configMenu.AddBoolOption(
                mod: this.ModManifest,
                name: () => i18n.Get("config.open_menu.name"),
                tooltip: () => i18n.Get("config.open_menu.desc"),
                getValue: () => this.config.OpenMenuOnStop,
                setValue: value => this.config.OpenMenuOnStop = value
            );
        }
    }
}
