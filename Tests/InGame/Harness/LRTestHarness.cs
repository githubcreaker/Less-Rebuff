using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using LessRebuff;
using RimWorld;
using UnityEngine;
using Verse;
using EngineInput = UnityEngine.InputSystem.InputSystem;
using EngineMouse = UnityEngine.InputSystem.Mouse;

namespace LRTest
{
    /// <summary>
    /// In-game tests for Less Rebuff. Inert unless the game is started with -lrtest=main, reload, language, addon,
    /// addon-off, addon-on or addon-language. main starts with no settings file and leaves one for reload, which checks
    /// that the game applied it at startup. language checks the same after a change of language, which makes the game
    /// load all its defs again (see <see cref="LRLanguageSwitch"/>). The add-on scenarios run with the test add-on
    /// (Tests/InGame/AddOn), which declares events of its own and changes one of the mod's, then without it, then with
    /// it again, and last with it after a change of language: the add-on's settings must come back (see <see
    /// cref="AddOnChecks"/>).
    /// Each check is logged as "[LRTEST] PASS ..." or, as a warning, "[LRTEST] FAIL ...", then one "[LRTEST] RESULT"
    /// line, and the game quits. Started with -Headless, the game draws no UI, so main skips the settings window
    /// checks, and addon the page checks with the add-on's events and dev mode's hot reload, which waits for its
    /// loading screen.
    /// </summary>
    public class LRTestComponent : GameComponent
    {
        private const string P = "[LRTEST] ";

        // Less Rebuff's own events, which come first in RomanceThoughts.All, with their names in English.
        private static readonly string[] BuiltIns = { "Rebuffed", "HadToRebuff", "BrokeUp", "CheatedOn", "Divorced", "ProposalRejected" };
        private static readonly string[] BuiltInLabels =
        {
            "Failed to romance someone", "Someone failed to romance me", "Someone broke up with me", "Someone cheated on me",
            "Someone divorced me", "Someone rejected my marriage proposal"
        };
        // The game's own limits in RimWorld 1.7, indexed like BuiltIns.
        private static readonly int[] VanillaMood = { 5, 5, 2, 2, 2, 5 };
        private static readonly int[] VanillaOpinion = { 5, 5, 1, 1, 1, 1 };
        // The game's own values in RimWorld 1.7, indexed like BuiltIns: each thought's mood effect or opinion offset, in its
        // one stage, and how many days it lasts.
        internal static readonly float[] VanillaMoodEffect = { -5f, -3f, -15f, -20f, -20f, -18f };
        internal static readonly float[] VanillaMoodDays = { 3f, 3f, 25f, 25f, 30f, 25f };
        internal static readonly float[] VanillaOpinionOffset = { -10f, -15f, -50f, -70f, -70f, -30f };
        internal static readonly float[] VanillaOpinionDays = { 10f, 10f, 60f, 120f, 180f, 60f };
        // The events the tests pick out, by their index in RomanceThoughts.All; StartupChecks checks they still match.
        internal const int Rebuffed = 0, HadToRebuff = 1, BrokeUp = 2, CheatedOn = 3, Divorced = 4, ProposalRejected = 5;
        // An event's strengths and durations, in the order Percents lists them.
        private const int MoodStrengthPart = 0, MoodDurationPart = 1, OpinionStrengthPart = 2, OpinionDurationPart = 3;
        private static readonly string[] PartNames = { "mood strength", "mood duration", "opinion strength", "opinion duration" };
        // The settings page's buttons for each event: [-] and [+] for its limit, strength and duration, for mood, then for
        // opinion.
        private const int ButtonsPerEvent = 12;

        // Dialog_ModSettings: a 900 x 700 window with an 18 margin gives the mod 864 x 584 below its title, inside the
        // margin. The settings window checks that the open window does.
        private static readonly Rect SettingsRect = new Rect(0f, 40f, 864f, 584f);

        private readonly string scenario;
        private readonly bool active;
        private readonly bool headless;
        private int step, frames;
        private int checks, failures, errorsBefore;
        private Dialog_ModSettings dialog;
        private bool drawPending;
        private float drawnHeight = -1f;
        private string drawException;
        private bool drawFitted, belowOneShown, belowOneFitted;
        private string nullStageDraw = "not drawn";
        private long tipsAwayBytes = -1, oneTipBytes = -1;
        private string tipsAwayDetail = "not drawn";
        private bool rowTipInSight, rowTipOutOfSight = true, headerTipOverRow;
        private string scrolledTipsDetail = "not drawn";
        private int tipsShown = -1;
        private string tipsDetail = "not drawn";
        private bool stateKept;
        private string shotPath, longShotPath;
        private string[] shotKeys, shotOriginals, shotLabels;
        private float longHeight = -1f, longBaseHeight = -2f;
        private bool longShortened, longRestored;
        private int longTips = -1, longTexts;
        private string longDetail = "not drawn";
        private string stateDetail = "not drawn";
        private bool longNumberFits, offFits;
        private string longNumberDetail = "not drawn", offDetail = "not drawn";
        private Click[] clicks;
        private int clickIndex, clickPhase;
        private Vector2 clickAt;
        private SynchronizationContext mainThread;
        private float addOnHeight = -1f, shortHeight = -1f;
        private bool addOnFitted, shortFitted;
        private List<Rect> addOnButtons, shortButtons;
        private string addOnShot;
        private bool mainScrolled = true, addOnScrolled, shortScrolled;
        private int sharedTipShown = -1;
        // addon: the Rebuffed event before the hot reload, which the mod replaces once it has found the thoughts again.
        private RomanceThought beforeHotReload;
        private bool hotReloaded;
        private float hotReloadDeadline;
        private Pawn a, b, c, d;

        private static readonly string[] Scenarios = { "main", "reload", "language", "addon", "addon-off", "addon-on", "addon-language" };

        private static LessRebuffSettings Settings => LessRebuffMod.Settings;

        /// <summary>Whether the game runs with the test add-on, which adds events and changes one of the mod's.</summary>
        private bool AddOnLoaded => scenario == "addon" || scenario == "addon-on" || scenario == "addon-language";

        public LRTestComponent(Game game)
        {
            active = GenCommandLine.TryGetCommandLineArg("lrtest", out scenario) && Scenarios.Contains(scenario);
            headless = GenCommandLine.CommandLineArgPassed("headless");
        }

        public override void GameComponentUpdate()
        {
            if (!active)
            {
                return;
            }
            try
            {
                switch (step)
                {
                    case 0:
                        if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || LongEventHandler.ShouldWaitForEvent)
                        {
                            return;
                        }
                        GenCommandLine.TryGetCommandLineArg("lrtestrun", out string run);
                        Log.Message(P + "start scenario=" + scenario + " run=" + run + (headless ? " headless" : ""));
                        // Errors from here on are the tests'. run.sh also counts those the game logged as it started.
                        errorsBefore = ErrorCount();
                        StartupChecks();
                        MakePawns();
                        if (scenario == "main")
                        {
                            MainChecks();
                            step = 1;
                            if (headless)
                            {
                                Log.Message(P + "SKIP the settings window checks: a headless game draws no UI");
                                PersistenceChecks();
                                step = 9;
                            }
                        }
                        else if (scenario.StartsWith("addon", StringComparison.Ordinal))
                        {
                            if (scenario == "addon-language")
                            {
                                AddOnLanguageChecks();
                            }
                            if (scenario == "addon-off")
                            {
                                ConstructorApplyChecks();
                            }
                            AddOnChecks();
                            step = 9;
                            if (scenario == "addon")
                            {
                                SharedThoughtChecks();
                                StageLimitChecks();
                                OwnLimitChecks();
                                DurationInEffectChecks();
                                StrengthTipChecks();
                                if (headless)
                                {
                                    Log.Message(P + "SKIP the settings page checks with the add-on's events: a headless game draws no UI");
                                }
                                else
                                {
                                    step = 20;
                                }
                            }
                        }
                        else
                        {
                            if (scenario == "language")
                            {
                                LanguageChecks();
                            }
                            ReloadChecks();
                            if (scenario == "reload")
                            {
                                StartupApplyChecks();
                            }
                            step = 9;
                        }
                        return;
                    case 1:
                        // The default settings, but with the first event's mood and opinion limits at 0 ("off"), which
                        // dims its opinion strength, while its mood strength and both durations, which still apply to the
                        // penalties colonists have, stay as they are; the third's mood limit at the highest; and a
                        // strength and a duration changed. So the screenshots below show the same page each run, with
                        // buttons that can't change their value and values that differ from the game's. The clicks after
                        // them start from these settings.
                        Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                        Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
                        Settings.SetMoodLimit(Rebuffed, 0);
                        Settings.SetOpinionLimit(Rebuffed, 0);
                        Settings.SetMoodLimit(BrokeUp, LessRebuffSettings.Highest);
                        Settings.SetMoodStrength(BrokeUp, 50);
                        Settings.SetOpinionDuration(Divorced, 150);
                        RomanceThoughts.Apply(Settings);
                        dialog = new Dialog_ModSettings(LoadedModManager.GetMod<LessRebuffMod>());
                        Find.WindowStack.Add(dialog);
                        frames = 0;
                        step = 2;
                        return;
                    case 2:
                        // A screenshot of the window for a person to look at, such as how buttons that can't change a
                        // limit look, which no check here can see. run.sh asks for it with -lrtestshots=<folder>.
                        // A second one shows it with the texts made too long, as in LongTextChecks, for a few frames.
                        if (++frames == 20 && GenCommandLine.TryGetCommandLineArg("lrtestshots", out string shots))
                        {
                            shotPath = Path.Combine(shots, "settings-window.png");
                            longShotPath = Path.Combine(shots, "settings-window-long-texts.png");
                            ScreenCapture.CaptureScreenshot(shotPath);
                            Log.Message(P + "screenshot of the settings window: " + shotPath);
                        }
                        else if (frames == 22 && longShotPath != null)
                        {
                            shotKeys = LongTextKeys().Append(NoLimitKey).Append(OffKey).ToArray();
                            shotOriginals = MakeTextsLong(shotKeys);
                            shotLabels = MakeLabelsLong();
                        }
                        else if (frames == 24 && longShotPath != null)
                        {
                            ScreenCapture.CaptureScreenshot(longShotPath);
                            Log.Message(P + "screenshot of the settings window with texts too long for their space: " + longShotPath);
                        }
                        else if (frames == 26 && shotKeys != null)
                        {
                            RestoreTexts(shotKeys, shotOriginals);
                            RestoreLabels(shotLabels);
                        }
                        if (frames < 30)
                        {
                            return;
                        }
                        Check(Find.WindowStack.IsOpen(dialog), "the settings window opened and stayed open for 30 frames");
                        WindowFitChecks();
                        if (shotKeys != null)
                        {
                            Check(shotKeys.Select((k, i) => k.Translate() == shotOriginals[i]).All(x => x) && LabelsRestored(shotLabels),
                                "after the second screenshot, the page's texts are the language's own again");
                        }
                        clicks = Clicks();
                        clickIndex = clickPhase = 0;
                        mainThread = SynchronizationContext.Current;
                        step = 5;
                        return;
                    case 5:
                        if (!ClickStep())
                        {
                            return;
                        }
                        // The mouse leaves the game's window, as the engine has it when the real one does, so the page
                        // checks that follow don't have it over a cell.
                        mainThread?.Post(_ => EngineInput.QueueMouseMove(new Vector2(-1f, -1f)), null);
                        frames = 0;
                        step = 6;
                        return;
                    case 6:
                        if (++frames < 3)
                        {
                            return;
                        }
                        dialog.Close(doCloseSound: false);
                        drawPending = true;
                        step = 3;
                        return;
                    case 3:
                        if (drawPending)
                        {
                            return;
                        }
                        if (shotPath != null)
                        {
                            Check(File.Exists(shotPath) && File.Exists(longShotPath), "both screenshots of the settings window were saved", shotPath + ", " + longShotPath);
                        }
                        Check(drawException == null, "the settings page draws without an exception", drawException);
                        Check(drawnHeight > 0f && drawnHeight <= SettingsRect.height, "the settings page fits the settings window",
                            "used " + drawnHeight + " of " + SettingsRect.height);
                        Check(!mainScrolled, "with Less Rebuff's own six events, the page shows every row without scrolling");
                        Check(drawFitted, "every one-line text on the settings page fits its space: preset names, column headers, event and row names, and values");
                        Check(belowOneShown && belowOneFitted, "with game limits below 1, the settings give \"" + SettingsWindow.LimitText(-1) + "\" and \"" + SettingsWindow.LimitText(0) + "\", and the page still fits every text",
                            "given " + belowOneShown + ", fitted " + belowOneFitted);
                        Check(nullStageDraw == "drawn", "with a null first stage, the settings page still draws, and builds that event's tooltip", nullStageDraw);
                        Check(tipsAwayBytes >= 0 && tipsAwayBytes < oneTipBytes,
                            "with the mouse off the page, drawing it builds none of the event tooltips: with their descriptions made very long, it allocates less than building one does",
                            tipsAwayDetail);
                        Check(longBaseHeight > 0f && longHeight == longBaseHeight && longShortened,
                            "with texts too long for their space, as a translation might have, the page keeps its height and shortens them",
                            "height " + longHeight + " (" + longBaseHeight + " as usual), shortened " + longShortened);
                        Check(longTexts > 0 && longTips == longTexts, "each of the " + longTexts + " shortened texts has a tooltip that starts with its full text", longDetail);
                        Check(longRestored, "after that, the page's texts are the language's own again");
                        Check(longNumberFits, "with \"no limit\" far too long, the [-] and [+] buttons and the number between them stay within their column", longNumberDetail);
                        Check(offFits, "a limit of 0 shows \"" + SettingsWindow.LimitText(0) + "\", which fits also when a translation makes it wider than \"" + SettingsWindow.LimitText(-1) + "\"", offDetail);
                        Check(stateKept, "drawn with another text alignment, color and font, and word wrap off, the page looks the same and puts all four back", stateDetail);
                        Check(tipsShown == RomanceThoughts.All.Count + 3, "the page still offers each event's tooltip, with its text, the first preset's, and two values'", tipsDetail);
                        Check(rowTipInSight, "in a page too short for every row, the first row's mood strength offers its tooltip with the mouse over it", scrolledTipsDetail);
                        Check(!rowTipOutOfSight && headerTipOverRow,
                            "with that row scrolled out of sight, under the column headers, the mouse over its strength there gets the Strength header's tooltip, not the hidden row's",
                            scrolledTipsDetail);
                        RomanceThought first = RomanceThoughts.All[Rebuffed];
                        Check(first.VanillaMoodLimit == VanillaMood[Rebuffed] && first.VanillaOpinionLimit == VanillaOpinion[Rebuffed]
                            && first.MoodDef.stackLimit == Settings.MoodLimit(Rebuffed) && first.OpinionDef.stackLimitForSameOtherPawn == Settings.OpinionLimit(Rebuffed)
                            && first.MoodDef.stages[0] != null,
                            "after that, the real game limits and stages are back and the game still has the settings' limits");
                        PersistenceChecks();
                        step = 9;
                        return;
                    case 20:
                        // addon, with a window: the settings window with the add-on's events, for a person to look at, its
                        // rows scrolled to the end, where the add-on's are. The page keeps the position within its rows.
                        PageScroll = new Vector2(0f, 100000f);
                        dialog = new Dialog_ModSettings(LoadedModManager.GetMod<LessRebuffMod>());
                        Find.WindowStack.Add(dialog);
                        frames = 0;
                        step = 21;
                        return;
                    case 21:
                        if (++frames == 20 && GenCommandLine.TryGetCommandLineArg("lrtestshots", out string addOnShots))
                        {
                            addOnShot = Path.Combine(addOnShots, "settings-window-addon.png");
                            ScreenCapture.CaptureScreenshot(addOnShot);
                            Log.Message(P + "screenshot of the settings window with the add-on's events: " + addOnShot);
                        }
                        if (frames < 30)
                        {
                            return;
                        }
                        Check(Find.WindowStack.IsOpen(dialog), "with the add-on's events, the settings window opened and stayed open for 30 frames");
                        Check(PageScroll.y > 0f, "with the add-on's events, the settings window's rows scrolled", "scrolled to " + PageScroll);
                        dialog.Close(doCloseSound: false);
                        PageScroll = Vector2.zero;
                        drawPending = true;
                        step = 22;
                        return;
                    case 22:
                        if (drawPending)
                        {
                            return;
                        }
                        AddOnPageChecks();
                        step = 9;
                        return;
                    case 9:
                        if (scenario == "addon" && !hotReloaded)
                        {
                            hotReloaded = true;
                            if (headless)
                            {
                                Log.Message(P + "SKIP the hot reload checks: the game's hot reload waits until its loading screen is drawn, which a headless game never does");
                            }
                            else
                            {
                                StartHotReload();
                                step = 30;
                                return;
                            }
                        }
                        Finish(null);
                        return;
                    case 30:
                        if (Time.realtimeSinceStartup > hotReloadDeadline)
                        {
                            Finish("60 seconds after the hot reload began, it hadn't ended, or the mod hadn't found the thoughts again");
                            return;
                        }
                        // The hot reload is a long event, and the mod's own work after it another.
                        if (LongEventHandler.AnyEventNowOrWaiting || RomanceThoughts.All[Rebuffed] == beforeHotReload)
                        {
                            return;
                        }
                        HotReloadChecks();
                        step = 9;
                        return;
                    case 10:
                        if (++frames == 30)
                        {
                            Root.Shutdown();
                        }
                        return;
                }
            }
            catch (Exception e)
            {
                Finish("exception: " + e);
            }
        }

        public override void GameComponentOnGUI()
        {
            if (!active || !drawPending || Event.current.type != EventType.Repaint)
            {
                return;
            }
            try
            {
                if (scenario == "addon")
                {
                    AddOnPageDraws();
                    drawPending = false;
                    return;
                }
                drawnHeight = SettingsWindow.Draw(SettingsRect, Settings);
                drawFitted = SettingsWindow.LastDrawFitted;
                mainScrolled = SettingsWindow.LastDrawScrolled;

                // Again, with game limits below 1 on the first row, as another mod might set them: none for mood, 0 for
                // opinion. Nothing is clicked, so the page doesn't apply them to the game. Everything is put back after.
                RomanceThought t = RomanceThoughts.All[Rebuffed];
                Dictionary<string, int>[] savedLimits = SaveStored();
                int vanillaMood = t.VanillaMoodLimit, vanillaOpinion = t.VanillaOpinionLimit;
                try
                {
                    t.VanillaMoodLimit = -1;
                    t.VanillaOpinionLimit = 0;
                    Settings.SetMoodLimit(Rebuffed, -1);
                    Settings.SetOpinionLimit(Rebuffed, 0);
                    belowOneShown = Settings.MoodLimit(Rebuffed) == -1 && Settings.OpinionLimit(Rebuffed) == 0;
                    SettingsWindow.Draw(SettingsRect, Settings);
                    belowOneFitted = SettingsWindow.LastDrawFitted;
                }
                finally
                {
                    t.VanillaMoodLimit = vanillaMood;
                    t.VanillaOpinionLimit = vanillaOpinion;
                    RestoreStored(savedLimits);
                }

                // And with a null first stage, which the game allows: the whole page must still draw, and build that
                // event's tooltip, the one thing on it that reads the stage. The page builds a tooltip only for the cell
                // under the mouse, so this draw uses the game's debug view "draw tooltip edges", as TooltipChecks does,
                // with which it builds them all. The stage and the debug view are put back after.
                ThoughtStage moodStage = t.MoodDef.stages[0];
                bool edges = DebugViewSettings.drawTooltipEdges;
                try
                {
                    t.MoodDef.stages[0] = null;
                    int id = new TipSignal(SettingsWindow.EventTip(t)).uniqueId;
                    IDictionary activeTips = ActiveTips();
                    activeTips.Remove(id);
                    DebugViewSettings.drawTooltipEdges = true;
                    SettingsWindow.Draw(SettingsRect, Settings);
                    nullStageDraw = activeTips.Contains(id) ? "drawn" : "drawn, but without that event's tooltip";
                }
                catch (Exception e)
                {
                    nullStageDraw = "threw " + e.GetType().Name + ": " + e.Message;
                }
                finally
                {
                    t.MoodDef.stages[0] = moodStage;
                    DebugViewSettings.drawTooltipEdges = edges;
                }

                TooltipChecks();
                ScrolledRowTipChecks();
                GuiStateChecks();
                LongTextChecks();
            }
            catch (Exception e)
            {
                drawException = e.ToString();
            }
            drawPending = false;
        }

        // The settings window, open, must fit the game's window whole, as the screenshots show it, and give the page the
        // rect the checks draw it in: Dialog_ModSettings puts it inside the window's margin, below the title and above
        // the close button.
        private void WindowFitChecks()
        {
            Rect window = dialog.windowRect;
            Rect page = new Rect(0f, 40f, window.width - 2f * Window.StandardMargin, window.height - 2f * Window.StandardMargin - 40f - Window.CloseButSize.y);
            Check(window.xMin >= 0f && window.yMin >= 0f && window.xMax <= UI.screenWidth && window.yMax <= UI.screenHeight && page == SettingsRect,
                "the settings window fits the game's window whole, and gives the page the space the checks draw it in",
                "window " + window + " in " + UI.screenWidth + " x " + UI.screenHeight + " at a UI scale of " + Prefs.UIScale + "; page " + page + ", checks " + SettingsRect);
        }

        /// <summary>
        /// A click on the open settings window, and the limits and the strengths and durations (see <see cref="Percents"/>)
        /// it should leave in the settings and the game.
        /// </summary>
        private sealed record Click(int Button, string What, int[] Mood, int[] Opinion, int[][] Values);

        // A [-] and a [+] for each kind of value, a button that can't change its value, and every preset, from the
        // screenshots' settings: the defaults, but the mood and opinion limits of Rebuffed at 0 (off), the mood limit of
        // BrokeUp at 10, BrokeUp's mood strength at 50% and the opinion duration of Divorced at 150%. The last click gives
        // the defaults again.
        private static Click[] Clicks()
        {
            int[] ones = Enumerable.Repeat(1, RomanceThoughts.All.Count).ToArray();
            int[] offMood = { 0, 1, 10, 1, 1, 1 }, offOpinion = { 0, 5, 1, 1, 1, 1 };
            int[] mood = { 1, 1, 9, 1, 1, 1 }, opinion = { 0, 4, 1, 1, 2, 1 };
            int[][] start = Percents((BrokeUp, MoodStrengthPart, 50), (Divorced, OpinionDurationPart, 150));
            return new[]
            {
                new Click(ValueButton(Rebuffed, true, SettingsWindow.Strength, true), "Rebuffed's opinion strength [+], which does nothing while its limit is off",
                    offMood, offOpinion, start),
                new Click(ValueButton(Rebuffed, false, SettingsWindow.Strength, true),
                    "Rebuffed's mood strength [+], which still applies to the penalties colonists have while its limit is off", offMood, offOpinion,
                    Percents((Rebuffed, MoodStrengthPart, 110), (BrokeUp, MoodStrengthPart, 50), (Divorced, OpinionDurationPart, 150))),
                new Click(ValueButton(Rebuffed, false, SettingsWindow.Strength, false), "Rebuffed's mood strength [-], back to 100%", offMood, offOpinion, start),
                new Click(LimitButton(Rebuffed, false, true), "Rebuffed's mood [+], from off", new[] { 1, 1, 10, 1, 1, 1 }, offOpinion, start),
                new Click(LimitButton(HadToRebuff, true, false), "HadToRebuff's opinion [-]", new[] { 1, 1, 10, 1, 1, 1 }, new[] { 0, 4, 1, 1, 1, 1 }, start),
                new Click(LimitButton(BrokeUp, false, false), "BrokeUp's mood [-], from 10", mood, new[] { 0, 4, 1, 1, 1, 1 }, start),
                new Click(LimitButton(Divorced, true, true), "Divorced's opinion [+]", mood, opinion, start),
                new Click(ValueButton(BrokeUp, false, SettingsWindow.Strength, false), "BrokeUp's mood strength [-], from 50%", mood, opinion,
                    Percents((BrokeUp, MoodStrengthPart, 40), (Divorced, OpinionDurationPart, 150))),
                new Click(ValueButton(Divorced, true, SettingsWindow.Duration, true), "Divorced's opinion duration [+], from 150%", mood, opinion,
                    Percents((BrokeUp, MoodStrengthPart, 40), (Divorced, OpinionDurationPart, 160))),
                new Click(ValueButton(ProposalRejected, true, SettingsWindow.Strength, true), "ProposalRejected's opinion strength [+]", mood, opinion,
                    Percents((BrokeUp, MoodStrengthPart, 40), (Divorced, OpinionDurationPart, 160), (ProposalRejected, OpinionStrengthPart, 110))),
                new Click(PresetButton(LessRebuffSettings.Preset.Vanilla), "the Vanilla preset", VanillaMood, VanillaOpinion, Percents()),
                new Click(PresetButton(LessRebuffSettings.Preset.LessRebuffOpinion), "the Less Rebuff + opinion preset", ones, ones, Percents()),
                new Click(PresetButton(LessRebuffSettings.Preset.LessRebuff), "the Less Rebuff preset", ones, VanillaOpinion, Percents())
            };
        }

