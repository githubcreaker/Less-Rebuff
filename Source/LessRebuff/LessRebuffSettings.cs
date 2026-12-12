using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using Verse;

namespace LessRebuff
{
    /// <summary>
    /// How many of each romance penalty a colonist can have at once, by event (<see cref="RomanceThought"/>). Kept in
    /// RimWorld's Config folder, not in saves.
    /// </summary>
    public class LessRebuffSettings : ModSettings
    {
        /// <summary>A limit that follows the game's own value, whatever the game version sets it to.</summary>
        public const int Vanilla = -1;

        /// <summary>The lowest limit the settings page offers: 0, which turns the penalty off.</summary>
        public const int Lowest = 0;

        /// <summary>The highest limit the settings page offers, unless the game's own value is higher.</summary>
        public const int Highest = 10;

        public enum Preset
        {
            /// <summary>Every limit as the game sets it.</summary>
            Vanilla,

            /// <summary>Less Rebuff's original behavior: mood penalties don't stack, opinion penalties stack as in the game.</summary>
            LessRebuff,

            /// <summary>Neither mood nor opinion penalties stack.</summary>
            LessRebuffOpinion
        }

        /// <summary>
        /// Every preset, in the order the settings page shows them. A read-only wrapper, as <see cref="RomanceThoughts.All"/> is.
        /// </summary>
        public static readonly IReadOnlyList<Preset> AllPresets = Array.AsReadOnly(new[] { Preset.Vanilla, Preset.LessRebuff, Preset.LessRebuffOpinion });

        // The limits that differ from their event's default, by event key: Vanilla to follow the game's own limit, or 0 and
        // up. A limit set to the game's own value with the page's buttons is kept as Vanilla too. A preset keeps its own
        // values (see ApplyPreset). Keyed, not by the events' order, so that the limits of an event that isn't in the game
        // now, as when another mod that adds it is turned off, stay in the file for when it is back.
        private readonly Dictionary<string, int> moodLimits = new Dictionary<string, int>();
        private readonly Dictionary<string, int> opinionLimits = new Dictionary<string, int>();

        /// <summary>The mood limit in effect for the event.</summary>
        public int MoodLimit(RomanceThought t)
        {
            ArgumentNullException.ThrowIfNull(t);
            int limit = moodLimits.GetValueOrDefault(t.key, t.DefaultMoodLimit);
            return limit == Vanilla ? t.VanillaMoodLimit : limit;
        }

        /// <summary>The per-person opinion limit in effect for the event.</summary>
        public int OpinionLimit(RomanceThought t)
        {
            ArgumentNullException.ThrowIfNull(t);
            int limit = opinionLimits.GetValueOrDefault(t.key, t.DefaultOpinionLimit);
            return limit == Vanilla ? t.VanillaOpinionLimit : limit;
        }

        /// <summary>
        /// Sets the event's mood limit: <see cref="Vanilla"/> (-1, not "no limit") or the game's own value is stored as
        /// <see cref="Vanilla"/>, to follow the game; 0 (off) and up is kept; and any other negative value gives the
        /// event's default, as it does when the settings are loaded.
        /// </summary>
        public void SetMoodLimit(RomanceThought t, int limit)
        {
            ArgumentNullException.ThrowIfNull(t);
            Store(moodLimits, t.key, limit == t.VanillaMoodLimit ? Vanilla : limit, t.DefaultMoodLimit);
        }

        /// <summary>Sets the event's per-person opinion limit, as <see cref="SetMoodLimit"/> does.</summary>
        public void SetOpinionLimit(RomanceThought t, int limit)
        {
            ArgumentNullException.ThrowIfNull(t);
            Store(opinionLimits, t.key, limit == t.VanillaOpinionLimit ? Vanilla : limit, t.DefaultOpinionLimit);
        }

        // Keeps a limit only where it differs from the event's default, which is then what a missing one gives. Any
        // negative value other than Vanilla gives the default too.
        private static void Store(Dictionary<string, int> limits, string key, int limit, int fallback)
        {
            if (limit == fallback || !IsStored(limit))
            {
                limits.Remove(key);
            }
            else
            {
                limits[key] = limit;
            }
        }

        private static bool IsStored(int limit) => limit == Vanilla || limit >= Lowest;

