using System;
using System.Collections.Generic;
using Verse;

namespace LessRebuff
{
    /// <summary>
    /// How many of each romance penalty a colonist can have at once. Kept in RimWorld's Config folder, not in saves.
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

        // The defaults are the LessRebuff preset, so a player updating from the original mod sees no change. Loading the
        // settings uses them for a limit the file doesn't have, and saving leaves out a limit equal to its default.
        private const int DefaultMoodLimit = 1;
        private const int DefaultOpinionLimit = Vanilla;

        // One limit per thought, indexed like RomanceThoughts.All and sized from it, so a thought added there gets a limit
        // here. Vanilla follows the game's own limit; a limit set to the game's own value with the page's buttons is kept
        // as Vanilla too. A preset keeps its own values (see ApplyPreset).
        private readonly int[] moodLimits = Filled(DefaultMoodLimit);
        private readonly int[] opinionLimits = Filled(DefaultOpinionLimit);

        // RomanceThoughts.All is built from names alone, so this is safe at any time: the game's defs are looked up later.
        private static int[] Filled(int limit)
        {
            int[] limits = new int[RomanceThoughts.All.Count];
            Array.Fill(limits, limit);
            return limits;
        }

        /// <summary>The mood limit in effect for <see cref="RomanceThoughts.All"/>[i].</summary>
        public int MoodLimit(int i)
        {
            RomanceThoughts.FindDefs();
            return moodLimits[i] == Vanilla ? RomanceThoughts.All[i].VanillaMoodLimit : moodLimits[i];
        }

        /// <summary>The per-person opinion limit in effect for <see cref="RomanceThoughts.All"/>[i].</summary>
        public int OpinionLimit(int i)
        {
            RomanceThoughts.FindDefs();
            return opinionLimits[i] == Vanilla ? RomanceThoughts.All[i].VanillaOpinionLimit : opinionLimits[i];
        }

        /// <summary>
        /// Sets the mood limit for <see cref="RomanceThoughts.All"/>[i]: <see cref="Vanilla"/> (-1, not "no limit") or the
        /// game's own value is stored as <see cref="Vanilla"/>, to follow the game; 0 (off) and up is kept; and any other
        /// negative value gives the default, 1, as it does when the settings are loaded.
        /// </summary>
        public void SetMoodLimit(int i, int limit)
        {
            RomanceThoughts.FindDefs();
            moodLimits[i] = limit == RomanceThoughts.All[i].VanillaMoodLimit ? Vanilla : Sanitized(limit, DefaultMoodLimit);
        }

        /// <summary>
        /// Sets the per-person opinion limit for <see cref="RomanceThoughts.All"/>[i], as <see cref="SetMoodLimit"/> does,
        /// except that the default, for any other negative value, follows the game.
        /// </summary>
        public void SetOpinionLimit(int i, int limit)
        {
            RomanceThoughts.FindDefs();
            opinionLimits[i] = limit == RomanceThoughts.All[i].VanillaOpinionLimit ? Vanilla : Sanitized(limit, DefaultOpinionLimit);
        }

        /// <summary>
        /// Sets every limit to the preset's. Vanilla, and Less Rebuff's opinion limits, follow the game; every 1 is kept
        /// as 1, even where the game's own limit is 1 now, so a later game version or another mod can't change it.
        /// </summary>
        public void ApplyPreset(Preset preset)
        {
            for (int i = 0; i < RomanceThoughts.All.Count; i++)
            {
                moodLimits[i] = preset == Preset.Vanilla ? Vanilla : 1;
                opinionLimits[i] = preset == Preset.LessRebuffOpinion ? 1 : Vanilla;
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
            RomanceThoughts.FindDefs();
            for (int p = 0; p < AllPresets.Count; p++)
            {
                Preset preset = AllPresets[p];
                bool matches = true;
                for (int i = 0; i < RomanceThoughts.All.Count && matches; i++)
                {
                    RomanceThought t = RomanceThoughts.All[i];
                    int mood = preset == Preset.Vanilla ? t.VanillaMoodLimit : 1;
                    int opinion = preset == Preset.LessRebuffOpinion ? 1 : t.VanillaOpinionLimit;
                    matches = (t.MoodDef == null || MoodLimit(i) == mood) && (t.OpinionDef == null || OpinionLimit(i) == opinion);
                }
                if (matches)
                {
                    return preset;
                }
            }
            return null;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            // Only limits that differ from the defaults are written.
            for (int i = 0; i < RomanceThoughts.All.Count; i++)
            {
                string key = RomanceThoughts.All[i].key;
                Scribe_Values.Look(ref moodLimits[i], "mood_" + key, DefaultMoodLimit);
                Scribe_Values.Look(ref opinionLimits[i], "opinion_" + key, DefaultOpinionLimit);
                if (Scribe.mode == LoadSaveMode.LoadingVars)
                {
                    // The page stores only Vanilla or 0 and up. Any other negative value comes from a hand-edited file and
                    // would mean no limit, which the page offers only when it is the game's own (stored as Vanilla). It
                    // gets the default, as a limit missing from the file does, not 0, which turns the penalty off.
                    moodLimits[i] = Sanitized(moodLimits[i], DefaultMoodLimit);
                    opinionLimits[i] = Sanitized(opinionLimits[i], DefaultOpinionLimit);
                }
            }
        }

        private static int Sanitized(int limit, int fallback) => limit == Vanilla || limit >= Lowest ? limit : fallback;
    }
}
