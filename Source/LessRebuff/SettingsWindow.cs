using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RimWorld;
using UnityEngine;
using Verse;

namespace LessRebuff
{
    /// <summary>
    /// The settings page (Options > Mod options > Less Rebuff (Configurable)): preset buttons, then a table with a
    /// block for each romance event: its name, beside a row for its mood penalty and one for its opinion penalty, each
    /// with how many of it a colonist can have at once, how strong it is and how long it lasts. The rows scroll if they
    /// don't all fit. A change applies to the game at once.
    /// </summary>
    public static class SettingsWindow
    {
        private const float HeaderHeight = 28f;
        private const float RowHeight = 26f;
        private const float BlockGap = 4f;
        internal const float ButtonSize = 24f;
        private const float NumberWidth = 40f;
        private const float ValueGap = 8f;
        private const float EventColumnShare = 0.37f;
        private const float SideColumnShare = 0.2f;

        /// <summary>The columns of values, in the page's order, which <see cref="LastButtons"/> and <see cref="CellTip"/> follow.</summary>
        internal const int Limit = 0, Strength = 1, Duration = 2;

        private const int ValueColumns = 3;

        /// <summary>
        /// Whether every one-line text fitted its space in the last <see cref="Draw"/>: the preset names, the column
        /// headers, the event and row names and the values. One that doesn't, as a long translation might not, is cut short
        /// with "...", and its tooltip starts with the full text. The in-game tests check this.
        /// </summary>
        public static bool LastDrawFitted { get; private set; }

        /// <summary>
        /// Whether the rows scrolled in the last <see cref="Draw"/>, as they do when they don't all fit. The in-game tests
        /// check this.
        /// </summary>
        internal static bool LastDrawScrolled { get; private set; }

        /// <summary>
        /// Where the last <see cref="Draw"/> put the page's buttons, from the top left corner of its rect, for the in-game
        /// tests, which click them: the presets', in the order of <see cref="LessRebuffSettings.AllPresets"/>, then for each
        /// event, [-] and [+] for its limit, strength and duration, for mood, then for opinion. Each is empty where the
        /// page has none: where the event sets no such thought or the game has none, and for a duration another value sets.
        /// In rows that scroll, where the scrolled row is, which may be out of sight.
        /// </summary>
        internal static IReadOnlyList<Rect> LastButtons => lastButtons;

        private static readonly List<Rect> lastButtons = new List<Rect>();

        private static Vector2 scrollPosition;

        /// <summary>
        /// Texts already cut short, by text, width and font: the game's Truncate measures the text again for each
        /// character it removes, and the page is drawn several times a frame.
        /// </summary>
        private static readonly Dictionary<(string, float, GameFont), string> shortened = new Dictionary<(string, float, GameFont), string>();

        // The percentages as the page shows them, made from the language's format, which they are kept with: the page
        // draws two dozen several times a frame.
        private static readonly Dictionary<int, string> percentTexts = new Dictionary<int, string>();
        private static string percentFormat;

        /// <summary>A limit as the page shows it: the number, "off" for 0, or "no limit" for a negative limit.</summary>
        public static string LimitText(int limit) => limit switch
        {
            < 0 => "LessRebuff_NoLimit".Translate().ToString(),
            0 => "LessRebuff_Off".Translate().ToString(),
            _ => limit.ToString(CultureInfo.InvariantCulture)
        };

        /// <summary>A strength or duration as the page shows it, such as "50%".</summary>
        public static string PercentText(int percent)
        {
            string format = "LessRebuff_Percent".Translate();
            if (format != percentFormat)
            {
                percentTexts.Clear();
                percentFormat = format;
            }
            if (!percentTexts.TryGetValue(percent, out string text))
            {
                text = format.Replace("{0}", percent.ToString(CultureInfo.InvariantCulture));
                percentTexts[percent] = text;
            }
            return text;
        }