        /// <summary>
        /// Sets the limits of every event in the game to the preset's. Vanilla, and Less Rebuff's opinion limits, follow
        /// the game; every 1 is kept as 1, even where the game's own limit is 1 now, so a later game version or another
        /// mod can't change it. The limits of an event that isn't in the game now are left as they are.
        /// </summary>
        public void ApplyPreset(Preset preset)
        {
            foreach (RomanceThought t in RomanceThoughts.All)
            {
                Store(moodLimits, t.key, preset == Preset.Vanilla ? Vanilla : 1, t.DefaultMoodLimit);
                Store(opinionLimits, t.key, preset == Preset.LessRebuffOpinion ? 1 : Vanilla, t.DefaultOpinionLimit);
            }
        }

        /// <summary>
        /// The limit one step down (<paramref name="direction"/> below 0) or up from <paramref name="limit"/> on the
        /// settings page, or <paramref name="limit"/> itself if there is no step that way.
        /// </summary>
        /// <remarks>
        /// The page offers <see cref="Lowest"/> (0, with which the game drops the thought as soon as a colonist gains it)
        /// to <see cref="Highest"/>, or to the game's own limit if that is higher. Another mod may have set the game's own
        /// limit to a negative value, which lifts the limit, and the page offers that value too, above the highest. (For a
        /// mood thought, a repeat from the same person then renews their penalty instead of adding one.)
        /// </remarks>
        public static int StepLimit(int limit, int vanilla, int direction)
        {
            int highest = Math.Max(Highest, vanilla);
            if (direction < 0)
            {
                if (limit < 0)
                {
                    return highest;
                }
                return limit > Lowest ? limit - 1 : limit;
            }
            if (limit < 0)
            {
                return limit;
            }
            if (limit < highest)
            {
                return limit + 1;
            }
            return vanilla < 0 ? vanilla : limit;
        }

        /// <summary>The preset whose limits are all in effect now, or null if the settings match none.</summary>
        public Preset? CurrentPreset()
        {
            IReadOnlyList<RomanceThought> events = RomanceThoughts.All;
            foreach (Preset preset in AllPresets)
            {
                bool matches = true;
                foreach (RomanceThought t in events)
                {
                    int mood = preset == Preset.Vanilla ? t.VanillaMoodLimit : 1;
                    int opinion = preset == Preset.LessRebuffOpinion ? 1 : t.VanillaOpinionLimit;
                    if ((t.MoodDef != null && MoodLimit(t) != mood) || (t.OpinionDef != null && OpinionLimit(t) != opinion))
                    {
                        matches = false;
                        break;
                    }
                }
                if (matches)
                {
                    return preset;
                }
            }
            return null;
        }

        /// <summary>
        /// Writes each stored limit as mood_{key} or opinion_{key}: the game's events' in their order, then any others'.
        /// Loads every such limit in the file, whatever events the game has, as it loads the settings before its defs.
        /// </summary>
        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                List<string> keys = RomanceThoughts.All.Select(t => t.key).ToList();
                keys.AddRange(moodLimits.Keys.Concat(opinionLimits.Keys).Except(keys).Distinct().OrderBy(k => k, StringComparer.Ordinal));
                foreach (string key in keys)
                {
                    Write(moodLimits, MoodPrefix, key);
                    Write(opinionLimits, OpinionPrefix, key);
                }
            }
            else if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                moodLimits.Clear();
                opinionLimits.Clear();
                foreach (XmlNode node in Scribe.loader.curXmlParent.ChildNodes)
                {
                    // The page stores only Vanilla or 0 and up. Any other value comes from a hand-edited file, where a
                    // negative one would mean no limit, which the page offers only when it is the game's own (stored as
                    // Vanilla): such a limit is left out, so it gives the default, as a missing one does, not 0, which
                    // turns the penalty off.
                    if (node is XmlElement && int.TryParse(node.InnerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int limit) && IsStored(limit))
                    {
                        if (node.Name.StartsWith(MoodPrefix, StringComparison.Ordinal))
                        {
                            moodLimits[node.Name.Substring(MoodPrefix.Length)] = limit;
                        }
                        else if (node.Name.StartsWith(OpinionPrefix, StringComparison.Ordinal))
                        {
                            opinionLimits[node.Name.Substring(OpinionPrefix.Length)] = limit;
                        }
                    }
                }
            }
        }

        private const string MoodPrefix = "mood_", OpinionPrefix = "opinion_";

        private static void Write(Dictionary<string, int> limits, string prefix, string key)
        {
            if (limits.TryGetValue(key, out int limit))
            {
                Scribe_Values.Look(ref limit, prefix + key, forceSave: true);
            }
        }
    }
}
