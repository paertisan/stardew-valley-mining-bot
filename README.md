# MiningBot

**MiningBot** is a [Stardew Valley](https://www.stardewvalley.net/) mod that mines for you. It walks your farmer to rocks, swings the pickaxe, finds the way down, and swaps to your weapon when a monster gets close.

It is a fork of [WaterBot](https://github.com/andyruwruw/stardew-valley-water-bot) by andyruwruw, and works the same way: it moves your real farmer with the game's own pathfinder and uses your real tools, so time, energy and tool strength all still matter.

This is an early version for personal use.

## Where it works

| Area | Notes |
| --- | --- |
| The Mines | Floors 1-120. |
| Skull Cavern | Takes ladders and, if you allow it, jumps down holes. |
| Volcano Dungeon | Walks to the stairs, steps on floor switches to open gates, opens treasure chests, and cools lava with the watering can when needed. Stops at the top. |
| Highlands Cavern (Stardew Valley Expanded) | One big map with no way down. The run ends when nothing is left. |
| Iridium Quarry (Stardew Valley Expanded) | Same. The monsters here are far stronger than the bot's simple fighting can handle, so expect the low-health stop. |

In the two Expanded areas there is no ladder, so "Ladder first" behaves like "Resources first".

## How to use

1. Put a pickaxe on your toolbar, plus a weapon if you want it to fight and a watering can if you're heading into the Volcano.
2. Go to one of the areas above.
3. Either **right-click a rock while holding the pickaxe**, or press **B**.
4. Press any button to take control back.

## Modes

| Mode | What it does |
| --- | --- |
| Ladder first | Takes the ladder as soon as one exists. Until then it breaks the nearest rocks, since any rock can reveal the ladder. |
| Resources first | Mines every ore and gem node, breaks special boulders, and picks up every loose item (quartz, crystals, mushrooms) it can get to, then follows the ladder rule. |
| Clear the floor | Breaks everything it can reach, then takes the ladder. |

## The Volcano Dungeon

The Volcano works a little differently from the Mines, because the stairs are there from the start and nothing has to be dug up to find them.

- **Ladder first** heads straight for the stairs, digging through rocks only when that is quicker.
- **Gates.** If the stairs are behind a dwarf gate, the bot walks over the gate's floor switches to open it. "Resources first" and "Clear the floor" also open side rooms this way before leaving.
- **Chests.** Volcano chests spill their contents on the floor when opened, so the bot opens any it can reach, in every mode.
- **Lava.** With a watering can on your toolbar, the bot cools lava one tile at a time when there is no other way to the stairs, taking the route that uses the least water. "Resources first" and "Clear the floor" also cross lava for chests, ore and other valuables, but only while enough water is left to get out afterwards. Without a can, or with an empty one, lava is a wall, and the bot stops if it can't reach the stairs.
- **Refilling.** The entrance floor and the dwarf-shop floor each have a pool. The bot tops the can up there before leaving the floor.

## Boulders

Large two-by-two boulders are broken when your pickaxe is strong enough, and treated as walls when it isn't.

- **Special boulders** count as resources: meteorites (gold pickaxe or better) and the ore and gem boulders added by content packs for [Item Extensions](https://www.nexusmods.com/stardewvalley/mods/20357), such as Lumisteria Glimmering Clumps and Nodes. "Resources first" and "Clear the floor" both go for them.
- **Plain boulders** (the large rocks in the Mines and the Highlands Cavern) are broken by "Clear the floor", and by any mode when digging through one is the quickest way to somewhere.
- Boulders that need a weapon or an axe are left alone.

Change the mode and the other settings in-game with [Generic Mod Config Menu](https://www.nexusmods.com/stardewvalley/mods/5098), or by editing `config.json` in the mod's folder.

## How it works

The bot repeats one loop:

1. **Look at the floor.** Starting from your farmer, it spreads outward one tile at a time and works out how much effort it takes to get to every rock, ore node, barrel, loose item and ladder. Walking a tile costs one step. A rock can be passed too, at the price of the swings it takes to break. So the bot knows when digging straight through a few rocks beats walking the long way round.
2. **Pick the least-effort target** that the current mode cares about.
3. **Walk next to it** using the game's pathfinder. If rocks are in the way, the first of them becomes the target.
4. **Swing until it breaks** (or pick the item up), then look at the floor again.

When the target is the ladder, it goes down and starts over on the next floor.

Two things are checked constantly and interrupt the loop:

- **Monsters.** If one comes within range, the bot stops, switches to the strongest weapon on your toolbar, faces the monster and swings. When nothing is in range it switches back to the pickaxe. It does not dodge or chase.
- **Stop conditions.** The bot stops by itself when your health or energy is low, when it gets late, when your backpack is full, when a floor has an unopened treasure chest, or when there is nothing left it can do. When that happens it opens your backpack, which pauses the game, and shows the reason again when you close it.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| Mode | Ladder first | See above. |
| Start/stop key | B | Starts the bot in any area it works in. |
| Take the ladder automatically | On | If off, the bot walks to the ladder and stops. |
| Cool lava with the watering can | On | In the Volcano, cross lava when there is no other way. See above. |
| Jump down holes in Skull Cavern | On | Holes drop 3-15 floors and cost 3 health per floor. The bot only jumps when the worst possible fall would still leave you above the low-health stop. |
| Floors per run | 0 | Stop after this many floors. 0 means no limit. |
| Break barrels and crates | On | Used by "Resources first" and "Clear the floor". |
| Pick up loose items | On | Quartz, crystals, mushrooms and the like. Used by "Resources first" and "Clear the floor". |
| Fight nearby monsters | On | Swap to a weapon and swing when a monster is close. |
| Monster distance | 2 tiles | How close a monster must be. |
| Stop below health % | 40 | Hands control back when health drops below this. |
| Stop below energy | 15 | Stops when energy drops to this amount. |
| Stop at time | 2400 | Game clock time to stop at (2400 is midnight). |
| Stop when backpack is full | On | Stops when no backpack slot is empty. |
| Open the backpack when the bot stops | On | When the bot stops by itself, the backpack opens so the game is paused until you take over. |

## The walking animation

Normally the game resets the walk animation on every tick in which no movement key is held, so a farmer moved by the pathfinder glides along on one frame. MiningBot uses [Harmony](https://stardewvalleywiki.com/Modding:Modder_Guide/APIs/Harmony) to ignore those resets while the bot is walking. If a game update ever breaks that patch, the mod logs a warning and carries on without it.

## Building

The project uses [ModBuildConfig](https://www.nuget.org/packages/Pathoschild.Stardew.ModBuildConfig), which finds your game folder and copies the built mod into `Mods/MiningBot`:

```
dotnet build MiningBot/MiningBot.csproj -c Release
```

## Credits

Forked from [WaterBot](https://github.com/andyruwruw/stardew-valley-water-bot) by Andrew Young (andyruwruw), under the MIT license. The start trigger, the "any button stops it" rule, the pathfinder-driven movement, the stand-here/act-there target idea and the settings menu all come from WaterBot. WaterBot's crop grouping and route planning were replaced with a floor scanner that re-plans after every rock, because a mine floor changes as you dig.