        /// <summary>
        /// Draws the page in <paramref name="inRect"/>, then puts back the caller's text alignment, color, font and word wrap.
        /// </summary>
        /// <returns>The height the page used, which the in-game tests compare with the window's.</returns>
        public static float Draw(Rect inRect, LessRebuffSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            // The page draws from the game's defaults, and it and the game's widgets set the text alignment, color, font
            // and word wrap as they go. Whatever the caller had set is put back afterward, also if anything throws: the game's
            // window catches the exception, but would leave the page's settings for everything it draws next.
            TextAnchor anchor = Text.Anchor;
            Color color = GUI.color;
            GameFont font = Text.Font;
            bool wrap = Text.WordWrap;
            try
            {
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                Text.WordWrap = true;
                return DrawPage(inRect, settings);
            }
            finally
            {
                Text.Anchor = anchor;
                GUI.color = color;
                Text.Font = font;
                Text.WordWrap = wrap;
            }
        }

        private static float DrawPage(Rect inRect, LessRebuffSettings settings)
        {
            RomanceThoughts.FindDefs();
            LastDrawFitted = true;
            lastButtons.Clear();
            bool changed = false;
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);

            listing.Label("LessRebuff_Intro".Translate());
            listing.Gap(6f);

            // The game draws the page several times a frame, so a tooltip is built only when the game would take it: for
            // the cell under the mouse, while the page is painted (see ShowsTip). Building all of them each time was most
            // of the page's work.
            Rect presetRow = listing.GetRect(32f);
            IReadOnlyList<LessRebuffSettings.Preset> presets = LessRebuffSettings.AllPresets;
            const float gap = 10f;
            float buttonWidth = (presetRow.width - gap * (presets.Count - 1)) / presets.Count;
            for (int p = 0; p < presets.Count; p++)
            {
                Rect button = new Rect(presetRow.x + p * (buttonWidth + gap), presetRow.y, buttonWidth, presetRow.height);
                string key = PresetKey(presets[p]);
                string name = key.Translate();
                lastButtons.Add(button);
                if (Widgets.ButtonText(button, Fitted(name, button.width - 12f, out bool fits)))
                {
                    settings.ApplyPreset(presets[p]);
                    changed = true;
                }
                if (ShowsTip(button))
                {
                    TooltipHandler.TipRegion(button, WithFullText(name, fits, (key + "_Desc").Translate()));
                }
            }
            LessRebuffSettings.Preset? current = settings.CurrentPreset();
            listing.Gap(4f);
            listing.Label("LessRebuff_Current".Translate(current.HasValue ? PresetKey(current.Value).Translate() : "LessRebuff_Custom".Translate()));
            listing.GapLine();

            // The rows scroll if they don't all fit between the header and the footnote, with room left for the scrollbar.
            IReadOnlyList<RomanceThought> events = RomanceThoughts.All;
            string footnote = "LessRebuff_Footnote".Translate();
            float footnoteHeight = 12f + Text.CalcHeight(footnote, listing.ColumnWidth) + listing.verticalSpacing;
            float room = inRect.height - listing.CurHeight - HeaderHeight - footnoteHeight;
            float rowsHeight = RowsHeight(events);
            bool scrolls = rowsHeight > room;
            LastDrawScrolled = scrolls;
            Table table = new Table(scrolls ? listing.ColumnWidth - GenUI.ScrollBarWidth : listing.ColumnWidth);

            Rect header = listing.GetRect(HeaderHeight);
            Text.Anchor = TextAnchor.MiddleLeft;
            Rect eventHeader = table.EventCell(header);
            string eventText = "LessRebuff_ColumnEvent".Translate();
            if (!FittedLabel(eventHeader, eventText))
            {
                TooltipHandler.TipRegion(eventHeader, eventText);
            }
            HeaderWithTip(table.ValueCell(header, Limit), "LessRebuff_ColumnLimit");
            HeaderWithTip(table.ValueCell(header, Strength), "LessRebuff_ColumnStrength");
            HeaderWithTip(table.ValueCell(header, Duration), "LessRebuff_ColumnDuration");
            Text.Anchor = TextAnchor.UpperLeft;

