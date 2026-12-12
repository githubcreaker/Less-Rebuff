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
        /// <summary>
        /// Names the event's limits, strengths and durations in the settings file: its def's <c>defName</c>.
        /// </summary>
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
        /// The mood limit for a player who hasn't set it: <see cref="LessRebuffSettings.Vanilla"/> to follow the game, or 0
        /// and up.
        /// </summary>
        public int DefaultMoodLimit { get; internal set; }

        /// <summary>The opinion limit for a player who hasn't set it, as <see cref="DefaultMoodLimit"/>.</summary>
        public int DefaultOpinionLimit { get; internal set; }

        // The next six are set by RomanceThoughts.FindDefs on each load. Other mods can only read them; the in-game
        // tests set them through InternalsVisibleTo.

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

        /// <summary>
        /// How many days the mood thought lasts, its <see cref="ThoughtDef.durationDays"/>, before this mod changed it, as
        /// the last load left it, like <see cref="VanillaMoodLimit"/>.
        /// </summary>
        public float VanillaMoodDays { get; internal set; }

        /// <summary>How many days the opinion thought lasts before this mod changed it, like <see cref="VanillaMoodDays"/>.</summary>
        public float VanillaOpinionDays { get; internal set; }

        // The mood effect of each stage of the mood thought, and the opinion offset of each stage of the opinion thought,
        // before this mod changed them: as the last load left them, or, for a stage another mod adds later, as it was when
        // this mod first saw it. Kept by the stage itself, not its place, so that a stage put before the others, or taken
        // out, doesn't give them another's value.
        private readonly Dictionary<ThoughtStage, float> vanillaMoodStages = new Dictionary<ThoughtStage, float>(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ThoughtStage, float> vanillaOpinionStages = new Dictionary<ThoughtStage, float>(ReferenceEqualityComparer.Instance);

        // The game's own value of each stage of the mood or opinion thought, in their order now: NaN for a null stage.
        internal float[] VanillaMoodEffects => VanillaValues(MoodDef, false);
        internal float[] VanillaOpinionOffsets => VanillaValues(OpinionDef, true);

        // The other event, if any, whose limit applies to this event's mood thought: the one whose opinion thought it is,
        // which is this one where it names one thought for both. The game keeps a memory only while both its limits allow
        // it. Likewise for the opinion thought, which may be another event's mood thought. Set by RomanceThoughts.FindDefs.
        internal RomanceThought MoodThoughtAlsoOpinionOf { get; set; }
        internal RomanceThought OpinionThoughtAlsoMoodOf { get; set; }

        /// <summary>
        /// The game's own mood effect, or opinion offset, of a stage of the event's thought: as recorded, or as it is now
        /// for a stage this mod hasn't seen yet.
        /// </summary>
        internal float VanillaValue(ThoughtStage stage, bool opinion) =>
            (opinion ? vanillaOpinionStages : vanillaMoodStages).TryGetValue(stage, out float value) ? value : Current(stage, opinion);

        /// <summary>
        /// The game's own value of a stage, recorded the first time this sees the stage: for every stage, as the game
        /// loads its defs, and for one another mod adds later, when the settings are next applied, before they change it.
        /// </summary>
        internal float RecordVanillaValue(ThoughtStage stage, bool opinion)
        {
            Dictionary<ThoughtStage, float> values = opinion ? vanillaOpinionStages : vanillaMoodStages;
            if (!values.TryGetValue(stage, out float value))
            {
                value = Current(stage, opinion);
                values.Add(stage, value);
            }
            return value;
        }

        // For the in-game tests: records a stage's value as the game's own.
        internal void SetVanillaValue(ThoughtStage stage, bool opinion, float value) => (opinion ? vanillaOpinionStages : vanillaMoodStages)[stage] = value;

        // Records the game's own value of every stage of both thoughts.
        internal void RecordVanillaValues()
        {
            foreach ((ThoughtDef def, bool opinion) in new[] { (MoodDef, false), (OpinionDef, true) })
            {
                foreach (ThoughtStage stage in def?.stages ?? Enumerable.Empty<ThoughtStage>())
                {
                    if (stage != null)
                    {
                        RecordVanillaValue(stage, opinion);
                    }
                }
            }
        }

        private float[] VanillaValues(ThoughtDef def, bool opinion) => def?.stages == null
            ? Array.Empty<float>()
            : def.stages.Select(stage => stage == null ? float.NaN : VanillaValue(stage, opinion)).ToArray();

        private static float Current(ThoughtStage stage, bool opinion) => opinion ? stage.baseOpinionOffset : stage.baseMoodEffect;

        /// <summary>
        /// Whether the event's mood penalty sets its thought's duration. A thought lasts as long for every penalty it gives,
        /// so one that gives two penalties on the page, as one thought with both a mood effect and an opinion offset can,
        /// has its duration set by the first of them only. <see cref="LessRebuffSettings.MoodDurationInEffect"/> gives the
        /// duration in effect.
        /// </summary>
        public bool SetsMoodDuration { get; internal set; }

        /// <summary>Whether the event's opinion penalty sets its thought's duration, as <see cref="SetsMoodDuration"/>.</summary>
        public bool SetsOpinionDuration { get; internal set; }

        // The penalty on the page that sets the duration of the event's mood or opinion thought: the first that the thought
        // gives, of this event or an earlier one; this event's own where the game has no such thought. Set by
        // RomanceThoughts.FindDefs.
        internal (RomanceThought Event, bool Opinion) MoodDurationSetBy { get; set; }
        internal (RomanceThought Event, bool Opinion) OpinionDurationSetBy { get; set; }

        internal RomanceThought(RomanceEventDef def, string moodDefName, string opinionDefName, int defaultMoodLimit, int defaultOpinionLimit)
        {
            Def = def;
            key = def.defName;
            this.moodDefName = moodDefName;
            this.opinionDefName = opinionDefName;
            DefaultMoodLimit = defaultMoodLimit;
            DefaultOpinionLimit = defaultOpinionLimit;
            MoodDurationSetBy = (this, false);
            OpinionDurationSetBy = (this, true);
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
    /// <para>
    /// Strength scales each stage's <see cref="ThoughtStage.baseMoodEffect"/> or <see cref="ThoughtStage.baseOpinionOffset"/>,
    /// and duration the thought's <see cref="ThoughtDef.durationDays"/>. The game reads a mood penalty's effect, and
    /// every penalty's duration, from the thought each time, so those changes apply to penalties colonists already
    /// have; an opinion penalty copies its offset from the stage when a colonist gains it, and keeps it, so a change of
    /// opinion strength applies to new ones.
    /// </para>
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
        /// them. Empty until the game has loaded its defs, and again while it loads new ones, as after a change of
        /// language, and made from the new ones once it has; a hot reload keeps the defs, and the events. So look an event
        /// up by its key with <see cref="Named"/> rather than keep it or its index. A read-only wrapper, so a cast doesn't
        /// give back a list that could be changed.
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

        // Set each time the game loads its defs, as it reads the mod's own def, and cleared once the mod has applied its
        // limits to them.
        private static bool applyPending;

        // The settings Apply was given before or while the game loaded its defs, before OnDefsLoaded recorded the game's
        // values, which applies them then.
        private static LessRebuffSettings deferred;

        /// <summary>
        /// Makes the events from the game's <see cref="RomanceEventDef"/>s, finds their thoughts and records their limits,
        /// effects and durations as they are, before this mod changes them. Until the game has finished loading its defs,
        /// and while it loads new ones, it leaves the mod with no events, so a call then can't leave it without the new
        /// ones, or with the old ones; then runs once per load (see <see cref="OnDefsLoaded"/>), and again once it is
        /// done, as another mod's startup code can call it before then.
        /// </summary>
        public static void FindDefs()
        {
            if (!PlayDataLoader.Loaded)
            {
                Forget();
                return;
            }
            if (defsFound)
            {
                return;
            }
            defsFound = true;
            all.Clear();
            byKey.Clear();
            // Each thought's limit is set by one event: the first that names it.
            Dictionary<ThoughtDef, RomanceEventDef> moodOwners = new Dictionary<ThoughtDef, RomanceEventDef>();
            Dictionary<ThoughtDef, RomanceEventDef> opinionOwners = new Dictionary<ThoughtDef, RomanceEventDef>();
            // A thought lasts as long for each penalty it gives, so its duration is set by the first penalty on the page
            // that it gives: as mood or opinion, of this event or an earlier one.
            Dictionary<ThoughtDef, (RomanceThought, bool)> durations = new Dictionary<ThoughtDef, (RomanceThought, bool)>();
            List<RomanceEventDef> defs = DefDatabase<RomanceEventDef>.AllDefsListForReading;
            string own = LessRebuffMod.PackageId;
            static bool Own(RomanceEventDef d, string own) => d.modContentPack != null && d.modContentPack.PackageId == own;
            foreach (RomanceEventDef def in defs.Where(d => Own(d, own)).Concat(defs.Where(d => !Own(d, own))))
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
                    VanillaOpinionLimit = opinionDef?.stackLimitForSameOtherPawn ?? 0,
                    VanillaMoodDays = moodDef?.durationDays ?? 0f,
                    VanillaOpinionDays = opinionDef?.durationDays ?? 0f
                };
                t.MoodDurationSetBy = DurationSetter(durations, moodDef, (t, false));
                t.OpinionDurationSetBy = DurationSetter(durations, opinionDef, (t, true));
                t.SetsMoodDuration = moodDef != null && t.MoodDurationSetBy == (t, false);
                t.SetsOpinionDuration = opinionDef != null && t.OpinionDurationSetBy == (t, true);
                t.RecordVanillaValues();
                all.Add(t);
                byKey.Add(t.key, t);
            }
            // Where one thought gives two penalties on the page, both their limits apply to it.
            foreach (RomanceThought t in all)
            {
                t.MoodThoughtAlsoOpinionOf = t.MoodDef == null ? null : all.Find(u => u.OpinionDef == t.MoodDef);
                t.OpinionThoughtAlsoMoodOf = t.OpinionDef == null ? null : all.Find(u => u.MoodDef == t.OpinionDef);
            }
        }

        // Drops the events: before the first load, and in each load that replaces every def, as after a change of
        // language, as theirs are the defs the game has dropped. FindDefs makes them again once the load is done.
        private static void Forget()
        {
            defsFound = false;
            all.Clear();
            byKey.Clear();
        }

        // The penalty that sets a thought's duration: the first on the page that the thought gives, which is this one if no
        // earlier one does; this one where the game has no such thought.
        private static (RomanceThought, bool) DurationSetter(Dictionary<ThoughtDef, (RomanceThought, bool)> setters, ThoughtDef def, (RomanceThought, bool) penalty)
        {
            if (def == null)
            {
                return penalty;
            }
            setters.TryAdd(def, penalty);
            return setters[def];
        }

        /// <summary>
        /// The thought an event names, if the event is to set its limit, strength and duration: then it is in <paramref name="owners"/>, and
        /// in <paramref name="found"/> if the game has it. Null, with a warning, if it isn't a memory, if it is to be an
        /// opinion thought and isn't social, or if an earlier event sets it; and the name, with a warning, if the game
        /// doesn't have it, so the page can say so.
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
            // Only a social thought gives an opinion of someone. The per-person limit applies to any memory about someone,
            // so set on a mood thought, it would cap or turn off that thought's mood penalties instead.
            if (opinion && !thought.IsSocial)
            {
                Warn(name + ", the opinion thought of the romance event " + def.defName + ", isn't a social thought, the only kind that gives an opinion of someone, so the event leaves it alone.");
                return null;
            }
            if (owners.TryGetValue(thought, out RomanceEventDef owner))
            {
                Warn("The romance events " + owner.defName + " and " + def.defName + " both name " + name + " as their " + kind + " thought: "
                    + owner.defName + " sets its limit, strength and duration, and " + def.defName + " leaves it alone.");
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
        /// Called by <see cref="LessRebuffDef"/> each time the game reads it from the XML, early in each load of the defs:
        /// settings applied from then on wait until the load is done (see <see cref="Apply"/>). The game is loaded
        /// throughout a hot reload, which gives the thoughts their values from the XML again before it resolves any def, so
        /// waiting for <see cref="QueueOnDefsLoaded"/> would be too late: settings applied in between, as from another
        /// mod's def, would be recorded as the game's own values, and applied to them again.
        /// A load that replaces every def, at startup or after a change of language, also drops the events made from the
        /// last load's, which a call before the mod's own work after the load would otherwise still get (see
        /// <see cref="FindDefs"/>). A hot reload keeps the defs, and the events.
        /// </summary>
        internal static void OnDefRead()
        {
            applyPending = true;
            if (!PlayDataLoader.Loaded)
            {
                Forget();
            }
        }

        /// <summary>
        /// Called by <see cref="LessRebuffDef"/> each time the game resolves its defs, while it loads them: at startup,
        /// and on a change of language or a hot reload, which give every thought its values from the XML again (see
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
        /// limits, effects and durations, other mods' changes included, and gives them the settings' values.
        /// </summary>
        internal static void OnDefsLoaded()
        {
            // Two loads in a row, such as a change of language that startup code asks for, queue two of these, which both
            // run after the second load. Only the first does anything: the second would record the mod's own values as
            // the game's.
            if (!applyPending)
            {
                return;
            }
            applyPending = false;
            defsFound = false;
            LessRebuffSettings settings = deferred ?? LessRebuffMod.Settings;
            deferred = null;
            if (settings == null)
            {
                Log.Error("[Less Rebuff] The mod's settings weren't loaded, so the game's own limits, strengths and durations are left as they are.");
                return;
            }
            Apply(settings);
        }

        /// <summary>
        /// Gives every event's thoughts the settings' limits, effects and durations. Before the game has loaded its defs, as
        /// from a mod's constructor, and while it loads them, from when it reads the mod's own def (see
        /// <see cref="OnDefRead"/>) until the mod has recorded the game's values for that load (see
        /// <see cref="OnDefsLoaded"/>), it keeps the settings and gives them then, in place of the player's, for that load:
        /// there are no thoughts to give them to before, other mods' startup code can still change the thoughts until that
        /// is done, so the mod records their values after it, and values given before would be recorded as the game's own.
        /// The last settings given that way are the ones given.
        /// </summary>
        public static void Apply(LessRebuffSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            // Pending from when the game reads the mod's def in any load, including a hot reload, during which the game
            // stays loaded. Not loaded: before the first load, and from the start of a change of language, which clears
            // every def.
            if (applyPending || !PlayDataLoader.Loaded)
            {
                deferred = settings;
                return;
            }
            foreach (RomanceThought t in All)
            {
                if (t.MoodDef != null)
                {
                    t.MoodDef.stackLimit = settings.MoodLimit(t);
                    Scale(t, t.MoodDef, settings.MoodStrength(t), false);
                    if (t.SetsMoodDuration)
                    {
                        t.MoodDef.durationDays = Scaled(t.VanillaMoodDays, settings.MoodDuration(t));
                    }
                }
                if (t.OpinionDef != null)
                {
                    t.OpinionDef.stackLimitForSameOtherPawn = settings.OpinionLimit(t);
                    Scale(t, t.OpinionDef, settings.OpinionStrength(t), true);
                    if (t.SetsOpinionDuration)
                    {
                        t.OpinionDef.durationDays = Scaled(t.VanillaOpinionDays, settings.OpinionDuration(t));
                    }
                }
            }
        }

        // Gives each stage of the event's thought the percentage of its own mood effect, or opinion offset, in the game: as
        // recorded, or, for a stage another mod added since, as it is now, which is then recorded. A null stage is left alone.
        private static void Scale(RomanceThought t, ThoughtDef def, int percent, bool opinion)
        {
            foreach (ThoughtStage stage in def.stages ?? Enumerable.Empty<ThoughtStage>())
            {
                if (stage == null)
                {
                    continue;
                }
                float value = Scaled(t.RecordVanillaValue(stage, opinion), percent);
                if (opinion)
                {
                    stage.baseOpinionOffset = value;
                }
                else
                {
                    stage.baseMoodEffect = value;
                }
            }
        }

        /// <summary>
        /// A percentage of the game's own value, as the settings give a strength or duration. At 100% it is that value
        /// exactly: multiplied by 100 and divided again, some values with three decimals or more come back a little off,
        /// which can make a duration a tick shorter.
        /// </summary>
        internal static float Scaled(float value, int percent) => percent == LessRebuffSettings.DefaultPercent ? value : value * percent / 100f;
    }
}
