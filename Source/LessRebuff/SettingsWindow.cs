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
    /// The settings page (Options > Mod options > Less Rebuff): preset buttons, then a table with one row per romance
    /// event and its mood and opinion limits, whose rows scroll if they don't all fit. A change applies to the game at once.
    /// </summary>
    public static class SettingsWindow
    {
        private const float RowHeight = 30f;
        private const float ScrollbarWidth = 16f;
        internal const float ButtonSize = 24f;
        private const float NumberWidth = 40f;
        private const float EventColumnShare = 0.44f;

        /// <summary>
        /// Whether every one-line text fitted its space in the last <see cref="Draw"/>: the preset names, the column
        /// headers, the event names and the limits. One that doesn't, as a long translation might not, is cut short with
        /// "...", and its tooltip starts with the full text. The in-game tests check this.
        /// </summary>
        public static bool LastDrawFitted { get; private set; }

        /// <summary>
        /// Where the last <see cref="Draw"/> put the page's buttons, from the top left corner of its rect, for the in-game
        /// tests, which click them: the presets', in the order of <see cref="LessRebuffSettings.AllPresets"/>, then each
        /// event's [-] and [+] for mood, then for opinion (empty where it sets no such thought or the game has none). In
        /// rows that scroll, where the scrolled row is, which may be out of sight.
        /// </summary>
        internal static IReadOnlyList<Rect> LastButtons => lastButtons;

        private static readonly List<Rect> lastButtons = new List<Rect>();

        private static Vector2 scrollPosition;

        /// <summary>
        /// Texts already cut short, by text, width and font: the game's Truncate measures the text again for each
        /// character it removes, and the page is drawn several times a frame.
        /// </summary>
        private static readonly Dictionary<(string, float, GameFont), string> shortened = new Dictionary<(string, float, GameFont), string>();

        /// <summary>A limit as the page shows it: the number, "off" for 0, or "no limit" for a negative limit.</summary>
        public static string LimitText(int limit) => limit switch
        {
            < 0 => "LessRebuff_NoLimit".Translate().ToString(),
            0 => "LessRebuff_Off".Translate().ToString(),
            _ => limit.ToString(CultureInfo.InvariantCulture)
        };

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
            float room = inRect.height - listing.CurHeight - RowHeight - footnoteHeight;
            bool scrolls = events.Count * RowHeight > room;
            float tableWidth = scrolls ? listing.ColumnWidth - ScrollbarWidth : listing.ColumnWidth;

            Rect header = listing.GetRect(RowHeight);
            header.width = tableWidth;
            Columns(header, out Rect eventColumn, out Rect moodColumn, out Rect opinionColumn);
            Text.Anchor = TextAnchor.MiddleLeft;
            string eventHeader = "LessRebuff_ColumnEvent".Translate();
            if (!FittedLabel(eventColumn, eventHeader))
            {
                TooltipHandler.TipRegion(eventColumn, eventHeader);
            }
            HeaderWithTip(moodColumn, "LessRebuff_ColumnMood");
            HeaderWithTip(opinionColumn, "LessRebuff_ColumnOpinion");
            Text.Anchor = TextAnchor.UpperLeft;

            float numberWidth = NumberColumnWidth(moodColumn.width);

            if (!scrolls)
            {
                foreach (RomanceThought t in events)
                {
                    Rect row = listing.GetRect(RowHeight);
                    changed |= EventRow(row, t, settings, numberWidth, Vector2.zero);
                }
            }
            else
            {
                Rect outRect = listing.GetRect(Math.Max(RowHeight, room));
                Rect viewRect = new Rect(0f, 0f, tableWidth, events.Count * RowHeight);
                Widgets.BeginScrollView(outRect, ref scrollPosition, viewRect);
                // Where the rows are, from the page's corner, for LastButtons.
                Vector2 toPage = outRect.position - scrollPosition;
                for (int i = 0; i < events.Count; i++)
                {
                    Rect row = new Rect(0f, i * RowHeight, tableWidth, RowHeight);
                    changed |= EventRow(row, events[i], settings, numberWidth, toPage);
                }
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

        /// <summary>One event's row: its name, with its tooltip, and its mood and opinion limits.</summary>
        /// <returns>Whether a button changed a limit.</returns>
        private static bool EventRow(Rect row, RomanceThought t, LessRebuffSettings settings, float numberWidth, Vector2 toPage)
        {
            bool changed = false;
            Widgets.DrawHighlightIfMouseover(row);
            Columns(row, out Rect eventColumn, out Rect moodColumn, out Rect opinionColumn);
            Text.Anchor = TextAnchor.MiddleLeft;
            string eventName = t.Label;
            bool nameFits = FittedLabel(eventColumn, eventName);
            Text.Anchor = TextAnchor.UpperLeft;
            if (ShowsTip(eventColumn))
            {
                TooltipHandler.TipRegion(eventColumn, WithFullText(eventName, nameFits, EventTip(t)));
            }
            if (LimitCell(moodColumn, numberWidth, t.MoodDef, t.moodDefName, settings.MoodLimit(t), t.VanillaMoodLimit, toPage, out int mood))
            {
                settings.SetMoodLimit(t, mood);
                changed = true;
            }
            if (LimitCell(opinionColumn, numberWidth, t.OpinionDef, t.opinionDefName, settings.OpinionLimit(t), t.VanillaOpinionLimit, toPage, out int opinion))
            {
                settings.SetOpinionLimit(t, opinion);
                changed = true;
            }
            return changed;
        }

        /// <summary>The width of the mood column, and of the opinion column, on a page <paramref name="width"/> wide.</summary>
        internal static float LimitColumnWidth(float width) => (width - width * EventColumnShare) / 2f;

        /// <summary>
        /// The width of the limit's number between [-] and [+]: room for the widest limit text, "no limit" or "off", but
        /// never so much that the [+] button leaves the column. A longer text is cut short there, like any other.
        /// </summary>
        internal static float NumberColumnWidth(float limitColumnWidth) =>
            Math.Min(Math.Max(NumberWidth, Math.Max(Text.CalcSize(LimitText(-1)).x, Text.CalcSize(LimitText(0)).x) + 8f),
                Math.Max(0f, limitColumnWidth - 2f * ButtonSize));

        private static void Columns(Rect row, out Rect eventColumn, out Rect moodColumn, out Rect opinionColumn)
        {
            float eventWidth = row.width * EventColumnShare;
            float limitWidth = LimitColumnWidth(row.width);
            eventColumn = new Rect(row.x + 4f, row.y, eventWidth - 8f, row.height);
            moodColumn = new Rect(row.x + eventWidth, row.y, limitWidth, row.height);
            opinionColumn = new Rect(moodColumn.xMax, row.y, limitWidth, row.height);
        }

        /// <summary>
        /// Draws one limit as "[-] 3 [+] (vanilla 5)"; "not in this game" if the event names a thought the game doesn't
        /// have; or nothing if it sets no such thought. <paramref name="toPage"/> takes the cell to the page's corner.
        /// </summary>
        /// <returns>Whether a button changed the limit, which is then in <paramref name="newLimit"/>.</returns>
        private static bool LimitCell(Rect cell, float numberWidth, ThoughtDef thought, string thoughtName, int limit, int vanilla, Vector2 toPage, out int newLimit)
        {
            newLimit = limit;
            if (thought == null)
            {
                lastButtons.Add(default);
                lastButtons.Add(default);
                if (thoughtName == null)
                {
                    return false;
                }
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.MiddleLeft;
                string notInGame = "LessRebuff_NotInGame".Translate();
                if (!FittedLabel(cell, notInGame))
                {
                    TooltipHandler.TipRegion(cell, notInGame);
                }
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
                return false;
            }

            float buttonY = cell.y + (cell.height - ButtonSize) / 2f;
            Rect minus = new Rect(cell.x, buttonY, ButtonSize, ButtonSize);
            Rect number = new Rect(minus.xMax, cell.y, numberWidth, cell.height);
            Rect plus = new Rect(number.xMax, buttonY, ButtonSize, ButtonSize);
            Rect vanillaLabel = new Rect(plus.xMax + 8f, cell.y, Math.Max(0f, cell.xMax - plus.xMax - 8f), cell.height);
            lastButtons.Add(new Rect(minus.position + toPage, minus.size));
            lastButtons.Add(new Rect(plus.position + toPage, plus.size));

            // The game's own limit may be negative (no limit), set by another mod; StepLimit says where the page offers it.
            int down = LessRebuffSettings.StepLimit(limit, vanilla, -1);
            int up = LessRebuffSettings.StepLimit(limit, vanilla, 1);
            if (StepButton(minus, "-", down != limit))
            {
                newLimit = down;
            }
            if (StepButton(plus, "+", up != limit))
            {
                newLimit = up;
            }

            Text.Anchor = TextAnchor.MiddleCenter;
            string limitText = LimitText(limit);
            if (!FittedLabel(number, limitText))
            {
                TooltipHandler.TipRegion(number, limitText);
            }
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = Color.gray;
            string vanillaText = "LessRebuff_Vanilla".Translate(LimitText(vanilla));
            if (!FittedLabel(vanillaLabel, vanillaText))
            {
                TooltipHandler.TipRegion(vanillaLabel, vanillaText);
            }
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            return newLimit != limit;
        }

        /// <summary>
        /// A [-] or [+] button, which is inactive where it can't change the limit. The game's own button, given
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
        /// A limit column's header, with a tooltip of its description, which starts with the full header if that was cut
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
        /// An event's tooltip: its description, a blank line, then its mood and opinion thoughts as the game defines them.
        /// A thought that is missing, or whose first stage is, gets no line. With no description, the thoughts' lines
        /// start it.
        /// </summary>
        public static string EventTip(RomanceThought t)
        {
            ArgumentNullException.ThrowIfNull(t);
            StringBuilder tip = new StringBuilder(t.Description ?? "");
            string separator = tip.Length > 0 ? "\n\n" : "";
            // RimWorld runs in en-US, which writes these numbers as the invariant culture does.
            ThoughtStage mood = FirstStage(t.MoodDef);
            if (mood != null)
            {
                tip.Append(separator).Append("LessRebuff_MoodTip".Translate(StageLabel(mood.label), mood.baseMoodEffect.ToString("0.#", CultureInfo.InvariantCulture), t.MoodDef.durationDays.ToString("0.#", CultureInfo.InvariantCulture)));
                separator = "\n";
            }
            ThoughtStage opinion = FirstStage(t.OpinionDef);
            if (opinion != null)
            {
                // The Social tab shows a stage's `labelSocial` when it has one.
                tip.Append(separator).Append("LessRebuff_OpinionTip".Translate(StageLabel(opinion.labelSocial ?? opinion.label), opinion.baseOpinionOffset.ToString("0.#", CultureInfo.InvariantCulture), t.OpinionDef.durationDays.ToString("0.#", CultureInfo.InvariantCulture)));
            }
            return tip.ToString();
        }

        /// <summary>
        /// The stage colonists get: a memory thought's first, unless code forces another. Null if the thought is missing or
        /// its first stage is null, which the game allows (a colonist with such a thought gets no effect from it).
        /// </summary>
        private static ThoughtStage FirstStage(ThoughtDef def) => def == null || def.stages.NullOrEmpty() ? null : def.stages[0];

        /// <summary>
        /// A label's placeholders for the people involved: <c>{0}</c> in a label, named ones such as <c>{OTHERPAWN_labelShort}</c>
        /// in a <c>labelSocial</c>.
        /// </summary>
        private static readonly Regex Placeholder = new Regex(@"\{[^{}]*\}");

        /// <summary>A thought's label, such as "rebuffed by ...", with "..." for each person.</summary>
        private static string StageLabel(string label) => Placeholder.Replace(label ?? "", "...");
    }
}
