using StardewValley;
using StardewValley.Locations;

namespace MiningBot.Framework
{
    /// <summary>The kinds of place the bot knows how to work in.</summary>
    enum AreaKind
    {
        /// <summary>Floors 1-120 of the regular Mines. Leave by ladder.</summary>
        Mines,

        /// <summary>Skull Cavern. Leave by ladder or by jumping down a hole. No bottom.</summary>
        SkullCavern,

        /// <summary>The Volcano Dungeon on Ginger Island. Leave by the stairs, which may be behind a gate opened by floor switches.</summary>
        Volcano,

        /// <summary>A single open map with no way down, such as SVE's Highlands Cavern. The run ends when nothing is left.</summary>
        OpenMap
    }

    static class Areas
    {
        /// <summary>Single-map mining areas, by the game's internal location name.</summary>
        private static readonly HashSet<string> OpenMaps = new(StringComparer.OrdinalIgnoreCase)
        {
            "Custom_HighlandsCavern", // Stardew Valley Expanded: Highlands Cavern (Crystal Cavern)
            "Custom_IridiumQuarry"    // Stardew Valley Expanded: Iridium Quarry in the Crimson Badlands
        };

        /// <summary>Works out what kind of area a location is, or null if the bot doesn't work there.</summary>
        public static AreaKind? Identify(GameLocation? location)
        {
            if (location is MineShaft shaft)
            {
                if (shaft.mineLevel >= 1 && shaft.mineLevel <= MineShaft.bottomOfMineLevel)
                {
                    return AreaKind.Mines;
                }

                if (shaft.mineLevel > MineShaft.bottomOfMineLevel && shaft.mineLevel != MineShaft.quarryMineShaft)
                {
                    return AreaKind.SkullCavern;
                }

                return null;
            }

            if (location is VolcanoDungeon)
            {
                return AreaKind.Volcano;
            }

            if (location != null && OpenMaps.Contains(location.Name))
            {
                return AreaKind.OpenMap;
            }

            return null;
        }
    }
}
