using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LessRebuff
{
    /// <summary>
    /// One romance event, as the game loaded it: from a <see cref="RomanceEventDef"/>, with the mood and opinion thoughts
    /// it sets. <see cref="RomanceThoughts"/> makes a new one for each event each time the game loads its defs.
    /// </summary>
    public sealed class RomanceThought
    {
        /// <summary>Names the event's limits in the settings file: its def's <c>defName</c>.</summary>
        public readonly string key;

        /// <summary>
        /// The <c>defName</c> of the mood thought the event sets, or null if it sets none: if its def names none, or names one
        /// that isn't a memory or that an earlier event sets already. A thought the game doesn't have stays named, with
        /// a null <see cref="MoodDef"/>.
        /// </summary>
        public readonly string moodDefName;

        /// <summary>The <c>defName</c> of the opinion thought the event sets, or null, as <see cref="moodDefName"/>.</summary>
        public readonly string opinionDefName;

        /// <summary>The event's def.</summary>
        public RomanceEventDef Def { get; }

        /// <summary>The event's name on the settings page: its def's label, capitalized, or its key if it has none.</summary>
        public string Label => Def.label.NullOrEmpty() ? key : Def.LabelCap.Resolve();

        /// <summary>What the event is, from its def, which starts its tooltip on the page; null if it has none.</summary>
        public string Description => Def.description;

        /// <summary>
        /// The mood limit for a player who hasn't changed it: <see cref="LessRebuffSettings.Vanilla"/> to follow the game,
        /// or 0 and up.
        /// </summary>
        public int DefaultMoodLimit { get; }

        /// <summary>The opinion limit for a player who hasn't changed it, as <see cref="DefaultMoodLimit"/>.</summary>
        public int DefaultOpinionLimit { get; }

        // The next four are set by RomanceThoughts.FindDefs on each load. Other mods can only read them; the in-game tests
        // set them through InternalsVisibleTo.

        /// <summary>The mood thought, found once the game has loaded its defs; null if the event sets none or the game has none.</summary>
        public ThoughtDef MoodDef { get; internal set; }

        /// <summary>The opinion thought, found once the game has loaded its defs; null if the event sets none or the game has none.</summary>
        public ThoughtDef OpinionDef { get; internal set; }

        /// <summary>
        /// The mood thought's <see cref="ThoughtDef.stackLimit"/> before this mod changed it, as the last load left it:
        /// the game's value with other mods' patches, and, at startup, any change their startup code made, which doesn't
        /// run again on a later load.
        /// </summary>
        public int VanillaMoodLimit { get; internal set; }

        /// <summary>
        /// The opinion thought's <see cref="ThoughtDef.stackLimitForSameOtherPawn"/> before this mod changed it, as the
        /// last load left it, like <see cref="VanillaMoodLimit"/>.
        /// </summary>
        public int VanillaOpinionLimit { get; internal set; }

        internal RomanceThought(RomanceEventDef def, string moodDefName, string opinionDefName, int defaultMoodLimit, int defaultOpinionLimit)
        {
            Def = def;
            key = def.defName;
            this.moodDefName = moodDefName;
            this.opinionDefName = opinionDefName;
            DefaultMoodLimit = defaultMoodLimit;
            DefaultOpinionLimit = defaultOpinionLimit;
        }
    }

    /// <summary>
    /// The romance events this mod changes, and how it changes them.
    /// </summary>
    /// <remarks>
    /// A mood thought's <see cref="ThoughtDef.stackLimit"/> caps how many of it a colonist can have at once, from anyone.
    /// An opinion thought's <see cref="ThoughtDef.stackLimitForSameOtherPawn"/> caps how many of it a colonist can have
    /// about one pawn, which is all that pawn's opinion counts. Its <see cref="ThoughtDef.stackLimit"/> (300) counts
    /// across everyone, so it is left alone: lowering it would make a colonist forget one pawn's penalty when another
    /// pawn gave the same one. The game reads both limits each time a colonist gains the thought, so a change applies at
    /// once, in a game in progress too.
    /// </remarks>
    public static class RomanceThoughts
    {
        private static readonly List<RomanceThought> all = new List<RomanceThought>();
        private static readonly IReadOnlyList<RomanceThought> allReadOnly = all.AsReadOnly();
        private static readonly Dictionary<string, RomanceThought> byKey = new Dictionary<string, RomanceThought>();

        // The warnings logged since the game last loaded its defs: FindDefs can run more than once a load (see there).
        private static readonly HashSet<string> warned = new HashSet<string>();

        /// <summary>
        /// The events, in the order of the settings page: this mod's own, then other mods', in the order the game loaded
        /// them. Empty until the game has loaded its defs, and made again each time it does, so look an event up by its
        /// key with <see cref="Named"/> rather than keep it or its index. A read-only wrapper, so a cast doesn't give back
        /// a list that could be changed.
        /// </summary>
        public static IReadOnlyList<RomanceThought> All
        {
            get
            {
                FindDefs();
                return allReadOnly;
            }
        }

        /// <summary>The event with this key (its def's <c>defName</c>), or null if the game has none.</summary>
        public static RomanceThought Named(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            FindDefs();
            return byKey.GetValueOrDefault(key);
        }

        private static bool defsFound;

        // Set each time the game resolves its defs, cleared once the mod has applied its limits to them.
        private static bool applyPending;

        /// <summary>
        /// Makes the events from the game's <see cref="RomanceEventDef"/>s, finds their thoughts and records their limits
        /// as they are, before this mod changes them. Does nothing until the game has finished loading its defs, so a call
        /// made earlier can't leave the mod without them; then runs once per load (see <see cref="OnDefsLoaded"/>), and
        /// again once it is done, as another mod's startup code can call it before then.
        /// </summary>
        public static void FindDefs()
        {
            if (defsFound || !PlayDataLoader.Loaded)
            {
                return;
            }
            defsFound = true;
            all.Clear();
            byKey.Clear();
            // Each thought's limit is set by one event: the first that names it.
            Dictionary<ThoughtDef, RomanceEventDef> moodOwners = new Dictionary<ThoughtDef, RomanceEventDef>();
            Dictionary<ThoughtDef, RomanceEventDef> opinionOwners = new Dictionary<ThoughtDef, RomanceEventDef>();
            List<RomanceEventDef> defs = DefDatabase<RomanceEventDef>.AllDefsListForReading;
            ModContentPack own = LessRebuffMod.ContentPack;
            foreach (RomanceEventDef def in defs.Where(d => d.modContentPack == own).Concat(defs.Where(d => d.modContentPack != own)))
            {
                // The game keeps one def per `defName`, so this is only a guard.
                if (byKey.ContainsKey(def.defName))
                {
                    continue;
                }
                string mood = Claim(def, def.MoodThought, false, moodOwners, out ThoughtDef moodDef);
                string opinion = Claim(def, def.OpinionThought, true, opinionOwners, out ThoughtDef opinionDef);
                if (mood == null && opinion == null)
                {
                    Warn(def.MoodThought.NullOrEmpty() && def.OpinionThought.NullOrEmpty()
                        ? "The romance event " + def.defName + " names no mood or opinion thought, so it's left out of the settings."
                        : "The romance event " + def.defName + " has no thought left to set, so it's left out of the settings.");
                    continue;
                }
                RomanceThought t = new RomanceThought(def, mood, opinion, DefaultLimit(def, def.DefaultMoodLimit, "defaultMoodLimit"),
                    DefaultLimit(def, def.DefaultOpinionLimit, "defaultOpinionLimit"))
                {
                    MoodDef = moodDef,
                    OpinionDef = opinionDef,
                    VanillaMoodLimit = moodDef?.stackLimit ?? 0,
                    VanillaOpinionLimit = opinionDef?.stackLimitForSameOtherPawn ?? 0
                };
                all.Add(t);
                byKey.Add(t.key, t);
            }
        }

        /// <summary>
        /// The thought an event names, if the event is to set its limit: then it is in <paramref name="owners"/>, and
        /// in <paramref name="found"/> if the game has it. Null, with a warning, if it isn't a memory or an earlier event
        /// sets it; and the name, with a warning, if the game doesn't have it, so the page can say so.
        /// </summary>
        private static string Claim(RomanceEventDef def, string name, bool opinion, Dictionary<ThoughtDef, RomanceEventDef> owners, out ThoughtDef found)
        {
            found = null;
            if (name.NullOrEmpty())
            {
                return null;
            }
            string kind = opinion ? "opinion" : "mood";
            ThoughtDef thought = DefDatabase<ThoughtDef>.GetNamedSilentFail(name);
            if (thought == null)
            {
                Warn("The game has no thought " + name + ", the " + kind + " thought of the romance event " + def.defName + ", so its " + kind + " setting does nothing.");
                return name;
            }
            // The game reads both limits when a colonist gains a memory; other thoughts can use `stackLimit` their own way.
            if (!thought.IsMemory)
            {
                Warn(name + ", the " + kind + " thought of the romance event " + def.defName + ", isn't a memory, whose limits are the ones this mod sets, so the event leaves it alone.");
                return null;
            }
            if (owners.TryGetValue(thought, out RomanceEventDef owner))
            {
                Warn("The romance events " + owner.defName + " and " + def.defName + " both name " + name + " as their " + kind + " thought: "
                    + owner.defName + " sets its limit, and " + def.defName + " leaves it alone.");
                return null;
            }
            owners.Add(thought, def);
            found = thought;
            return name;
        }

        /// <summary>An event's default limit, or Vanilla, with a warning, if the def gives one the page doesn't store.</summary>
        private static int DefaultLimit(RomanceEventDef def, int limit, string field)
        {
            if (limit == LessRebuffSettings.Vanilla || limit >= LessRebuffSettings.Lowest)
            {
                return limit;
            }
            Warn("The romance event " + def.defName + " has a " + field + " of " + limit + ", which isn't -1 (as in the game) or 0 and up, so it follows the game.");
            return LessRebuffSettings.Vanilla;
        }

        // Logs a warning once per load of the game's defs.
        private static void Warn(string text)
        {
            if (warned.Add(text))
            {
                Log.Warning("[Less Rebuff] " + text);
            }
        }

        /// <summary>
        /// Called by <see cref="LessRebuffDef"/> each time the game resolves its defs, while it loads them: at startup,
        /// and on a change of language or a hot reload, which give every thought its limits from the XML again (see
        /// <see cref="LessRebuffDef"/>). Has <see cref="OnDefsLoaded"/> run once the load, and what other mods do right
        /// after it, are done.
        /// </summary>
        internal static void QueueOnDefsLoaded()
        {
            applyPending = true;
            warned.Clear();
            // When a load ends, the game runs the callbacks queued with ExecuteWhenFinished in one pass, and a callback
            // queued during the pass joins its end. The game runs every mod's startup code in that pass, and anything that
            // code defers this way runs later in it. Queued from the pass after the startup code, as the second callback
            // here is, a long event runs once the pass is done, and after any long event that code queued. Until then the
            // game is paused, and with no text, the event shows nothing.
            LongEventHandler.ExecuteWhenFinished(() => LongEventHandler.ExecuteWhenFinished(() =>
                LongEventHandler.QueueLongEvent(OnDefsLoaded, null, false, null, showExtraUIInfo: false, forceHideUI: true)));
        }

        /// <summary>
        /// Run after each load (see <see cref="QueueOnDefsLoaded"/>). Finds the thoughts the game loaded, records their
        /// limits, other mods' changes included, and gives them the settings' limits.
        /// </summary>
        internal static void OnDefsLoaded()
        {
            // Two loads in a row, such as a change of language that startup code asks for, queue two of these, which both
            // run after the second load. Only the first does anything: the second would record the mod's own limits as
            // the game's.
            if (!applyPending)
            {
                return;
            }
            applyPending = false;
            defsFound = false;
            if (LessRebuffMod.Settings == null)
            {
                Log.Error("[Less Rebuff] The mod's settings weren't loaded, so the game's own limits are left as they are.");
                return;
            }
            Apply(LessRebuffMod.Settings);
        }

        /// <summary>Sets every event's thoughts' limits from the settings.</summary>
        public static void Apply(LessRebuffSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            foreach (RomanceThought t in All)
            {
                if (t.MoodDef != null)
                {
                    t.MoodDef.stackLimit = settings.MoodLimit(t);
                }
                if (t.OpinionDef != null)
                {
                    t.OpinionDef.stackLimitForSameOtherPawn = settings.OpinionLimit(t);
                }
            }
        }
    }
}