            float numberWidth = NumberColumnWidth(table.ValueWidth);
            if (!scrolls)
            {
                changed |= EventBlocks(listing.GetRect(rowsHeight).position, table, events, settings, numberWidth, Vector2.zero);
            }
            else
            {
                Rect outRect = listing.GetRect(Math.Max(RowHeight, room));
                // Kept within the rows, which may have become fewer, or the space taller, since the last draw.
                scrollPosition.y = Mathf.Clamp(scrollPosition.y, 0f, Math.Max(0f, rowsHeight - outRect.height));
                Widgets.BeginScrollView(outRect, ref scrollPosition, new Rect(0f, 0f, table.Width, rowsHeight));
                // Where the rows are, from the page's corner, for LastButtons.
                changed |= EventBlocks(Vector2.zero, table, events, settings, numberWidth, outRect.position - scrollPosition);
                Widgets.EndScrollView();
            }

            listing.GapLine();
            GUI.color = Color.gray;
            listing.Label(footnote);
            GUI.color = Color.white;

            float used = listing.CurHeight;
            listing.End();
            if (changed)
            {
                RomanceThoughts.Apply(settings);
            }
            return used;
        }

        private static string PresetKey(LessRebuffSettings.Preset preset) => "LessRebuff_Preset_" + preset;

        // An event's rows: one for each thought it names, which the game may not have.
        private static int Rows(RomanceThought t) => Math.Max(1, (t.moodDefName != null ? 1 : 0) + (t.opinionDefName != null ? 1 : 0));

        // The height of the events' blocks, one under the other with a gap between.
        private static float RowsHeight(IReadOnlyList<RomanceThought> events)
        {
            float height = 0f;
            for (int i = 0; i < events.Count; i++)
            {
                height += (i > 0 ? BlockGap : 0f) + Rows(events[i]) * RowHeight;
            }
            return height;
        }

        /// <summary>Draws each event's block, from <paramref name="origin"/> down.</summary>
        /// <returns>Whether a button changed a value.</returns>
        private static bool EventBlocks(Vector2 origin, Table table, IReadOnlyList<RomanceThought> events, LessRebuffSettings settings, float numberWidth, Vector2 toPage)
        {
            bool changed = false;
            float y = origin.y;
            for (int i = 0; i < events.Count; i++)
            {
                Rect block = new Rect(origin.x, y, table.Width, Rows(events[i]) * RowHeight);
                changed |= EventBlock(block, i % 2 == 1, table, events[i], settings, numberWidth, toPage);
                y = block.yMax + BlockGap;
            }
            return changed;
        }

        /// <summary>
        /// One event's block: its name, with its tooltip, beside a row for its mood penalty and one for its opinion penalty,
        /// each left out where the event sets no such thought. Every other block is shaded, to tell them apart.
        /// </summary>
        private static bool EventBlock(Rect block, bool shaded, Table table, RomanceThought t, LessRebuffSettings settings, float numberWidth, Vector2 toPage)
        {
            if (shaded)
            {
                Widgets.DrawLightHighlight(block);
            }
            Rect name = table.EventCell(block);
            Text.Anchor = TextAnchor.MiddleLeft;
            string label = t.Label;
            bool fits = FittedLabel(name, label);
            Text.Anchor = TextAnchor.UpperLeft;
            if (ShowsTip(name))
            {
                TooltipHandler.TipRegion(name, WithFullText(label, fits, EventTip(t)));
            }

            bool changed = false;
            float y = block.y;
            for (int side = 0; side < 2; side++)
            {
                bool opinion = side == 1;
                if ((opinion ? t.opinionDefName : t.moodDefName) == null)
                {
                    AddNoButtons(2 * ValueColumns);
                    continue;
                }
                changed |= PenaltyRow(new Rect(block.x, y, block.width, RowHeight), table, t, opinion, settings, numberWidth, toPage);
                y += RowHeight;
            }
            return changed;
        }

