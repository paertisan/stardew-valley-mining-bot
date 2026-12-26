using HarmonyLib;
using StardewModdingAPI;
using StardewValley;

namespace MiningBot.Framework
{
    /// <summary>
    /// Makes the walking animation play while the bot is moving the player.
    ///
    /// Why it's needed: on every tick, the game's keyboard handling sees that no movement key
    /// is held and tells the farmer to stand still, which resets the walk animation to its
    /// first frame. The pathfinder then moves the farmer anyway, so the farmer glides along
    /// stuck on that first frame. (WaterBot has the same quirk.)
    ///
    /// The fix: while the bot is walking the player, ignore the "stand still" orders that come
    /// from the keyboard handling. Orders from anywhere else, including the pathfinder itself
    /// when it arrives, still go through.
    /// </summary>
    static class WalkAnimationFix
    {
        private static Func<bool>? isBotWalking;
        private static bool insideControlInput;

        public static void Apply(string modId, Func<bool> isBotWalking)
        {
            WalkAnimationFix.isBotWalking = isBotWalking;

            try
            {
                Harmony harmony = new(modId);

                harmony.Patch(
                    original: AccessTools.Method(typeof(Game1), "UpdateControlInput"),
                    prefix: new HarmonyMethod(typeof(WalkAnimationFix), nameof(Before_UpdateControlInput)),
                    finalizer: new HarmonyMethod(typeof(WalkAnimationFix), nameof(After_UpdateControlInput))
                );
                harmony.Patch(
                    original: AccessTools.Method(typeof(Farmer), nameof(Farmer.Halt)),
                    prefix: new HarmonyMethod(typeof(WalkAnimationFix), nameof(Before_Halt))
                );
                harmony.Patch(
                    original: AccessTools.Method(typeof(Farmer), nameof(Farmer.setMoving)),
                    prefix: new HarmonyMethod(typeof(WalkAnimationFix), nameof(Before_SetMoving))
                );
            }
            catch (Exception ex)
            {
                // The bot works without this; the farmer just won't animate while walking.
                Logger.Log($"Couldn't apply the walking animation fix; the bot will still work.\n{ex}", LogLevel.Warn);
            }
        }

        private static bool ShouldIgnore(Farmer farmer)
        {
            return insideControlInput
                && Game1.activeClickableMenu == null
                && ReferenceEquals(farmer, Game1.player)
                && isBotWalking != null
                && isBotWalking();
        }

        private static void Before_UpdateControlInput()
        {
            insideControlInput = true;
        }

        private static void After_UpdateControlInput()
        {
            insideControlInput = false;
        }

        /// <summary>Returning false skips the game's own method.</summary>
        private static bool Before_Halt(Farmer __instance)
        {
            return !ShouldIgnore(__instance);
        }

        /// <summary>Returning false skips the game's own method.</summary>
        private static bool Before_SetMoving(Farmer __instance, byte command)
        {
            // 33, 34, 36 and 40 mean "stop moving up/right/down/left"; 64 means "halt".
            bool isStopOrder = command == 33 || command == 34 || command == 36 || command == 40 || (command & 64) == 64;
            return !(isStopOrder && ShouldIgnore(__instance));
        }
    }
}
