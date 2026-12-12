using UnityEngine;
using Verse;

namespace LessRebuff
{
    public class LessRebuffMod : Mod
    {
        /// <summary>The settings, loaded when the game creates the mod, before it loads its defs.</summary>
        public static LessRebuffSettings Settings { get; private set; }

        /// <summary>
        /// This mod's package ID, whose own romance events come first on the settings page. Kept rather than the content
        /// pack: each time the game loads its defs, as after a change of language, it makes new packs for the mods, whose
        /// defs then name the new one, while it keeps this object, made with the first.
        /// </summary>
        internal static string PackageId { get; private set; }

        public LessRebuffMod(ModContentPack content) : base(content)
        {
            PackageId = content.PackageId;
            Settings = GetSettings<LessRebuffSettings>();
        }

        /// <summary>The mod's name in Options > Mod options, and the title of its settings window.</summary>
        public override string SettingsCategory() => "Less Rebuff (Configurable)";

        public override void DoSettingsWindowContents(Rect inRect) => SettingsWindow.Draw(inRect, Settings);

        /// <summary>Called when the settings window closes.</summary>
        public override void WriteSettings()
        {
            base.WriteSettings();
            RomanceThoughts.Apply(Settings);
        }
    }

    /// <summary>
    /// The mod's own def, in 1.7/Defs/LessRebuff.xml. It holds nothing: it is there because the game resolves every def
    /// each time it loads them. That is at startup, and again, without restarting, when the player changes language in
    /// the options, which clears every def and loads new ones, or uses dev mode's hot reload, which reads every def again
    /// into the one already loaded. Either way these thoughts get their values from the XML again, and the game doesn't
    /// run startup code (<see cref="StaticConstructorOnStartup"/>) a second time. So this is where the mod learns of each
    /// load, without needing Harmony: as the game reads the def from the XML, early in the load, and as it resolves it,
    /// later, when the mod has its settings applied once the load is done.
    /// </summary>
    public class LessRebuffDef : Def
    {
        public override void PostLoad()
        {
            base.PostLoad();
            RomanceThoughts.OnDefRead();
        }

        public override void ResolveReferences()
        {
            base.ResolveReferences();
            RomanceThoughts.QueueOnDefsLoaded();
        }
    }
}
