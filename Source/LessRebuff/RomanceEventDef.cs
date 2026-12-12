using Verse;

namespace LessRebuff
{
    /// <summary>
    /// A romance event on the settings page: the thoughts a colonist gets from it, whose limits, strengths and durations
    /// the page sets. Less Rebuff declares its own six in 1.7/Defs/RomanceEventDefs.xml; another mod can declare more, or
    /// change or remove these with a patch. See "For mod authors" in the README.
    /// </summary>
    /// <remarks>
    /// The <c>defName</c> names the event's limits, strengths and durations in the settings file, so it must stay the
    /// same from one version to the next; another mod's should start with something of its own, such as its name. The
    /// <c>label</c> is the event's name on the page, and the <c>description</c>, if any, starts its tooltip. Both can
    /// be translated as any def's can.
    /// The fields are read from XML; code reads them through the properties.
    /// </remarks>
    public class RomanceEventDef : Def
    {
        // Filled from XML by the game, by name, which C# and Rider can't see: so the fields can't be `readonly` or `const`,
        // nor the properties auto-properties, whose fields have other names.
        // ReSharper disable ConvertToConstant.Local, FieldCanBeMadeReadOnly.Local, ConvertToAutoProperty
#pragma warning disable CS0649
        private string moodThought;
        private string opinionThought;
#pragma warning restore CS0649
        private int defaultMoodLimit = LessRebuffSettings.Vanilla;
        private int defaultOpinionLimit = LessRebuffSettings.Vanilla;

        /// <summary>
        /// The <c>defName</c> of the mood thought the event gives, whose <see cref="RimWorld.ThoughtDef.stackLimit"/> the page
        /// sets: how many a colonist can have at once, from anyone. Null if it gives none.
        /// </summary>
        public string MoodThought => moodThought;

        /// <summary>
        /// The <c>defName</c> of the opinion thought the event gives, whose
        /// <see cref="RimWorld.ThoughtDef.stackLimitForSameOtherPawn"/> the page sets: how many a colonist can have about
        /// the same person. Null if it gives none.
        /// </summary>
        public string OpinionThought => opinionThought;

        /// <summary>
        /// The mood limit for a player who hasn't changed it: <see cref="LessRebuffSettings.Vanilla"/> (-1, the default)
        /// to follow the game, or 0 and up.
        /// </summary>
        public int DefaultMoodLimit => defaultMoodLimit;

        /// <summary>The opinion limit for a player who hasn't changed it, as <see cref="DefaultMoodLimit"/>.</summary>
        public int DefaultOpinionLimit => defaultOpinionLimit;
        // ReSharper restore ConvertToConstant.Local, FieldCanBeMadeReadOnly.Local, ConvertToAutoProperty
    }
}
