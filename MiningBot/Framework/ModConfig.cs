using StardewModdingAPI;

namespace MiningBot.Framework
{
    /// <summary>What the bot goes after on each floor.</summary>
    public enum MiningMode
    {
        /// <summary>Take the ladder as soon as one exists; otherwise break the nearest rocks until one appears.</summary>
        LadderFirst,

        /// <summary>Mine every ore and gem node and pick up every loose item that can be reached, then follow the ladder rule.</summary>
        ResourcesFirst,

        /// <summary>Break everything that can be reached, then take the ladder.</summary>
        ClearFloor
    }

    /// <summary>Player settings, saved to config.json and editable through Generic Mod Config Menu.</summary>
    public class ModConfig
    {
        public MiningMode Mode { get; set; } = MiningMode.LadderFirst;
        public SButton ToggleKey { get; set; } = SButton.B;
        public bool AutoDescend { get; set; } = true;
        public bool UseHoles { get; set; } = true;
        public bool UseWateringCan { get; set; } = true;
        public int FloorsPerRun { get; set; } = 0;
        public bool BreakContainers { get; set; } = true;
        public bool CollectItems { get; set; } = true;

        public bool FightMonsters { get; set; } = true;
        public int MonsterRange { get; set; } = 2;

        public int StopBelowHealthPercent { get; set; } = 40;
        public int StopBelowStamina { get; set; } = 15;
        public int StopAtTime { get; set; } = 2400;
        public bool StopWhenInventoryFull { get; set; } = true;
        public bool OpenMenuOnStop { get; set; } = true;
    }
}
