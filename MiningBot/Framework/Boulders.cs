using StardewValley;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace MiningBot
{
    /// <summary>
    /// The part of the Item Extensions mod's API the bot uses. Item Extensions is what lets
    /// content packs such as Lumisteria Glimmering Clumps and Nodes add their own boulders.
    /// </summary>
    public interface IItemExtensionsApi
    {
        bool GetResourceData(string id, bool isClump, out object data);
        bool GetBreakingTool(string id, bool isClump, out string tool);
    }
}

namespace MiningBot.Framework
{
    /// <summary>
    /// Knows about large two-by-two boulders ("resource clumps" in the game's code): which ones a
    /// pickaxe can break, how many swings they take, and which ones are worth going out of the
    /// way for.
    /// </summary>
    static class Boulders
    {
        /// <summary>The tag Item Extensions puts on boulders added by content packs.</summary>
        private const string CustomBoulderKey = "mistyspring.ItemExtensions/CustomClumpId";

        /// <summary>Set at startup if Item Extensions is installed.</summary>
        public static IItemExtensionsApi? ItemExtensions;

        private static readonly Dictionary<string, (bool Known, bool Pickaxe, int MinLevel)> CustomRules = new();

        /// <summary>
        /// Describes a boulder for the bot. Returns false if the player's pickaxe can't break it,
        /// in which case the bot treats it as a wall. (Hitting a boulder with a pickaxe that is
        /// too weak pops up a message box, so the bot must never try.)
        /// </summary>
        /// <param name="kind">Whether the boulder is ordinary rock or holds something valuable.</param>
        /// <param name="swings">How many swings it will take.</param>
        public static bool TryDescribe(ResourceClump clump, Pickaxe? pickaxe, out TargetKind kind, out int swings)
        {
            kind = TargetKind.Boulder;
            swings = 0;

            if (pickaxe == null || clump is GiantCrop || clump.health.Value <= 0f)
            {
                return false;
            }

            int level = pickaxe.UpgradeLevel;
            int damage = Math.Max(1, (int)((level + 1) * 0.75f));

            if (clump.modData.TryGetValue(CustomBoulderKey, out string? customId))
            {
                // A boulder from a content pack: Lumisteria's ore and gem boulders, for example.
                (bool known, bool usesPickaxe, int minLevel) = GetCustomRule(customId, isBoulder: true);
                if (!known || !usesPickaxe || level < minLevel)
                {
                    return false;
                }

                kind = TargetKind.ResourceBoulder;
                damage += pickaxe.additionalPower.Value;
            }
            else
            {
                switch (clump.parentSheetIndex.Value)
                {
                    // Large rocks found in the Mines and in SVE's Highlands Cavern. Any pickaxe.
                    case 752:
                    case 754:
                    case 756:
                    case 758:
                        break;

                    // The farm boulder. Needs a steel pickaxe.
                    case 672:
                        if (level < 2)
                        {
                            return false;
                        }
                        break;

                    // Meteorites. Need a gold pickaxe. They hold iridium.
                    case 148:
                    case 622:
                        if (level < 3)
                        {
                            return false;
                        }
                        kind = TargetKind.ResourceBoulder;
                        break;

                    // Stumps, logs and anything else: not a pickaxe job.
                    default:
                        return false;
                }
            }

            swings = Math.Max(1, (int)Math.Ceiling(clump.health.Value / damage));
            return true;
        }

        /// <summary>
        /// Whether the player's pickaxe can break a single-tile node. Always true for the game's
        /// own stones; nodes added by content packs can need another tool or a better pickaxe,
        /// and hitting those with the wrong one pops up a message box.
        /// </summary>
        public static bool CanBreakNode(StardewValley.Object node, int pickaxeLevel)
        {
            if (ItemExtensions == null)
            {
                return true;
            }

            (bool known, bool usesPickaxe, int minLevel) = GetCustomRule(node.ItemId, isBoulder: false);
            return !known || (usesPickaxe && pickaxeLevel >= minLevel);
        }

        /// <summary>Asks Item Extensions which tool a content-pack boulder or node needs.</summary>
        private static (bool Known, bool Pickaxe, int MinLevel) GetCustomRule(string id, bool isBoulder)
        {
            string key = (isBoulder ? "boulder:" : "node:") + id;
            if (CustomRules.TryGetValue(key, out var cached))
            {
                return cached;
            }

            (bool Known, bool Pickaxe, int MinLevel) rule = (false, false, 0);
            try
            {
                if (ItemExtensions != null && ItemExtensions.GetBreakingTool(id, isBoulder, out string tool) && tool != null)
                {
                    bool usesPickaxe = tool.Equals("Pickaxe", StringComparison.OrdinalIgnoreCase)
                        || tool.Equals("Pick", StringComparison.OrdinalIgnoreCase)
                        || tool.Equals("vanilla", StringComparison.OrdinalIgnoreCase)
                        || tool.Equals("Any", StringComparison.OrdinalIgnoreCase)
                        || tool.Equals("All", StringComparison.OrdinalIgnoreCase)
                        || tool.Equals("Tool", StringComparison.OrdinalIgnoreCase);

                    int minLevel = 0;
                    if (ItemExtensions.GetResourceData(id, isBoulder, out object data) && data != null)
                    {
                        object? value = data.GetType().GetProperty("MinToolLevel")?.GetValue(data);
                        if (value is int number)
                        {
                            minLevel = number;
                        }
                    }

                    rule = (true, usesPickaxe, minLevel);
                }
            }
            catch (Exception ex)
            {
                Logger.Trace($"Couldn't read Item Extensions data for '{id}'; leaving it alone. {ex.Message}");
                rule = (true, false, 0);
            }

            CustomRules[key] = rule;
            return rule;
        }
    }
}
