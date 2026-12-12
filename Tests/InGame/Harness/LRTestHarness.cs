using System;
using System.Collections;
using System.Collections.Generic;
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
    /// addon-off or addon-on. main starts with no settings file and leaves one for reload, which checks that the game
    /// applied it at startup. language checks the same after a change of language, which makes the game load all its
    /// defs again (see <see cref="LRLanguageSwitch"/>). The add-on scenarios run with the test add-on (Tests/InGame/AddOn),
    /// which declares events of its own and changes one of the mod's, then without it, then with it again: the
    /// add-on's settings must come back (see <see cref="AddOnChecks"/>).
    /// Each check is logged as "[LRTEST] PASS ..." or, as a warning, "[LRTEST] FAIL ...", then one "[LRTEST] RESULT"
    /// line, and the game quits. Started with -Headless, the game draws no UI, so main skips the settings window checks.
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
        // The events the tests pick out, by their index in RomanceThoughts.All; StartupChecks checks they still match.
        internal const int Rebuffed = 0, HadToRebuff = 1, BrokeUp = 2, Divorced = 4, ProposalRejected = 5;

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
        private Pawn a, b, c, d;

        private static readonly string[] Scenarios = { "main", "reload", "language", "addon", "addon-off", "addon-on" };

        private static LessRebuffSettings Settings => LessRebuffMod.Settings;

        /// <summary>Whether the game runs with the test add-on, which adds events and changes one of the mod's.</summary>
        private bool AddOnLoaded => scenario == "addon" || scenario == "addon-on";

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
                            AddOnChecks();
                            step = 9;
                            if (scenario == "addon")
                            {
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
                            step = 9;
                        }
                        return;
                    case 1:
                        // The default settings, but with the first event's mood limit at 0 ("off") and the third's at the
                        // highest, so the screenshots below show the same page each run, with a [-] and a [+] that can't
                        // change their limit. The clicks after them start from these settings.
                        Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
                        Settings.SetMoodLimit(Rebuffed, 0);
                        Settings.SetMoodLimit(BrokeUp, LessRebuffSettings.Highest);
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
                        Check(drawFitted, "every one-line text on the settings page fits its space: preset names, column headers, event names and limits");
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
                        Check(tipsShown == RomanceThoughts.All.Count + 1, "the page still offers each event's tooltip, with its text, and the first preset's", tipsDetail);
                        RomanceThought first = RomanceThoughts.All[Rebuffed];
                        Check(first.VanillaMoodLimit == VanillaMood[Rebuffed] && first.VanillaOpinionLimit == VanillaOpinion[Rebuffed]
                            && first.MoodDef.stackLimit == Settings.MoodLimit(Rebuffed) && first.OpinionDef.stackLimitForSameOtherPawn == Settings.OpinionLimit(Rebuffed)
                            && first.MoodDef.stages[0] != null,
                            "after that, the real game limits and stages are back and the game still has the settings' limits");
                        PersistenceChecks();
                        step = 9;
                        return;
                    case 20:
                        // addon, with a window: the settings window with the add-on's events, for a person to look at.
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
                        dialog.Close(doCloseSound: false);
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
                        Finish(null);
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

                // Again, with game limits below 1 on the first row, as another mod might set them: none for mood, 0 for
                // opinion. Nothing is clicked, so the page doesn't apply them to the game. Everything is put back after.
                RomanceThought t = RomanceThoughts.All[Rebuffed];
                (Dictionary<string, int>, Dictionary<string, int>) savedLimits = SaveLimits();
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
                    RestoreLimits(savedLimits);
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

        /// <summary>A click on the open settings window, and the limits it should leave in the settings and the game.</summary>
        private sealed record Click(int Button, string What, int[] Mood, int[] Opinion);

        // A [-] and a [+] in each column, and every preset, from the screenshots' settings: the defaults, but the mood
        // limit of Rebuffed at 0 (off) and that of BrokeUp at 10. The last click gives the defaults again.
        private static Click[] Clicks()
        {
            int[] ones = Enumerable.Repeat(1, RomanceThoughts.All.Count).ToArray();
            return new[]
            {
                new Click(LimitButton(Rebuffed, false, true), "Rebuffed's mood [+], from off", new[] { 1, 1, 10, 1, 1, 1 }, VanillaOpinion),
                new Click(LimitButton(HadToRebuff, true, false), "HadToRebuff's opinion [-]", new[] { 1, 1, 10, 1, 1, 1 }, new[] { 5, 4, 1, 1, 1, 1 }),
                new Click(LimitButton(BrokeUp, false, false), "BrokeUp's mood [-], from 10", new[] { 1, 1, 9, 1, 1, 1 }, new[] { 5, 4, 1, 1, 1, 1 }),
                new Click(LimitButton(Divorced, true, true), "Divorced's opinion [+]", new[] { 1, 1, 9, 1, 1, 1 }, new[] { 5, 4, 1, 1, 2, 1 }),
                new Click(PresetButton(LessRebuffSettings.Preset.Vanilla), "the Vanilla preset", VanillaMood, VanillaOpinion),
                new Click(PresetButton(LessRebuffSettings.Preset.LessRebuffOpinion), "the Less Rebuff + opinion preset", ones, ones),
                new Click(PresetButton(LessRebuffSettings.Preset.LessRebuff), "the Less Rebuff preset", ones, VanillaOpinion)
            };
        }

        // A button's index in SettingsWindow.LastButtons.
        private static int PresetButton(LessRebuffSettings.Preset preset) => LessRebuffSettings.AllPresets.ToList().IndexOf(preset);
        private static int LimitButton(int row, bool opinion, bool plus) => LessRebuffSettings.AllPresets.Count + 4 * row + (opinion ? 2 : 0) + (plus ? 1 : 0);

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
                int buttons = LessRebuffSettings.AllPresets.Count + 4 * RomanceThoughts.All.Count;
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
            bool open = Find.WindowStack.IsOpen(dialog);
            Check(open && mood.SequenceEqual(click.Mood) && opinion.SequenceEqual(click.Opinion) && gameMood.SequenceEqual(click.Mood) && gameOpinion.SequenceEqual(click.Opinion),
                "clicking " + click.What + " in the settings window changes the settings, and the game's limits, while the window is open",
                "settings " + LimitsText(mood, opinion) + ", game " + LimitsText(gameMood, gameOpinion) + ", expected " + LimitsText(click.Mood, click.Opinion)
                    + (open ? "" : "; the window closed"));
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
                int[] ids = tips.Select(tip => new TipSignal(tip).uniqueId)
                    .Append(new TipSignal("LessRebuff_Preset_Vanilla_Desc".Translate().Resolve()).uniqueId).ToArray();
                IDictionary activeTips = ActiveTips();
                foreach (int id in ids)
                {
                    activeTips.Remove(id);
                }
                DebugViewSettings.drawTooltipEdges = true;
                SettingsWindow.Draw(SettingsRect, Settings);
                bool[] shown = ids.Select(id => activeTips.Contains(id)).ToArray();
                tipsShown = shown.Count(x => x);
                tipsDetail = "missing: " + string.Join(", ", RomanceThoughts.All.Select(rt => rt.key).Append("the Vanilla preset").Where((_, i) => !shown[i]));
            }
            finally
            {
                DebugViewSettings.drawTooltipEdges = edges;
            }
        }

        /// <summary>
        /// Draws the page in a GUI group far off the screen, where the real mouse can't be over it. Returns the mouse
        /// position in the group, as the page saw it.
        /// </summary>
        private static Vector2 DrawAway()
        {
            Widgets.BeginGroup(new Rect(-100000f, -100000f, SettingsRect.xMax, SettingsRect.yMax));
            try
            {
                SettingsWindow.Draw(SettingsRect, Settings);
                return Event.current.mousePosition;
            }
            finally
            {
                Widgets.EndGroup();
            }
        }

        /// <summary>The game's private list of the tooltips it is showing or about to show, by id.</summary>
        private static IDictionary ActiveTips() =>
            (IDictionary)typeof(TooltipHandler).GetField("activeTips", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        /// <summary>
        /// The settings' private mood or opinion limits, by event key, as stored: only those that differ from the event's
        /// default. Changes to them change the settings.
        /// </summary>
        private static Dictionary<string, int> StoredLimits(LessRebuffSettings settings, string field) =>
            (Dictionary<string, int>)typeof(LessRebuffSettings).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(settings);

        /// <summary>A copy of the settings' stored limits, mood then opinion, for <see cref="RestoreLimits"/>.</summary>
        private static (Dictionary<string, int>, Dictionary<string, int>) SaveLimits() =>
            (new Dictionary<string, int>(StoredLimits(Settings, "moodLimits")), new Dictionary<string, int>(StoredLimits(Settings, "opinionLimits")));

        private static void RestoreLimits((Dictionary<string, int> mood, Dictionary<string, int> opinion) saved)
        {
            foreach ((string field, Dictionary<string, int> limits) in new[] { ("moodLimits", saved.mood), ("opinionLimits", saved.opinion) })
            {
                Dictionary<string, int> stored = StoredLimits(Settings, field);
                stored.Clear();
                foreach (KeyValuePair<string, int> limit in limits)
                {
                    stored.Add(limit.Key, limit.Value);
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

        // Texts too long for their space, as a translation might have: the event names, the three column headers and the
        // preset names, each made far wider than its space in the active language for two draws. The page must keep its
        // height and shorten them, and each one's tooltip must start with the full text: shown with the game's debug view
        // "draw tooltip edges", as in TooltipChecks. One limit is set to 3, which no preset sets, so "Current settings"
        // says "Custom": a preset's long name there is a paragraph, which rightly grows. The language's own texts, the
        // settings and the debug view are put back after.
        private void LongTextChecks()
        {
            (Dictionary<string, int>, Dictionary<string, int>) savedLimits = SaveLimits();
            Dictionary<string, LoadedLanguage.KeyedReplacement> keyed = LanguageDatabase.activeLanguage.keyedReplacements;
            string[] keys = LongTextKeys();
            longTexts = RomanceThoughts.All.Count + keys.Length;
            string[] originals = null, labels = null, noLimitOriginal = null, offOriginal = null;
            Vector2 mouse = Event.current.mousePosition;
            bool edges = DebugViewSettings.drawTooltipEdges;
            try
            {
                // "Off" sets the width of every limit's number too, so a translation of it wider than "no limit" still fits.
                Settings.SetMoodLimit(Rebuffed, 0);
                offOriginal = MakeTextsLong(new[] { OffKey }, 2 * NoLimitKey.Translate().Length);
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
                string[] tips = RomanceThoughts.All.Select(t => t.Label + "\n\n" + SettingsWindow.EventTip(t))
                    .Append(Long("LessRebuff_ColumnEvent"))
                    .Append(Long("LessRebuff_ColumnMood") + "\n\n" + Desc("LessRebuff_ColumnMood_Desc"))
                    .Append(Long("LessRebuff_ColumnOpinion") + "\n\n" + Desc("LessRebuff_ColumnOpinion_Desc"))
                    .Concat(LessRebuffSettings.AllPresets.Select(preset => Long("LessRebuff_Preset_" + preset) + "\n\n" + Desc("LessRebuff_Preset_" + preset + "_Desc")))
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
                float column = SettingsWindow.LimitColumnWidth(SettingsRect.width);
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
                RestoreLimits(savedLimits);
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
        private static string[] LongTextKeys() => new[] { "LessRebuff_ColumnEvent", "LessRebuff_ColumnMood", "LessRebuff_ColumnOpinion" }
            .Concat(LessRebuffSettings.AllPresets.Select(preset => "LessRebuff_Preset_" + preset)).ToArray();

        // Repeats each text, in the active language, to at least `length` characters: by default 120, far wider than its
        // space on the page (the widest is 372 pixels). Counted in characters, as the screenshot step runs outside the GUI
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
            ModContentPack mod = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.PackageId == "githubcreaker.lessrebuff");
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
                // events before the mod applied its settings, so a warning logged at each look would show twice.
                string[][] expected =
                {
                    new[] { "LRTest_Copycat", "BrokeUp", "BrokeUpWithMeMood" },
                    new[] { "LRTest_Copycat", "LRTest_Missing" },
                    new[] { "LRTest_Copycat", "defaultOpinionLimit", "-5" },
                    new[] { "LRTest_NotMemory", "Naked", "memory" },
                    new[] { "LRTest_NotMemory", "left out" },
                    new[] { "LRTest_Empty", "left out" }
                };
                string[] unmatched = expected.Where(words => warnings.Count(w => words.All(w.Contains)) != 1).Select(words => string.Join(" ", words)).ToArray();
                Check(warnings.Length == expected.Length && unmatched.Length == 0,
                    "the mod warned once about each of the add-on's " + expected.Length + " mistakes, and about nothing else",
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
                (Rebuffed, nameof(Rebuffed)), (HadToRebuff, nameof(HadToRebuff)), (BrokeUp, nameof(BrokeUp)), (Divorced, nameof(Divorced)),
                (ProposalRejected, nameof(ProposalRejected))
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
            }

            string[] textKeys = new[]
            {
                "Intro", "Current", "Custom", "ColumnEvent", "ColumnMood", "ColumnMood_Desc", "ColumnOpinion", "ColumnOpinion_Desc",
                "Vanilla", "NoLimit", "Off", "NotInGame", "MoodTip", "OpinionTip", "Footnote",
                "Preset_Vanilla", "Preset_Vanilla_Desc", "Preset_LessRebuff", "Preset_LessRebuff_Desc", "Preset_LessRebuffOpinion", "Preset_LessRebuffOpinion_Desc"
            }.Select(k => "LessRebuff_" + k).ToArray();
            string[] missing = textKeys.Where(k => !k.CanTranslate()).ToArray();
            Check(missing.Length == 0, "all " + textKeys.Length + " translation keys exist", string.Join(", ", missing));
        }

        private void MainChecks()
        {
            Check(!File.Exists(SettingsPath()), "no settings file at startup");

            // Defaults: Less Rebuff's original behavior.
            CheckLimits("defaults applied at startup", new[] { 1, 1, 1, 1, 1, 1 }, VanillaOpinion);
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

            LimitStepChecks();
            EventTipChecks();
            NullArgumentChecks();
        }

        // Another mod calling the mod's public methods with null gets an ArgumentNullException that names the argument,
        // not a NullReferenceException from inside them, and nothing changes.
        private void NullArgumentChecks()
        {
            string Limits() => string.Join(" ", RomanceThoughts.All.Select(t => t.MoodDef?.stackLimit + "/" + t.OpinionDef?.stackLimitForSameOtherPawn));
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
                Thrown(() => Settings.SetMoodLimit(null, 1)), Thrown(() => Settings.SetOpinionLimit(null, 1))
            };
            string after = Limits();
            Check(apply == "ArgumentNullException(settings)" && draw == "ArgumentNullException(settings)" && tip == "ArgumentNullException(t)"
                && named == "ArgumentNullException(key)" && settings.All(x => x == "ArgumentNullException(t)") && after == before,
                "the mod's public methods, given null, throw an ArgumentNullException that names the argument, and change nothing",
                "Apply: " + apply + ", Draw: " + draw + ", EventTip: " + tip + ", Named: " + named + ", the settings' limits: " + string.Join(", ", settings)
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

            Check(t.MoodDef == moodDef && moodDef.stages[0] == moodStage && opinionDef.stages[0] == opinionStage && opinionStage.labelSocial == labelSocial,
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
        private void LimitStepChecks()
        {
            // { the game's own limit, the limit now, [-] gives, [+] gives }
            int[][] cases =
            {
                new[] { 5, 0, 0, 1 }, new[] { 5, 1, 0, 2 }, new[] { 5, 5, 4, 6 }, new[] { 5, 10, 9, 10 },
                new[] { 12, 10, 9, 11 }, new[] { 12, 12, 11, 12 },
                new[] { -1, -1, 10, -1 }, new[] { -1, 10, 9, -1 }, new[] { -1, 1, 0, 2 }, new[] { -1, 0, 0, 1 },
                new[] { 0, 0, 0, 1 }, new[] { 0, 1, 0, 2 }, new[] { 0, 10, 9, 10 }
            };
            string wrong = string.Join("; ", cases
                .Where(x => LessRebuffSettings.StepLimit(x[1], x[0], -1) != x[2] || LessRebuffSettings.StepLimit(x[1], x[0], 1) != x[3])
                .Select(x => "game " + x[0] + ", limit " + x[1] + ": [-] " + LessRebuffSettings.StepLimit(x[1], x[0], -1) + ", [+] " + LessRebuffSettings.StepLimit(x[1], x[0], 1)));
            Check(wrong.Length == 0, "the [-] and [+] buttons give the expected limit in " + cases.Length + " cases", wrong);

            foreach (int vanilla in new[] { 5, 12, 0, -1 })
            {
                HashSet<int> offered = Reachable(vanilla, vanilla);
                int highest = Math.Max(LessRebuffSettings.Highest, vanilla);
                HashSet<int> expected = new HashSet<int>(Enumerable.Range(0, highest + 1)) { vanilla };
                int[] stuck = offered.Where(v => !Reachable(v, vanilla).Contains(vanilla)).OrderBy(v => v).ToArray();
                Check(offered.SetEquals(expected) && stuck.Length == 0,
                    "with the game's own limit at " + vanilla + ", the buttons offer 0 to " + highest + (vanilla < 0 ? " and it" : "") + ", and every one leads back to it",
                    "offered " + string.Join(" ", offered.OrderBy(v => v)) + (stuck.Length > 0 ? "; no way back from " + string.Join(" ", stuck) : ""));
            }

            Check(SettingsWindow.LimitText(-1) == NoLimitKey.Translate().ToString() && SettingsWindow.LimitText(0) == OffKey.Translate().ToString() && SettingsWindow.LimitText(3) == "3",
                "the page shows a negative limit as \"" + SettingsWindow.LimitText(-1) + "\" and 0 as \"" + SettingsWindow.LimitText(0) + "\"");
        }

        // Every limit the buttons can reach from start.
        private static HashSet<int> Reachable(int start, int vanilla)
        {
            HashSet<int> seen = new HashSet<int> { start };
            Queue<int> queue = new Queue<int>(seen);
            while (queue.Count > 0)
            {
                int limit = queue.Dequeue();
                foreach (int next in new[] { LessRebuffSettings.StepLimit(limit, vanilla, -1), LessRebuffSettings.StepLimit(limit, vanilla, 1) })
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
            Settings.ApplyPreset(LessRebuffSettings.Preset.LessRebuff);
            Settings.SetMoodLimit(Rebuffed, 5);
            Settings.SetMoodLimit(BrokeUp, 3);
            Settings.SetOpinionLimit(BrokeUp, 0);
            Settings.SetMoodLimit(Divorced, 0);
            Settings.SetOpinionLimit(Rebuffed, 2);
            mod.WriteSettings();
            CheckLimits("settings applied when written", new[] { 5, 1, 3, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });

            string path = SettingsPath();
            string xml = File.Exists(path) ? File.ReadAllText(path) : "";
            Log.Message(P + "settings file " + path + ":\n" + xml);
            Check(xml.Contains("<mood_Rebuffed>-1</mood_Rebuffed>"), "a limit equal to the game's own is saved as vanilla (-1)");
            Check(xml.Contains("<mood_BrokeUp>3</mood_BrokeUp>") && xml.Contains("<opinion_BrokeUp>0</opinion_BrokeUp>") && xml.Contains("<mood_Divorced>0</mood_Divorced>")
                && xml.Contains("<opinion_Rebuffed>2</opinion_Rebuffed>"), "changed limits are saved, a mood and an opinion limit of 0 included");
            Check(!xml.Contains("mood_HadToRebuff") && !xml.Contains("opinion_Divorced"), "default limits aren't written");

            LessRebuffSettings loaded = LoadedModManager.ReadModSettings<LessRebuffSettings>(mod.Content.FolderName, mod.GetType().Name);
            Check(loaded.MoodLimit(Rebuffed) == 5 && loaded.MoodLimit(HadToRebuff) == 1 && loaded.MoodLimit(BrokeUp) == 3 && loaded.MoodLimit(Divorced) == 0
                && loaded.OpinionLimit(Rebuffed) == 2 && loaded.OpinionLimit(HadToRebuff) == 5 && loaded.OpinionLimit(BrokeUp) == 0,
                "the saved settings load back, a mood and an opinion limit of 0 included",
                "mood " + string.Join(",", RomanceThoughts.All.Select((_, i) => loaded.MoodLimit(i))) + ", opinion " + string.Join(",", RomanceThoughts.All.Select((_, i) => loaded.OpinionLimit(i))));

            // In a hand-edited file, a negative limit other than -1 would mean no limit, which the page offers only as the
            // game's own: it loads as the default, as a missing one does, not as 0, which turns the penalty off.
            File.WriteAllText(path, xml.Replace("<mood_Divorced>0</mood_Divorced>", "<mood_Divorced>-5</mood_Divorced>")
                .Replace("</ModSettings>", "<opinion_HadToRebuff>-5</opinion_HadToRebuff></ModSettings>"));
            LessRebuffSettings edited = LoadedModManager.ReadModSettings<LessRebuffSettings>(mod.Content.FolderName, mod.GetType().Name);
            Check(edited.OpinionLimit(HadToRebuff) == VanillaOpinion[HadToRebuff] && edited.MoodLimit(Divorced) == 1,
                "a limit of -5 in the file loads as the default: mood 1, opinion as in the game",
                "opinion " + edited.OpinionLimit(HadToRebuff) + ", mood " + edited.MoodLimit(Divorced));
            File.WriteAllText(path, xml);
        }

        // The thoughts the game uses now, looked up by name: after a change of language they aren't the ones it loaded at
        // startup, which the mod may still hold.
        private static ThoughtDef LiveMood(int i) => DefDatabase<ThoughtDef>.GetNamed(RomanceThoughts.All[i].moodDefName);
        private static ThoughtDef LiveOpinion(int i) => DefDatabase<ThoughtDef>.GetNamed(RomanceThoughts.All[i].opinionDefName);

        /// <summary>
        /// From <see cref="LRLateChange"/>: as the game started, another mod changed the Rebuffed thoughts' limits after
        /// every mod's startup code had run. Less Rebuff must count the changes as the game's own limits, and its settings
        /// must still win: by default, mood 1, and opinion as in the game. Afterward, the settings and every thought's
        /// limits are put back as the mod left them at startup, so that the checks that follow still test its work there,
        /// except the other mod's change: the recorded limits of the Rebuffed thoughts, and their opinion limit, go back to
        /// the game's own.
        /// </summary>
        private void LateChangeChecks()
        {
            RomanceThought t = RomanceThoughts.All[Rebuffed];
            ThoughtDef mood = LiveMood(Rebuffed), opinion = LiveOpinion(Rebuffed);
            int count = RomanceThoughts.All.Count;
            int[] moodsInEffect = Enumerable.Range(0, count).Select(i => LiveMood(i).stackLimit).ToArray();
            int[] opinionsInEffect = Enumerable.Range(0, count).Select(i => LiveOpinion(i).stackLimitForSameOtherPawn).ToArray();
            (Dictionary<string, int>, Dictionary<string, int>) savedLimits = SaveLimits();
            try
            {
                Check(t.VanillaMoodLimit == LRLateChange.Mood && mood.stackLimit == 1,
                    "a mood limit another mod changes in a callback its startup code defers counts as the game's own, and the settings' limit applies after it",
                    "recorded " + t.VanillaMoodLimit + ", in effect " + mood.stackLimit + "; expected " + LRLateChange.Mood + " and 1");
                Check(t.VanillaOpinionLimit == LRLateChange.Opinion && opinion.stackLimitForSameOtherPawn == LRLateChange.Opinion,
                    "an opinion limit another mod changes in a long event its startup code queues counts as the game's own, and the settings, which follow it, keep it",
                    "recorded " + t.VanillaOpinionLimit + ", in effect " + opinion.stackLimitForSameOtherPawn + "; expected " + LRLateChange.Opinion + " for both");
                Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                RomanceThoughts.Apply(Settings);
                Check(mood.stackLimit == LRLateChange.Mood && opinion.stackLimitForSameOtherPawn == LRLateChange.Opinion,
                    "the Vanilla preset then gives the limits the other mod set",
                    "mood " + mood.stackLimit + ", opinion " + opinion.stackLimitForSameOtherPawn);
            }
            finally
            {
                for (int i = 0; i < count; i++)
                {
                    LiveMood(i).stackLimit = moodsInEffect[i];
                    LiveOpinion(i).stackLimitForSameOtherPawn = opinionsInEffect[i];
                }
                RestoreLimits(savedLimits);
                opinion.stackLimitForSameOtherPawn = VanillaOpinion[Rebuffed];
                t.VanillaMoodLimit = VanillaMood[Rebuffed];
                t.VanillaOpinionLimit = VanillaOpinion[Rebuffed];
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
            Check(LRLanguageSwitch.ReadyAtMenu, "at the main menu, once startup was done, the mod held the thoughts the game had loaded, with the settings' limits",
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

        // The test add-on's events, through a round trip. With the add-on (addon), they follow the mod's own events, with
        // their defaults, and get limits of their own, which are saved. Without it (addon-off), they are gone from the
        // page, but their settings stay in the file through a preset and a change to another limit. With it again
        // (addon-on), they have those limits back, and the game uses them. With the add-on, its patch also gives the
        // mod's ProposalRejected event another thought, and its mistakes are left alone.
        private void AddOnChecks()
        {
            LessRebuffMod mod = LoadedModManager.GetMod<LessRebuffMod>();
            string path = SettingsPath();
            static bool AddOnSaved(string xml) => xml.Contains("<mood_LRTest_Jilted>2</mood_LRTest_Jilted>") && xml.Contains("<opinion_LRTest_Jilted>0</opinion_LRTest_Jilted>");
            ThoughtDef gameProposalMood = DefDatabase<ThoughtDef>.GetNamed("RejectedMyProposalMood");

            if (scenario == "addon-off")
            {
                Check(RomanceThoughts.Named("LRTest_Jilted") == null && RomanceThoughts.All[ProposalRejected].MoodDef == gameProposalMood,
                    "without the add-on, its events are gone, and ProposalRejected has the game's thought again");
                string xml = File.ReadAllText(path);
                Check(AddOnSaved(xml), "the settings file still has the add-on event's limits", xml);
                (Dictionary<string, int>, Dictionary<string, int>) saved = SaveLimits();
                Settings.ApplyPreset(LessRebuffSettings.Preset.Vanilla);
                mod.WriteSettings();
                string afterPreset = File.ReadAllText(path);
                RestoreLimits(saved);
                Settings.SetMoodLimit(BrokeUp, 4);
                mod.WriteSettings();
                string afterChange = File.ReadAllText(path);
                Check(AddOnSaved(afterPreset) && afterPreset.Contains("<mood_Divorced>-1</mood_Divorced>"),
                    "a preset sets the events in the game, and leaves the add-on event's limits in the file", afterPreset);
                Check(AddOnSaved(afterChange) && afterChange.Contains("<mood_BrokeUp>4</mood_BrokeUp>"),
                    "changing another limit and saving keeps them in the file too", afterChange);
                CheckLimits("after that", new[] { 5, 1, 4, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });
                return;
            }

            List<ModContentPack> mods = LoadedModManager.RunningModsListForReading;
            int addOn = mods.FindIndex(m => m.PackageId == "lrtest.addon"), lessRebuff = mods.FindIndex(m => m.PackageId == "githubcreaker.lessrebuff");
            Check(addOn >= 0 && addOn < lessRebuff, "the test add-on is loaded, before Less Rebuff", "add-on at " + addOn + ", Less Rebuff at " + lessRebuff);
            string[] keys = RomanceThoughts.All.Select(t => t.key).ToArray();
            if (!Check(keys.SequenceEqual(BuiltIns.Concat(new[] { "LRTest_Jilted", "LRTest_Snubbed", "LRTest_Copycat" })),
                "the add-on's events follow Less Rebuff's own, in the order it declares them, without the two that have no thought to set",
                "events: " + string.Join(", ", keys)))
            {
                throw new Exception("the add-on's events aren't the ones the tests know");
            }
            RomanceThought jilted = RomanceThoughts.Named("LRTest_Jilted"), snubbed = RomanceThoughts.Named("LRTest_Snubbed"), copycat = RomanceThoughts.Named("LRTest_Copycat");
            RomanceThought proposal = RomanceThoughts.All[ProposalRejected];
            ThoughtDef jiltedMood = DefDatabase<ThoughtDef>.GetNamed("LRTest_JiltedMood"), jiltedOpinion = DefDatabase<ThoughtDef>.GetNamed("LRTest_Jilted");
            ThoughtDef proposalMood = DefDatabase<ThoughtDef>.GetNamed("LRTest_RejectedMood"), naked = DefDatabase<ThoughtDef>.GetNamed("Naked");

            Check(proposal.moodDefName == "LRTest_RejectedMood" && proposal.MoodDef == proposalMood && proposalMood.stackLimit == Settings.MoodLimit(ProposalRejected)
                && gameProposalMood.stackLimit == VanillaMood[ProposalRejected],
                "with the add-on's patch, ProposalRejected's setting applies to the add-on's thought, and the game's own keeps its limit",
                "ProposalRejected sets " + proposal.moodDefName + ", " + proposalMood.stackLimit + " (setting " + Settings.MoodLimit(ProposalRejected) + "); the game's own "
                    + gameProposalMood.stackLimit);
            Check(naked.stackLimit == 1, "a thought that isn't a memory keeps its limit, though an event names it", "Naked: " + naked.stackLimit);
            Check(copycat.moodDefName == null && copycat.MoodDef == null && RomanceThoughts.All[BrokeUp].MoodDef.stackLimit == Settings.MoodLimit(BrokeUp)
                && copycat.opinionDefName == "LRTest_Missing" && copycat.OpinionDef == null && copycat.DefaultOpinionLimit == LessRebuffSettings.Vanilla,
                "an event that names another event's mood thought leaves it to that event, keeps a thought the game doesn't have as \"not in this game\", and follows the game for a default below -1",
                "mood " + (copycat.moodDefName ?? "none") + ", BrokeUp's thought " + RomanceThoughts.All[BrokeUp].MoodDef.stackLimit + " (setting " + Settings.MoodLimit(BrokeUp)
                    + "), opinion " + (copycat.opinionDefName ?? "none") + ", default " + copycat.DefaultOpinionLimit);

            if (scenario == "addon-on")
            {
                Check(Settings.MoodLimit(jilted) == 2 && Settings.OpinionLimit(jilted) == 0 && jiltedMood.stackLimit == 2 && jiltedOpinion.stackLimitForSameOtherPawn == 0,
                    "with the add-on back, its event has the limits saved before it was turned off, and the game has them",
                    "settings " + Settings.MoodLimit(jilted) + "/" + Settings.OpinionLimit(jilted) + ", game " + jiltedMood.stackLimit + "/" + jiltedOpinion.stackLimitForSameOtherPawn);
                JiltedInGame("as saved before the add-on was turned off", jiltedMood, jiltedOpinion);
                CheckLimits("Less Rebuff's own events, with the change made while the add-on was off", new[] { 5, 1, 4, 1, 0, 1 }, new[] { 2, 5, 0, 1, 1, 1 });
                return;
            }

            string snubbedTip = SettingsWindow.EventTip(snubbed);
            Check(jilted.Label == "Jilted (test)" && jilted.Description == "A test event from Less Rebuff's test add-on." && snubbed.Description == null
                && snubbedTip.StartsWith("Mood: ", StringComparison.Ordinal),
                "an add-on event's name and description come from its def's label and description; with no description, the tooltip starts with its thought",
                jilted.Label + " / " + jilted.Description + " / " + snubbedTip);
            Check(jilted.MoodDef == jiltedMood && jilted.OpinionDef == jiltedOpinion && jilted.VanillaMoodLimit == 5 && jilted.VanillaOpinionLimit == 4
                && Settings.MoodLimit(jilted) == 5 && Settings.OpinionLimit(jilted) == 4 && jiltedMood.stackLimit == 5 && jiltedOpinion.stackLimitForSameOtherPawn == 4,
                "an add-on event with no limits saved, and no defaults in its def, follows the game's own limits",
                "settings " + Settings.MoodLimit(jilted) + "/" + Settings.OpinionLimit(jilted) + ", game " + jiltedMood.stackLimit + "/" + jiltedOpinion.stackLimitForSameOtherPawn);
            ThoughtDef snubbedMood = DefDatabase<ThoughtDef>.GetNamed("LRTest_SnubbedMood");
            Check(snubbed.MoodDef == snubbedMood && snubbed.opinionDefName == null && snubbed.OpinionDef == null && snubbed.VanillaMoodLimit == 6
                && Settings.MoodLimit(snubbed) == 1 && snubbedMood.stackLimit == 1,
                "a mood-only event works, with the default its def gives: 1, where the game's own is 6",
                "setting " + Settings.MoodLimit(snubbed) + ", game " + snubbedMood.stackLimit);
            ClearAll();
            Gain(snubbedMood, b, c);
            Check(Memories(a, snubbedMood).Count == 1, "with that default, two of its mood penalties from two people leave 1", Describe(Memories(a, snubbedMood)));

            Settings.SetMoodLimit(jilted, 2);
            Settings.SetOpinionLimit(jilted, 0);
            RomanceThoughts.Apply(Settings);
            JiltedInGame("with limits of 2 and 0", jiltedMood, jiltedOpinion);
            mod.WriteSettings();
            string file = File.ReadAllText(path);
            Check(AddOnSaved(file) && !file.Contains("LRTest_Snubbed") && !file.Contains("LRTest_Copycat"),
                "the add-on event's limits are saved under its defName, and the other add-on events' defaults aren't written", file);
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
            addOnButtons = SettingsWindow.LastButtons.ToList();
            shortHeight = SettingsWindow.Draw(new Rect(SettingsRect.x, SettingsRect.y, SettingsRect.width, ShortPageHeight), Settings);
            shortFitted = SettingsWindow.LastDrawFitted;
            shortButtons = SettingsWindow.LastButtons.ToList();
        }

        private void AddOnPageChecks()
        {
            int count = RomanceThoughts.All.Count;
            int buttons = LessRebuffSettings.AllPresets.Count + 4 * count;
            List<string> keys = RomanceThoughts.All.Select(t => t.key).ToList();
            int jilted = keys.IndexOf("LRTest_Jilted"), snubbed = keys.IndexOf("LRTest_Snubbed"), copycat = keys.IndexOf("LRTest_Copycat");
            static bool Drawn(List<Rect> drawn, int row, bool opinion) =>
                drawn[LimitButton(row, opinion, false)] != default && drawn[LimitButton(row, opinion, true)] != default;
            if (!Check(addOnButtons != null && addOnButtons.Count == buttons && shortButtons.Count == buttons,
                "the page drew the presets' buttons and four for each of the " + count + " events, in both sizes",
                addOnButtons == null ? "not drawn" : addOnButtons.Count + " and " + shortButtons.Count + " buttons, not " + buttons))
            {
                return;
            }
            // Edges included: Rect.Contains counts a point on the right or bottom edge as outside.
            Rect[] outside = addOnButtons.Where(r => r != default && !(r.xMin >= 0f && r.yMin >= 0f && r.xMax <= SettingsRect.width && r.yMax <= SettingsRect.height)).ToArray();
            Check(addOnHeight > 0f && addOnHeight <= SettingsRect.height && addOnFitted && outside.Length == 0,
                "with the add-on's " + (count - BuiltIns.Length) + " events, the page still fits the settings window, with every text and button in it",
                "used " + addOnHeight + " of " + SettingsRect.height + ", fitted " + addOnFitted + ", buttons outside: " + string.Join(", ", outside));
            Check(Drawn(addOnButtons, jilted, false) && Drawn(addOnButtons, jilted, true) && Drawn(addOnButtons, snubbed, false) && !Drawn(addOnButtons, snubbed, true)
                && !Drawn(addOnButtons, copycat, false) && !Drawn(addOnButtons, copycat, true),
                "the page has [-] and [+] for each thought an event sets, and none for a thought it has none of, leaves to another event, or the game doesn't have");
            float[] moodX = Enumerable.Range(0, count).Where(row => Drawn(shortButtons, row, false)).Select(row => shortButtons[LimitButton(row, false, false)].x).Distinct().ToArray();
            Rect below = shortButtons[LimitButton(snubbed, false, false)];
            Check(shortHeight > 0f && shortHeight <= ShortPageHeight && shortFitted && moodX.Length == 1 && below.yMin > ShortPageHeight,
                "in a space too short for every event, the page keeps to it, and its rows scroll in one column, the last ones out of sight",
                "used " + shortHeight + " of " + ShortPageHeight + ", fitted " + shortFitted + ", mood [-] at x " + string.Join(", ", moodX) + ", " + keys[snubbed] + "'s at y " + below.yMin);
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
            bool pass = abortReason == null && failures == 0 && errors == 0;
            Log.Message(P + "RESULT " + (pass ? "PASS" : "FAIL") + " scenario=" + scenario + " checks=" + checks + " failed=" + failures
                + " errors=" + errors + (abortReason == null ? "" : " aborted: " + abortReason));
            step = 10;
            frames = 0;
        }
    }

    /// <summary>
    /// An early caller, as another mod could be: it asks Less Rebuff for the thoughts while the game creates mods, before
    /// it has loaded any defs. The startup checks then find the thoughts and no warnings from Less Rebuff.
    /// </summary>
    public class LRTestMod : Mod
    {
        public LRTestMod(ModContentPack content) : base(content)
        {
            if (GenCommandLine.TryGetCommandLineArg("lrtest", out _))
            {
                Log.Message("[LRTEST] asking Less Rebuff for the thoughts before the game has loaded its defs");
                RomanceThoughts.FindDefs();
            }
        }
    }

    /// <summary>
    /// For -lrtest=main: changes the Rebuffed thoughts' limits late in startup, as another mod's startup code can: the
    /// mood limit in a callback it defers with ExecuteWhenFinished, the opinion limit in a long event it queues. Both
    /// run after every mod's startup code. LRTestComponent.LateChangeChecks checks what Less Rebuff makes of them.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class LRLateChange
    {
        /// <summary>Limits that are neither the game's own nor ones the default settings give.</summary>
        public const int Mood = 7, Opinion = 6;

        static LRLateChange()
        {
            if (!GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario) || scenario != "main")
            {
                return;
            }
            RomanceThought t = RomanceThoughts.All[LRTestComponent.Rebuffed];
            ThoughtDef mood = DefDatabase<ThoughtDef>.GetNamed(t.moodDefName), opinion = DefDatabase<ThoughtDef>.GetNamed(t.opinionDefName);
            Log.Message("[LRTEST] changing " + t.key + "'s limits late in startup, as another mod's startup code can");
            LongEventHandler.ExecuteWhenFinished(() => mood.stackLimit = Mood);
            LongEventHandler.QueueLongEvent(() => opinion.stackLimitForSameOtherPawn = Opinion, null, false, null);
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
        /// settings' limits; <see cref="MenuDetail"/> says what it held.
        /// </summary>
        public static bool ReadyAtMenu { get; private set; }

        public static string MenuDetail { get; private set; } = "not checked";

        /// <summary>Whether the game in progress was started after both changes of language.</summary>
        public static bool Switched { get; private set; }

        private static int menuChecks;

        static LRLanguageSwitch()
        {
            if (!GenCommandLine.TryGetCommandLineArg("lrtest", out string scenario) || scenario != "language")
            {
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

        // Whether the mod holds the thoughts the game has loaded, and has given them the settings' limits.
        private static bool ModReady(out string held)
        {
            LessRebuffSettings settings = LessRebuffMod.Settings;
            bool ready = settings != null;
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < RomanceThoughts.All.Count; i++)
            {
                RomanceThought t = RomanceThoughts.All[i];
                bool current = t.MoodDef != null && t.MoodDef == DefDatabase<ThoughtDef>.GetNamedSilentFail(t.moodDefName)
                    && t.OpinionDef != null && t.OpinionDef == DefDatabase<ThoughtDef>.GetNamedSilentFail(t.opinionDefName);
                ready &= current && settings != null && t.MoodDef.stackLimit == settings.MoodLimit(i) && t.OpinionDef.stackLimitForSameOtherPawn == settings.OpinionLimit(i);
                text.Append(i == 0 ? "" : ", ").Append(t.key).Append(current ? " " + t.MoodDef.stackLimit + "/" + t.OpinionDef.stackLimitForSameOtherPawn : " not the game's thoughts");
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