        /// <summary>
        /// One penalty's row: its name, then its limit, strength and duration, or "not in this game" where the game lacks
        /// the thought the event names. While the penalty is off (see <see cref="PenaltyOff"/>), an opinion strength does
        /// nothing, and is dimmed, with inactive buttons; a mood strength and a duration still apply to the penalties
        /// colonists have. A limit that the thought's other limit of 0 turns off is dimmed, its buttons still active.
        /// </summary>
        /// <returns>Whether a button changed a value.</returns>
        private static bool PenaltyRow(Rect row, Table table, RomanceThought t, bool opinion, LessRebuffSettings settings, float numberWidth, Vector2 toPage)
        {
            Widgets.DrawHighlightIfMouseover(table.SideAndValues(row));
            Rect side = table.SideCell(row);
            Text.Anchor = TextAnchor.MiddleLeft;
            string sideName = (opinion ? "LessRebuff_RowOpinion" : "LessRebuff_RowMood").Translate();
            if (!FittedLabel(side, sideName))
            {
                TooltipHandler.TipRegion(side, sideName);
            }
            Text.Anchor = TextAnchor.UpperLeft;

            if ((opinion ? t.OpinionDef : t.MoodDef) == null)
            {
                AddNoButtons(2 * ValueColumns);
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.MiddleLeft;
                Rect cells = table.ValueCells(row);
                string notInGame = "LessRebuff_NotInGame".Translate();
                if (!FittedLabel(cells, notInGame))
                {
                    TooltipHandler.TipRegion(cells, notInGame);
                }
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
                return false;
            }

            bool changed = false;
            // The game's own limit may be negative (no limit), set by another mod; StepLimit says where the page offers it.
            int limit = opinion ? settings.OpinionLimit(t) : settings.MoodLimit(t);
            int vanilla = opinion ? t.VanillaOpinionLimit : t.VanillaMoodLimit;
            int fallback = opinion ? t.DefaultOpinionLimit : t.DefaultMoodLimit;
            int step = DrawValue(table.ValueCell(row, Limit), numberWidth, LimitText(limit), limit != vanilla, LessRebuffSettings.StepLimit(limit, vanilla, fallback, -1) != limit,
                LessRebuffSettings.StepLimit(limit, vanilla, fallback, 1) != limit, limit != 0 && PenaltyOff(t, settings, opinion), toPage, t, settings, opinion, Limit);
            if (step != 0)
            {
                int newLimit = LessRebuffSettings.StepLimit(limit, vanilla, fallback, step);
                if (opinion)
                {
                    settings.SetOpinionLimit(t, newLimit);
                }
                else
                {
                    settings.SetMoodLimit(t, newLimit);
                }
                changed = true;
            }

            int strength = opinion ? settings.OpinionStrength(t) : settings.MoodStrength(t);
            step = PercentValue(table.ValueCell(row, Strength), numberWidth, strength, ValueApplies(t, settings, opinion, Strength), toPage, t, settings, opinion, Strength);
            if (step != 0)
            {
                if (opinion)
                {
                    settings.SetOpinionStrength(t, LessRebuffSettings.StepPercent(strength, step));
                }
                else
                {
                    settings.SetMoodStrength(t, LessRebuffSettings.StepPercent(strength, step));
                }
                changed = true;
            }

            Rect durationCell = table.ValueCell(row, Duration);
            if (!(opinion ? t.SetsOpinionDuration : t.SetsMoodDuration))
            {
                // Another penalty on the page, given by the same thought, sets its duration.
                AddNoButtons(2);
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.MiddleCenter;
                string shared = "LessRebuff_DurationShared".Translate();
                bool sharedFits = FittedLabel(new Rect(durationCell.x, durationCell.y, 2f * ButtonSize + numberWidth, durationCell.height), shared);
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
                if (ShowsTip(durationCell))
                {
                    TooltipHandler.TipRegion(durationCell, WithFullText(shared, sharedFits, CellTip(t, settings, opinion, Duration)));
                }
                return changed;
            }
            int duration = opinion ? settings.OpinionDuration(t) : settings.MoodDuration(t);
            step = PercentValue(durationCell, numberWidth, duration, ValueApplies(t, settings, opinion, Duration), toPage, t, settings, opinion, Duration);
            if (step != 0)
            {
                if (opinion)
                {
                    settings.SetOpinionDuration(t, LessRebuffSettings.StepPercent(duration, step));
                }
                else
                {
                    settings.SetMoodDuration(t, LessRebuffSettings.StepPercent(duration, step));
                }
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Whether a colonist keeps none of the penalty's new ones: its limit is 0, or the thought's other limit is, as the
        /// game keeps a memory only while both its limits allow it. That is the limit of another penalty on the page, where
        /// the thought also gives one, or else the thought's own, as the game or another mod sets it.
        /// </summary>
        internal static bool PenaltyOff(RomanceThought t, LessRebuffSettings settings, bool opinion)
        {
            if ((opinion ? settings.OpinionLimit(t) : settings.MoodLimit(t)) == 0)
            {
                return true;
            }
            RomanceThought other = opinion ? t.OpinionThoughtAlsoMoodOf : t.MoodThoughtAlsoOpinionOf;
            if (other != null)
            {
                return (opinion ? settings.MoodLimit(other) : settings.OpinionLimit(other)) == 0;
            }
            return OwnOtherLimit(opinion ? t.OpinionDef : t.MoodDef, opinion) == 0;
        }

        // The thought's other limit, which no penalty on the page sets: for an opinion thought, how many of it a colonist
        // can have from anyone (`stackLimit`); for a mood thought, about the same person (`stackLimitForSameOtherPawn`).
        // Null where the game has no such thought.
        private static int? OwnOtherLimit(ThoughtDef def, bool opinion) => def == null ? null : opinion ? def.stackLimit : def.stackLimitForSameOtherPawn;

        // Whether the game counts the per-person limit for each stage of the thought on its own: it does unless the stages
        // stack, and it shows only where the thought has more than one.
        private static bool CountsStagesApart(ThoughtDef def) => !def.stagesStack && def.stages != null && def.stages.Count(stage => stage != null) > 1;

        /// <summary>
        /// Whether a strength or duration changes anything: all do but the opinion strength of a penalty that is off, as
        /// each opinion penalty keeps the strength it started with. The game reads a mood strength, and a duration, from
        /// the thought each time, so they still apply to the penalties colonists have.
        /// </summary>
        internal static bool ValueApplies(RomanceThought t, LessRebuffSettings settings, bool opinion, int column) =>
            !(opinion && column == Strength && PenaltyOff(t, settings, opinion));

        // A strength or duration, which [-] and [+] step as LessRebuffSettings.StepPercent does, and which is dimmed, with
        // inactive buttons, where it changes nothing.
        private static int PercentValue(Rect cell, float numberWidth, int percent, bool applies, Vector2 toPage, RomanceThought t, LessRebuffSettings settings, bool opinion, int column) =>
            DrawValue(cell, numberWidth, PercentText(percent), percent != LessRebuffSettings.DefaultPercent, applies && LessRebuffSettings.StepPercent(percent, -1) != percent,
                applies && LessRebuffSettings.StepPercent(percent, 1) != percent, !applies, toPage, t, settings, opinion, column);

        /// <summary>
        /// Draws a value as "[-] 50% [+]": white where it differs from the game's own and gray where it doesn't, or dimmed
        /// where it doesn't apply now, with inactive buttons where they can't change it. Its tooltip (see
        /// <see cref="CellTip"/>) starts with the full value if that was cut short. <paramref name="toPage"/> takes the cell
        /// to the page's corner, for <see cref="LastButtons"/>.
        /// </summary>
        /// <returns>-1 if [-] was clicked, 1 if [+] was, or 0.</returns>
        private static int DrawValue(Rect cell, float numberWidth, string text, bool differs, bool canDown, bool canUp, bool dimmed, Vector2 toPage,
            RomanceThought t, LessRebuffSettings settings, bool opinion, int column)
        {
            float buttonY = cell.y + (cell.height - ButtonSize) / 2f;
            Rect minus = new Rect(cell.x, buttonY, ButtonSize, ButtonSize);
            Rect number = new Rect(minus.xMax, cell.y, numberWidth, cell.height);
            Rect plus = new Rect(number.xMax, buttonY, ButtonSize, ButtonSize);
            lastButtons.Add(new Rect(minus.position + toPage, minus.size));
            lastButtons.Add(new Rect(plus.position + toPage, plus.size));

            int step = 0;
            if (StepButton(minus, "-", canDown))
            {
                step = -1;
            }
            if (StepButton(plus, "+", canUp))
            {
                step = 1;
            }

            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = dimmed ? Widgets.InactiveColor : differs ? Color.white : Color.gray;
            bool fits = FittedLabel(number, text);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            if (ShowsTip(cell))
            {
                string tip = CellTip(t, settings, opinion, column);
                if (tip != null || !fits)
                {
                    TooltipHandler.TipRegion(cell, tip == null ? text : WithFullText(text, fits, tip));
                }
            }
            return step;
        }

        private static void AddNoButtons(int count)
        {
            for (int i = 0; i < count; i++)
            {
                lastButtons.Add(default);
            }
        }

        /// <summary>
        /// A value's tooltip on the page: for a limit, the game's own; where another penalty on the page comes from the same
        /// thought, that both limits apply to it, or else where the thought's own other limit is 0, that it keeps none; and
        /// for an opinion limit whose thought's stages don't stack, that it counts each stage on its own. For a strength,
        /// the penalty's effect with the settings and in the game, from the thought's first stage, the only one the game's
        /// own romance thoughts have, saying so where the thought has more, and for an opinion penalty that isn't whole,
        /// that the game rounds it; for a duration, how many days it lasts, likewise, or why the page has none where
        /// another penalty sets it. While the penalty is off, a strength's and a duration's say what they still apply to,
        /// also a strength's whose thought's first stage is null, which has no effect to give. Null where the event's
        /// thought is missing, or where that first stage is null and the penalty isn't off.
        /// </summary>
        internal static string CellTip(RomanceThought t, LessRebuffSettings settings, bool opinion, int column)
        {
            ThoughtDef def = opinion ? t.OpinionDef : t.MoodDef;
            if (def == null)
            {
                return null;
            }
            string tip;
            switch (column)
            {
                case Limit:
                    tip = "LessRebuff_LimitTip".Translate(LimitText(opinion ? t.VanillaOpinionLimit : t.VanillaMoodLimit));
                    RomanceThought other = opinion ? t.OpinionThoughtAlsoMoodOf : t.MoodThoughtAlsoOpinionOf;
                    if (other != null)
                    {
                        tip += "\n\n" + (opinion ? "LessRebuff_LimitSharedMood_Desc" : "LessRebuff_LimitSharedOpinion_Desc").Translate(other.Label);
                    }
                    else if (OwnOtherLimit(def, opinion) == 0)
                    {
                        tip += "\n\n" + (opinion ? "LessRebuff_ThoughtOffAnyone_Desc" : "LessRebuff_ThoughtOffPerPerson_Desc").Translate();
                    }
                    if (opinion && CountsStagesApart(def))
                    {
                        tip += "\n\n" + "LessRebuff_LimitPerStage_Desc".Translate();
                    }
                    return tip;
                case Strength:
                    ThoughtStage first = FirstStage(def);
                    if (first == null)
                    {
                        // No effect to give, but while the penalty is off, the tooltip still says what the strength does.
                        tip = null;
                        break;
                    }
                    float game = t.VanillaValue(first, opinion);
                    int strength = opinion ? settings.OpinionStrength(t) : settings.MoodStrength(t);
                    float scaled = RomanceThoughts.Scaled(game, strength);
                    tip = (opinion ? "LessRebuff_OpinionStrengthTip" : "LessRebuff_MoodStrengthTip").Translate(Number(scaled), Number(game));
                    int stages = def.stages.Count(stage => stage != null);
                    if (stages > 1)
                    {
                        tip += "\n\n" + "LessRebuff_FirstStage_Desc".Translate(stages);
                    }
                    if (opinion && !Mathf.Approximately(scaled, Mathf.Round(scaled)))
                    {
                        tip += "\n\n" + "LessRebuff_OpinionRounded_Desc".Translate();
                    }
                    break;
                default:
                    if (!(opinion ? t.SetsOpinionDuration : t.SetsMoodDuration))
                    {
                        return "LessRebuff_DurationShared_Desc".Translate();
                    }
                    float days = opinion ? t.VanillaOpinionDays : t.VanillaMoodDays;
                    int duration = opinion ? settings.OpinionDuration(t) : settings.MoodDuration(t);
                    tip = "LessRebuff_DurationTip".Translate(Number(RomanceThoughts.Scaled(days, duration)), Number(days));
                    break;
            }
            if (!PenaltyOff(t, settings, opinion))
            {
                return tip;
            }
            string off = (ValueApplies(t, settings, opinion, column) ? "LessRebuff_OffExisting" : "LessRebuff_OffNothing").Translate();
            return tip == null ? off : tip + "\n\n" + off;
        }

        /// <summary>The width of each value's column, on a page <paramref name="width"/> wide.</summary>
        internal static float ValueColumnWidth(float width) => width * (1f - EventColumnShare - SideColumnShare) / ValueColumns;

        /// <summary>
        /// The width of a value between [-] and [+]: room for the widest a value can be, "no limit", "off" or the highest
        /// percentage, but never so much that the [+] button comes closer than 8 pixels to the next column. A longer text is
        /// cut short there, like any other.
        /// </summary>
        internal static float NumberColumnWidth(float valueColumnWidth)
        {
            float widest = Math.Max(Math.Max(Text.CalcSize(LimitText(-1)).x, Text.CalcSize(LimitText(0)).x), Text.CalcSize(PercentText(LessRebuffSettings.HighestPercent)).x);
            return Math.Min(Math.Max(NumberWidth, widest + 8f), Math.Max(0f, valueColumnWidth - 2f * ButtonSize - ValueGap));
        }

        /// <summary>
        /// Where the table's columns are across: the event's name, the penalty's name, then its three values. A text column
        /// keeps 4 pixels from each side, so a text cut short doesn't run into the next column.
        /// </summary>
        private readonly struct Table
        {
            private readonly float eventWidth, sideWidth;

            public Table(float width)
            {
                Width = width;
                eventWidth = width * EventColumnShare;
                sideWidth = width * SideColumnShare;
                ValueWidth = ValueColumnWidth(width);
            }

            public float Width { get; }

            public float ValueWidth { get; }

            public Rect EventCell(Rect row) => new Rect(row.x + 4f, row.y, eventWidth - 8f, row.height);

            public Rect SideCell(Rect row) => new Rect(row.x + eventWidth + 4f, row.y, sideWidth - 8f, row.height);

            public Rect ValueCell(Rect row, int column) => new Rect(row.x + eventWidth + sideWidth + column * ValueWidth, row.y, ValueWidth, row.height);

            public Rect ValueCells(Rect row) => new Rect(row.x + eventWidth + sideWidth, row.y, ValueColumns * ValueWidth, row.height);

            public Rect SideAndValues(Rect row) => new Rect(row.x + eventWidth, row.y, Width - eventWidth, row.height);
        }

        /// <summary>
        /// A [-] or [+] button, which is inactive where it can't change its value. The game's own button, given
        /// active: false, only ignores the click: it still looks, lights up and sounds like an active one. So an inactive
        /// one is drawn here instead, dimmed with the color of the game's disabled checkboxes, without any response to
        /// the mouse.
        /// </summary>
        private static bool StepButton(Rect rect, string label, bool active)
        {
            if (active)
            {
                return Widgets.ButtonText(rect, label);
            }
            Color color = GUI.color;
            TextAnchor anchor = Text.Anchor;
            GUI.color = Widgets.InactiveColor;
            Widgets.DrawAtlas(rect, Widgets.ButtonBGAtlas);
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(rect, label);
            Text.Anchor = anchor;
            GUI.color = color;
            return false;
        }

        /// <summary>
        /// The text, or if it is wider than <paramref name="width"/> in the current font, as a long translation might be,
        /// the text cut short with "...". Then <see cref="LastDrawFitted"/> is false.
        /// </summary>
        private static string Fitted(string text, float width, out bool fits)
        {
            fits = Text.CalcSize(text).x <= width;
            if (fits)
            {
                return text;
            }
            LastDrawFitted = false;
            (string, float, GameFont) key = (text, width, Text.Font);
            if (!shortened.TryGetValue(key, out string result))
            {
                // Only a few texts are ever cut short, but a new language brings new ones.
                if (shortened.Count >= 100)
                {
                    shortened.Clear();
                }
                result = text.Truncate(width);
                // The game's Truncate keeps "..." however little room there is; with less room than that, draw nothing.
                if (Text.CalcSize(result).x > width)
                {
                    result = "";
                }
                shortened[key] = result;
            }
            return result;
        }

        /// <summary>Draws a one-line text, cut short as <see cref="Fitted"/> does.</summary>
        /// <returns>Whether it fitted, so a caller can put the full text in the tooltip if it didn't.</returns>
        private static bool FittedLabel(Rect rect, string text)
        {
            // Without word wrap, as the game's one-line buttons draw their labels: a text that measures as fitting can't
            // then break onto a second line at the very edge of its space.
            string fitted = Fitted(text, rect.width, out bool fits);
            bool wrap = Text.WordWrap;
            Text.WordWrap = false;
            Widgets.Label(rect, fitted);
            Text.WordWrap = wrap;
            return fits;
        }

        /// <summary>
        /// A value column's header, with a tooltip of its description, which starts with the full header if that was cut
        /// short. It keeps 8 pixels from the next column, so a header cut short doesn't run into it.
        /// </summary>
        private static void HeaderWithTip(Rect rect, string key)
        {
            string header = key.Translate();
            bool fits = FittedLabel(new Rect(rect.x, rect.y, rect.width - 8f, rect.height), header);
            if (ShowsTip(rect))
            {
                TooltipHandler.TipRegion(rect, WithFullText(header, fits, (key + "_Desc").Translate()));
            }
        }

        /// <summary>
        /// Whether TooltipHandler.TipRegion would take a tooltip for the rect now: while the page is painted, not on a
        /// layout or input event, and with the mouse over the rect or the debug view that shows every tooltip's edges on.
        /// The page builds a tooltip's text only then.
        /// </summary>
        private static bool ShowsTip(Rect rect) =>
            Event.current.type == EventType.Repaint && (Mouse.IsOver(rect) || DebugViewSettings.drawTooltipEdges);

        /// <summary>A tooltip: the description, after the full text of its label and a blank line if that was cut short.</summary>
        private static string WithFullText(string label, bool fits, string description) => fits ? description : label + "\n\n" + description;

        /// <summary>
        /// An event's tooltip: its description, a blank line, then its mood and opinion thoughts as the game defines them,
        /// with the game's own values, whatever the settings make of them. A thought that is missing, or whose first stage
        /// is, gets no line. With no description, the thoughts' lines start it.
        /// </summary>
        public static string EventTip(RomanceThought t)
        {
            ArgumentNullException.ThrowIfNull(t);
            StringBuilder tip = new StringBuilder(t.Description ?? "");
            string separator = tip.Length > 0 ? "\n\n" : "";
            ThoughtStage mood = FirstStage(t.MoodDef);
            if (mood != null)
            {
                tip.Append(separator).Append("LessRebuff_MoodTip".Translate(StageLabel(mood.label), Number(t.VanillaValue(mood, false)), Number(t.VanillaMoodDays)));
                separator = "\n";
            }
            ThoughtStage opinion = FirstStage(t.OpinionDef);
            if (opinion != null)
            {
                // The Social tab shows a stage's `labelSocial` when it has one.
                tip.Append(separator).Append("LessRebuff_OpinionTip".Translate(StageLabel(opinion.labelSocial ?? opinion.label),
                    Number(t.VanillaValue(opinion, true)), Number(t.VanillaOpinionDays)));
            }
            return tip.ToString();
        }

        /// <summary>
        /// The stage colonists get: a memory thought's first, unless code forces another. Null if the thought is missing or
        /// its first stage is null, which the game allows (a colonist with such a thought gets no effect from it).
        /// </summary>
        private static ThoughtStage FirstStage(ThoughtDef def) => def == null || def.stages.NullOrEmpty() ? null : def.stages[0];

        // A value in a tooltip. RimWorld runs in en-US, which writes these numbers as the invariant culture does.
        private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>
        /// A label's placeholders for the people involved: <c>{0}</c> in a label, named ones such as <c>{OTHERPAWN_labelShort}</c>
        /// in a <c>labelSocial</c>.
        /// </summary>
        private static readonly Regex Placeholder = new Regex(@"\{[^{}]*\}");

        /// <summary>A label, such as "rebuffed by ...", with "..." for each person.</summary>
        private static string StageLabel(string label) => Placeholder.Replace(label ?? "", "...");
    }
}
