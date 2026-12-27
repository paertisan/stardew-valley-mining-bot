# MiningBot v0.6.0

- In the Volcano, the bot switches to the watering can to cool lava when there is no other way to the stairs. The thorough modes also cross lava for chests and ore while enough water is left to get out. It refills the can at the pools on the entrance and dwarf-shop floors.

# MiningBot v0.5.0

- Works in the Volcano Dungeon: walks to the stairs, steps on floor switches to open dwarf gates, opens treasure chests, and stops at the top. Lava is treated as a wall.

# MiningBot v0.4.0

- Works in Skull Cavern, including jumping down holes (optional).
- Works in Stardew Valley Expanded's Highlands Cavern and Iridium Quarry. These have no way down, so the run ends when nothing is left.
- Breaks large boulders: mine rocks, meteorites, and the ore and gem boulders added through Item Extensions (for example by Lumisteria Glimmering Clumps and Nodes). Special boulders count as resources.
- Leaves alone any mod-added node or boulder that needs a different tool or a better pickaxe.
- Searches nearby first and only scans a whole large map when nothing close by fits.

# MiningBot v0.3.0

- When the bot stops by itself, it opens the backpack so the game is paused. The reason is shown again when the backpack is closed. Can be turned off in the settings.

# MiningBot v0.2.0

- "Resources first" and "Clear the floor" now pick up loose items such as quartz, fire quartz, earth crystals and frozen tears.
- Smarter routes: the bot weighs walking around rocks against digging through them and takes whichever is less effort.
- The walking animation now plays while the bot moves the farmer.

# MiningBot v0.1.0

Forked from WaterBot v1.4.1 and turned into a mining bot.

- Works in the regular Mines (floors 1-120).
- Three modes: ladder first, resources first, clear the floor.
- Switches to the best weapon on the toolbar when a monster is close, then back to the pickaxe.
- Stops on low health, low energy, late hour, full backpack, treasure floors, or when nothing is left to do.
- Start by right-clicking a rock with the pickaxe or pressing B. Any button stops it.

Everything below this line is the original WaterBot changelog.

---

# v1.2.1

🐛 Bug Fix

- Fixed bug when trying to water after all crops are already watered.

# v1.2.0

🚀 New Feature

- Translations for different languages added.

🐛 Bug Fix

- Fixed bug when calculating best path through groups

# v1.1.1

🚀 New Feature

- Bot now works on any location (Greenhouse included).
- Any action button set in options now works, not just right-click.

🐛 Bug Fix

- Fixed bug where groups of only unwalkable crops broke the bot.

💅 Polish

- If all crops are grouped, skips TSP algorithm.

# v1.1.0

🚀 New Feature

- Doesn't start bot when harvesting plants and accidentally holding Watering Can.
- Doesn't water crops that are ready to harvest, unless they are crops that regrow after harvest.
- Refills water instantly if needed, instead of walking to the first group at the start.
- Update keys linked to Nexus and Github.

🐛 Bug Fix

- Works with all Watering Can upgrades.
- Correctly finds standing place next to refillable tile.
- Finding the nearest refillable tile should and take less memory.
- Checks for accidental empty groupings.
- Now exits task if now suitable refill tile is reachable.

💅 Polish

- Removal of unnecessary imports.
- Provided console feedback on major events.

# v1.0.0

🚀 New Feature

- Waters your crops upon right-clicking a crop.
- Refills Watering Can when nessisary.