        // A button's index in SettingsWindow.LastButtons. `column` is SettingsWindow.Limit, Strength or Duration.
        private static int PresetButton(LessRebuffSettings.Preset preset) => LessRebuffSettings.AllPresets.ToList().IndexOf(preset);
        private static int ValueButton(int row, bool opinion, int column, bool plus) =>
            LessRebuffSettings.AllPresets.Count + ButtonsPerEvent * row + (opinion ? ButtonsPerEvent / 2 : 0) + 2 * column + (plus ? 1 : 0);
        private static int LimitButton(int row, bool opinion, bool plus) => ValueButton(row, opinion, SettingsWindow.Limit, plus);

        // The clicks, one step a frame, through the game's own input, as a player's mouse gives it: the mouse goes to the
        // button's center and presses, then lets go. The page must then have changed the settings and given the game the
        // new limits, with the window still open (closing it applies them too). Each frame the engine runs what was posted
        // to the main thread, then reads the mouse's buttons, then updates the game, and it forgets a press or release at
        // the end of the frame, so each change is posted from here for the next frame. Returns true once every click is
        // done, or one wasn't taken.
        private bool ClickStep()
        {
            if (clickIndex >= clicks.Length)
            {
                return true;
            }
            Click click = clicks[clickIndex];
            if (clickPhase == 0)
            {
                int buttons = LessRebuffSettings.AllPresets.Count + ButtonsPerEvent * RomanceThoughts.All.Count;
                if (mainThread == null || SettingsWindow.LastButtons.Count != buttons)
                {
                    Check(false, "the harness can click the settings window",
                        mainThread == null ? "no main-thread context to post to" : SettingsWindow.LastButtons.Count + " buttons drawn, not " + buttons);
                    clickIndex = clicks.Length;
                    return true;
                }
                Vector2 down = clickAt = MouseAt(SettingsWindow.LastButtons[click.Button]);
                mainThread.Post(_ =>
                {
                    EngineInput.QueueMouseMove(down);
                    EngineInput.QueueMouseButton(0, true, down);
                }, null);
                clickPhase = 1;
                frames = 0;
                return false;
            }
            bool pressed = EngineMouse.current.leftButton.isPressed;
            if (clickPhase == 1 && pressed)
            {
                Vector2 up = clickAt;
                mainThread.Post(_ => EngineInput.QueueMouseButton(0, false, up), null);
                clickPhase = 2;
                frames = 0;
            }
            else if (clickPhase == 2 && !pressed)
            {
                CheckClick(click);
                clickIndex++;
                clickPhase = 0;
            }
            else if (++frames > 60)
            {
                Check(false, "the game took the click on " + click.What, "the mouse button was " + (pressed ? "still down" : "never down") + " after 60 frames");
                clickIndex = clicks.Length;
                return true;
            }
            return false;
        }

        // The center of a button of the open settings window, given from the page's corner, as the game's input takes
        // the mouse: in the game window's pixels, from its bottom left corner.
        private Vector2 MouseAt(Rect button)
        {
            Vector2 ui = dialog.windowRect.position + new Vector2(Window.StandardMargin, Window.StandardMargin) + SettingsRect.position + button.center;
            return new Vector2(ui.x * Prefs.UIScale, (UI.screenHeight - ui.y) * Prefs.UIScale);
        }

        private void CheckClick(Click click)
        {
            int[] all = Enumerable.Range(0, RomanceThoughts.All.Count).ToArray();
            int[] mood = all.Select(Settings.MoodLimit).ToArray(), opinion = all.Select(Settings.OpinionLimit).ToArray();
            int[] gameMood = all.Select(i => LiveMood(i).stackLimit).ToArray(), gameOpinion = all.Select(i => LiveOpinion(i).stackLimitForSameOtherPawn).ToArray();
            int[][] percents = SettingsPercents(Settings);
            string gameValues = GameValuesWrong(click.Values);
            bool open = Find.WindowStack.IsOpen(dialog);
            Check(open && mood.SequenceEqual(click.Mood) && opinion.SequenceEqual(click.Opinion) && gameMood.SequenceEqual(click.Mood) && gameOpinion.SequenceEqual(click.Opinion)
                && SamePercents(percents, click.Values) && gameValues.Length == 0,
                "clicking " + click.What + " in the settings window gives the settings expected, and the game has them, while the window is open",
                "settings " + LimitsText(mood, opinion) + ", " + PercentsText(percents) + "; game " + LimitsText(gameMood, gameOpinion) + (gameValues.Length > 0 ? ", " + gameValues : "")
                    + "; expected " + LimitsText(click.Mood, click.Opinion) + ", " + PercentsText(click.Values) + (open ? "" : "; the window closed"));
        }

        private static string LimitsText(int[] mood, int[] opinion) => "mood [" + string.Join(",", mood) + "] opinion [" + string.Join(",", opinion) + "]";

        // Tooltips are built only for the cell under the mouse. First with the mouse off the page: drawing it must build
        // none of the event tooltips. For this their descriptions are made very long, so that building even one allocates
        // far more than the rest of the page does. This engine takes the mouse position inside a GUI group from the real
        // cursor, not from one set here, so the page is drawn in a group far off the screen, where the cursor can't be.
        // Then each event's tooltip, with its text, and the first preset's must still be offered: for that, the game's
        // debug view "draw tooltip edges", with which the game, and the page, offer every tooltip whatever the mouse does.
        // Reads the game's private list of active tooltips, where each is kept under an id from its text. The descriptions
        // and the debug view are put back after.
        private void TooltipChecks()
        {
            bool edges = DebugViewSettings.drawTooltipEdges;
            try
            {
                DebugViewSettings.drawTooltipEdges = false;
                string[] descs = RomanceThoughts.All.Select(t => t.Def.description).ToArray();
                foreach (RomanceThought t in RomanceThoughts.All)
                {
                    t.Def.description = Repeated(t.Def.description, 20000);
                }
                try
                {
                    // The first draw fills the page's store of texts cut short.
                    DrawAway();
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    Vector2 mouse = DrawAway();
                    tipsAwayBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    before = GC.GetAllocatedBytesForCurrentThread();
                    string tip = SettingsWindow.EventTip(RomanceThoughts.All[Rebuffed]);
                    oneTipBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    tipsAwayDetail = "drawing the page with the mouse at " + mouse + " in it allocated " + tipsAwayBytes
                        + " bytes; building one event tooltip, of " + tip.Length + " characters, allocates " + oneTipBytes;
                }
                finally
                {
                    for (int i = 0; i < descs.Length; i++)
                    {
                        RomanceThoughts.All[i].Def.description = descs[i];
                    }
                }
                Log.Message(P + tipsAwayDetail);

                // The page gives every tooltip as a string: a TipSignal made from a TaggedString has another ID.
                string[] tips = RomanceThoughts.All.Select(SettingsWindow.EventTip).ToArray();
                string[] valueTips =
                {
                    SettingsWindow.CellTip(RomanceThoughts.All[Rebuffed], Settings, false, SettingsWindow.Strength),
                    SettingsWindow.CellTip(RomanceThoughts.All[Divorced], Settings, true, SettingsWindow.Duration)
                };
                int[] ids = tips.Select(tip => new TipSignal(tip).uniqueId)
                    .Append(new TipSignal("LessRebuff_Preset_Vanilla_Desc".Translate().Resolve()).uniqueId)
                    .Concat(valueTips.Select(tip => new TipSignal(tip ?? "").uniqueId)).ToArray();
                IDictionary activeTips = ActiveTips();
                foreach (int id in ids)
                {
                    activeTips.Remove(id);
                }
                DebugViewSettings.drawTooltipEdges = true;
                SettingsWindow.Draw(SettingsRect, Settings);
                bool[] shown = ids.Select(id => activeTips.Contains(id)).ToArray();
                tipsShown = shown.Count(x => x);
                tipsDetail = "missing: " + string.Join(", ", RomanceThoughts.All.Select(rt => rt.key)
                    .Concat(new[] { "the Vanilla preset", "Rebuffed's mood strength", "Divorced's opinion duration" }).Where((_, i) => !shown[i]));
            }
            finally
            {
                DebugViewSettings.drawTooltipEdges = edges;
            }
        }

        // Rows that scroll out of sight lie under the page's headers and presets, or its footnote, so the mouse can be
        // over one of them there. The game's scroll view (Widgets.BeginScrollView) blocks the mouse inside it while it is
        // outside the view (Mouse.IsOver), so such a row must offer no tooltip. In a page too short for every row, the
        // mouse is put over the first row's mood strength: the engine takes the mouse from the real cursor, so the page is
        // drawn in a GUI group placed for the cursor to fall there. With the rows at the top, that strength, in sight,
        // must offer its tooltip, which shows that the mouse reaches the page. Scrolled by one row, it lies under the
        // Strength column's header, whose tooltip the mouse must get instead. The scroll position is put back after.
        private void ScrolledRowTipChecks()
        {
            Rect page = new Rect(SettingsRect.x, SettingsRect.y, SettingsRect.width, ShortPageHeight);
            // The first row's [-] and [+] for its strength, and the second row's [-], from the page's corner.
            int minus = ValueButton(Rebuffed, false, SettingsWindow.Strength, false), plus = ValueButton(Rebuffed, false, SettingsWindow.Strength, true);
            int nextRow = ValueButton(Rebuffed, true, SettingsWindow.Strength, false);
            string rowTip = SettingsWindow.CellTip(RomanceThoughts.All[Rebuffed], Settings, false, SettingsWindow.Strength);
            int rowId = new TipSignal(rowTip).uniqueId, headerId = new TipSignal("LessRebuff_ColumnStrength_Desc".Translate().Resolve()).uniqueId;
            IDictionary activeTips = ActiveTips();
            Vector2 scroll = PageScroll;
            try
            {
                PageScroll = Vector2.zero;
                DrawAway(page);
                bool scrolls = SettingsWindow.LastDrawScrolled;
                Rect[] buttons = SettingsWindow.LastButtons.ToArray();
                Vector2 inSight = new Vector2((buttons[minus].xMax + buttons[plus].xMin) / 2f, buttons[minus].center.y);
                float rowHeight = buttons[nextRow].y - buttons[minus].y;
                activeTips.Remove(rowId);
                Vector2 seen = DrawWithMouseAt(page, inSight);
                // The engine places the mouse on a grid finer than a pixel.
                rowTipInSight = scrolls && Vector2.Distance(seen, inSight) < 1f && activeTips.Contains(rowId);
                string detail = "scrolls " + scrolls + "; in sight, the mouse at " + inSight + ", seen at " + seen + ", the row's tooltip " + rowTipInSight;

                PageScroll = new Vector2(0f, rowHeight);
                DrawAway(page);
                buttons = SettingsWindow.LastButtons.ToArray();
                Vector2 outOfSight = new Vector2((buttons[minus].xMax + buttons[plus].xMin) / 2f, buttons[minus].center.y);
                activeTips.Remove(rowId);
                activeTips.Remove(headerId);
                seen = DrawWithMouseAt(page, outOfSight);
                bool there = Vector2.Distance(seen, outOfSight) < 1f && Mathf.Approximately(outOfSight.y, inSight.y - rowHeight) && Mathf.Approximately(PageScroll.y, rowHeight);
                rowTipOutOfSight = !there || activeTips.Contains(rowId);
                headerTipOverRow = there && activeTips.Contains(headerId);
                scrolledTipsDetail = detail + "; scrolled by " + PageScroll.y + " of a row's " + rowHeight + ", the mouse at " + outOfSight + ", seen at " + seen
                    + ", the row's tooltip " + activeTips.Contains(rowId) + ", the header's " + activeTips.Contains(headerId);
            }
            finally
            {
                PageScroll = scroll;
            }
        }

        /// <summary>
        /// Draws the page in a GUI group far off the screen, where the real mouse can't be over it. Returns the mouse
        /// position in the group, as the page saw it.
        /// </summary>
        private static Vector2 DrawAway() => DrawAway(SettingsRect);

        private static Vector2 DrawAway(Rect page)
        {
            Widgets.BeginGroup(new Rect(-100000f, -100000f, page.xMax, page.yMax));
            try
            {
                SettingsWindow.Draw(page, Settings);
                return Event.current.mousePosition;
            }
            finally
            {
                Widgets.EndGroup();
            }
        }

        /// <summary>
        /// Draws the page in <paramref name="page"/>, in a GUI group placed so that the real mouse is at
        /// <paramref name="target"/> from the page's corner. Returns where the page saw the mouse, from its corner.
        /// </summary>
        private static Vector2 DrawWithMouseAt(Rect page, Vector2 target)
        {
            Widgets.BeginGroup(new Rect(Event.current.mousePosition - page.position - target, page.max));
            try
            {
                SettingsWindow.Draw(page, Settings);
                return Event.current.mousePosition - page.position;
            }
            finally
            {
                Widgets.EndGroup();
            }
        }

        /// <summary>The page's private scroll position, which every draw of it shares.</summary>
        private static Vector2 PageScroll
        {
            get => (Vector2)PageScrollField.GetValue(null);
            set => PageScrollField.SetValue(null, value);
        }

        private static readonly FieldInfo PageScrollField = typeof(SettingsWindow).GetField("scrollPosition", BindingFlags.NonPublic | BindingFlags.Static);

