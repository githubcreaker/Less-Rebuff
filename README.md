# Less Rebuff (Configurable)

A RimWorld 1.7 mod that tones down the mood effects of failed romance, with settings for each penalty.

By default, each of these mood penalties applies once at most, instead of stacking:

- Failed to romance someone.
- Someone failed to romance me.
- Someone broke up with me.
- Someone cheated on me.
- Someone divorced me.
- Someone rejected my marriage proposal.

This continues [Less Rebuff](https://github.com/DingoDjango/Less-Rebuff) by KapTaiN_KaVerN and Dingo ([Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=774543761)), which does the same with an XML patch and has no settings. It replaces that mod (`Dingo.LessRebuff`). Don't run both. The game loads them together with only a warning, but this mod reads each limit after other mods' patches, so the Vanilla preset would keep that mod's limit of 1 on mood penalties instead of the game's own.

## Settings

Options > Mod options > Less Rebuff (Configurable) shows each event above, and each event another mod adds (see [For mod authors](#for-mod-authors)), with a row for its mood penalty and one for its opinion penalty. Each row has three settings:

- **Most at once**: how many of the penalty a colonist can have at once, from anyone for mood and about the same person for opinion.
- **Strength**: how strong the penalty is, from 10% to 200% of the game's own, in steps of 10%.
- **Duration**: how long the penalty lasts, from 10% to 200% of the game's own, in steps of 10%.

Each limit goes from 0, which turns the penalty off, to 10, or to the game's own limit, or the event's default, if that is higher. A limit of 0 keeps colonists from getting the penalty, but not the ones they have, which wear off as usual. The row's mood strength and duration still apply to those; only an opinion strength, which each penalty keeps from when the colonist got it, does nothing then, and is dimmed. Where one thought gives both of an event's penalties, both limits apply to it, so 0 in either turns both off. The other limit is then dimmed, and each limit's tooltip says why. A thought's other limit, which the page doesn't set (for an opinion thought, how many of it a colonist can have from anyone; for a mood thought, about the same person), counts too, so if another mod sets it to 0, the page shows the penalty as off in the same way. For the first two events, the opinion penalties also hold back repeated romance attempts. A colonist tries on their own to romance someone only while each has an opinion of at least 5 of the other, and with Biotech, you can order an attempt only while the other's opinion of the colonist is above 5, which only the second event's opinion penalty holds back. With those opinion limits at 0, only the colonists' other opinions do. The "Someone failed to romance me" mood penalty comes only when the colonist's opinion of that person, counting this attempt's opinion penalty, is 0 or lower, so with that opinion penalty off, it comes less often.

A value is white where it differs from the game's own, and gray where it is the same. Its tooltip gives the game's own value, and for a strength or duration, the penalty or days it gives, such as "-2.5 mood, where the game has -5". A strength's is from the thought's first stage, the only one the game's own romance thoughts have. The tooltip says so where another mod's thought has more, and where an opinion penalty isn't a whole number, it says that the game rounds it. Each event name's tooltip lists the event's mood and opinion effects as the game defines them. A name or header too long for its space, as a translation might have, is cut short with "...", and its tooltip starts with it in full. If the rows don't all fit, they scroll. Three presets set every limit, and Vanilla also every strength and duration:

| Preset | Mood | Opinion | Strength and duration |
| --- | --- | --- | --- |
| Vanilla | as in the game | as in the game | 100% |
| Less Rebuff (the default) | 1 | as in the game | as they are |
| Less Rebuff + opinion | 1 | 1 | as they are |

In the game, the mood limits are 5, 5, 2, 2, 2 and 5 (in the order above). Only the first two events stack opinion, up to 5 times each about the same person (−10 and −15 each, up to −41 and −61). The others already allow one per person. These are the penalties and how long they last:

| Event | Mood | Opinion |
| --- | --- | --- |
| Failed to romance someone | −5 for 3 days | −10 for 10 days |
| Someone failed to romance me | −3 for 3 days | −15 for 10 days |
| Someone broke up with me | −15 for 25 days | −50 for 60 days |
| Someone cheated on me | −20 for 25 days | −70 for 120 days |
| Someone divorced me | −20 for 30 days | −70 for 180 days |
| Someone rejected my marriage proposal | −18 for 25 days | −30 for 60 days |

Changes apply at once, in a game in progress too, and reach the penalties colonists already have, except for opinion strength. An opinion penalty keeps the strength it had when the colonist got it, so a change applies to new ones. A shorter duration ends the penalties already older than it, within a few seconds. Lowering a limit doesn't take away penalties colonists already have. The extra ones go the next time the colonist gets the same penalty (for opinion, about the same person), or when they wear off. The settings are kept in RimWorld's `Config` folder, not in saves, so the mod is safe to add to or remove from a game in progress. The opinion penalties colonists have keep, in the save, the strength they started with, so after you remove the mod, those keep it until they wear off.

## How it works

The events are defs, in `1.7/Defs/RomanceEventDefs.xml`, each naming the game's thoughts it sets. The game loads them at startup, and again when you change language in the options, which replaces every def without restarting. The mod finds the new ones then, through a def of its own (`1.7/Defs/LessRebuff.xml`) that the game calls on every load, so it needs no Harmony. Each time the game has loaded the thoughts, and again whenever the settings change, the mod changes these fields of them:

- A mood thought's `stackLimit` caps how many of it a colonist can have at once.
- An opinion thought's `stackLimitForSameOtherPawn` caps how many of it a colonist can have about one person, which is all that person's opinion counts. Its `stackLimit` (300) counts across everyone and is left alone, because lowering it would make a colonist forget one person's penalty when another gave the same one. The game counts the per-person limit for each of the thought's stages on its own, unless they stack (`stagesStack`); the game's own romance opinion thoughts have one stage each.
- Strength scales each stage's `baseMoodEffect` of a mood thought, and `baseOpinionOffset` of an opinion thought. The game reads a mood penalty's effect from its stage each time, but a colonist's opinion penalty copies its stage's offset when they gain it, and keeps it in the save. The game counts opinion in whole numbers. It adds up a colonist's penalties from one thought about the same person, those of each stage on their own where the thought's stages don't stack, and rounds each total before adding it to the opinion. Each stage is scaled from the value it had when Less Rebuff first saw it, so a stage another mod adds later, before the others or after, is scaled from its own value, and the others keep theirs.
- Duration scales the thought's `durationDays`, which the game reads each time, so a penalty older than a new, shorter duration goes at the colonist's next check of their memories, within a few seconds. A colonist's penalty that another mod gave a duration of its own keeps that. A thought that gives two of the page's penalties, as the mood and opinion thought of one event, or of two, has one duration. The first of them on the page sets it, and the other shows "shared".

Past either limit, the oldest goes, so at 0 the thought goes as soon as the colonist gains it. The game reads both each time a colonist gains a new one, but not when another mod renews one the colonist has (`TryGainMemoryFast`), which makes it last longer, also at 0. The mod changes the thoughts once the game has loaded and every mod's startup code has run, along with what that code itself queues to run when loading ends. Before that, it records the values the thoughts have then, which the Vanilla preset, the percentages and the page's tooltips use. Settings another mod's startup code applies sooner wait until then, so the mod never records its own values as the game's. So a change another mod makes as the game starts counts as the game's own value, and your settings still apply after it. A limit you set to the game's own value is saved as "vanilla", so it follows the game if a later version or another mod changes it. The presets save what they say. Vanilla follows the game, as do Less Rebuff's opinion limits, and every 1 stays 1, even where the game's own limit is also 1. Limits are saved by event, under its def's name, once you set them, with a preset or a button, also where they equal the event's default. That way, if a later version or an update to the mod that adds the event changes that default, a limit you set stays as you set it. Only the limits you never set follow the default. Strengths and durations are saved likewise, as percentages, only where they aren't 100%. A percentage outside 10% to 200% in a hand-edited file loads as 100%.

## For mod authors

Another mod can add romance events to the settings page, or change or remove Less Rebuff's own, in XML alone. It needs no reference to Less Rebuff's DLL, and the mods can load in either order.

### Adding an event

Declare a `LessRebuff.RomanceEventDef` in your mod's `Defs`, with `MayRequire` set to Less Rebuff's package ID:

```xml
<LessRebuff.RomanceEventDef MayRequire="githubcreaker.LessRebuffConfigurable">
  <defName>MyMod_Jilted</defName>
  <label>jilted</label>
  <description>The colonist's lover left them for someone else.</description>
  <moodThought>MyMod_JiltedMood</moodThought>
  <opinionThought>MyMod_Jilted</opinionThought>
</LessRebuff.RomanceEventDef>
```

- `MayRequire`: without Less Rebuff, the game skips the def before it looks up its type, so it logs no error.
- `defName`: names the event's limits, strengths and durations in the players' settings files, so keep it the same from one version to the next, and start it with something of your own, such as your mod's name. Less Rebuff's own events are `Rebuffed`, `HadToRebuff`, `BrokeUp`, `CheatedOn`, `Divorced` and `ProposalRejected`.
- `label`: the event's name on the page, which capitalizes it. `description`, if you give one, starts the name's tooltip, before the thoughts' effects. Translate both with `DefInjected`, as any def's.
- `moodThought`, `opinionThought`: the `defName`s of the event's thoughts. Leave either out for an event that has only one. The page sets the mood thought's `stackLimit` and the opinion thought's `stackLimitForSameOtherPawn`, scales each stage's `baseMoodEffect` and `baseOpinionOffset`, and the thoughts' `durationDays`. A memory to which your mod gives a duration of its own (`durationTicksOverride`) keeps it, whatever the page's duration. The opinion thought must be a social memory, whose `thoughtClass` implements `ISocialThought`, as `Thought_MemorySocial` does, since only such a thought gives an opinion of someone. One that builds up and fades its own way, as `Thought_MemorySocialCumulative` does, ignores its duration, so the page's duration does nothing for it. Where a thought has several stages, a strength's tooltip gives the first's effect, and says so. If the first stage is null, the tooltip gives no effect, and shows only while the penalty is off, to say what the strength still does. If it has several stages that don't stack (no `stagesStack`), the game counts the per-person limit for each stage on its own, so a colonist can have that many of each stage about the same person; the limit's tooltip on the page says so. The page doesn't set a thought's other limit, an opinion thought's `stackLimit` or a mood thought's `stackLimitForSameOtherPawn`, but at 0 the game keeps none of the thought, and the page then shows the penalty as off.
- `defaultMoodLimit`, `defaultOpinionLimit`: the limits for a player who hasn't set them. A player who has, with a preset or a button, keeps their own, also one that equals your default, so a default you change in an update reaches only those who never set that limit. A default above 10, and above the game's own limit, raises the highest the page offers for your event, so the player can always get back to it. Without them, or with -1, they follow the game, so adding Less Rebuff changes nothing about your thoughts until the player does; the page then shows the current preset as Custom until the player picks one. With a mood default of 1, your event stacks as Less Rebuff's own do by default, and the Less Rebuff preset still shows as current.

Your events come after Less Rebuff's own, in the order the game loads them, and the presets set them too.

### Changing or removing an event

Patch Less Rebuff's defs. This patch gives an event another thought, as a mod that replaces one of the game's would:

```xml
<Operation Class="PatchOperationConditional">
  <xpath>Defs/LessRebuff.RomanceEventDef[defName="BrokeUp"]/moodThought</xpath>
  <match Class="PatchOperationReplace">
    <xpath>Defs/LessRebuff.RomanceEventDef[defName="BrokeUp"]/moodThought</xpath>
    <value>
      <moodThought>MyMod_BrokeUpMood</moodThought>
    </value>
  </match>
</Operation>
```

`PatchOperationConditional` makes the patch do nothing, with no error, when Less Rebuff isn't loaded. The players' settings stay with the event's `defName`, so they apply to the new thought. Removing the whole def with `PatchOperationRemove` removes the event.

### What Less Rebuff checks

Each of these logs a warning starting with `[Less Rebuff]`, once each time the game loads its defs:

- **Only memories.** The game reads both limits when a colonist gains a memory, so an event leaves a thought that isn't one alone. Some situational thoughts use `stackLimit` their own way.
- **Social opinion thoughts.** An event leaves an opinion thought that isn't social alone. Such a thought gives no opinion, and the per-person limit applies to any memory about someone, so it would cap the thought's mood penalties about each person instead, and at 0 turn them off.
- **One event per limit.** If two events name the same mood thought, or the same opinion thought, the first on the page sets its limit, strength and duration, and the other leaves it alone.
- **Missing thoughts.** A thought the game doesn't have, as when the mod that adds it isn't loaded, shows as "not in this game".
- **Events with nothing to set.** An event with no thought left to set is left off the page.
- **Defaults below -1.** They follow the game.

The players' settings are kept by `defName` also for events that aren't in the game, so when your mod is turned off and on again, its events get their settings back. A thought that gives both of an event's penalties, or penalties of two events, takes its duration from the first on the page, with no warning, and the page shows "shared" for the other. Both its limits apply to it, as the game keeps a memory only while both allow it, so while either is 0 the page shows the other penalty as off too.

### Reloading

A change of language in the options reloads every def, events included. Dev mode's hot reload only updates the defs already loaded, so it picks up a change to an event, but adding or removing one takes a restart or a change of language.

### From C\#

`RomanceThoughts.All` lists the events in the page's order, and `RomanceThoughts.Named(defName)` finds one; `LessRebuffMod.Settings.MoodLimit(event)` and `OpinionLimit(event)` give its limits in effect, and `MoodStrength`, `OpinionStrength`, `MoodDuration` and `OpinionDuration` the percentages set for it. A thought lasts as long for every penalty it gives, so where one gives two penalties on the page, only the first one's duration applies. The event's `SetsMoodDuration` and `SetsOpinionDuration` say whether its penalty sets its thought's duration, and the settings' `MoodDurationInEffect(event)` and `OpinionDurationInEffect(event)` give the duration in effect. `RomanceThoughts.Apply(settings)` gives the thoughts the settings' values. Called before the game has loaded its defs, as from your mod's constructor, or while it loads them, from when it reads Less Rebuff's own def, before those of the mods that load after it, until Less Rebuff has recorded the game's values for that load, it waits and gives them then, in place of the player's, until settings are applied again, as when the player changes them or the game loads its defs again; the last settings given that way are the ones given. The game's next load of its defs makes new ones, so look an event up again rather than keep it. While a change of language loads new defs, `All` is empty, and once they are loaded it lists the new events, also before Less Rebuff has applied its settings.

## Building

The mod's DLL, `Less Rebuff/1.7/Assemblies/LessRebuff.dll`, is built from `Source/LessRebuff` with the .NET 10 SDK, against RimWorld 1.7's own `Assembly-CSharp.dll` and `UnityStubs.dll`:

```bash
dotnet build Source/LessRebuff -c Release
```

The project looks for RimWorld where Steam installs it by default:

- macOS: `~/Library/Application Support/Steam/steamapps/common/RimWorld`
- Windows: `C:\Program Files (x86)\Steam\steamapps\common\RimWorld`
- Linux: `~/.local/share/Steam/steamapps/common/RimWorld`, or else `~/.steam/steam/steamapps/common/RimWorld`

Only the macOS one is tested. RimWorld 1.7 keeps those DLLs beside the game's executable, no longer in a `Managed` folder. They are in `RimWorld.app/Contents/MacOS` on macOS, and in the install folder itself on Windows, where 1.7 mod templates reference them too. Linux is assumed to match Windows. For a game installed elsewhere, such as in another Steam library, pass its folder with `-p:RimWorldInstallDir="/path/to/RimWorld"`, or the folder that holds the DLLs with `-p:RimWorldManagedDir="/path/to/folder"`.

Only a Release build writes the mod's DLL. Any other build, such as a plain `dotnet build` or Rider's Build (Debug by default), goes to `Source/LessRebuff/bin/Debug/` and leaves the committed DLL alone.

This also copies the mod into the `Mods` folder of that install (as `Mods/LessRebuff-Configurable`), ready to try or to upload to the Steam Workshop:

```bash
dotnet build Source/LessRebuff -c Release -p:DeployToRimWorld=true
```

The copy mirrors the `Less Rebuff` folder, so a file in the copy that isn't in that folder is deleted. Keep only the mod's files there. The deploy needs `-c Release`, and with any other build it stops with an error. After the first Workshop upload, RimWorld writes `About/PublishedFileId.txt` into that copy, and the next deploy copies it back here, to be committed.

## Tests

`Tests/InGame/run.sh` builds the mod and runs it in RimWorld 1.7, unattended, and reports each check. It covers the defaults, every preset, real stacking with generated colonists, each penalty's strength and duration, the settings page, clicked as a player would, saving and loading the settings, changes of language, dev mode's hot reload, and another mod's events, through turning that mod off and on again, and a change of language with it loaded. See [Tests/InGame/README.md](Tests/InGame/README.md).

## Checking the docs

[rumdl](https://github.com/rvben/rumdl) checks the Markdown's formatting. [Vale](https://vale.sh) checks the spelling and wording of the Markdown docs, the mod's name and description in `About/About.xml`, the strings in `Languages`, any text players see in `Defs` and the comments in the C# code. Install both (`brew install rumdl vale` on macOS), then run these from the repository root:

```bash
rumdl check .
python3 .vale/lint.py
```

rumdl's settings in `.rumdl.toml` keep its default rules except line length, as each paragraph and list item is kept on one line. `rumdl fmt` fixes what it can.

With no arguments, `.vale/lint.py` checks every Markdown, XML and C# file in the repository, new ones not yet added to git included, except what git ignores; name files to check only those. It prints one line per alert, `file:line:column: level: rule: message`, and exits 1 if any alert is an error. Vale reads only prose, so the script also scans every text file in the repository, or each file named, for curly quotes, and reports them as errors, including those in code, strings, scripts and XML comments. It needs Python 3 and no packages. The script reads the C# comments itself, because Vale on its own skips the rest of a line after a `<see/>` or `<paramref/>` tag and all of `<param>` and `<returns>`. On Markdown and XML files, plain `vale` (`vale README.md`) works the same. For XML, Vale runs `xsltproc`, which macOS includes.

Vale's settings are in `.vale.ini`, based on those of [`rimworld-same-room-lovin`](https://github.com/githubcreaker/rimworld-same-room-lovin). They use Vale's built-in rules and two of this repository's own, in `.vale/styles/LessRebuff`, which keep quotes straight and spelling American, as in RimWorld and its API. Both report errors. Vale's own spelling check accepts British forms too, so `AmericanSpelling.yml` lists the common ones (`colour`, `behaviour`, `-ise` and so on); add others as they turn up. Vale doesn't read string literals in the code, such as the test harness's check names, so check those by eye. Nothing is downloaded, so don't run `vale sync`. Add words Vale doesn't know to `.vale/styles/config/vocabularies/LessRebuff/accept.txt`, one per line. Vale then also holds the text to the case written there, so `GitHub` in that list flags `github` in the docs; write a word that can start a sentence as `[Dd]ecompiled`. Mark code names as code instead, with backticks in Markdown and `//` comments and `<c>` in `///` doc comments.

## Checking the code

`.editorconfig` sets Rider's C# inspections as in [`rimworld-same-room-lovin`](https://github.com/githubcreaker/rimworld-same-room-lovin). The naming rules are off, as RimWorld's public fields are lowerCamelCase and the test harness's public types start with `LR`, and so are suggestions that only change the code's style. Rider's allocation hints stay on. The test harness references the mod's project, not its built DLL, so Rider's solution-wide analysis counts the tests' uses of the mod's code and doesn't report members that only the tests use as unused. With these settings, Rider shows three findings, all in the test harness and on purpose. Two are exact comparisons of heights from the same computation, and the third is the `Game` parameter that RimWorld's `GameComponent` constructor needs.

The same file turns off the .NET SDK analyzers' rules that clash with RimWorld's conventions, such as the one against public fields. A build with the recommended set then reports nothing, for the mod and for the harness, and the mod's DLL comes out the same. These commands run that build:

```bash
dotnet build Source/LessRebuff -c Release --no-incremental -p:AnalysisLevel=latest-recommended
dotnet build Tests/InGame/Harness -c Release --no-incremental -p:AnalysisLevel=latest-recommended
```

## Credits

- Original mod by KapTaiN_KaVerN and Dingo: <https://github.com/DingoDjango/Less-Rebuff>