        /// <summary>The game's private list of the tooltips it is showing or about to show, by id.</summary>
        private static IDictionary ActiveTips() =>
            (IDictionary)typeof(TooltipHandler).GetField("activeTips", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        // The settings' private stores, by field: the limits the player has set, and the strengths and durations other than
        // 100%, by event key.
        private static readonly string[] StoreFields = { "moodLimits", "opinionLimits", "moodStrengths", "opinionStrengths", "moodDurations", "opinionDurations" };

        /// <summary>One of the settings' private stores (see <see cref="StoreFields"/>). Changes to it change the settings.</summary>
        private static Dictionary<string, int> Stored(LessRebuffSettings settings, string field) =>
            (Dictionary<string, int>)typeof(LessRebuffSettings).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(settings);

        /// <summary>A copy of every one of the settings' stores, for <see cref="RestoreStored"/>.</summary>
        private static Dictionary<string, int>[] SaveStored() => StoreFields.Select(field => new Dictionary<string, int>(Stored(Settings, field))).ToArray();

        /// <summary>Empty stores, for <see cref="RestoreStored"/>: the settings as new, with nothing the player has set.</summary>
        private static Dictionary<string, int>[] NoneStored() => StoreFields.Select(_ => new Dictionary<string, int>()).ToArray();

        private static void RestoreStored(Dictionary<string, int>[] saved)
        {
            for (int i = 0; i < StoreFields.Length; i++)
            {
                Dictionary<string, int> stored = Stored(Settings, StoreFields[i]);
                stored.Clear();
                foreach (KeyValuePair<string, int> value in saved[i])
                {
                    stored.Add(value.Key, value.Value);
                }
            }
        }

        // The page is drawn with the caller's text alignment, color and font set to others than the game's defaults, and word
        // wrap off: it must look the same, so take the same height, and put all four back as they were. The real ones are
        // put back after.
        private void GuiStateChecks()
        {
            TextAnchor anchor = Text.Anchor;
            Color color = GUI.color;
            GameFont font = Text.Font;
            bool wrap = Text.WordWrap;
            try
            {
                Color tint = new Color(1f, 0.5f, 0.5f, 0.5f);
                Text.Anchor = TextAnchor.LowerRight;
                GUI.color = tint;
                Text.Font = GameFont.Tiny;
                Text.WordWrap = false;
                float height = SettingsWindow.Draw(SettingsRect, Settings);
                stateKept = height == drawnHeight && Text.Anchor == TextAnchor.LowerRight && GUI.color == tint && Text.Font == GameFont.Tiny && !Text.WordWrap;
                stateDetail = "height " + height + " (" + drawnHeight + " as usual), then " + Text.Anchor + ", " + GUI.color + ", " + Text.Font
                    + ", word wrap " + Text.WordWrap;
            }
            finally
            {
                Text.Anchor = anchor;
                GUI.color = color;
                Text.Font = font;
                Text.WordWrap = wrap;
            }
        }

        // Texts too long for their space, as a translation might have: the event names, the column headers, the row names
        // and the preset names, each made far wider than its space in the active language for two draws. The page must keep its
        // height and shorten them, and each one's tooltip must start with the full text: shown with the game's debug view
        // "draw tooltip edges", as in TooltipChecks. One limit is set to 3, which no preset sets, so "Current settings"
        // says "Custom": a preset's long name there is a paragraph, which rightly grows. The language's own texts, the
        // settings and the debug view are put back after.
        private void LongTextChecks()
        {
            Dictionary<string, int>[] savedLimits = SaveStored();
            Dictionary<string, LoadedLanguage.KeyedReplacement> keyed = LanguageDatabase.activeLanguage.keyedReplacements;
            string[] keys = LongTextKeys();
            longTexts = RomanceThoughts.All.Count + keys.Length;
            string[] originals = null, labels = null, noLimitOriginal = null, offOriginal = null;
            Vector2 mouse = Event.current.mousePosition;
            bool edges = DebugViewSettings.drawTooltipEdges;
            try
            {
                // "Off" sets the width of every value's number too, so a translation of it wider than "no limit" still fits, as
                // long as the value's column has room for it: in English, by a few characters.
                Settings.SetMoodLimit(Rebuffed, 0);
                offOriginal = MakeTextsLong(new[] { OffKey }, NoLimitKey.Translate().Length + 1);
                SettingsWindow.Draw(SettingsRect, Settings);
                bool offDrawFitted = SettingsWindow.LastDrawFitted;
                GameFont font = Text.Font;
                Text.Font = GameFont.Small;
                float offWidth = Text.CalcSize(SettingsWindow.LimitText(0)).x, noLimitWidth = Text.CalcSize(SettingsWindow.LimitText(-1)).x;
                Text.Font = font;
                offFits = offDrawFitted && Settings.MoodLimit(Rebuffed) == 0 && SettingsWindow.LimitText(0) == keyed[OffKey].value && offWidth > noLimitWidth;
                offDetail = "fitted " + offDrawFitted + ", mood limit " + Settings.MoodLimit(Rebuffed) + ", shown as \"" + SettingsWindow.LimitText(0) + "\", "
                    + offWidth + " wide, \"" + SettingsWindow.LimitText(-1) + "\" " + noLimitWidth;
                RestoreTexts(new[] { OffKey }, offOriginal);

                Settings.SetMoodLimit(Rebuffed, 3);
                Event.current.mousePosition = new Vector2(-10000f, -10000f);
                DebugViewSettings.drawTooltipEdges = false;
                longBaseHeight = Settings.CurrentPreset() == null ? SettingsWindow.Draw(SettingsRect, Settings) : -3f;
                originals = MakeTextsLong(keys);
                labels = MakeLabelsLong();
                longHeight = SettingsWindow.Draw(SettingsRect, Settings);
                longShortened = !SettingsWindow.LastDrawFitted;

                string Long(string key) => keyed[key].value;
                string Desc(string key) => key.Translate().Resolve();
                // In the order of LongTextKeys. A text with a description has it in its tooltip, after the full text.
                string[] tips = RomanceThoughts.All.Select(t => t.Label + "\n\n" + SettingsWindow.EventTip(t))
                    .Concat(keys.Select(key => (key + "_Desc").CanTranslate() ? Long(key) + "\n\n" + Desc(key + "_Desc") : Long(key)))
                    .ToArray();
                int[] ids = tips.Select(tip => new TipSignal(tip).uniqueId).ToArray();
                IDictionary activeTips = ActiveTips();
                foreach (int id in ids)
                {
                    activeTips.Remove(id);
                }
                DebugViewSettings.drawTooltipEdges = true;
                SettingsWindow.Draw(SettingsRect, Settings);
                bool[] shown = ids.Select(id => activeTips.Contains(id)).ToArray();
                longTips = shown.Count(x => x);
                longDetail = "missing: " + string.Join(", ", RomanceThoughts.All.Select(t => t.key).Concat(keys).Where((_, i) => !shown[i]));

                // "No limit" sets the width of every limit's number, shown or not, so a long one must not push the [+]
                // buttons out of their column.
                noLimitOriginal = MakeTextsLong(new[] { NoLimitKey });
                float column = SettingsWindow.ValueColumnWidth(SettingsRect.width);
                float number = SettingsWindow.NumberColumnWidth(column);
                longNumberFits = 2f * SettingsWindow.ButtonSize + number <= column;
                longNumberDetail = "buttons " + 2f * SettingsWindow.ButtonSize + " and number " + number + " in a column of " + column;
            }
            finally
            {
                if (originals != null)
                {
                    RestoreTexts(keys, originals);
                }
                if (labels != null)
                {
                    RestoreLabels(labels);
                }
                if (noLimitOriginal != null)
                {
                    RestoreTexts(new[] { NoLimitKey }, noLimitOriginal);
                }
                if (offOriginal != null)
                {
                    RestoreTexts(new[] { OffKey }, offOriginal);
                }
                RestoreStored(savedLimits);
                DebugViewSettings.drawTooltipEdges = edges;
                Event.current.mousePosition = mouse;
            }
            longRestored = originals != null && keys.Select((k, i) => k.Translate() == originals[i]).All(x => x) && LabelsRestored(labels)
                && noLimitOriginal != null && NoLimitKey.Translate() == noLimitOriginal[0] && offOriginal != null && OffKey.Translate() == offOriginal[0];
        }

        private const string NoLimitKey = "LessRebuff_NoLimit";
        private const string OffKey = "LessRebuff_Off";

        // The keys of the page's one-line texts that the long-text checks and screenshot make too long, with the event
        // names, which are the events' labels (see MakeLabelsLong).
        private static string[] LongTextKeys() => new[]
            {
                "LessRebuff_ColumnEvent", "LessRebuff_ColumnLimit", "LessRebuff_ColumnStrength", "LessRebuff_ColumnDuration", "LessRebuff_RowMood", "LessRebuff_RowOpinion"
            }
            .Concat(LessRebuffSettings.AllPresets.Select(preset => "LessRebuff_Preset_" + preset)).ToArray();

        // Repeats each text, in the active language, to at least `length` characters: by default 120, far wider than its
        // space on the page (the widest, the event column, is about 310 pixels). Counted in characters, as the screenshot step runs outside the GUI
        // pass. Returns the language's own texts, for RestoreTexts.
        private static string[] MakeTextsLong(string[] keys, int length = 120)
        {
            Dictionary<string, LoadedLanguage.KeyedReplacement> keyed = LanguageDatabase.activeLanguage.keyedReplacements;
            string[] originals = keys.Select(k => keyed[k].value).ToArray();
            for (int i = 0; i < keys.Length; i++)
            {
                keyed[keys[i]].value = Repeated(originals[i], length);
            }
            return originals;
        }

        // The text, repeated to at least `length` characters.
        private static string Repeated(string text, int length)
        {
            StringBuilder repeated = new StringBuilder(text);
            while (repeated.Length < length)
            {
                repeated.Append(' ').Append(text);
            }
            return repeated.ToString();
        }

        // The event names, which are their defs' labels, made long as MakeTextsLong makes the page's other texts. Returns
        // the defs' own labels, for RestoreLabels. A def keeps its capitalized label until told to forget it.
        private static string[] MakeLabelsLong(int length = 120)
        {
            string[] originals = RomanceThoughts.All.Select(t => t.Def.label).ToArray();
            foreach (RomanceThought t in RomanceThoughts.All)
            {
                t.Def.label = Repeated(t.Def.label, length);
                t.Def.ClearCachedData();
            }
            return originals;
        }

        private static void RestoreLabels(string[] originals)
        {
            for (int i = 0; i < originals.Length; i++)
            {
                RomanceThoughts.All[i].Def.label = originals[i];
                RomanceThoughts.All[i].Def.ClearCachedData();
            }
        }

        private static bool LabelsRestored(string[] originals) =>
            originals != null && RomanceThoughts.All.Select((t, i) => t.Def.label == originals[i] && t.Label == originals[i].CapitalizeFirst()).All(x => x);

        private static void RestoreTexts(string[] keys, string[] originals)
        {
            Dictionary<string, LoadedLanguage.KeyedReplacement> keyed = LanguageDatabase.activeLanguage.keyedReplacements;
            for (int i = 0; i < keys.Length; i++)
            {
                keyed[keys[i]].value = originals[i];
            }
        }

        // Checks that hold in every scenario: the mod is loaded and found the game's thoughts with their vanilla limits. In
        // main, LateChangeChecks too.
        private void StartupChecks()
        {
            ModContentPack mod = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.PackageId == "githubcreaker.lessrebuffconfigurable");
            if (!Check(mod != null, "Less Rebuff is among the running mods"))
            {
                throw new Exception("Less Rebuff is not loaded");
            }
            Log.Message(P + "mod root=" + mod.RootDir + " folders=" + string.Join(" | ", mod.foldersToLoadDescendingOrder)
                + " assemblies=" + string.Join(", ", mod.assemblies.loadedAssemblies.Select(x => x.GetName().Name + " " + x.ManifestModule.ModuleVersionId)));
            Check(mod.assemblies.loadedAssemblies.Any(x => x.GetName().Name == "LessRebuff"), "the game loaded LessRebuff.dll");
            string[] warnings = Log.Messages.Where(m => m.text != null && m.text.Contains("[Less Rebuff]")).Select(m => m.text).ToArray();
            if (AddOnLoaded)
            {
                // Each of the add-on's mistakes, by the words its warning must have; the harness also asked for the
                // events before the mod applied its settings, so a warning logged at each look would show twice. The mod
                // warns again each time the game loads its defs: in addon-language, twice.
                int loads = scenario == "addon-language" ? 2 : 1;
                string[][] expected =
                {
                    new[] { "BrokeUpWithMeMood", "BrokeUp sets its limit, strength and duration", "LRTest_Copycat leaves it alone" },
                    new[] { "LRTest_Copycat", "LRTest_Missing" },
                    new[] { "LRTest_Copycat", "defaultOpinionLimit", "-5" },
                    new[] { "LRTest_NotMemory", "Naked", "memory" },
                    new[] { "LRTest_NotMemory", "left out" },
                    new[] { "LRTest_NotSocial", "LRTest_SnubbedMood", "social" },
                    new[] { "LRTest_NotSocial", "left out" },
                    new[] { "LRTest_Empty", "left out" }
                };
                string[] unmatched = expected.Where(words => warnings.Count(w => words.All(w.Contains)) != loads).Select(words => string.Join(" ", words)).ToArray();
                Check(warnings.Length == expected.Length * loads && unmatched.Length == 0,
                    "the mod warned " + (loads == 1 ? "once" : loads + " times, once a load,") + " about each of the add-on's " + expected.Length + " mistakes, and about nothing else",
                    warnings.Length + " warnings: " + string.Join(" | ", warnings) + "; not matched once: " + string.Join("; ", unmatched));
            }
            else
            {
                Check(warnings.Length == 0, "the mod logged no warnings at startup, though the harness asked for the thoughts before the game loaded them",
                    string.Join(" | ", warnings));
            }

            // Another mod can't change the mod's state by accident: no public type declares a public field that can be
            // written, a public setter, or a public array, whose items could be replaced. That includes an array behind a
            // read-only type such as IReadOnlyList, which a cast gets back: for static fields and properties, their value
            // is checked too. Enums are left out, as their value field is public. The harness itself sets some of these
            // through InternalsVisibleTo.
            Assembly lessRebuff = mod.assemblies.loadedAssemblies.First(x => x.GetName().Name == "LessRebuff");
            const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            string[] writable = lessRebuff.GetExportedTypes().Where(type => !type.IsEnum).SelectMany(type =>
                type.GetFields(declared).Where(f => (!f.IsInitOnly && !f.IsLiteral) || f.FieldType.IsArray || (f.IsStatic && !f.IsLiteral && f.GetValue(null) is Array))
                    .Select(f => type.Name + "." + f.Name)
                    .Concat(type.GetProperties(declared).Where(p => (p.SetMethod != null && p.SetMethod.IsPublic) || p.PropertyType.IsArray
                            || (p.GetMethod != null && p.GetMethod.IsPublic && p.GetMethod.IsStatic && p.GetIndexParameters().Length == 0 && p.GetValue(null) is Array))
                        .Select(p => type.Name + "." + p.Name)))
                .ToArray();
            Check(writable.Length == 0, "the mod's public types expose no state that other code can change: no writable public field, public setter or public array, even behind a read-only type",
                "writable: " + string.Join(", ", writable));

            // The mod's own events come first, from its defs, with any other mod's after them. The checks below name
            // events by their index there, and list the game's own limits for each of the six.
            string[] keys = RomanceThoughts.All.Select(t => t.key).ToArray();
            if (!Check(keys.Take(BuiltIns.Length).SequenceEqual(BuiltIns) && VanillaMood.Length == BuiltIns.Length && VanillaOpinion.Length == BuiltIns.Length,
                "the settings list Less Rebuff's own " + BuiltIns.Length + " events first, in their order, and the tests list the game's own limits for each",
                "events: " + string.Join(", ", keys)))
            {
                throw new Exception("the mod's own events aren't the ones the tests know");
            }
            if (!AddOnLoaded)
            {
                Check(keys.Length == BuiltIns.Length, "with no other mod's events, the settings list only those", "events: " + string.Join(", ", keys));
            }
            Check(RomanceThoughts.All.All(t => RomanceThoughts.Named(t.key) == t) && RomanceThoughts.Named("LRTest_NoSuchEvent") == null,
                "RomanceThoughts.Named finds each event by its key, and gives null for a key no event has");
            string[] labels = RomanceThoughts.All.Take(BuiltIns.Length).Select(t => t.Label).ToArray();
            Check(labels.SequenceEqual(BuiltInLabels) && RomanceThoughts.All.Take(BuiltIns.Length).All(t => !t.Description.NullOrEmpty()),
                "Less Rebuff's own events take their names and descriptions from their defs", "names: " + string.Join(", ", labels));

            // Each index the tests name is that of the event with the same key, so a reordered list can't make a check
            // test the wrong event.
            (int index, string key)[] named =
            {
                (Rebuffed, nameof(Rebuffed)), (HadToRebuff, nameof(HadToRebuff)), (BrokeUp, nameof(BrokeUp)), (CheatedOn, nameof(CheatedOn)),
                (Divorced, nameof(Divorced)), (ProposalRejected, nameof(ProposalRejected))
            };
            string[] misnamed = named.Where(n => n.index >= RomanceThoughts.All.Count || RomanceThoughts.All[n.index].key != n.key)
                .Select(n => n.key + " = " + n.index + (n.index < RomanceThoughts.All.Count ? ", which is " + RomanceThoughts.All[n.index].key : "")).ToArray();
            Check(misnamed.Length == 0, "the event indexes the tests name match the mod's events", "wrong: " + string.Join("; ", misnamed));

            // Before anything below reads the game's limits: these checks put the game's own limits back afterward.
            if (scenario == "main")
            {
                LateChangeChecks();
            }

            // New settings, as for a player without a settings file: a limit for every thought, at the defaults.
            try
            {
                LessRebuffSettings settings = new LessRebuffSettings();
                string fresh = string.Join(", ", RomanceThoughts.All.Take(BuiltIns.Length).Select((t, i) => t.key + " " + settings.MoodLimit(i) + "/" + settings.OpinionLimit(i)));
                Check(Enumerable.Range(0, BuiltIns.Length).All(i => settings.MoodLimit(i) == 1 && settings.OpinionLimit(i) == VanillaOpinion[i])
                    && (AddOnLoaded || settings.CurrentPreset() == LessRebuffSettings.Preset.LessRebuff),
                    "new settings have a limit for every thought, at the defaults: mood 1, opinion as in the game", fresh);
                Check(SamePercents(SettingsPercents(settings), Percents()), "new settings give every strength and duration as in the game: 100%", PercentsText(SettingsPercents(settings)));
            }
            catch (Exception e)
            {
                Check(false, "new settings have a limit for every thought, at the defaults: mood 1, opinion as in the game", "threw " + e.GetType().Name + ": " + e.Message);
            }

            for (int i = 0; i < BuiltIns.Length; i++)
            {
                RomanceThought t = RomanceThoughts.All[i];
                Check(t.MoodDef != null && t.OpinionDef != null, t.key + ": both thoughts found");
                Check(t.VanillaMoodLimit == VanillaMood[i] && t.VanillaOpinionLimit == VanillaOpinion[i], t.key + ": vanilla limits recorded",
                    "mood " + t.VanillaMoodLimit + ", opinion " + t.VanillaOpinionLimit);
                Check(t.VanillaMoodEffects.SequenceEqual(new[] { VanillaMoodEffect[i] }) && t.VanillaOpinionOffsets.SequenceEqual(new[] { VanillaOpinionOffset[i] })
                    && Mathf.Approximately(t.VanillaMoodDays, VanillaMoodDays[i]) && Mathf.Approximately(t.VanillaOpinionDays, VanillaOpinionDays[i])
                    && t.SetsMoodDuration && t.SetsOpinionDuration,
                    t.key + ": the game's own effects and durations recorded, and the event sets both durations",
                    "mood [" + string.Join(", ", t.VanillaMoodEffects) + "] for " + t.VanillaMoodDays + " days, opinion [" + string.Join(", ", t.VanillaOpinionOffsets) + "] for "
                        + t.VanillaOpinionDays + " days, sets durations " + t.SetsMoodDuration + "/" + t.SetsOpinionDuration);
            }

            string[] textKeys = new[]
            {
                "Intro", "Current", "Custom", "ColumnEvent", "ColumnLimit", "ColumnLimit_Desc", "ColumnStrength", "ColumnStrength_Desc",
                "ColumnDuration", "ColumnDuration_Desc", "RowMood", "RowOpinion", "NoLimit", "Off", "Percent", "NotInGame", "LimitTip", "MoodStrengthTip",
                "OpinionStrengthTip", "DurationTip", "DurationShared", "DurationShared_Desc", "LimitSharedMood_Desc", "LimitSharedOpinion_Desc", "ThoughtOffAnyone_Desc",
                "ThoughtOffPerPerson_Desc", "LimitPerStage_Desc", "FirstStage_Desc", "OpinionRounded_Desc", "OffExisting", "OffNothing", "MoodTip", "OpinionTip", "Footnote",
                "Preset_Vanilla", "Preset_Vanilla_Desc", "Preset_LessRebuff", "Preset_LessRebuff_Desc", "Preset_LessRebuffOpinion", "Preset_LessRebuffOpinion_Desc"
            }.Select(k => "LessRebuff_" + k).ToArray();
            string[] missing = textKeys.Where(k => !k.CanTranslate()).ToArray();
            Check(missing.Length == 0, "all " + textKeys.Length + " translation keys exist", string.Join(", ", missing));
            // The keys of the page before strength and duration, which nothing uses now.
            string[] stale = new[] { "ColumnMood", "ColumnMood_Desc", "ColumnOpinion", "ColumnOpinion_Desc", "Vanilla" }.Select(k => "LessRebuff_" + k).Where(k => k.CanTranslate()).ToArray();
            Check(stale.Length == 0, "the page's old translation keys are gone", string.Join(", ", stale));
        }

        private void MainChecks()
        {
            Check(!File.Exists(SettingsPath()), "no settings file at startup");

            // Defaults: Less Rebuff's original behavior.
            CheckLimits("defaults applied at startup", new[] { 1, 1, 1, 1, 1, 1 }, VanillaOpinion);
            CheckValues("defaults applied at startup", Percents());
            Check(Settings.CurrentPreset() == LessRebuffSettings.Preset.LessRebuff, "the defaults are the Less Rebuff preset");
            Check(LessRebuffSettings.AllPresets.OrderBy(x => x).SequenceEqual(Enum.GetValues<LessRebuffSettings.Preset>().OrderBy(x => x)),
                "the list of presets the page shows has every preset once", string.Join(", ", LessRebuffSettings.AllPresets));
            for (int i = 0; i < RomanceThoughts.All.Count; i++)
            {
                ThoughtDef mood = RomanceThoughts.All[i].MoodDef;
                ClearAll();
                Gain(mood, b, c, d);
                List<Thought_Memory> left = Memories(a, mood);
                Check(left.Count == 1 && left[0].otherPawn == d, RomanceThoughts.All[i].key + ": with the defaults, the newest of three mood penalties replaces the others",
                    Describe(left));
                ClearAll();
                Gain(mood, b, b);
                Check(Memories(a, mood).Count == 1, RomanceThoughts.All[i].key + ": with the defaults, a repeat from the same person doesn't stack");
            }
            OpinionStacking("with the defaults", Rebuffed, 3, 3);
            OpinionStacking("with the defaults", HadToRebuff, 3, 3);

            // Vanilla preset.
            Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
            RomanceThoughts.Apply(Settings);
            CheckLimits("Vanilla preset", VanillaMood, VanillaOpinion);
            Check(Settings.CurrentPreset() == LessRebuffSettings.Preset.Vanilla, "the Vanilla preset is recognized");
            for (int i = 0; i < RomanceThoughts.All.Count; i++)
            {
                ThoughtDef mood = RomanceThoughts.All[i].MoodDef;
                ClearAll();
                Gain(mood, b, c, d);
                int expected = Math.Min(3, VanillaMood[i]);
                Check(Memories(a, mood).Count == expected, RomanceThoughts.All[i].key + ": with Vanilla, three mood penalties from three people leave " + expected,
                    Describe(Memories(a, mood)));
            }
            // In the game, mood penalties about different people count in full; about the same person, less.
            ThoughtDef rebuffedMood = RomanceThoughts.All[Rebuffed].MoodDef;
            ClearAll();
            Gain(rebuffedMood, b);
            float one = MoodOffsetOf(a, rebuffedMood);
            ClearAll();
            Gain(rebuffedMood, b, c, d);
            float three = MoodOffsetOf(a, rebuffedMood);
            Check(one < 0f && Mathf.Approximately(three, 3f * one), "with Vanilla, rebuffs by three people count in full", "one " + one + ", three " + three);
            ClearAll();
            Gain(rebuffedMood, b, b, b);
            float same = MoodOffsetOf(a, rebuffedMood);
            float m = rebuffedMood.stackedEffectMultiplier;
            Check(Mathf.Approximately(same, one * (1f + m + m * m)), "with Vanilla, three rebuffs by the same person count less", "three " + same + ", one " + one);
            OpinionStacking("with Vanilla", Rebuffed, 5, 5);

            // Less Rebuff + opinion preset.
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuffOpinion);
            RomanceThoughts.Apply(Settings);
            CheckLimits("Less Rebuff + opinion preset", new[] { 1, 1, 1, 1, 1, 1 }, new[] { 1, 1, 1, 1, 1, 1 });
            Check(Settings.CurrentPreset() == LessRebuffSettings.Preset.LessRebuffOpinion, "the Less Rebuff + opinion preset is recognized");
            OpinionStacking("with Less Rebuff + opinion", Rebuffed, 3, 1);
            OpinionStacking("with Less Rebuff + opinion", HadToRebuff, 3, 1);
            // The limit is per person: a penalty about someone else doesn't remove this one.
            ThoughtDef rebuffedOpinion = RomanceThoughts.All[Rebuffed].OpinionDef;
            ClearAll();
            Gain(rebuffedOpinion, b, c);
            Check(Memories(a, rebuffedOpinion, b).Count == 1 && Memories(a, rebuffedOpinion, c).Count == 1,
                "with Less Rebuff + opinion, a penalty about one person stays when another person gives the same one", Describe(Memories(a, rebuffedOpinion)));

            PresetStorageChecks();

            // A custom limit above the game's own, and a limit set to the game's own value.
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            Settings.SetMoodLimit(BrokeUp, 3);
            RomanceThoughts.Apply(Settings);
            Check(RomanceThoughts.All[BrokeUp].MoodDef.stackLimit == 3, "a custom mood limit of 3 is applied");
            Check(Settings.CurrentPreset() == null, "custom settings match no preset");
            ClearAll();
            Gain(RomanceThoughts.All[BrokeUp].MoodDef, b, c, d);
            Check(Memories(a, RomanceThoughts.All[BrokeUp].MoodDef).Count == 3, "with a custom limit of 3, three break-ups stack (the game allows 2)");

            // A limit of 0 turns the penalty off: the game adds it, then drops it at once. One the colonist had before goes
            // the next time they get the same penalty: for mood, from anyone (a repeat from the same person renews it
            // first); for opinion, about the same person.
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            RomanceThoughts.Apply(Settings);
            ClearAll();
            Gain(rebuffedMood, b);
            Gain(rebuffedOpinion, b, c);
            Settings.SetMoodLimit(Rebuffed, 0);
            Settings.SetOpinionLimit(Rebuffed, 0);
            RomanceThoughts.Apply(Settings);
            Check(rebuffedMood.stackLimit == 0 && rebuffedOpinion.stackLimitForSameOtherPawn == 0, "limits of 0 are applied",
                "mood " + rebuffedMood.stackLimit + ", opinion " + rebuffedOpinion.stackLimitForSameOtherPawn);
            Gain(rebuffedMood, b);
            Gain(rebuffedOpinion, b);
            Check(Memories(a, rebuffedMood).Count == 0 && Memories(a, rebuffedOpinion, b).Count == 0 && Memories(a, rebuffedOpinion, c).Count == 1,
                "with limits of 0, a rebuff takes away the mood penalty the colonist had, and their opinion penalty about that person, but not one about someone else",
                "mood: " + Describe(Memories(a, rebuffedMood)) + "; opinion: " + Describe(Memories(a, rebuffedOpinion)));
            ClearAll();
            Gain(rebuffedMood, b, c);
            Gain(rebuffedOpinion, b, c);
            Check(Memories(a, rebuffedMood).Count == 0 && Memories(a, rebuffedOpinion).Count == 0 && MoodOffsetOf(a, rebuffedMood) == 0f,
                "with limits of 0, rebuffs by two people leave no mood or opinion penalty",
                "mood: " + Describe(Memories(a, rebuffedMood)) + "; opinion: " + Describe(Memories(a, rebuffedOpinion)));
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            RomanceThoughts.Apply(Settings);
            ClearAll();

            ValueChecks();
            OffValueChecks();
            ExactDefaultChecks();
            StageChangeChecks();
            ExplicitChoiceChecks();
            LimitStepChecks();
            EventTipChecks();
            NullArgumentChecks();
        }

        // Strength and duration: percentages of the game's own values, which the page sets for each event's mood and
        // opinion penalty. The game reads a mood penalty's strength, and both penalties' duration, from the thought each
        // time, so a change applies to the penalties colonists already have too; each opinion penalty keeps the strength it
        // started with, so a change applies to new ones. The settings go back to the defaults after.
        private void ValueChecks()
        {
            RomanceThought rebuffed = RomanceThoughts.All[Rebuffed], brokeUp = RomanceThoughts.All[BrokeUp];
            ThoughtDef rebuffedMood = rebuffed.MoodDef, rebuffedOpinion = rebuffed.OpinionDef;

            // Strength. The opinion penalty brings its mood penalty, through the thought's thoughtToMake.
            ClearAll();
            Gain(rebuffedOpinion, b);
            float moodBefore = MoodOffsetOf(a, rebuffedMood), opinionBefore = OpinionOf(rebuffedOpinion, b);
            Settings.SetMoodStrength(rebuffed, 50);
            Settings.SetOpinionStrength(rebuffed, 50);
            RomanceThoughts.Apply(Settings);
            CheckValues("mood and opinion strengths of 50% for Rebuffed", Percents((Rebuffed, MoodStrengthPart, 50), (Rebuffed, OpinionStrengthPart, 50)));
            float moodAfter = MoodOffsetOf(a, rebuffedMood), opinionKept = OpinionOf(rebuffedOpinion, b);
            Check(moodBefore < 0f && Mathf.Approximately(moodAfter, moodBefore / 2f), "a mood strength of 50% halves the mood penalty a colonist already has, at once",
                "before " + moodBefore + ", after " + moodAfter);
            Gain(rebuffedOpinion, c);
            float opinionNew = OpinionOf(rebuffedOpinion, c);
            Check(opinionBefore < 0f && Mathf.Approximately(opinionKept, opinionBefore) && Mathf.Approximately(opinionNew, opinionBefore / 2f),
                "an opinion strength of 50% halves new opinion penalties, and leaves those colonists already have",
                "before " + opinionBefore + ", the same one after " + opinionKept + ", a new one " + opinionNew);
            string moodTip = SettingsWindow.CellTip(rebuffed, Settings, false, SettingsWindow.Strength) ?? "";
            string opinionTip = SettingsWindow.CellTip(rebuffed, Settings, true, SettingsWindow.Strength) ?? "";
            Check(moodTip.Contains("-2.5") && moodTip.Contains("-5") && opinionTip.Contains("-5") && opinionTip.Contains("-10"),
                "a strength's tooltip gives the penalty with the settings, and in the game", moodTip + " / " + opinionTip);

            // Duration: the colonist has both penalties about b, 15 and 40 days old. Their thoughts then last half as long,
            // 12.5 and 30 days, which the penalties are older than, then one and a half times as long, 37.5 and 90 days.
            ThoughtDef brokeUpMood = brokeUp.MoodDef, brokeUpOpinion = brokeUp.OpinionDef;
            ClearAll();
            Gain(brokeUpOpinion, b);
            Thought_Memory moodMemory = Memories(a, brokeUpMood, b).FirstOrDefault(), opinionMemory = Memories(a, brokeUpOpinion, b).FirstOrDefault();
            if (Check(moodMemory != null && opinionMemory != null, "BrokeUp's opinion penalty brings its mood penalty"))
            {
                moodMemory.age = 15 * GenDate.TicksPerDay;
                opinionMemory.age = 40 * GenDate.TicksPerDay;
                bool keptBefore = !moodMemory.ShouldDiscard && !opinionMemory.ShouldDiscard;
                Settings.SetMoodDuration(brokeUp, 50);
                Settings.SetOpinionDuration(brokeUp, 50);
                RomanceThoughts.Apply(Settings);
                int moodHalf = moodMemory.DurationTicks, opinionHalf = opinionMemory.DurationTicks;
                bool goneAtHalf = moodMemory.ShouldDiscard && opinionMemory.ShouldDiscard;
                Settings.SetMoodDuration(brokeUp, 150);
                Settings.SetOpinionDuration(brokeUp, 150);
                RomanceThoughts.Apply(Settings);
                Check(keptBefore && goneAtHalf && moodHalf == 750000 && opinionHalf == 1800000 && !moodMemory.ShouldDiscard && !opinionMemory.ShouldDiscard
                    && moodMemory.DurationTicks == 2250000 && opinionMemory.DurationTicks == 5400000,
                    "a duration applies at once to the penalties colonists already have, mood and opinion: at 50% they are past it, at 150% they last longer",
                    "kept before " + keptBefore + "; at 50%: " + moodHalf + " and " + opinionHalf + " ticks, past them " + goneAtHalf + "; at 150%: " + moodMemory.DurationTicks
                        + " and " + opinionMemory.DurationTicks + ", past them " + moodMemory.ShouldDiscard + "/" + opinionMemory.ShouldDiscard);
            }
            CheckValues("those, and mood and opinion durations of 150% for BrokeUp",
                Percents((Rebuffed, MoodStrengthPart, 50), (Rebuffed, OpinionStrengthPart, 50), (BrokeUp, MoodDurationPart, 150), (BrokeUp, OpinionDurationPart, 150)));
            string durationTip = SettingsWindow.CellTip(brokeUp, Settings, false, SettingsWindow.Duration) ?? "";
            string limitTip = SettingsWindow.CellTip(brokeUp, Settings, false, SettingsWindow.Limit) ?? "";
            Check(durationTip.Contains("37.5") && durationTip.Contains("25") && limitTip.Contains(SettingsWindow.LimitText(VanillaMood[BrokeUp])),
                "a duration's tooltip gives the days with the settings, and in the game, and a limit's gives the game's own", durationTip + " / " + limitTip);

            // Presets: Vanilla gives the game's own values back, and the other two leave them as they are, so they are
            // recognized whatever the values.
            int[][] changed = SettingsPercents(Settings);
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuffOpinion);
            bool keptByOpinion = SamePercents(SettingsPercents(Settings), changed) && Settings.CurrentPreset() == LessRebuffSettings.Preset.LessRebuffOpinion;
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            bool keptByLessRebuff = SamePercents(SettingsPercents(Settings), changed) && Settings.CurrentPreset() == LessRebuffSettings.Preset.LessRebuff;
            Check(!SamePercents(changed, Percents()) && keptByOpinion && keptByLessRebuff,
                "the Less Rebuff presets leave strength and duration as they are, and are recognized whatever they are", PercentsText(SettingsPercents(Settings)));
            Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
            bool vanilla = Settings.CurrentPreset() == LessRebuffSettings.Preset.Vanilla;
            Settings.SetOpinionDuration(rebuffed, 90);
            bool notVanilla = Settings.CurrentPreset() == null;
            Settings.SetOpinionDuration(rebuffed, 100);
            RomanceThoughts.Apply(Settings);
            Check(vanilla && notVanilla && Settings.CurrentPreset() == LessRebuffSettings.Preset.Vanilla,
                "the Vanilla preset gives the game's own strengths and durations, and with any other, the settings aren't Vanilla",
                "Vanilla " + vanilla + ", then with one duration at 90% " + (notVanilla ? "Custom" : "still a preset"));
            CheckValues("after the Vanilla preset", Percents());

            // The setters store what loading the settings would: 10% to 200%, between the steps too; any other value gives
            // 100%.
            (int percent, int stored)[] cases = { (250, 100), (5, 100), (0, 100), (-10, 100), (55, 55), (10, 10), (200, 200) };
            string wrongSet = "";
            foreach ((int percent, int stored) in cases)
            {
                Settings.SetMoodStrength(rebuffed, percent);
                Settings.SetOpinionStrength(rebuffed, percent);
                Settings.SetMoodDuration(rebuffed, percent);
                Settings.SetOpinionDuration(rebuffed, percent);
                int[] got = { Settings.MoodStrength(rebuffed), Settings.OpinionStrength(rebuffed), Settings.MoodDuration(rebuffed), Settings.OpinionDuration(rebuffed) };
                if (got.Any(value => value != stored))
                {
                    wrongSet += percent + " gives " + string.Join("/", got) + "; ";
                }
            }
            Check(wrongSet.Length == 0, "setting a strength or duration of 10% to 200% keeps it, between the steps too, and any other value gives 100%, as loading the settings would",
                wrongSet);

            // The page's [-] and [+]: steps of 10% from 10% to 200%, and from a value between the steps, to the next step.
            int[][] steps =
            {
                new[] { 100, 90, 110 }, new[] { 10, 10, 20 }, new[] { 200, 190, 200 }, new[] { 105, 100, 110 }, new[] { 15, 10, 20 }, new[] { 195, 190, 200 },
                new[] { 55, 50, 60 }
            };
            string wrongStep = string.Join("; ", steps
                .Where(x => LessRebuffSettings.StepPercent(x[0], -1) != x[1] || LessRebuffSettings.StepPercent(x[0], 1) != x[2])
                .Select(x => x[0] + "%: [-] " + LessRebuffSettings.StepPercent(x[0], -1) + ", [+] " + LessRebuffSettings.StepPercent(x[0], 1)));
            HashSet<int> offered = ReachablePercents(LessRebuffSettings.DefaultPercent);
            Check(wrongStep.Length == 0 && offered.SetEquals(Enumerable.Range(1, 20).Select(x => 10 * x)),
                "the strength and duration buttons step by 10%, from 10% to 200%, and from a value between the steps to the next one",
                wrongStep + "; from 100% they offer " + string.Join(" ", offered.OrderBy(x => x)));

            Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            RomanceThoughts.Apply(Settings);
            ClearAll();
        }

        // Every percentage the strength and duration buttons can reach from start.
        private static HashSet<int> ReachablePercents(int start)
        {
            HashSet<int> seen = new HashSet<int> { start };
            Queue<int> queue = new Queue<int>(seen);
            while (queue.Count > 0)
            {
                int percent = queue.Dequeue();
                foreach (int next in new[] { LessRebuffSettings.StepPercent(percent, -1), LessRebuffSettings.StepPercent(percent, 1) })
                {
                    if (seen.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
            return seen;
        }

        // The opinion the colonist's first penalty of the thought about the pawn gives, or NaN if they have none.
        private float OpinionOf(ThoughtDef def, Pawn about)
        {
            List<Thought_Memory> memories = Memories(a, def, about);
            return memories.Count > 0 ? ((ISocialThought)memories[0]).OpinionOffset() : float.NaN;
        }

        // Another mod calling the mod's public methods with null gets an ArgumentNullException that names the argument,
        // not a NullReferenceException from inside them, and nothing changes.
        private void NullArgumentChecks()
        {
            string Limits() => string.Join(" ", RomanceThoughts.All.Select(t => t.MoodDef?.stackLimit + "/" + t.OpinionDef?.stackLimitForSameOtherPawn + "/"
                + t.MoodDef?.stages[0]?.baseMoodEffect + "/" + t.OpinionDef?.durationDays));
            static string Thrown(Action call)
            {
                try
                {
                    call();
                    return "nothing";
                }
                catch (ArgumentNullException e)
                {
                    return "ArgumentNullException(" + e.ParamName + ")";
                }
                catch (Exception e)
                {
                    return e.GetType().Name;
                }
            }
            string before = Limits();
            string apply = Thrown(() => RomanceThoughts.Apply(null));
            string draw = Thrown(() => SettingsWindow.Draw(SettingsRect, null));
            string tip = Thrown(() => SettingsWindow.EventTip(null));
            string named = Thrown(() => RomanceThoughts.Named(null));
            string[] settings =
            {
                Thrown(() => Settings.MoodLimit(null)), Thrown(() => Settings.OpinionLimit(null)),
                Thrown(() => Settings.SetMoodLimit(null, 1)), Thrown(() => Settings.SetOpinionLimit(null, 1)),
                Thrown(() => Settings.MoodStrength(null)), Thrown(() => Settings.OpinionStrength(null)),
                Thrown(() => Settings.MoodDuration(null)), Thrown(() => Settings.OpinionDuration(null)),
                Thrown(() => Settings.SetMoodStrength(null, 50)), Thrown(() => Settings.SetOpinionStrength(null, 50)),
                Thrown(() => Settings.SetMoodDuration(null, 50)), Thrown(() => Settings.SetOpinionDuration(null, 50))
            };
            string after = Limits();
            Check(apply == "ArgumentNullException(settings)" && draw == "ArgumentNullException(settings)" && tip == "ArgumentNullException(t)"
                && named == "ArgumentNullException(key)" && settings.All(x => x == "ArgumentNullException(t)") && after == before,
                "the mod's public methods, given null, throw an ArgumentNullException that names the argument, and change nothing",
                "Apply: " + apply + ", Draw: " + draw + ", EventTip: " + tip + ", Named: " + named + ", the settings' methods: " + string.Join(", ", settings)
                    + "; limits " + before + " then " + after);
        }

        /// <summary>
        /// Each event's tooltip, also for thoughts another mod might change: a null first stage, which the game allows; a
        /// <c>labelSocial</c>, which the Social tab shows in place of the label and which names people with
        /// <c>{OTHERPAWN_...}</c>; or no mood thought at all. Each change is put back right after.
        /// </summary>
        private void EventTipChecks()
        {
            RomanceThought t = RomanceThoughts.All[Rebuffed];
            ThoughtDef moodDef = t.MoodDef, opinionDef = t.OpinionDef;
            ThoughtStage moodStage = moodDef.stages[0], opinionStage = opinionDef.stages[0];
            string description = t.Description;
            string moodLabel = moodStage.label.Replace("{0}", "...");
            string opinionLabel = opinionStage.label.Replace("{0}", "...");

            string[] lines = TipLines(t);
            Check(lines.Length == 4 && lines[0] == description && lines[1] == "" && lines[2].Quotes(moodLabel) && lines[3].Quotes(opinionLabel),
                "Rebuffed: the tooltip has the description, a blank line, then the mood and opinion lines", string.Join(" / ", lines));

            try
            {
                moodDef.stages[0] = null;
                lines = TipLines(t);
            }
            finally
            {
                moodDef.stages[0] = moodStage;
            }
            Check(lines.Length == 3 && lines[1] == "" && lines[2].Quotes(opinionLabel),
                "with a null first mood stage, the tooltip leaves the mood line out and keeps the blank line", string.Join(" / ", lines));

            try
            {
                opinionDef.stages[0] = null;
                lines = TipLines(t);
            }
            finally
            {
                opinionDef.stages[0] = opinionStage;
            }
            Check(lines.Length == 3 && lines[1] == "" && lines[2].Quotes(moodLabel),
                "with a null first opinion stage, the tooltip leaves the opinion line out", string.Join(" / ", lines));

            try
            {
                t.MoodDef = null;
                lines = TipLines(t);
            }
            finally
            {
                t.MoodDef = moodDef;
            }
            Check(lines.Length == 3 && lines[1] == "" && lines[2].Quotes(opinionLabel),
                "with no mood thought, the opinion line still follows a blank line", string.Join(" / ", lines));

            string labelSocial = opinionStage.labelSocial;
            try
            {
                opinionStage.labelSocial = "snubbed by {OTHERPAWN_labelShort}";
                lines = TipLines(t);
            }
            finally
            {
                opinionStage.labelSocial = labelSocial;
            }
            Check(lines.Length == 4 && lines[3].Quotes("snubbed by ..."),
                "with a labelSocial, the opinion line shows it, with \"...\" for the person", string.Join(" / ", lines));

            // The tooltip gives the game's own values, which the thoughts no longer have once the settings change them.
            string[] before = TipLines(t), after;
            float changedEffect, changedDays;
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Settings.SetMoodStrength(t, 50);
                Settings.SetMoodDuration(t, 50);
                Settings.SetOpinionStrength(t, 150);
                Settings.SetOpinionDuration(t, 150);
                RomanceThoughts.Apply(Settings);
                changedEffect = moodStage.baseMoodEffect;
                changedDays = opinionDef.durationDays;
                after = TipLines(t);
            }
            finally
            {
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
            Check(Mathf.Approximately(changedEffect, -2.5f) && Mathf.Approximately(changedDays, 15f) && before.Length == 4 && before.SequenceEqual(after)
                && before[2].Contains("-5") && before[3].Contains("-10"),
                "with other strengths and durations, the tooltip still gives the game's own values",
                "the thoughts at " + changedEffect + " mood and " + changedDays + " days: " + string.Join(" / ", before) + ", then " + string.Join(" / ", after));

            Check(t.MoodDef == moodDef && moodDef.stages[0] == moodStage && opinionDef.stages[0] == opinionStage && opinionStage.labelSocial == labelSocial
                && Mathf.Approximately(moodStage.baseMoodEffect, VanillaMoodEffect[Rebuffed]) && Mathf.Approximately(opinionDef.durationDays, VanillaOpinionDays[Rebuffed]),
                "after that, the thoughts are as the game loaded them");
        }

        // The event's tooltip, line by line, or the exception it threw.
        private static string[] TipLines(RomanceThought t)
        {
            try
            {
                return SettingsWindow.EventTip(t).Split('\n');
            }
            catch (Exception e)
            {
                return new[] { "threw " + e.GetType().Name + ": " + e.Message };
            }
        }

        // A preset keeps its values when the game's own limits change, as a later version or another mod might change them.
        // Only the values the mod recorded are changed here, each put back right after. Then the setters' out-of-range values.
        private void PresetStorageChecks()
        {
            RomanceThought t = RomanceThoughts.All[BrokeUp];
            int vanillaMood = t.VanillaMoodLimit, vanillaOpinion = t.VanillaOpinionLimit;
            int newMood = vanillaMood + 2, newOpinion = vanillaOpinion + 2;

            // { preset, its mood and opinion limits for BrokeUp once the game's own change }
            (LessRebuffSettings.Preset preset, int mood, int opinion)[] expected =
            {
                (LessRebuffSettings.Preset.Vanilla, newMood, newOpinion),
                (LessRebuffSettings.Preset.LessRebuff, 1, newOpinion),
                (LessRebuffSettings.Preset.LessRebuffOpinion, 1, 1)
            };
            foreach ((LessRebuffSettings.Preset preset, int mood, int opinion) in expected)
            {
                Settings.ApplyPreset(preset);
                int gotMood, gotOpinion;
                try
                {
                    t.VanillaMoodLimit = newMood;
                    t.VanillaOpinionLimit = newOpinion;
                    gotMood = Settings.MoodLimit(BrokeUp);
                    gotOpinion = Settings.OpinionLimit(BrokeUp);
                }
                finally
                {
                    t.VanillaMoodLimit = vanillaMood;
                    t.VanillaOpinionLimit = vanillaOpinion;
                }
                Check(gotMood == mood && gotOpinion == opinion,
                    preset + " preset: when the game's own BrokeUp limits change from " + vanillaMood + " and " + vanillaOpinion + " to " + newMood + " and " + newOpinion + ", its limits are " + mood + " and " + opinion,
                    "got " + gotMood + " and " + gotOpinion);
            }

            // Also a mood 1 picked while the game's own limit was 1 too.
            int moodAfter;
            try
            {
                t.VanillaMoodLimit = 1;
                Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
                t.VanillaMoodLimit = newMood;
                moodAfter = Settings.MoodLimit(BrokeUp);
            }
            finally
            {
                t.VanillaMoodLimit = vanillaMood;
            }
            Check(moodAfter == 1, "Less Rebuff preset: a mood limit of 1 picked while the game's own was also 1 stays 1 when the game's own changes", "got " + moodAfter);

            // The settings file keeps the preset's 1s, and they load back as 1s.
            LessRebuffMod mod = LoadedModManager.GetMod<LessRebuffMod>();
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuffOpinion);
            mod.WriteSettings();
            string xml = File.ReadAllText(SettingsPath());
            string[] alreadyOne = Enumerable.Range(0, RomanceThoughts.All.Count).Where(i => VanillaOpinion[i] == 1).Select(i => RomanceThoughts.All[i].key).ToArray();
            Check(alreadyOne.All(k => xml.Contains("<opinion_" + k + ">1</opinion_" + k + ">")),
                "Less Rebuff + opinion saves 1, not vanilla, for " + string.Join(", ", alreadyOne) + ", whose limit in the game is also 1", xml);
            LessRebuffSettings loaded = LoadedModManager.ReadModSettings<LessRebuffSettings>(mod.Content.FolderName, mod.GetType().Name);
            int loadedOpinion;
            try
            {
                t.VanillaOpinionLimit = newOpinion;
                loadedOpinion = loaded.OpinionLimit(BrokeUp);
            }
            finally
            {
                t.VanillaOpinionLimit = vanillaOpinion;
            }
            Check(loadedOpinion == 1, "loaded back, those 1s stay 1 when the game's own limit changes", "got " + loadedOpinion);

            // The setters store what loading the settings would: 0 is kept (off), -1 (Vanilla) follows the game, and any
            // other negative value gives the default: mood 1, opinion as in the game.
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            Settings.SetMoodLimit(Rebuffed, 0);
            int zero = Settings.MoodLimit(Rebuffed);
            Settings.SetOpinionLimit(Rebuffed, 0);
            int opinionZero = Settings.OpinionLimit(Rebuffed);
            Settings.SetMoodLimit(Rebuffed, -5);
            int minusFive = Settings.MoodLimit(Rebuffed);
            Settings.SetOpinionLimit(Rebuffed, -5);
            int opinionMinusFive = Settings.OpinionLimit(Rebuffed);
            Settings.SetMoodLimit(Rebuffed, LessRebuffSettings.Vanilla);
            int followsGame = Settings.MoodLimit(Rebuffed);
            Check(zero == 0 && opinionZero == 0 && minusFive == 1 && opinionMinusFive == VanillaOpinion[Rebuffed] && followsGame == VanillaMood[Rebuffed],
                "setting a limit of 0 stores 0, -1 follows the game, and -5 gives the default (mood 1, opinion as in the game), as loading the settings would",
                "mood 0 -> " + zero + ", opinion 0 -> " + opinionZero + ", mood -5 -> " + minusFive + ", opinion -5 -> " + opinionMinusFive + ", mood -1 -> " + followsGame);
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            Check(t.VanillaMoodLimit == VanillaMood[BrokeUp] && t.VanillaOpinionLimit == VanillaOpinion[BrokeUp], "after that, the recorded game limits are as the game loaded them");
        }

        // The settings page's [-] and [+] buttons: 0 (off) to 10, or to the game's own limit if that is higher, and also
        // a negative game limit (no limit), which only another mod would set, above the highest.
        // A limit of 0 stops new penalties, but those colonists have stay until they wear off or the colonist gets the same
        // penalty again. The game reads a mood penalty's strength, and every penalty's duration, from the thought each
        // time, so those settings still change them, and the page keeps their buttons, with a tooltip that says so. An
        // opinion penalty keeps the strength it started with, so with its limit at 0 its strength changes nothing, and the
        // page makes its buttons inactive. The settings go back as they were after.
        // A thought's first stage may be null, as the game allows: the strength's tooltip then has no value to give, but
        // with the penalty off it must still say what the strength does. The stages go back after.
        private void OffValueChecks()
        {
            RomanceThought t = RomanceThoughts.All[Rebuffed];
            ThoughtDef mood = t.MoodDef, opinion = t.OpinionDef;
            ThoughtStage moodStage = mood.stages[0], opinionStage = opinion.stages[0];
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                RestoreStored(NoneStored());
                RomanceThoughts.Apply(Settings);
                ClearAll();
                Gain(mood, b);
                Gain(opinion, b);
                Thought_Memory moodMemory = Memories(a, mood).FirstOrDefault();
                Thought_MemorySocial opinionMemory = Memories(a, opinion).FirstOrDefault() as Thought_MemorySocial;
                float effect = MoodOffsetOf(a, mood);
                if (!Check(moodMemory != null && opinionMemory != null && effect < 0f, "with the defaults, a rebuffed colonist has both of its penalties"))
                {
                    return;
                }
                float offset = opinionMemory.opinionOffset;
                int moodTicks = moodMemory.DurationTicks, opinionTicks = opinionMemory.DurationTicks;
                Settings.SetMoodLimit(t, 0);
                Settings.SetOpinionLimit(t, 0);
                Settings.SetMoodStrength(t, 50);
                Settings.SetMoodDuration(t, 50);
                Settings.SetOpinionStrength(t, 50);
                Settings.SetOpinionDuration(t, 50);
                RomanceThoughts.Apply(Settings);
                bool kept = Memories(a, mood).Count == 1 && Memories(a, opinion).Count == 1;
                float effectNow = MoodOffsetOf(a, mood);
                Check(kept && Mathf.Approximately(effectNow, effect / 2f) && Math.Abs(moodMemory.DurationTicks - moodTicks / 2) <= 1
                    && Math.Abs(opinionMemory.DurationTicks - opinionTicks / 2) <= 1 && Mathf.Approximately(opinionMemory.opinionOffset, offset),
                    "with both limits of Rebuffed at 0, the penalties a colonist already has stay; its mood strength and both durations of 50% still halve them, while its opinion strength leaves theirs",
                    "kept " + kept + ", mood " + effectNow + " (was " + effect + "), " + moodMemory.DurationTicks + " ticks (was " + moodTicks + "), opinion "
                        + opinionMemory.opinionOffset + " (was " + offset + "), " + opinionMemory.DurationTicks + " ticks (was " + opinionTicks + ")");

                (bool opinion, int column)[] values = { (false, SettingsWindow.Strength), (false, SettingsWindow.Duration), (true, SettingsWindow.Strength), (true, SettingsWindow.Duration) };
                bool[] applies = values.Select(v => SettingsWindow.ValueApplies(t, Settings, v.opinion, v.column)).ToArray();
                Check(applies.SequenceEqual(new[] { true, true, false, true }),
                    "with both limits at 0, the page keeps the buttons of the mood strength and both durations, which still apply to the penalties colonists have, and makes the opinion strength's inactive",
                    "mood strength, mood duration, opinion strength, opinion duration: " + string.Join(", ", applies));
                string existing = "LessRebuff_OffExisting".Translate().Resolve(), nothing = "LessRebuff_OffNothing".Translate().Resolve();
                string[] tips = values.Select(v => SettingsWindow.CellTip(t, Settings, v.opinion, v.column) ?? "").ToArray();
                Check(tips[0].Contains(existing) && tips[1].Contains(existing) && !tips[2].Contains(existing) && tips[2].Contains(nothing) && tips[3].Contains(existing),
                    "their tooltips say which apply only to the penalties colonists already have, and which does nothing", string.Join(" | ", tips));
                Settings.SetMoodLimit(t, 1);
                Settings.SetOpinionLimit(t, 1);
                tips = values.Select(v => SettingsWindow.CellTip(t, Settings, v.opinion, v.column) ?? "").ToArray();
                Check(tips.All(tip => !tip.Contains(existing) && !tip.Contains(nothing)), "with the limits above 0, they don't", string.Join(" | ", tips));

                ClearAll();
                mood.stages[0] = null;
                opinion.stages[0] = null;
                string[] nullTips = new[] { false, true }.Select(side => SettingsWindow.CellTip(t, Settings, side, SettingsWindow.Strength)).ToArray();
                Check(nullTips.All(tip => tip == null), "with a null first stage, and the limits above 0, the strengths have no tooltip",
                    string.Join(" | ", nullTips.Select(tip => tip ?? "none")));
                Settings.SetMoodLimit(t, 0);
                Settings.SetOpinionLimit(t, 0);
                nullTips = new[] { false, true }.Select(side => SettingsWindow.CellTip(t, Settings, side, SettingsWindow.Strength)).ToArray();
                Check(nullTips[0] == existing && nullTips[1] == nothing,
                    "with a null first stage, and both limits at 0, the strengths' tooltips still say that the mood strength applies only to the penalties colonists already have, and the opinion strength does nothing",
                    string.Join(" | ", nullTips.Select(tip => tip ?? "none")));
            }
            finally
            {
                mood.stages[0] = moodStage;
                opinion.stages[0] = opinionStage;
                ClearAll();
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // At 100%, a strength or duration must be the game's own value, exactly. Another mod's value may have more decimals
        // than the game's, and float arithmetic doesn't give every such value back: 0.041 times 100, then divided by 100, is
        // a little less, which makes a duration of 0.041 days a tick shorter. First every value with up to three decimals,
        // from -100 to 100, as the game reads it from a def; then the mood thought of Rebuffed, with 0.041 days recorded as
        // the game's own duration. The settings and the duration go back after.
        private void ExactDefaultChecks()
        {
            int count = 0;
            List<string> changed = new List<string>();
            for (int n = -100000; n <= 100000; n++, count++)
            {
                string text = (n / 1000m).ToString(CultureInfo.InvariantCulture);
                float value = float.Parse(text, CultureInfo.InvariantCulture), scaled = RomanceThoughts.Scaled(value, LessRebuffSettings.DefaultPercent);
                if (BitConverter.SingleToInt32Bits(scaled) != BitConverter.SingleToInt32Bits(value))
                {
                    changed.Add(text + " gives " + scaled.ToString("R", CultureInfo.InvariantCulture));
                }
            }
            Check(changed.Count == 0, "at 100%, each of the " + count + " values with up to three decimals from -100 to 100 is exactly the game's own",
                changed.Count + " are not, as " + string.Join(", ", changed.Take(5)));

            RomanceThought t = RomanceThoughts.All[Rebuffed];
            float game = t.VanillaMoodDays;
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                RestoreStored(NoneStored());
                t.VanillaMoodDays = 0.041f;
                RomanceThoughts.Apply(Settings);
                float days = t.MoodDef.durationDays;
                Check(BitConverter.SingleToInt32Bits(days) == BitConverter.SingleToInt32Bits(0.041f) && t.MoodDef.DurationTicks == 2460,
                    "with 0.041 days recorded as the game's own duration of a thought, at 100% the thought lasts exactly that, 2460 ticks",
                    days.ToString("R", CultureInfo.InvariantCulture) + " days, " + t.MoodDef.DurationTicks + " ticks");
            }
            finally
            {
                t.VanillaMoodDays = game;
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // Another mod can change a thought's stages after startup, as by putting a new one before the others. Each stage's
        // strength is a percentage of the value it had when the mod first saw it: the others keep theirs, and the new one
        // is scaled from its own, once, however often the settings are applied. The stage and settings go back after.
        private void StageChangeChecks()
        {
            RomanceThought t = RomanceThoughts.All[Rebuffed];
            ThoughtDef mood = t.MoodDef;
            ThoughtStage added = new ThoughtStage { label = "rebuffed hard (test)", baseMoodEffect = -30f };
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                ClearAll();
                mood.stages.Insert(0, added);
                Settings.SetMoodStrength(t, 50);
                RomanceThoughts.Apply(Settings);
                RomanceThoughts.Apply(Settings);
                float[] half = mood.stages.Select(s => s.baseMoodEffect).ToArray();
                mood.stages.Remove(added);
                Settings.SetMoodStrength(t, LessRebuffSettings.DefaultPercent);
                RomanceThoughts.Apply(Settings);
                float[] full = mood.stages.Select(s => s.baseMoodEffect).ToArray();
                float own = VanillaMoodEffect[Rebuffed];
                Check(half.Length == 2 && Mathf.Approximately(half[0], -15f) && Mathf.Approximately(half[1], own / 2f) && full.Length == 1 && Mathf.Approximately(full[0], own),
                    "with a stage another mod put first after startup, a strength of 50% halves each stage's own value, once however often it is applied, and 100% then gives the game's own back",
                    "at 50% [" + string.Join(", ", half) + "], expected [-15, " + own / 2f + "]; at 100% [" + string.Join(", ", full) + "], expected [" + own + "]");
            }
            finally
            {
                mood.stages.Remove(added);
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // A limit the player sets, with a preset or a button, stays as set, also when it is the event's default then: an
        // add-on's update, or a later version of this mod, can change the default, which must not change the player's
        // choice. A limit the player never set follows the default, whatever it becomes. The defaults change here as such
        // an update would change them, through the mod's InternalsVisibleTo; they and the settings are put back after.
        private void ExplicitChoiceChecks()
        {
            RomanceThought had = RomanceThoughts.All[HadToRebuff], divorced = RomanceThoughts.All[Divorced], cheated = RomanceThoughts.All[CheatedOn];
            (RomanceThought t, int mood, int opinion)[] defaults = new[] { had, divorced, cheated }.Select(t => (t, t.DefaultMoodLimit, t.DefaultOpinionLimit)).ToArray();
            Dictionary<string, int>[] saved = SaveStored();
            LessRebuffMod mod = LoadedModManager.GetMod<LessRebuffMod>();
            try
            {
                // The Vanilla preset on HadToRebuff, whose opinion default is the game's own limit (-1), as the preset's.
                RestoreStored(NoneStored());
                Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                had.DefaultMoodLimit = 3;
                had.DefaultOpinionLimit = 3;
                int vanillaMood = Settings.MoodLimit(had), vanillaOpinion = Settings.OpinionLimit(had);
                LessRebuffSettings.Preset? vanillaCurrent = Settings.CurrentPreset();
                Check(vanillaMood == VanillaMood[HadToRebuff] && vanillaOpinion == VanillaOpinion[HadToRebuff] && vanillaCurrent == LessRebuffSettings.Preset.Vanilla,
                    "the Vanilla preset's limits stay the game's own when the event's defaults change, also one that was the default, and the preset stays current",
                    "mood " + vanillaMood + ", opinion " + vanillaOpinion + ", current preset " + (vanillaCurrent?.ToString() ?? "none"));
                had.DefaultMoodLimit = defaults[0].mood;
                had.DefaultOpinionLimit = defaults[0].opinion;

                // The Less Rebuff preset gives HadToRebuff a mood limit of 1, its default; saved, and loaded back, it stays 1.
                RestoreStored(NoneStored());
                Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
                mod.WriteSettings();
                string xml = File.ReadAllText(SettingsPath());
                had.DefaultMoodLimit = 3;
                int lessRebuffMood = Settings.MoodLimit(had);
                LessRebuffSettings.Preset? lessRebuffCurrent = Settings.CurrentPreset();
                int loadedMood = LoadedModManager.ReadModSettings<LessRebuffSettings>(mod.Content.FolderName, mod.GetType().Name).MoodLimit(had);
                Check(lessRebuffMood == 1 && loadedMood == 1 && lessRebuffCurrent == LessRebuffSettings.Preset.LessRebuff
                    && xml.Contains("<mood_HadToRebuff>1</mood_HadToRebuff>") && xml.Contains("<opinion_HadToRebuff>-1</opinion_HadToRebuff>"),
                    "the Less Rebuff preset saves every limit it sets, also those equal to the event's default, which then stay when the default changes",
                    "mood " + lessRebuffMood + ", loaded back " + loadedMood + ", current preset " + (lessRebuffCurrent?.ToString() ?? "none") + "; file:\n" + xml);
                had.DefaultMoodLimit = defaults[0].mood;

                // With the buttons: the mood limit of Divorced set to 1, its default, and that of CheatedOn never set.
                RestoreStored(NoneStored());
                Settings.SetMoodLimit(divorced, 1);
                divorced.DefaultMoodLimit = 3;
                cheated.DefaultMoodLimit = 3;
                int set = Settings.MoodLimit(divorced), unset = Settings.MoodLimit(cheated);
                Settings.SetMoodLimit(divorced, -5);
                int reset = Settings.MoodLimit(divorced);
                Check(set == 1 && unset == 3 && reset == 3,
                    "a limit set to the event's default stays when the default changes, while one never set, or set to a negative value other than -1, follows the new default",
                    "set " + set + ", never set " + unset + ", set to -5 " + reset);
            }
            finally
            {
                foreach ((RomanceThought t, int mood, int opinion) in defaults)
                {
                    t.DefaultMoodLimit = mood;
                    t.DefaultOpinionLimit = opinion;
                }
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        private void LimitStepChecks()
        {
            // { the game's own limit, the event's default (-1: the game's), the limit now, [-] gives, [+] gives }
            int[][] cases =
            {
                new[] { 5, -1, 0, 0, 1 }, new[] { 5, -1, 1, 0, 2 }, new[] { 5, -1, 5, 4, 6 }, new[] { 5, -1, 10, 9, 10 },
                new[] { 12, -1, 10, 9, 11 }, new[] { 12, -1, 12, 11, 12 },
                new[] { -1, -1, -1, 10, -1 }, new[] { -1, -1, 10, 9, -1 }, new[] { -1, -1, 1, 0, 2 }, new[] { -1, -1, 0, 0, 1 },
                new[] { 0, -1, 0, 0, 1 }, new[] { 0, -1, 1, 0, 2 }, new[] { 0, -1, 10, 9, 10 },
                // An event whose own default is higher than 10 and the game's limit: the buttons reach it too.
                new[] { 6, 12, 12, 11, 12 }, new[] { 6, 12, 11, 10, 12 }, new[] { 6, 12, 10, 9, 11 }, new[] { 6, 1, 10, 9, 10 },
                new[] { -1, 12, 12, 11, -1 }, new[] { -1, 12, -1, 12, -1 }
            };
            string wrong = string.Join("; ", cases
                .Where(x => LessRebuffSettings.StepLimit(x[2], x[0], x[1], -1) != x[3] || LessRebuffSettings.StepLimit(x[2], x[0], x[1], 1) != x[4])
                .Select(x => "game " + x[0] + ", default " + x[1] + ", limit " + x[2] + ": [-] " + LessRebuffSettings.StepLimit(x[2], x[0], x[1], -1) + ", [+] "
                    + LessRebuffSettings.StepLimit(x[2], x[0], x[1], 1)));
            Check(wrong.Length == 0, "the [-] and [+] buttons give the expected limit in " + cases.Length + " cases", wrong);

            // { the game's own limit, the event's default }
            foreach ((int vanilla, int fallback) in new[] { (5, -1), (12, -1), (0, -1), (-1, -1), (5, 1), (6, 12), (-1, 12) })
            {
                int start = fallback < 0 ? vanilla : fallback;
                HashSet<int> offered = Reachable(start, vanilla, fallback);
                int highest = Math.Max(LessRebuffSettings.Highest, Math.Max(vanilla, fallback));
                HashSet<int> expected = new HashSet<int>(Enumerable.Range(0, highest + 1)) { vanilla };
                int[] stuck = offered.Where(v => !Reachable(v, vanilla, fallback).Contains(vanilla) || !Reachable(v, vanilla, fallback).Contains(start)).OrderBy(v => v).ToArray();
                Check(offered.SetEquals(expected) && stuck.Length == 0,
                    "with the game's own limit at " + vanilla + (fallback < 0 ? "" : " and the event's default at " + fallback) + ", the buttons offer 0 to " + highest
                        + (vanilla < 0 ? " and no limit" : "") + ", and every one leads back to " + (fallback < 0 ? "the game's" : "both"),
                    "offered " + string.Join(" ", offered.OrderBy(v => v)) + (stuck.Length > 0 ? "; no way back from " + string.Join(" ", stuck) : ""));
            }

            Check(SettingsWindow.LimitText(-1) == NoLimitKey.Translate().ToString() && SettingsWindow.LimitText(0) == OffKey.Translate().ToString() && SettingsWindow.LimitText(3) == "3",
                "the page shows a negative limit as \"" + SettingsWindow.LimitText(-1) + "\" and 0 as \"" + SettingsWindow.LimitText(0) + "\"");
        }

        // Every limit the buttons can reach from start.
        private static HashSet<int> Reachable(int start, int vanilla, int fallback)
        {
            HashSet<int> seen = new HashSet<int> { start };
            Queue<int> queue = new Queue<int>(seen);
            while (queue.Count > 0)
            {
                int limit = queue.Dequeue();
                foreach (int next in new[] { LessRebuffSettings.StepLimit(limit, vanilla, fallback, -1), LessRebuffSettings.StepLimit(limit, vanilla, fallback, 1) })
                {
                    if (seen.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
            return seen;
        }

        // Saves a mix of settings, reads the file and loads it back. Leaves the file for the reload and language scenarios.
        private void PersistenceChecks()
        {
            LessRebuffMod mod = LoadedModManager.GetMod<LessRebuffMod>();
            // From settings as new, so the limits set below are the only ones the player has set.
            RestoreStored(NoneStored());
            Settings.SetMoodLimit(Rebuffed, 5);
            Settings.SetMoodLimit(BrokeUp, 3);
            Settings.SetOpinionLimit(BrokeUp, 0);
            Settings.SetMoodLimit(Divorced, 0);
            Settings.SetOpinionLimit(Rebuffed, 2);
            Settings.SetMoodStrength(Rebuffed, 50);
            Settings.SetOpinionStrength(HadToRebuff, 10);
            Settings.SetOpinionDuration(BrokeUp, 150);
            Settings.SetMoodDuration(Divorced, 10);
            Settings.SetMoodStrength(CheatedOn, 200);
            mod.WriteSettings();
            CheckLimits("settings applied when written", new[] { 5, 1, 3, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });
            CheckValues("settings applied when written", SavedPercents);

            string path = SettingsPath();
            string xml = File.Exists(path) ? File.ReadAllText(path) : "";
            Log.Message(P + "settings file " + path + ":\n" + xml);
            Check(xml.Contains("<mood_Rebuffed>-1</mood_Rebuffed>"), "a limit equal to the game's own is saved as vanilla (-1)");
            Check(xml.Contains("<mood_BrokeUp>3</mood_BrokeUp>") && xml.Contains("<opinion_BrokeUp>0</opinion_BrokeUp>") && xml.Contains("<mood_Divorced>0</mood_Divorced>")
                && xml.Contains("<opinion_Rebuffed>2</opinion_Rebuffed>"), "changed limits are saved, a mood and an opinion limit of 0 included");
            Check(!xml.Contains("mood_HadToRebuff") && !xml.Contains("opinion_Divorced"), "limits never set aren't written");
            string[] savedValues =
            {
                "<moodStrength_Rebuffed>50</moodStrength_Rebuffed>", "<opinionStrength_HadToRebuff>10</opinionStrength_HadToRebuff>",
                "<opinionDuration_BrokeUp>150</opinionDuration_BrokeUp>", "<moodDuration_Divorced>10</moodDuration_Divorced>", "<moodStrength_CheatedOn>200</moodStrength_CheatedOn>"
            };
            Check(savedValues.All(xml.Contains) && !xml.Contains("moodStrength_HadToRebuff") && !xml.Contains("Duration_Rebuffed"),
                "changed strengths and durations are saved, and those at 100% aren't");

            LessRebuffSettings loaded = LoadedModManager.ReadModSettings<LessRebuffSettings>(mod.Content.FolderName, mod.GetType().Name);
            Check(loaded.MoodLimit(Rebuffed) == 5 && loaded.MoodLimit(HadToRebuff) == 1 && loaded.MoodLimit(BrokeUp) == 3 && loaded.MoodLimit(Divorced) == 0
                && loaded.OpinionLimit(Rebuffed) == 2 && loaded.OpinionLimit(HadToRebuff) == 5 && loaded.OpinionLimit(BrokeUp) == 0,
                "the saved settings load back, a mood and an opinion limit of 0 included",
                "mood " + string.Join(",", RomanceThoughts.All.Select((_, i) => loaded.MoodLimit(i))) + ", opinion " + string.Join(",", RomanceThoughts.All.Select((_, i) => loaded.OpinionLimit(i))));
            Check(SamePercents(SettingsPercents(loaded), SavedPercents), "the saved strengths and durations load back", PercentsText(SettingsPercents(loaded)));

            // In a hand-edited file, a negative limit other than -1 would mean no limit, which the page offers only as the
            // game's own: it loads as the default, as a missing one does, not as 0, which turns the penalty off.
            // A strength or duration out of range loads as 100%, and one between the steps as it is.
            File.WriteAllText(path, xml.Replace("<mood_Divorced>0</mood_Divorced>", "<mood_Divorced>-5</mood_Divorced>")
                .Replace("<moodStrength_CheatedOn>200</moodStrength_CheatedOn>", "<moodStrength_CheatedOn>250</moodStrength_CheatedOn>")
                .Replace("</ModSettings>", "<opinion_HadToRebuff>-5</opinion_HadToRebuff><moodDuration_ProposalRejected>5</moodDuration_ProposalRejected>"
                    + "<opinionStrength_ProposalRejected>55</opinionStrength_ProposalRejected><opinionDuration_CheatedOn>x</opinionDuration_CheatedOn>"
                    + "<moodStrength_HadToRebuff>0</moodStrength_HadToRebuff></ModSettings>"));
            LessRebuffSettings edited = LoadedModManager.ReadModSettings<LessRebuffSettings>(mod.Content.FolderName, mod.GetType().Name);
            Check(edited.OpinionLimit(HadToRebuff) == VanillaOpinion[HadToRebuff] && edited.MoodLimit(Divorced) == 1,
                "a limit of -5 in the file loads as the default: mood 1, opinion as in the game",
                "opinion " + edited.OpinionLimit(HadToRebuff) + ", mood " + edited.MoodLimit(Divorced));
            int[][] editedPercents = Percents((Rebuffed, MoodStrengthPart, 50), (HadToRebuff, OpinionStrengthPart, 10), (BrokeUp, OpinionDurationPart, 150),
                (Divorced, MoodDurationPart, 10), (ProposalRejected, OpinionStrengthPart, 55));
            Check(SamePercents(SettingsPercents(edited), editedPercents), "in the file, a strength or duration out of range, or not a number, loads as 100%, and one between the steps as it is",
                PercentsText(SettingsPercents(edited)));
            File.WriteAllText(path, xml);
        }

        // The thoughts the game uses now, looked up by name: after a change of language they aren't the ones it loaded at
        // startup, which the mod may still hold.
        private static ThoughtDef LiveMood(int i) => DefDatabase<ThoughtDef>.GetNamed(RomanceThoughts.All[i].moodDefName);
        private static ThoughtDef LiveOpinion(int i) => DefDatabase<ThoughtDef>.GetNamed(RomanceThoughts.All[i].opinionDefName);

        /// <summary>
        /// From <see cref="LRLateChange"/>: as the game started, another mod changed the Rebuffed thoughts' limits, the mood
        /// thought's effect and the opinion thought's duration after every mod's startup code had run. Less Rebuff must
        /// count the changes as the game's own, and its settings must still win: by default, mood 1, opinion as in the game,
        /// and 100% of the values. Afterward, the settings and every thought's limits are put back as the mod left them at
        /// startup, so that the checks that follow still test its work there, except the other mod's change: the recorded
        /// limits and values of the Rebuffed thoughts, and their opinion limit and values, go back to the game's own.
        /// </summary>
        private void LateChangeChecks()
        {
            RomanceThought t = RomanceThoughts.All[Rebuffed];
            ThoughtDef mood = LiveMood(Rebuffed), opinion = LiveOpinion(Rebuffed);
            int count = RomanceThoughts.All.Count;
            int[] moodsInEffect = Enumerable.Range(0, count).Select(i => LiveMood(i).stackLimit).ToArray();
            int[] opinionsInEffect = Enumerable.Range(0, count).Select(i => LiveOpinion(i).stackLimitForSameOtherPawn).ToArray();
            Dictionary<string, int>[] savedLimits = SaveStored();
            try
            {
                Check(t.VanillaMoodEffects.SequenceEqual(new[] { LRLateChange.MoodEffect }) && Mathf.Approximately(mood.stages[0].baseMoodEffect, LRLateChange.MoodEffect)
                    && Mathf.Approximately(t.VanillaOpinionDays, LRLateChange.OpinionDays) && Mathf.Approximately(opinion.durationDays, LRLateChange.OpinionDays),
                    "a mood effect and an opinion duration another mod changes late in startup count as the game's own, which the settings, at 100%, keep",
                    "recorded [" + string.Join(", ", t.VanillaMoodEffects) + "] and " + t.VanillaOpinionDays + " days, in effect " + mood.stages[0].baseMoodEffect + " and "
                        + opinion.durationDays + "; expected " + LRLateChange.MoodEffect + " and " + LRLateChange.OpinionDays);
                Check(t.VanillaMoodLimit == LRLateChange.Mood && mood.stackLimit == 1,
                    "a mood limit another mod changes in a callback its startup code defers counts as the game's own, and the settings' limit applies after it",
                    "recorded " + t.VanillaMoodLimit + ", in effect " + mood.stackLimit + "; expected " + LRLateChange.Mood + " and 1");
                Check(t.VanillaOpinionLimit == LRLateChange.Opinion && opinion.stackLimitForSameOtherPawn == LRLateChange.Opinion,
                    "an opinion limit another mod changes in a long event its startup code queues counts as the game's own, and the settings, which follow it, keep it",
                    "recorded " + t.VanillaOpinionLimit + ", in effect " + opinion.stackLimitForSameOtherPawn + "; expected " + LRLateChange.Opinion + " for both");
                Settings.SetMoodStrength(t, 50);
                Settings.SetOpinionDuration(t, 50);
                RomanceThoughts.Apply(Settings);
                float halfEffect = mood.stages[0].baseMoodEffect, halfDays = opinion.durationDays;
                Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                RomanceThoughts.Apply(Settings);
                Check(Mathf.Approximately(halfEffect, LRLateChange.MoodEffect / 2f) && Mathf.Approximately(halfDays, LRLateChange.OpinionDays / 2f),
                    "a strength and a duration of 50% halve the other mod's values", "mood " + halfEffect + ", opinion " + halfDays + " days");
                Check(mood.stackLimit == LRLateChange.Mood && opinion.stackLimitForSameOtherPawn == LRLateChange.Opinion
                    && Mathf.Approximately(mood.stages[0].baseMoodEffect, LRLateChange.MoodEffect) && Mathf.Approximately(opinion.durationDays, LRLateChange.OpinionDays),
                    "the Vanilla preset then gives the limits and values the other mod set",
                    "mood " + mood.stackLimit + ", opinion " + opinion.stackLimitForSameOtherPawn + ", mood effect " + mood.stages[0].baseMoodEffect + ", opinion "
                        + opinion.durationDays + " days");
            }
            finally
            {
                for (int i = 0; i < count; i++)
                {
                    LiveMood(i).stackLimit = moodsInEffect[i];
                    LiveOpinion(i).stackLimitForSameOtherPawn = opinionsInEffect[i];
                }
                RestoreStored(savedLimits);
                opinion.stackLimitForSameOtherPawn = VanillaOpinion[Rebuffed];
                t.VanillaMoodLimit = VanillaMood[Rebuffed];
                t.VanillaOpinionLimit = VanillaOpinion[Rebuffed];
                mood.stages[0].baseMoodEffect = VanillaMoodEffect[Rebuffed];
                opinion.durationDays = VanillaOpinionDays[Rebuffed];
                t.SetVanillaValue(mood.stages[0], false, VanillaMoodEffect[Rebuffed]);
                t.VanillaOpinionDays = VanillaOpinionDays[Rebuffed];
            }
        }

        // After reload, from the main menu: the language was changed twice, during startup and at the main menu once
        // startup was done, so the game loaded new thoughts each time. The mod must use the last ones, and have given
        // them the settings' limits; ReloadChecks follows.
        private void LanguageChecks()
        {
            Check(LRLanguageSwitch.Switched, "the game was started after both changes of language");
            Check(LRLanguageSwitch.DefsBefore != null && RomanceThoughts.All.Select((_, i) => LiveMood(i)).All(def => !LRLanguageSwitch.DefsBefore.Contains(def)),
                "the changes of language made the game load new thoughts");
            Check(LRLanguageSwitch.ReadyAtMenu, "at the main menu, once startup was done, the mod held the thoughts the game had loaded, with the settings' limits, strengths and durations",
                LRLanguageSwitch.MenuDetail);
            Check(LRLanguageSwitch.DefsAtMenu != null && RomanceThoughts.All.Select((_, i) => LiveMood(i)).All(def => !LRLanguageSwitch.DefsAtMenu.Contains(def)),
                "the change of language at the main menu made the game load new thoughts again");
            string stale = string.Join(", ", RomanceThoughts.All.Where((t, i) => t.MoodDef != LiveMood(i) || t.OpinionDef != LiveOpinion(i)).Select(t => t.key));
            Check(stale.Length == 0, "the mod, and its settings page, use the thoughts the game loaded after the change at the main menu", "still the old ones: " + stale);
            Check(RomanceThoughts.All.Select((t, i) => t.VanillaMoodLimit == VanillaMood[i] && t.VanillaOpinionLimit == VanillaOpinion[i]).All(x => x),
                "the game's own limits are recorded again from the new thoughts, not from the ones the mod changed",
                string.Join(", ", RomanceThoughts.All.Select(t => t.key + " " + t.VanillaMoodLimit + "/" + t.VanillaOpinionLimit)));
        }

        // After main: the game applied the saved settings at startup.
        private void ReloadChecks()
        {
            Check(File.Exists(SettingsPath()), "the settings file from the main scenario is there");
            CheckLimits("saved settings applied at startup", new[] { 5, 1, 3, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });
            CheckValues("saved settings applied at startup", SavedPercents);
            Check(Settings.CurrentPreset() == null, "the saved settings match no preset");
            ClearAll();
            Gain(LiveMood(BrokeUp), b, c, d);
            Check(Memories(a, LiveMood(BrokeUp)).Count == 3, "three break-ups stack, as saved");
            Gain(LiveOpinion(BrokeUp), b, c, d);
            Check(Memories(a, LiveOpinion(BrokeUp)).Count == 0, "those break-ups give no opinion penalty, as saved (0)", Describe(Memories(a, LiveOpinion(BrokeUp))));
            Gain(LiveMood(Divorced), b, c);
            Check(Memories(a, LiveMood(Divorced)).Count == 0, "a divorce gives no mood penalty, as saved (0)", Describe(Memories(a, LiveMood(Divorced))));
            OpinionStacking("as saved", Rebuffed, 3, 2);
            ClearAll();
        }

        // reload: LRStartupApply applied the saved settings during startup, as an add-on's startup code can, before the mod
        // had recorded the game's values for this load. ReloadChecks found the settings applied once; the mod must also
        // have recorded the game's own values, not those it gave, so that the Vanilla preset gives them back.
        private void StartupApplyChecks()
        {
            string recorded = string.Join("; ", Enumerable.Range(0, BuiltIns.Length).Select(i => (t: RomanceThoughts.All[i], i))
                .Where(x => !x.t.VanillaMoodEffects.SequenceEqual(new[] { VanillaMoodEffect[x.i] }) || !x.t.VanillaOpinionOffsets.SequenceEqual(new[] { VanillaOpinionOffset[x.i] })
                    || !Mathf.Approximately(x.t.VanillaMoodDays, VanillaMoodDays[x.i]) || !Mathf.Approximately(x.t.VanillaOpinionDays, VanillaOpinionDays[x.i]))
                .Select(x => x.t.key + ": mood [" + string.Join(", ", x.t.VanillaMoodEffects) + "] for " + x.t.VanillaMoodDays + " days, opinion ["
                    + string.Join(", ", x.t.VanillaOpinionOffsets) + "] for " + x.t.VanillaOpinionDays + " days"));
            Check(recorded.Length == 0, "with the settings applied during startup, as an add-on can, the mod still recorded the game's own effects and durations", recorded);
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                RomanceThoughts.Apply(Settings);
                string wrong = GameValuesWrong(Percents());
                Check(wrong.Length == 0, "the Vanilla preset then gives the game's own effects and durations", wrong);
            }
            finally
            {
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // addon: `LRTest_Spurned` names one thought as both its mood and its opinion thought, so both its limits apply to that
        // thought: the game drops a new one as soon as it is past either, and with it both penalties. With either limit at
        // 0, both penalties are off, and the page must show the other as off too, with its strength inactive where that
        // does nothing, and a tooltip on each limit that says they go together. The settings go back after.
        private void SharedThoughtChecks()
        {
            RomanceThought spurned = RomanceThoughts.Named("LRTest_Spurned"), jilted = RomanceThoughts.Named("LRTest_Jilted");
            ThoughtDef def = spurned.MoodDef;
            string withMood = "LessRebuff_LimitSharedMood_Desc".Translate(spurned.Label).Resolve();
            string withOpinion = "LessRebuff_LimitSharedOpinion_Desc".Translate(spurned.Label).Resolve();
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Settings.SetMoodLimit(spurned, 0);
                Settings.SetOpinionLimit(spurned, 2);
                RomanceThoughts.Apply(Settings);
                ClearAll();
                Gain(def, b);
                int kept = Memories(a, def).Count;
                bool off = SettingsWindow.PenaltyOff(spurned, Settings, true), strength = SettingsWindow.ValueApplies(spurned, Settings, true, SettingsWindow.Strength);
                string tip = SettingsWindow.CellTip(spurned, Settings, true, SettingsWindow.Limit) ?? "";
                Check(kept == 0 && off && !strength && tip.Contains(withMood),
                    "with the mood limit of LRTest_Spurned, whose one thought gives both its penalties, at 0 and its opinion limit at 2, a colonist keeps none of the thought, and the page shows the opinion penalty as off too, with its strength inactive and a limit tooltip that says why",
                    "kept " + kept + ", off " + off + ", strength active " + strength + ", tooltip: " + tip);

                Settings.SetMoodLimit(spurned, 2);
                Settings.SetOpinionLimit(spurned, 0);
                RomanceThoughts.Apply(Settings);
                ClearAll();
                Gain(def, b);
                kept = Memories(a, def).Count;
                off = SettingsWindow.PenaltyOff(spurned, Settings, false);
                strength = SettingsWindow.ValueApplies(spurned, Settings, false, SettingsWindow.Strength);
                tip = SettingsWindow.CellTip(spurned, Settings, false, SettingsWindow.Limit) ?? "";
                Check(kept == 0 && off && strength && tip.Contains(withOpinion),
                    "with its opinion limit at 0 and its mood limit at 2, a colonist keeps none of it either, and the page shows the mood penalty as off too, with its strength, which still applies to the penalties colonists have, active, and a limit tooltip that says why",
                    "kept " + kept + ", off " + off + ", strength active " + strength + ", tooltip: " + tip);

                Settings.SetOpinionLimit(spurned, 2);
                bool neither = !SettingsWindow.PenaltyOff(spurned, Settings, false) && !SettingsWindow.PenaltyOff(spurned, Settings, true);
                string jiltedTips = (SettingsWindow.CellTip(jilted, Settings, false, SettingsWindow.Limit) ?? "") + " | " + (SettingsWindow.CellTip(jilted, Settings, true, SettingsWindow.Limit) ?? "");
                string[] jiltedShared = { "LessRebuff_LimitSharedMood_Desc".Translate(jilted.Label).Resolve(), "LessRebuff_LimitSharedOpinion_Desc".Translate(jilted.Label).Resolve() };
                Check(neither && !jiltedShared.Any(jiltedTips.Contains),
                    "with both limits above 0, neither penalty shows as off, and the limits of an event whose penalties come from two thoughts don't say they go together", jiltedTips);
            }
            finally
            {
                ClearAll();
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // addon: `LRTest_Spurned`'s thought has two stages, which don't stack, and the game counts the per-person limit for
        // each stage on its own: with an opinion limit of 1, a colonist keeps one memory of each stage about the same
        // person. The mood limit counts the whole thought. The opinion limit's tooltip says so, for such a thought only.
        private void StageLimitChecks()
        {
            RomanceThought spurned = RomanceThoughts.Named("LRTest_Spurned"), jilted = RomanceThoughts.Named("LRTest_Jilted");
            ThoughtDef def = spurned.OpinionDef;
            string perStage = "LessRebuff_LimitPerStage_Desc".Translate().Resolve();
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Settings.SetMoodLimit(spurned, 10);
                Settings.SetOpinionLimit(spurned, 1);
                RomanceThoughts.Apply(Settings);
                ClearAll();
                GainStage(def, 0, b);
                GainStage(def, 1, b);
                GainStage(def, 0, b);
                List<Thought_Memory> kept = Memories(a, def, b);
                int first = kept.Count(m => m.CurStageIndex == 0), second = kept.Count(m => m.CurStageIndex == 1);
                Check(first == 1 && second == 1,
                    "with the opinion limit of LRTest_Spurned, whose thought has two stages that don't stack, at 1, a colonist keeps one memory of each stage about the same person, as the game counts that limit for each stage",
                    "first stage " + first + ", second " + second);

                Settings.SetMoodLimit(spurned, 1);
                RomanceThoughts.Apply(Settings);
                ClearAll();
                GainStage(def, 0, b);
                GainStage(def, 1, c);
                int moodKept = Memories(a, def).Count;
                Check(moodKept == 1, "its mood limit counts the whole thought: at 1, a colonist keeps one memory of either stage", "kept " + moodKept);

                string opinionTip = SettingsWindow.CellTip(spurned, Settings, true, SettingsWindow.Limit) ?? "";
                string moodTip = SettingsWindow.CellTip(spurned, Settings, false, SettingsWindow.Limit) ?? "";
                string jiltedTip = SettingsWindow.CellTip(jilted, Settings, true, SettingsWindow.Limit) ?? "";
                Check(opinionTip.Contains(perStage) && !moodTip.Contains(perStage) && !jiltedTip.Contains(perStage),
                    "the opinion limit's tooltip says the game counts it for each stage where the thought's stages don't stack, and neither the mood limit's nor that of a thought with one stage does",
                    "opinion: " + opinionTip + " | mood: " + moodTip + " | LRTest_Jilted's opinion: " + jiltedTip);
            }
            finally
            {
                ClearAll();
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // addon: a strength's tooltip gives the penalty from the thought's first stage, which is the one the game's own
        // romance thoughts have, so for a thought with more stages, as `LRTest_Spurned`'s, it says which it is. The game
        // counts opinion in whole numbers, rounding the penalties a colonist has from one thought about the same person
        // together, so an opinion penalty that isn't whole says so; a mood penalty is never rounded.
        private void StrengthTipChecks()
        {
            RomanceThought spurned = RomanceThoughts.Named("LRTest_Spurned"), jilted = RomanceThoughts.Named("LRTest_Jilted");
            RomanceThought hadToRebuff = RomanceThoughts.All[HadToRebuff], rebuffed = RomanceThoughts.All[Rebuffed];
            string firstStage = "LessRebuff_FirstStage_Desc".Translate(2).Resolve(), rounded = "LessRebuff_OpinionRounded_Desc".Translate().Resolve();
            string Tip(RomanceThought t, bool opinion) => SettingsWindow.CellTip(t, Settings, opinion, SettingsWindow.Strength) ?? "";
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Check(Tip(spurned, false).Contains(firstStage) && Tip(spurned, true).Contains(firstStage) && !Tip(jilted, false).Contains(firstStage)
                    && !Tip(jilted, true).Contains(firstStage) && !Tip(rebuffed, false).Contains(firstStage),
                    "a strength's tooltip says it gives the first of the thought's stages where the thought has more than one, as LRTest_Spurned's has two, and only there",
                    "LRTest_Spurned's mood: " + Tip(spurned, false) + " | its opinion: " + Tip(spurned, true) + " | LRTest_Jilted's opinion: " + Tip(jilted, true));
                Settings.SetOpinionStrength(hadToRebuff, 50);
                Settings.SetMoodStrength(hadToRebuff, 50);
                string half = Tip(hadToRebuff, true), halfMood = Tip(hadToRebuff, false);
                Settings.SetOpinionStrength(hadToRebuff, 60);
                string whole = Tip(hadToRebuff, true);
                Check(half.Contains(rounded) && !whole.Contains(rounded) && !halfMood.Contains(rounded),
                    "an opinion strength's tooltip says the game rounds the penalty where it isn't whole (-7.5 at 50% of -15), and not where it is (-9 at 60%), nor for a mood penalty (-1.5)",
                    "50%: " + half + " | 60%: " + whole + " | mood at 50%: " + halfMood);
            }
            finally
            {
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // addon, last, with a window: dev mode's hot reload reads every def again into the one the game has, which stays
        // loaded. Armed here, HotReloadProbe applies settings from a def's resolver during it, once the game has given the
        // thoughts their values from the XML again and before Less Rebuff hears of the load from its own def, as another
        // mod's resolver can. Those settings must wait, as during any load, and then be applied once, to the game's own
        // values. A headless game never runs the hot reload: it waits until its loading screen is drawn.
        private void StartHotReload()
        {
            beforeHotReload = RomanceThoughts.All[Rebuffed];
            LessRebuffSettings settings = new LessRebuffSettings();
            settings.SetMoodStrength(beforeHotReload, HotReloadProbe.MoodStrength);
            settings.SetMoodDuration(beforeHotReload, HotReloadProbe.MoodDuration);
            HotReloadProbe.Armed = settings;
            hotReloadDeadline = Time.realtimeSinceStartup + 60f;
            Log.Message(P + "reloading every def, as dev mode's hot reload does, with a def resolver that applies settings during it");
            PlayDataLoader.HotReloadDefs();
        }

        private void HotReloadChecks()
        {
            RomanceThought rebuffed = RomanceThoughts.All[Rebuffed];
            float game = VanillaMoodDays[Rebuffed];
            Check(HotReloadProbe.Ran && HotReloadProbe.GameLoaded && Mathf.Approximately(HotReloadProbe.DaysBefore, game) && Mathf.Approximately(HotReloadProbe.DaysAfter, game),
                "during a hot reload, settings applied from a def's resolver, after the game has given the thoughts their values from the XML again, wait",
                "ran " + HotReloadProbe.Ran + ", game loaded " + HotReloadProbe.GameLoaded + ", days before " + HotReloadProbe.DaysBefore + ", after " + HotReloadProbe.DaysAfter);
            float days = rebuffed.MoodDef.durationDays, effect = rebuffed.MoodDef.stages[0].baseMoodEffect;
            Check(Mathf.Approximately(rebuffed.VanillaMoodDays, game) && rebuffed.VanillaMoodEffects.SequenceEqual(new[] { VanillaMoodEffect[Rebuffed] })
                && Mathf.Approximately(days, RomanceThoughts.Scaled(game, HotReloadProbe.MoodDuration))
                && Mathf.Approximately(effect, RomanceThoughts.Scaled(VanillaMoodEffect[Rebuffed], HotReloadProbe.MoodStrength)),
                "after it, the mod recorded the game's own values, and the thought has those settings, applied once",
                "recorded " + rebuffed.VanillaMoodDays + " days and [" + string.Join(", ", rebuffed.VanillaMoodEffects) + "], has " + days + " days and " + effect);
            RomanceThoughts.Apply(Settings);
            days = rebuffed.MoodDef.durationDays;
            Check(Mathf.Approximately(days, RomanceThoughts.Scaled(game, Settings.MoodDuration(rebuffed))),
                "the player's settings then apply to the game's own values", days + " days, " + Settings.MoodDuration(rebuffed) + "% of " + game);
        }

        // addon: the game keeps a memory only while both its thought's limits allow it. Where no event on the page sets the
        // other one, as for `LRTest_Jilted`, whose mood and opinion thoughts are two, it is the thought's own, as the game
        // or another mod sets it: at 0, colonists keep none of the penalty, and the page must show it as off.
        private void OwnLimitChecks()
        {
            RomanceThought jilted = RomanceThoughts.Named("LRTest_Jilted");
            ThoughtDef mood = jilted.MoodDef, opinion = jilted.OpinionDef;
            int fromAnyone = opinion.stackLimit, perPerson = mood.stackLimitForSameOtherPawn;
            string anyoneTip = "LessRebuff_ThoughtOffAnyone_Desc".Translate().Resolve(), perPersonTip = "LessRebuff_ThoughtOffPerPerson_Desc".Translate().Resolve();
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Settings.SetMoodLimit(jilted, 2);
                Settings.SetOpinionLimit(jilted, 1);
                RomanceThoughts.Apply(Settings);
                Check(!SettingsWindow.PenaltyOff(jilted, Settings, false) && !SettingsWindow.PenaltyOff(jilted, Settings, true),
                    "with LRTest_Jilted's limits above 0, and its thoughts' own other limits as the add-on gives them, neither of its penalties shows as off",
                    "from anyone " + fromAnyone + ", per person " + perPerson);

                opinion.stackLimit = 0;
                ClearAll();
                Gain(opinion, b);
                int kept = Memories(a, opinion).Count;
                bool off = SettingsWindow.PenaltyOff(jilted, Settings, true), strength = SettingsWindow.ValueApplies(jilted, Settings, true, SettingsWindow.Strength);
                string tip = SettingsWindow.CellTip(jilted, Settings, true, SettingsWindow.Limit) ?? "";
                Check(kept == 0 && off && !strength && tip.Contains(anyoneTip),
                    "with its opinion thought's own limit from anyone, which no event sets, at 0, a colonist keeps none of it, and the page shows the opinion penalty as off, its strength inactive, with a limit tooltip that says why",
                    "kept " + kept + ", off " + off + ", strength active " + strength + ", tooltip: " + tip);
                opinion.stackLimit = fromAnyone;

                mood.stackLimitForSameOtherPawn = 0;
                ClearAll();
                Gain(mood, b);
                kept = Memories(a, mood).Count;
                off = SettingsWindow.PenaltyOff(jilted, Settings, false);
                strength = SettingsWindow.ValueApplies(jilted, Settings, false, SettingsWindow.Strength);
                tip = SettingsWindow.CellTip(jilted, Settings, false, SettingsWindow.Limit) ?? "";
                Check(kept == 0 && off && strength && tip.Contains(perPersonTip),
                    "with its mood thought's own per-person limit at 0, a colonist keeps none of it either, and the page shows the mood penalty as off, its strength, which still applies to the penalties colonists have, active, with a limit tooltip that says why",
                    "kept " + kept + ", off " + off + ", strength active " + strength + ", tooltip: " + tip);
            }
            finally
            {
                opinion.stackLimit = fromAnyone;
                mood.stackLimitForSameOtherPawn = perPerson;
                ClearAll();
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // addon: `LRTest_Spurned`'s one thought lasts as long for both its penalties, and its mood row sets that, so its
        // opinion row's own duration does nothing. Another mod must be able to read the duration in effect, and which row
        // sets it.
        private void DurationInEffectChecks()
        {
            RomanceThought spurned = RomanceThoughts.Named("LRTest_Spurned"), jilted = RomanceThoughts.Named("LRTest_Jilted");
            Dictionary<string, int>[] saved = SaveStored();
            try
            {
                Settings.SetMoodDuration(spurned, 50);
                Settings.SetOpinionDuration(spurned, 200);
                Settings.SetMoodDuration(jilted, 70);
                Settings.SetOpinionDuration(jilted, 150);
                RomanceThoughts.Apply(Settings);
                float days = spurned.MoodDef.durationDays;
                int mood = Settings.MoodDurationInEffect(spurned), opinion = Settings.OpinionDurationInEffect(spurned);
                Check(Mathf.Approximately(days, 6f) && mood == 50 && opinion == 50 && Settings.OpinionDuration(spurned) == 200,
                    "with LRTest_Spurned's mood duration at 50% and its opinion duration at 200%, its thought lasts 6 days, and the duration in effect for both its penalties is 50%, while its opinion row keeps its own",
                    days + " days, in effect " + mood + "%/" + opinion + "%, opinion row " + Settings.OpinionDuration(spurned) + "%");
                Check(Settings.MoodDurationInEffect(jilted) == 70 && Settings.OpinionDurationInEffect(jilted) == 150 && Mathf.Approximately(jilted.MoodDef.durationDays, 7f)
                    && Mathf.Approximately(jilted.OpinionDef.durationDays, 30f),
                    "an event whose penalties come from two thoughts has its own durations in effect",
                    "in effect " + Settings.MoodDurationInEffect(jilted) + "%/" + Settings.OpinionDurationInEffect(jilted) + "%, " + jilted.MoodDef.durationDays + "/"
                        + jilted.OpinionDef.durationDays + " days");
                PropertyInfo[] sets = { typeof(RomanceThought).GetProperty("SetsMoodDuration"), typeof(RomanceThought).GetProperty("SetsOpinionDuration") };
                Check(sets.All(p => p != null && p.GetGetMethod() != null && p.GetSetMethod() == null) && spurned.SetsMoodDuration && !spurned.SetsOpinionDuration,
                    "another mod can read which of an event's penalties sets its thought's duration, and can't change it",
                    string.Join(", ", sets.Select(p => p == null ? "not public" : p.Name + (p.GetSetMethod() == null ? " read-only" : " writable"))));
            }
            finally
            {
                RestoreStored(saved);
                RomanceThoughts.Apply(Settings);
            }
        }

        // addon-off: LRTestMod's constructor applied settings of its own, as another mod's constructor can, before the game
        // had loaded any def. The mod must have kept them, given them once it had recorded the game's values, and recorded
        // the game's own, not those. Then the player's settings go back.
        private void ConstructorApplyChecks()
        {
            RomanceThought t = RomanceThoughts.All[Rebuffed];
            float effect = t.MoodDef.stages[0].baseMoodEffect;
            Check(t.MoodDef.stackLimit == LRTestMod.MoodLimit && t.OpinionDef.stackLimitForSameOtherPawn == LRTestMod.OpinionLimit
                && Mathf.Approximately(effect, RomanceThoughts.Scaled(VanillaMoodEffect[Rebuffed], LRTestMod.MoodStrength)),
                "settings another mod applied from its constructor, before the game had loaded its defs, apply once the game has",
                "Rebuffed: limits " + t.MoodDef.stackLimit + "/" + t.OpinionDef.stackLimitForSameOtherPawn + ", mood " + effect);
            Check(t.VanillaMoodLimit == VanillaMood[Rebuffed] && t.VanillaOpinionLimit == VanillaOpinion[Rebuffed] && t.VanillaMoodEffects.SequenceEqual(new[] { VanillaMoodEffect[Rebuffed] }),
                "the mod recorded the game's own values, not those settings'",
                "recorded limits " + t.VanillaMoodLimit + "/" + t.VanillaOpinionLimit + ", mood [" + string.Join(", ", t.VanillaMoodEffects) + "]");
            RomanceThoughts.Apply(Settings);
            Check(t.MoodDef.stackLimit == Settings.MoodLimit(t) && t.OpinionDef.stackLimitForSameOtherPawn == Settings.OpinionLimit(t),
                "applying the player's settings then gives theirs", "limits " + t.MoodDef.stackLimit + "/" + t.OpinionDef.stackLimitForSameOtherPawn);
        }

        // addon-language: with the add-on loaded before Less Rebuff, the language was changed at the main menu, as a player
        // can, which loads every def again. The game then makes new content packs for the mods, while it keeps Less
        // Rebuff's mod object, made with the old one. The add-on's events must still follow Less Rebuff's own, which keep
        // their thoughts: AddOnChecks follows, as for addon-on, which left the settings file this starts with.
        private void AddOnLanguageChecks()
        {
            Check(LRLanguageSwitch.Switched, "the game was started after the change of language");
            Check(LRLanguageSwitch.ReadyAtMenu, "at the main menu, once startup was done, the mod held the thoughts the game had loaded, with the settings' limits, strengths and durations",
                LRLanguageSwitch.MenuDetail);
            ThoughtDef[] now = RomanceThoughts.All.Where(t => t.MoodDef != null).Select(t => t.MoodDef).ToArray();
            Check(LRLanguageSwitch.DefsAtMenu != null && now.Length > 0 && now.All(def => !LRLanguageSwitch.DefsAtMenu.Contains(def)),
                "the change of language made the game load new thoughts");
            List<(bool Current, string Detail)> loads = HotReloadProbe.LoadEnds;
            Check(loads.Count == 2 && loads[1].Current,
                "as the change of language's load ended, before the mod applied its settings, the events it gave held the thoughts the game had just loaded, not the last load's",
                string.Join("; ", loads.Select((l, i) => "load " + (i + 1) + ": " + l.Detail)));
            ModContentPack kept = LoadedModManager.GetMod<LessRebuffMod>().Content;
            ModContentPack running = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.PackageId == "githubcreaker.lessrebuffconfigurable");
            Check(running != null && running != kept,
                "the game made new content packs for the mods, and Less Rebuff's mod object kept the one it was made with",
                "running " + running + ", the mod object's " + kept);
        }

        // The test add-on's events, through a round trip. With the add-on (addon), they follow the mod's own events, with
        // their defaults, and get limits of their own, which are saved. Without it (addon-off), they are gone from the
        // page, but their settings stay in the file through a preset and a change to another limit. With it again
        // (addon-on), they have those limits back, and the game uses them. With the add-on, its patch also gives the
        // mod's ProposalRejected event another thought, and its mistakes are left alone.
        private void AddOnChecks()
        {
            LessRebuffMod mod = LoadedModManager.GetMod<LessRebuffMod>();
            string path = SettingsPath();
            static bool AddOnSaved(string xml) => new[]
            {
                "<mood_LRTest_Jilted>2</mood_LRTest_Jilted>", "<opinion_LRTest_Jilted>0</opinion_LRTest_Jilted>",
                "<moodStrength_LRTest_Jilted>50</moodStrength_LRTest_Jilted>", "<opinionDuration_LRTest_Jilted>150</opinionDuration_LRTest_Jilted>"
            }.All(xml.Contains);
            ThoughtDef gameProposalMood = DefDatabase<ThoughtDef>.GetNamed("RejectedMyProposalMood");

            if (scenario == "addon-off")
            {
                Check(RomanceThoughts.Named("LRTest_Jilted") == null && RomanceThoughts.All[ProposalRejected].MoodDef == gameProposalMood,
                    "without the add-on, its events are gone, and ProposalRejected has the game's thought again");
                string xml = File.ReadAllText(path);
                Check(AddOnSaved(xml), "the settings file still has the add-on event's limits, strength and duration", xml);
                Dictionary<string, int>[] saved = SaveStored();
                Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                mod.WriteSettings();
                string afterPreset = File.ReadAllText(path);
                RestoreStored(saved);
                Settings.SetMoodLimit(BrokeUp, 4);
                mod.WriteSettings();
                string afterChange = File.ReadAllText(path);
                Check(AddOnSaved(afterPreset) && afterPreset.Contains("<mood_Divorced>-1</mood_Divorced>") && !afterPreset.Contains("moodStrength_Rebuffed"),
                    "the Vanilla preset sets the events in the game, their strengths and durations included, and leaves the add-on event's settings in the file", afterPreset);
                Check(AddOnSaved(afterChange) && afterChange.Contains("<mood_BrokeUp>4</mood_BrokeUp>"),
                    "changing another limit and saving keeps them in the file too", afterChange);
                CheckLimits("after that", new[] { 5, 1, 4, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });
                CheckValues("after that", SavedPercents);
                return;
            }

            List<ModContentPack> mods = LoadedModManager.RunningModsListForReading;
            int addOn = mods.FindIndex(m => m.PackageId == "lrtest.addon"), lessRebuff = mods.FindIndex(m => m.PackageId == "githubcreaker.lessrebuffconfigurable");
            Check(addOn >= 0 && addOn < lessRebuff, "the test add-on is loaded, before Less Rebuff", "add-on at " + addOn + ", Less Rebuff at " + lessRebuff);
            string[] keys = RomanceThoughts.All.Select(t => t.key).ToArray();
            string[] addOnKeys = { "LRTest_Jilted", "LRTest_Snubbed", "LRTest_Copycat", "LRTest_Spurned" };
            Check(keys.SequenceEqual(BuiltIns.Concat(addOnKeys)),
                "the add-on's events follow Less Rebuff's own, in the order it declares them, without the three that have no thought to set",
                "events: " + string.Join(", ", keys));
            // The checks below find the add-on's events by key; one more on the page fails the check above, not those.
            if (addOnKeys.Any(k => RomanceThoughts.Named(k) == null))
            {
                throw new Exception("the add-on's events aren't the ones the tests know");
            }
            RomanceThought jilted = RomanceThoughts.Named("LRTest_Jilted"), snubbed = RomanceThoughts.Named("LRTest_Snubbed"), copycat = RomanceThoughts.Named("LRTest_Copycat");
            RomanceThought spurned = RomanceThoughts.Named("LRTest_Spurned");
            ThoughtDef spurnedDef = DefDatabase<ThoughtDef>.GetNamed("LRTest_Spurned");
            RomanceThought proposal = RomanceThoughts.All[ProposalRejected];
            ThoughtDef jiltedMood = DefDatabase<ThoughtDef>.GetNamed("LRTest_JiltedMood"), jiltedOpinion = DefDatabase<ThoughtDef>.GetNamed("LRTest_Jilted");
            ThoughtDef proposalMood = DefDatabase<ThoughtDef>.GetNamed("LRTest_RejectedMood"), naked = DefDatabase<ThoughtDef>.GetNamed("Naked");

            Check(proposal.moodDefName == "LRTest_RejectedMood" && proposal.MoodDef == proposalMood && proposalMood.stackLimit == Settings.MoodLimit(ProposalRejected)
                && gameProposalMood.stackLimit == VanillaMood[ProposalRejected],
                "with the add-on's patch, ProposalRejected's setting applies to the add-on's thought, and the game's own keeps its limit",
                "ProposalRejected sets " + proposal.moodDefName + ", " + proposalMood.stackLimit + " (setting " + Settings.MoodLimit(ProposalRejected) + "); the game's own "
                    + gameProposalMood.stackLimit);
            Check(naked.stackLimit == 1, "a thought that isn't a memory keeps its limit, though an event names it", "Naked: " + naked.stackLimit);
            ThoughtDef snubbedMood = DefDatabase<ThoughtDef>.GetNamed("LRTest_SnubbedMood");
            ClearAll();
            Gain(snubbedMood, b);
            int snubbedKept = Memories(a, snubbedMood).Count;
            ClearAll();
            Check(RomanceThoughts.Named("LRTest_NotSocial") == null && snubbedMood.stackLimitForSameOtherPawn == -1 && snubbedKept == 1,
                "a mood thought that an event names as its opinion thought, which it can't be, keeps its per-person limit, and colonists keep its mood penalty",
                "LRTest_NotSocial " + (RomanceThoughts.Named("LRTest_NotSocial") == null ? "left out" : "on the page") + ", per-person limit " + snubbedMood.stackLimitForSameOtherPawn
                    + ", kept " + snubbedKept);
            Check(copycat.moodDefName == null && copycat.MoodDef == null && RomanceThoughts.All[BrokeUp].MoodDef.stackLimit == Settings.MoodLimit(BrokeUp)
                && copycat.opinionDefName == "LRTest_Missing" && copycat.OpinionDef == null && copycat.DefaultOpinionLimit == LessRebuffSettings.Vanilla,
                "an event that names another event's mood thought leaves it to that event, keeps a thought the game doesn't have as \"not in this game\", and follows the game for a default below -1",
                "mood " + (copycat.moodDefName ?? "none") + ", BrokeUp's thought " + RomanceThoughts.All[BrokeUp].MoodDef.stackLimit + " (setting " + Settings.MoodLimit(BrokeUp)
                    + "), opinion " + (copycat.opinionDefName ?? "none") + ", default " + copycat.DefaultOpinionLimit);
            Check(spurned.MoodDef == spurnedDef && spurned.OpinionDef == spurnedDef && spurned.SetsMoodDuration && !spurned.SetsOpinionDuration
                && spurned.VanillaMoodEffects.SequenceEqual(new[] { -6f, -8f }) && spurned.VanillaOpinionOffsets.SequenceEqual(new[] { -20f, -30f })
                && Mathf.Approximately(spurned.VanillaMoodDays, 12f) && Mathf.Approximately(spurned.VanillaOpinionDays, 12f),
                "an event whose mood and opinion thought are one thought, in two stages, records each stage's values, and its mood side alone sets the thought's duration",
                "mood " + spurned.MoodDef + ", opinion " + spurned.OpinionDef + ", sets durations " + spurned.SetsMoodDuration + "/" + spurned.SetsOpinionDuration + ", mood ["
                    + string.Join(", ", spurned.VanillaMoodEffects) + "], opinion [" + string.Join(", ", spurned.VanillaOpinionOffsets) + "], " + spurned.VanillaMoodDays + "/"
                    + spurned.VanillaOpinionDays + " days");

            if (scenario == "addon-on" || scenario == "addon-language")
            {
                Check(Settings.MoodStrength(jilted) == 50 && Settings.OpinionDuration(jilted) == 150 && Mathf.Approximately(jiltedMood.stages[0].baseMoodEffect, -2f)
                    && Mathf.Approximately(jiltedOpinion.durationDays, 30f),
                    "with the add-on back, its event has the strength and duration saved before it was turned off, and the game has them",
                    "settings " + Settings.MoodStrength(jilted) + "%/" + Settings.OpinionDuration(jilted) + "%, game " + jiltedMood.stages[0].baseMoodEffect + " and "
                        + jiltedOpinion.durationDays + " days");
                CheckValues("Less Rebuff's own events, as saved in main", SavedPercents);
                Check(Settings.MoodLimit(jilted) == 2 && Settings.OpinionLimit(jilted) == 0 && jiltedMood.stackLimit == 2 && jiltedOpinion.stackLimitForSameOtherPawn == 0,
                    "with the add-on back, its event has the limits saved before it was turned off, and the game has them",
                    "settings " + Settings.MoodLimit(jilted) + "/" + Settings.OpinionLimit(jilted) + ", game " + jiltedMood.stackLimit + "/" + jiltedOpinion.stackLimitForSameOtherPawn);
                JiltedInGame("as saved before the add-on was turned off", jiltedMood, jiltedOpinion);
                CheckLimits("Less Rebuff's own events, with the change made while the add-on was off", new[] { 5, 1, 4, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });
                return;
            }

            string snubbedTip = SettingsWindow.EventTip(snubbed);
            Check(jilted.Label == "Jilted (test)" && jilted.Description == "A test event from Less Rebuff's test add-on." && snubbed.Description == null
                && snubbedTip.Split('\n')[0].Quotes(snubbedMood.stages[0].label.Replace("{0}", "...")),
                "an add-on event's name and description come from its def's label and description; with no description, the tooltip starts with its thought",
                jilted.Label + " / " + jilted.Description + " / " + snubbedTip);
            Check(jilted.MoodDef == jiltedMood && jilted.OpinionDef == jiltedOpinion && jilted.VanillaMoodLimit == 5 && jilted.VanillaOpinionLimit == 4
                && Settings.MoodLimit(jilted) == 5 && Settings.OpinionLimit(jilted) == 4 && jiltedMood.stackLimit == 5 && jiltedOpinion.stackLimitForSameOtherPawn == 4,
                "an add-on event with no limits saved, and no defaults in its def, follows the game's own limits",
                "settings " + Settings.MoodLimit(jilted) + "/" + Settings.OpinionLimit(jilted) + ", game " + jiltedMood.stackLimit + "/" + jiltedOpinion.stackLimitForSameOtherPawn);
            Check(snubbed.MoodDef == snubbedMood && snubbed.opinionDefName == null && snubbed.OpinionDef == null && snubbed.VanillaMoodLimit == 6
                && Settings.MoodLimit(snubbed) == 1 && snubbedMood.stackLimit == 1,
                "a mood-only event works, with the default its def gives: 1, where the game's own is 6",
                "setting " + Settings.MoodLimit(snubbed) + ", game " + snubbedMood.stackLimit);
            ClearAll();
            Gain(snubbedMood, b, c);
            Check(Memories(a, snubbedMood).Count == 1, "with that default, two of its mood penalties from two people leave 1", Describe(Memories(a, snubbedMood)));

            // ProposalRejected's strength, like its limit, applies to the thought the add-on's patch gives it.
            Settings.SetMoodStrength(ProposalRejected, 50);
            RomanceThoughts.Apply(Settings);
            float addOnEffect = proposalMood.stages[0].baseMoodEffect, gameEffect = gameProposalMood.stages[0].baseMoodEffect;
            Settings.SetMoodStrength(ProposalRejected, LessRebuffSettings.DefaultPercent);
            RomanceThoughts.Apply(Settings);
            Check(Mathf.Approximately(addOnEffect, -9f) && Mathf.Approximately(gameEffect, -18f) && Mathf.Approximately(proposalMood.stages[0].baseMoodEffect, -18f),
                "with the add-on's patch, ProposalRejected's mood strength applies to the add-on's thought, and the game's own keeps its effect",
                "the add-on's " + addOnEffect + ", the game's own " + gameEffect);

            // One thought for both sides: each side's strength scales its own effect in every stage, and the duration
            // follows the mood side.
            Settings.SetMoodStrength(spurned, 50);
            Settings.SetOpinionStrength(spurned, 150);
            Settings.SetMoodDuration(spurned, 50);
            Settings.SetOpinionDuration(spurned, 200);
            RomanceThoughts.Apply(Settings);
            float[] moodEffects = spurnedDef.stages.Select(s => s.baseMoodEffect).ToArray(), opinionOffsets = spurnedDef.stages.Select(s => s.baseOpinionOffset).ToArray();
            float days = spurnedDef.durationDays;
            string sharedTip = SettingsWindow.CellTip(spurned, Settings, true, SettingsWindow.Duration);
            Settings.SetMoodStrength(spurned, LessRebuffSettings.DefaultPercent);
            Settings.SetOpinionStrength(spurned, LessRebuffSettings.DefaultPercent);
            Settings.SetMoodDuration(spurned, LessRebuffSettings.DefaultPercent);
            Settings.SetOpinionDuration(spurned, LessRebuffSettings.DefaultPercent);
            RomanceThoughts.Apply(Settings);
            Check(moodEffects.SequenceEqual(new[] { -3f, -4f }) && opinionOffsets.SequenceEqual(new[] { -30f, -45f }) && Mathf.Approximately(days, 6f)
                && sharedTip == "LessRebuff_DurationShared_Desc".Translate().Resolve(),
                "for that event, each side's strength scales its own effect in every stage, and the mood side's duration applies while the opinion side's, whose tooltip says why, does nothing",
                "mood [" + string.Join(", ", moodEffects) + "], opinion [" + string.Join(", ", opinionOffsets) + "], " + days + " days; tooltip: " + sharedTip);
            Check(spurnedDef.stages.Select(s => s.baseMoodEffect).SequenceEqual(new[] { -6f, -8f }) && spurnedDef.stages.Select(s => s.baseOpinionOffset).SequenceEqual(new[] { -20f, -30f })
                && Mathf.Approximately(spurnedDef.durationDays, 12f), "at 100%, that thought has the game's own values again");

            Settings.SetMoodLimit(jilted, 2);
            Settings.SetOpinionLimit(jilted, 0);
            Settings.SetMoodStrength(jilted, 50);
            Settings.SetOpinionDuration(jilted, 150);
            RomanceThoughts.Apply(Settings);
            JiltedInGame("with limits of 2 and 0", jiltedMood, jiltedOpinion);
            Check(Mathf.Approximately(jiltedMood.stages[0].baseMoodEffect, -2f) && Mathf.Approximately(jiltedOpinion.durationDays, 30f),
                "the add-on's event's strength and duration apply to its thoughts", jiltedMood.stages[0].baseMoodEffect + " and " + jiltedOpinion.durationDays + " days");
            mod.WriteSettings();
            string file = File.ReadAllText(path);
            Check(AddOnSaved(file) && !file.Contains("LRTest_Snubbed") && !file.Contains("LRTest_Copycat") && !file.Contains("LRTest_Spurned"),
                "the add-on event's limits, strength and duration are saved under its defName, and the other add-on events' defaults aren't written", file);
        }

        private void JiltedInGame(string when, ThoughtDef mood, ThoughtDef opinion)
        {
            ClearAll();
            Gain(mood, b, c, d);
            Gain(opinion, b, b, b);
            Check(Memories(a, mood).Count == 2 && Memories(a, opinion).Count == 0,
                "the add-on's event, " + when + ": three mood penalties from three people leave 2, and its opinion penalty is off",
                "mood: " + Describe(Memories(a, mood)) + "; opinion: " + Describe(Memories(a, opinion)));
            ClearAll();
        }

        // A page shorter than the settings window, too short for all the add-on scenario's events.
        private const float ShortPageHeight = 300f;

        // From GameComponentOnGUI, in addon with a window: the page with the add-on's events, in the settings window's
        // space, then in a shorter one.
        private void AddOnPageDraws()
        {
            addOnHeight = SettingsWindow.Draw(SettingsRect, Settings);
            addOnFitted = SettingsWindow.LastDrawFitted;
            addOnScrolled = SettingsWindow.LastDrawScrolled;
            addOnButtons = SettingsWindow.LastButtons.ToList();
            shortHeight = SettingsWindow.Draw(new Rect(SettingsRect.x, SettingsRect.y, SettingsRect.width, ShortPageHeight), Settings);
            shortFitted = SettingsWindow.LastDrawFitted;
            shortScrolled = SettingsWindow.LastDrawScrolled;
            shortButtons = SettingsWindow.LastButtons.ToList();

            // The tooltip of the duration that the opinion side of `LRTest_Spurned` leaves to its mood side, offered with the
            // game's debug view that shows every tooltip, as in TooltipChecks.
            string tip = SettingsWindow.CellTip(RomanceThoughts.Named("LRTest_Spurned"), Settings, true, SettingsWindow.Duration) ?? "";
            int id = new TipSignal(tip).uniqueId;
            IDictionary activeTips = ActiveTips();
            activeTips.Remove(id);
            bool edges = DebugViewSettings.drawTooltipEdges;
            try
            {
                DebugViewSettings.drawTooltipEdges = true;
                SettingsWindow.Draw(SettingsRect, Settings);
                sharedTipShown = tip.Length > 0 && activeTips.Contains(id) ? 1 : 0;
            }
            finally
            {
                DebugViewSettings.drawTooltipEdges = edges;
            }
        }

        private void AddOnPageChecks()
        {
            int count = RomanceThoughts.All.Count;
            int buttons = LessRebuffSettings.AllPresets.Count + ButtonsPerEvent * count;
            List<string> keys = RomanceThoughts.All.Select(t => t.key).ToList();
            int jilted = keys.IndexOf("LRTest_Jilted"), snubbed = keys.IndexOf("LRTest_Snubbed"), copycat = keys.IndexOf("LRTest_Copycat"), spurned = keys.IndexOf("LRTest_Spurned");
            static bool Drawn(List<Rect> drawn, int row, bool opinion, int column) =>
                drawn[ValueButton(row, opinion, column, false)] != default && drawn[ValueButton(row, opinion, column, true)] != default;
            static bool AllDrawn(List<Rect> drawn, int row, bool opinion) =>
                Drawn(drawn, row, opinion, SettingsWindow.Limit) && Drawn(drawn, row, opinion, SettingsWindow.Strength) && Drawn(drawn, row, opinion, SettingsWindow.Duration);
            static bool NoneDrawn(List<Rect> drawn, int row, bool opinion) =>
                Enumerable.Range(0, ButtonsPerEvent / 2).All(i => drawn[ValueButton(row, opinion, 0, false) + i] == default);
            if (!Check(addOnButtons != null && addOnButtons.Count == buttons && shortButtons.Count == buttons,
                "the page drew the presets' buttons and " + ButtonsPerEvent + " for each of the " + count + " events, in both sizes",
                addOnButtons == null ? "not drawn" : addOnButtons.Count + " and " + shortButtons.Count + " buttons, not " + buttons))
            {
                return;
            }
            // Rows that scroll can be out of sight below; across, every button must be in the page, and the rows' clear of the
            // scrollbar beside them.
            int presets = LessRebuffSettings.AllPresets.Count;
            Rect[] outside = addOnButtons.Where((r, i) => r != default
                && !(r.xMin >= 0f && r.yMin >= 0f && r.xMax <= SettingsRect.width - (i < presets ? 0f : GenUI.ScrollBarWidth))).ToArray();
            Check(addOnHeight > 0f && addOnHeight <= SettingsRect.height && addOnFitted && addOnScrolled && outside.Length == 0,
                "with the add-on's " + (count - BuiltIns.Length) + " events, the page still fits the settings window, with every text in it, and its rows scroll, with every button clear of the scrollbar",
                "used " + addOnHeight + " of " + SettingsRect.height + ", fitted " + addOnFitted + ", scrolled " + addOnScrolled + ", buttons outside: " + string.Join(", ", outside));
            Check(AllDrawn(addOnButtons, jilted, false) && AllDrawn(addOnButtons, jilted, true) && AllDrawn(addOnButtons, snubbed, false) && NoneDrawn(addOnButtons, snubbed, true)
                && NoneDrawn(addOnButtons, copycat, false) && NoneDrawn(addOnButtons, copycat, true) && AllDrawn(addOnButtons, spurned, false)
                && Drawn(addOnButtons, spurned, true, SettingsWindow.Limit) && Drawn(addOnButtons, spurned, true, SettingsWindow.Strength)
                && addOnButtons[ValueButton(spurned, true, SettingsWindow.Duration, false)] == default && addOnButtons[ValueButton(spurned, true, SettingsWindow.Duration, true)] == default,
                "the page has [-] and [+] for each value of each thought an event sets, but for a duration another of its values sets, and none for a thought it has none of, leaves to another event, or the game doesn't have");
            Check(sharedTipShown == 1, "a duration that another value sets offers a tooltip that says so");
            float[] moodX = Enumerable.Range(0, count).Where(row => Drawn(shortButtons, row, false, SettingsWindow.Limit)).Select(row => shortButtons[LimitButton(row, false, false)].x).Distinct().ToArray();
            Rect below = shortButtons[LimitButton(snubbed, false, false)];
            Check(shortHeight > 0f && shortHeight <= ShortPageHeight && shortFitted && shortScrolled && moodX.Length == 1 && below.yMin > ShortPageHeight,
                "in a space too short for every event, the page keeps to it, and its rows scroll in one column, the last ones out of sight",
                "used " + shortHeight + " of " + ShortPageHeight + ", fitted " + shortFitted + ", scrolled " + shortScrolled + ", mood [-] at x " + string.Join(", ", moodX) + ", "
                    + keys[snubbed] + "'s at y " + below.yMin);
            if (addOnShot != null)
            {
                Check(File.Exists(addOnShot), "the screenshot of the settings window with the add-on's events was saved", addOnShot);
            }
        }

        // The limits of Less Rebuff's own six events' thoughts in the game.
        private void CheckLimits(string what, int[] mood, int[] opinion)
        {
            int[] gotMood = Enumerable.Range(0, BuiltIns.Length).Select(i => LiveMood(i).stackLimit).ToArray();
            int[] gotOpinion = Enumerable.Range(0, BuiltIns.Length).Select(i => LiveOpinion(i).stackLimitForSameOtherPawn).ToArray();
            Check(gotMood.SequenceEqual(mood) && gotOpinion.SequenceEqual(opinion), what + ": the thoughts' limits",
                "mood [" + string.Join(",", gotMood) + "], opinion [" + string.Join(",", gotOpinion) + "]");
        }

        // The strengths and durations of Less Rebuff's own events, as the checks list them: by event index, its mood strength,
        // mood duration, opinion strength and opinion duration (see MoodStrengthPart), each 100% but the ones given.
        private static int[][] Percents(params (int row, int part, int percent)[] changes)
        {
            int[][] percents = BuiltIns.Select(_ => Enumerable.Repeat(LessRebuffSettings.DefaultPercent, PartNames.Length).ToArray()).ToArray();
            foreach ((int row, int part, int percent) in changes)
            {
                percents[row][part] = percent;
            }
            return percents;
        }

        // The strengths and durations PersistenceChecks saves, which the scenarios after main load.
        private static int[][] SavedPercents => Percents((Rebuffed, MoodStrengthPart, 50), (HadToRebuff, OpinionStrengthPart, 10), (BrokeUp, OpinionDurationPart, 150),
            (Divorced, MoodDurationPart, 10), (CheatedOn, MoodStrengthPart, 200));

        // The settings' strengths and durations of Less Rebuff's own events, as Percents lists them.
        internal static int[][] SettingsPercents(LessRebuffSettings settings) => Enumerable.Range(0, BuiltIns.Length)
            .Select(i => new[] { settings.MoodStrength(i), settings.MoodDuration(i), settings.OpinionStrength(i), settings.OpinionDuration(i) }).ToArray();

        private static bool SamePercents(int[][] x, int[][] y) => x.Length == y.Length && x.Zip(y, (p, q) => p.SequenceEqual(q)).All(same => same);

        private static string PercentsText(int[][] percents)
        {
            string text = string.Join(", ", percents.SelectMany((p, i) => p.Select((percent, part) => (i, part, percent)))
                .Where(x => x.percent != LessRebuffSettings.DefaultPercent).Select(x => BuiltIns[x.i] + " " + PartNames[x.part] + " " + x.percent + "%"));
            return text.Length > 0 ? text : "every strength and duration at 100%";
        }

        // What differs, in the thoughts the game uses now for Less Rebuff's own events, from the game's own values scaled by
        // the percentages; empty if nothing does.
        internal static string GameValuesWrong(int[][] percents)
        {
            List<string> wrong = new List<string>();
            for (int i = 0; i < BuiltIns.Length; i++)
            {
                ThoughtDef mood = LiveMood(i), opinion = LiveOpinion(i);
                Compare(BuiltIns[i] + "'s mood effect", mood.stages[0].baseMoodEffect, VanillaMoodEffect[i] * percents[i][MoodStrengthPart] / 100f);
                Compare(BuiltIns[i] + "'s mood days", mood.durationDays, VanillaMoodDays[i] * percents[i][MoodDurationPart] / 100f);
                Compare(BuiltIns[i] + "'s opinion offset", opinion.stages[0].baseOpinionOffset, VanillaOpinionOffset[i] * percents[i][OpinionStrengthPart] / 100f);
                Compare(BuiltIns[i] + "'s opinion days", opinion.durationDays, VanillaOpinionDays[i] * percents[i][OpinionDurationPart] / 100f);
            }
            return string.Join(", ", wrong);

            void Compare(string what, float value, float expected)
            {
                if (!Mathf.Approximately(value, expected))
                {
                    wrong.Add(what + " " + value + ", not " + expected);
                }
            }
        }

        // The strengths and durations of Less Rebuff's own events, in the settings and in the game's thoughts.
        private void CheckValues(string what, int[][] percents)
        {
            int[][] got = SettingsPercents(Settings);
            string wrong = GameValuesWrong(percents);
            Check(SamePercents(got, percents) && wrong.Length == 0, what + ": the strengths and durations, in the settings and the game",
                "settings: " + PercentsText(got) + "; expected " + PercentsText(percents) + (wrong.Length > 0 ? "; in the game: " + wrong : ""));
        }

        // The colonist gains the event's opinion penalty about b `times` times; `expected` of them should stay, and the
        // opinion they add up to should follow the game's stacking.
        private void OpinionStacking(string when, int index, int times, int expected)
        {
            ThoughtDef def = LiveOpinion(index);
            ClearAll();
            Gain(def, b);
            float one = ((ISocialThought)Memories(a, def, b)[0]).OpinionOffset();
            ClearAll();
            for (int i = 0; i < times; i++)
            {
                Gain(def, b);
            }
            List<Thought_Memory> left = Memories(a, def, b);
            float sum = 0f, factor = 1f;
            for (int i = 0; i < expected; i++)
            {
                sum += one * factor;
                factor *= def.stackedEffectMultiplier;
            }
            int opinion = left.Count > 0 ? a.needs.mood.thoughts.OpinionOffsetOfGroup((ISocialThought)left[0], b) : 0;
            Check(left.Count == expected && opinion == Mathf.RoundToInt(sum),
                RomanceThoughts.All[index].key + ": " + when + ", " + times + " opinion penalties about the same person leave " + expected,
                "left " + left.Count + ", opinion " + opinion + ", expected " + Mathf.RoundToInt(sum));
        }

        private void MakePawns()
        {
            Map map = Find.CurrentMap;
            List<ThoughtDef> defs = RomanceThoughts.All.SelectMany(t => new[] { t.MoodDef, t.OpinionDef }).Where(def => def != null).ToList();
            Pawn Make()
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    PawnGenerationRequest request = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                        forceGenerateNewPawn: true, canGeneratePawnRelations: false, allowPregnant: false, allowAddictions: false,
                        fixedBiologicalAge: 30f, fixedChronologicalAge: 30f);
                    Pawn p = PawnGenerator.GeneratePawn(request);
                    // A trait or gene can stop a pawn from getting a thought; such a pawn can't take part.
                    if (defs.All(def => ThoughtUtility.CanGetThought(p, def)))
                    {
                        GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
                        return p;
                    }
                }
                throw new Exception("no generated colonist could get all the events' thoughts");
            }
            a = Make();
            b = Make();
            c = Make();
            d = Make();
            Log.Message(P + "pawns: " + string.Join(", ", new[] { a, b, c, d }.Select(p => p.LabelShort)));
        }

        private void ClearAll()
        {
            foreach (ThoughtDef def in RomanceThoughts.All.SelectMany(t => new[] { t.MoodDef, t.OpinionDef }).Where(def => def != null))
            {
                a.needs.mood.thoughts.memories.RemoveMemoriesOfDef(def);
            }
        }

        // A memory of the thought in the given stage, about the other pawn.
        private void GainStage(ThoughtDef def, int stage, Pawn other) => a.needs.mood.thoughts.memories.TryGainMemory(ThoughtMaker.MakeThought(def, stage), other);

        private void Gain(ThoughtDef def, params Pawn[] others)
        {
            foreach (Pawn other in others)
            {
                a.needs.mood.thoughts.memories.TryGainMemory(def, other);
            }
        }

        private static List<Thought_Memory> Memories(Pawn p, ThoughtDef def, Pawn about = null) =>
            p.needs.mood.thoughts.memories.Memories.Where(m => m.def == def && (about == null || m.otherPawn == about)).ToList();

        private static float MoodOffsetOf(Pawn p, ThoughtDef def)
        {
            List<Thought> groups = new List<Thought>();
            p.needs.mood.thoughts.GetDistinctMoodThoughtGroups(groups);
            return groups.Where(g => g.def == def).Sum(g => p.needs.mood.thoughts.MoodOffsetOfGroup(g));
        }

        private static string Describe(List<Thought_Memory> memories) =>
            memories.Count + " left: " + string.Join(", ", memories.Select(m => "about " + (m.otherPawn?.LabelShort ?? "nobody")));

        private static string SettingsPath()
        {
            LessRebuffMod mod = LoadedModManager.GetMod<LessRebuffMod>();
            return Path.Combine(GenFilePaths.ConfigFolderPath, GenText.SanitizeFilename("Mod_" + mod.Content.FolderName + "_" + mod.GetType().Name + ".xml"));
        }

        private static int ErrorCount() => Log.Messages.Count(m => m.type == LogMessageType.Error);

        private bool Check(bool ok, string what, string detail = null)
        {
            checks++;
            if (ok)
            {
                Log.Message(P + "PASS " + what);
            }
            else
            {
                failures++;
                Log.Warning(P + "FAIL " + what + (detail.NullOrEmpty() ? "" : " (" + detail + ")"));
            }
            return ok;
        }

        private void Finish(string abortReason)
        {
            int errors = ErrorCount() - errorsBefore;
            // A scenario that made no check, as one whose checks were skipped would, tests nothing, so it fails.
            bool pass = abortReason == null && failures == 0 && errors == 0 && checks > 0;
            Log.Message(P + "RESULT " + (pass ? "PASS" : "FAIL") + " scenario=" + scenario + " checks=" + checks + " failed=" + failures
                + " errors=" + errors + (abortReason == null ? checks == 0 ? " no checks ran" : "" : " aborted: " + abortReason));
            step = 10;
            frames = 0;
        }
    }

    /// <summary>
    /// For the add-on scenarios: a def extension that the test add-on gives the root ThingCategoryDef, whose resolver the
    /// game runs before any other def's in a load, Less Rebuff's own included. In every load, it looks at Less Rebuff's
    /// events once the load is done, before Less Rebuff's own work after it (see <see cref="LoadEnds"/>). For -lrtest=addon,
    /// armed by LRTestComponent.StartHotReload, it also applies the settings it is given in the hot reload that follows,
    /// and records what it saw: LRTestComponent.HotReloadChecks checks them.
    /// </summary>
    public class HotReloadProbe : DefModExtension
    {
        /// <summary>
        /// For each load, startup's first: whether the events that Less Rebuff gave as the load ended, before it applied
        /// its settings, held the thoughts the game had just loaded, as another mod's code run then would see them, and
        /// what they held. LRTestComponent.AddOnLanguageChecks checks the one after a change of language.
        /// </summary>
        public static List<(bool Current, string Detail)> LoadEnds { get; } = new List<(bool, string)>();

        /// <summary>The Rebuffed event's mood strength and duration in those settings.</summary>
        public const int MoodStrength = 40, MoodDuration = 50;

        /// <summary>The settings to apply in the next load; cleared once applied.</summary>
        public static LessRebuffSettings Armed { get; set; }

        /// <summary>Whether it applied them; whether the game was loaded then, by PlayDataLoader.Loaded.</summary>
        public static bool Ran { get; private set; }
        public static bool GameLoaded { get; private set; }

        /// <summary>How many days the Rebuffed mood thought lasted just before applying them, and just after.</summary>
        public static float DaysBefore { get; private set; }
        public static float DaysAfter { get; private set; }

        public override void ResolveReferences(Def parentDef)
        {
            base.ResolveReferences(parentDef);
            // Once the load is done, with the game loaded, and before Less Rebuff's own work after it, which comes from a
            // callback that its def's resolver, after this one, queues behind this.
            LongEventHandler.ExecuteWhenFinished(() => LoadEnds.Add(EventsCurrent()));
            LessRebuffSettings settings = Armed;
            if (settings == null)
            {
                return;
            }
            Armed = null;
            ThoughtDef mood = DefDatabase<ThoughtDef>.GetNamed("RebuffedMyRomanceAttemptMood");
            GameLoaded = PlayDataLoader.Loaded;
            DaysBefore = mood.durationDays;
            Log.Message("[LRTEST] applying settings from a def's resolver during the hot reload");
            RomanceThoughts.Apply(settings);
            DaysAfter = mood.durationDays;
            Ran = true;
        }

        // Whether Less Rebuff's events hold the thoughts the game has now: for a side the event sets, the one it names,
        // or none if the game has none.
        private static (bool, string) EventsCurrent()
        {
            static ThoughtDef Live(string name) => name == null ? null : DefDatabase<ThoughtDef>.GetNamedSilentFail(name);
            IReadOnlyList<RomanceThought> events = RomanceThoughts.All;
            string[] old = events.Where(t => t.MoodDef != Live(t.moodDefName) || t.OpinionDef != Live(t.opinionDefName)).Select(t => t.key).ToArray();
            return (events.Count > 0 && old.Length == 0, events.Count + " events" + (old.Length == 0 ? "" : ", with old thoughts: " + string.Join(", ", old)));
        }
    }

    /// <summary>
    /// An early caller, as another mod could be: it asks Less Rebuff for the thoughts while the game creates mods, before
    /// it has loaded any defs. The startup checks then find the thoughts and no warnings from Less Rebuff. In addon-off, it
    /// also applies settings of its own then: LRTestComponent.ConstructorApplyChecks checks what Less Rebuff makes of them.
    /// </summary>
    public class LRTestMod : Mod
    {
        /// <summary>The limits and mood strength of the Rebuffed event in those settings: none is the game's own or the default.</summary>
        public const int MoodLimit = 8, OpinionLimit = 3, MoodStrength = 30;

        public LRTestMod(ModContentPack content) : base(content)
        {
            if (!GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario))
            {
                return;
            }
            Log.Message("[LRTEST] asking Less Rebuff for the thoughts before the game has loaded its defs");
            RomanceThoughts.FindDefs();
            if (scenario == "addon-off")
            {
                // The events aren't made yet, so the settings name Rebuffed through one made here, with its key.
                LessRebuffSettings settings = new LessRebuffSettings();
                RomanceThought rebuffed = new RomanceThought(new RomanceEventDef { defName = "Rebuffed" }, null, null, LessRebuffSettings.Vanilla, LessRebuffSettings.Vanilla);
                settings.SetMoodLimit(rebuffed, MoodLimit);
                settings.SetOpinionLimit(rebuffed, OpinionLimit);
                settings.SetMoodStrength(rebuffed, MoodStrength);
                Log.Message("[LRTEST] applying settings of its own before the game has loaded its defs, as another mod's constructor can");
                RomanceThoughts.Apply(settings);
            }
        }
    }

    /// <summary>
    /// For -lrtest=main: changes the Rebuffed thoughts late in startup, as another mod's startup code can: the mood
    /// thought's limit and effect in a callback it defers with ExecuteWhenFinished, the opinion thought's limit and
    /// duration in a long event it queues. Both run after every mod's startup code. LRTestComponent.LateChangeChecks
    /// checks what Less Rebuff makes of them.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class LRLateChange
    {
        /// <summary>Limits that are neither the game's own nor ones the default settings give.</summary>
        public const int Mood = 7, Opinion = 6;

        /// <summary>A mood effect and an opinion duration that aren't the game's own.</summary>
        public const float MoodEffect = -7f, OpinionDays = 12f;

        static LRLateChange()
        {
            if (!GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario) || scenario != "main")
            {
                return;
            }
            RomanceThought t = RomanceThoughts.All[LRTestComponent.Rebuffed];
            ThoughtDef mood = DefDatabase<ThoughtDef>.GetNamed(t.moodDefName), opinion = DefDatabase<ThoughtDef>.GetNamed(t.opinionDefName);
            Log.Message("[LRTEST] changing " + t.key + "'s thoughts late in startup, as another mod's startup code can");
            LongEventHandler.ExecuteWhenFinished(() =>
            {
                mood.stackLimit = Mood;
                mood.stages[0].baseMoodEffect = MoodEffect;
            });
            LongEventHandler.QueueLongEvent(() =>
            {
                opinion.stackLimitForSameOtherPawn = Opinion;
                opinion.durationDays = OpinionDays;
            }, null, false, null);
        }
    }

    /// <summary>
    /// For -lrtest=reload: applies Less Rebuff's settings during startup, as an add-on's startup code can, before the mod
    /// has recorded the game's values for this load. The saved settings from main, whose strengths and durations aren't
    /// all 100%, must still be applied once, to the game's own values: see LRTestComponent.StartupApplyChecks.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class LRStartupApply
    {
        static LRStartupApply()
        {
            if (!GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario) || scenario != "reload")
            {
                return;
            }
            Log.Message("[LRTEST] applying Less Rebuff's settings during startup, as an add-on's startup code can");
            RomanceThoughts.Apply(LessRebuffMod.Settings);
        }
    }

    /// <summary>
    /// For -lrtest=language, which starts the game without -quicktest, so it stops at the main menu. It changes the
    /// language to the one in use twice, as choosing it in the options would: the game clears all its defs and loads them
    /// again, without restarting. First as the game finishes loading, before Less Rebuff has applied its settings, then at
    /// the main menu once it has, as a player can (the game allows it only there). A few seconds later it starts a quick
    /// test game, where LRTestComponent checks.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class LRLanguageSwitch
    {
        /// <summary>The mood thoughts the game loaded at startup, indexed like RomanceThoughts.All.</summary>
        public static ThoughtDef[] DefsBefore { get; }

        /// <summary>The mood thoughts the mod held at the main menu, before the second change of language.</summary>
        public static ThoughtDef[] DefsAtMenu { get; private set; }

        /// <summary>
        /// Whether, at the main menu before the second change, the mod held the thoughts the game had loaded, with the
        /// settings' limits, strengths and durations; <see cref="MenuDetail"/> says what it held.
        /// </summary>
        public static bool ReadyAtMenu { get; private set; }

        public static string MenuDetail { get; private set; } = "not checked";

        /// <summary>Whether the game in progress was started after the changes of language.</summary>
        public static bool Switched { get; private set; }

        private static int menuChecks;

        static LRLanguageSwitch()
        {
            if (!GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario) || (scenario != "language" && scenario != "addon-language"))
            {
                return;
            }
            if (scenario == "addon-language")
            {
                // Only the change at the main menu, once startup is done.
                LongEventHandler.QueueLongEvent(Wait(5f), "LoadingLongEvent");
                LongEventHandler.QueueLongEvent(SwitchAtMenu, "LoadingLongEvent", false, null);
                return;
            }
            DefsBefore = RomanceThoughts.All.Select(t => DefDatabase<ThoughtDef>.GetNamed(t.moodDefName)).ToArray();
            Log.Message("[LRTEST] changing the language to " + LanguageDatabase.activeLanguage.folderName + " again during startup, which reloads the game's defs");
            // Queues the reload. The game runs events in order, so the ones below wait for it.
            LanguageDatabase.SelectLanguage(LanguageDatabase.activeLanguage);
            // Starting the game the moment the reload ended once stopped RimWorld 1.7's engine with a fatal error ("stalled
            // cross-thread pipe"). A player can't start one that quickly, and a few seconds at the menu avoided it.
            LongEventHandler.QueueLongEvent(Wait(5f), "LoadingLongEvent");
            LongEventHandler.QueueLongEvent(SwitchAtMenu, "LoadingLongEvent", false, null);
        }

        // At the main menu, once startup is done: Less Rebuff applies its settings in a long event it queues after the
        // ones above, so until it has, this queues itself again, behind it. Then this changes the language once more,
        // and starts the game a few seconds later.
        private static void SwitchAtMenu()
        {
            menuChecks++;
            bool ready = ModReady(out string held);
            if (!ready && menuChecks < 20)
            {
                LongEventHandler.QueueLongEvent(SwitchAtMenu, "LoadingLongEvent", false, null);
                return;
            }
            ReadyAtMenu = ready;
            MenuDetail = "on check " + menuChecks + ", mood/opinion limits: " + held;
            DefsAtMenu = RomanceThoughts.All.Select(t => t.MoodDef).ToArray();
            Log.Message("[LRTEST] at the main menu, the mod holds the thoughts " + MenuDetail);
            Log.Message("[LRTEST] changing the language to " + LanguageDatabase.activeLanguage.folderName + " again at the main menu, which reloads the game's defs");
            LanguageDatabase.SelectLanguage(LanguageDatabase.activeLanguage);
            LongEventHandler.QueueLongEvent(Wait(5f), "LoadingLongEvent");
            LongEventHandler.QueueLongEvent(() =>
            {
                Switched = true;
                Root_Play.SetupForQuickTestPlay();
                PageUtility.InitGameStart();
            }, "GeneratingMap", doAsynchronously: true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
        }

        // Whether the mod holds the thoughts the game has loaded, and has given them the settings' limits, strengths and
        // durations.
        private static bool ModReady(out string held)
        {
            LessRebuffSettings settings = LessRebuffMod.Settings;
            bool ready = settings != null;
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < RomanceThoughts.All.Count; i++)
            {
                // The add-on's events can name no thought, or one the game doesn't have: then the event must hold none.
                RomanceThought t = RomanceThoughts.All[i];
                ThoughtDef mood = t.moodDefName == null ? null : DefDatabase<ThoughtDef>.GetNamedSilentFail(t.moodDefName);
                ThoughtDef opinion = t.opinionDefName == null ? null : DefDatabase<ThoughtDef>.GetNamedSilentFail(t.opinionDefName);
                bool current = t.MoodDef == mood && t.OpinionDef == opinion;
                ready &= current && settings != null && (mood == null || mood.stackLimit == settings.MoodLimit(i))
                    && (opinion == null || opinion.stackLimitForSameOtherPawn == settings.OpinionLimit(i));
                text.Append(i == 0 ? "" : ", ").Append(t.key)
                    .Append(current ? " " + (mood?.stackLimit.ToString(CultureInfo.InvariantCulture) ?? "-") + "/" + (opinion?.stackLimitForSameOtherPawn.ToString(CultureInfo.InvariantCulture) ?? "-") : " not the game's thoughts");
            }
            if (ready)
            {
                string wrong = LRTestComponent.GameValuesWrong(LRTestComponent.SettingsPercents(settings));
                ready = wrong.Length == 0;
                text.Append(ready ? "; strengths and durations as the settings give them" : "; " + wrong);
            }
            held = text.ToString();
            return ready;
        }

        private static IEnumerable Wait(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
            }
        }
    }

    /// <summary>
    /// For the add-on scenarios: reads the mod's events as the game starts, as another mod's startup code can, before Less
    /// Rebuff applies its settings. The mod must still warn of each of the add-on's mistakes only once.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class LREarlyReader
    {
        static LREarlyReader()
        {
            if (GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario) && scenario.StartsWith("addon", StringComparison.Ordinal))
            {
                Log.Message("[LRTEST] reading Less Rebuff's events during startup: " + RomanceThoughts.All.Count + " events");
            }
        }
    }

    /// <summary>
    /// The settings by an event's index in RomanceThoughts.All, as the checks name events. The mod's own methods take the
    /// event: its index can change when the game loads its defs again.
    /// </summary>
    internal static class SettingsByIndex
    {
        public static int MoodLimit(this LessRebuffSettings settings, int i) => settings.MoodLimit(RomanceThoughts.All[i]);

        public static int OpinionLimit(this LessRebuffSettings settings, int i) => settings.OpinionLimit(RomanceThoughts.All[i]);

        public static void SetMoodLimit(this LessRebuffSettings settings, int i, int limit) => settings.SetMoodLimit(RomanceThoughts.All[i], limit);

        public static void SetOpinionLimit(this LessRebuffSettings settings, int i, int limit) => settings.SetOpinionLimit(RomanceThoughts.All[i], limit);

        public static int MoodStrength(this LessRebuffSettings settings, int i) => settings.MoodStrength(RomanceThoughts.All[i]);

        public static int OpinionStrength(this LessRebuffSettings settings, int i) => settings.OpinionStrength(RomanceThoughts.All[i]);

        public static int MoodDuration(this LessRebuffSettings settings, int i) => settings.MoodDuration(RomanceThoughts.All[i]);

        public static int OpinionDuration(this LessRebuffSettings settings, int i) => settings.OpinionDuration(RomanceThoughts.All[i]);

        public static void SetMoodStrength(this LessRebuffSettings settings, int i, int percent) => settings.SetMoodStrength(RomanceThoughts.All[i], percent);

        public static void SetOpinionStrength(this LessRebuffSettings settings, int i, int percent) => settings.SetOpinionStrength(RomanceThoughts.All[i], percent);

        public static void SetMoodDuration(this LessRebuffSettings settings, int i, int percent) => settings.SetMoodDuration(RomanceThoughts.All[i], percent);

        public static void SetOpinionDuration(this LessRebuffSettings settings, int i, int percent) => settings.SetOpinionDuration(RomanceThoughts.All[i], percent);
    }

    internal static class TipText
    {
        /// <summary>
        /// Whether a tooltip line quotes the label. Case is ignored: the game capitalizes the start of each sentence
        /// when it fills in a translated line, which a quoted label is.
        /// </summary>
        public static bool Quotes(this string line, string label) => line.Contains("\"" + label + "\"", StringComparison.OrdinalIgnoreCase);
    }
}
