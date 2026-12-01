# Taletape: guide for Claude

Taletape (called Povestitor, "storyteller" in Romanian, until 1.2) is Digital Immersive Box's audiobook player for Windows, built to look like a tape deck
(the **Bobină** look). It is a WPF app on .NET 10 (C#), with no MVVM framework: code-behind split into partial classes, one per feature.
`README.md` is the user-facing description of every feature; keep it current when you add or change one.

## Golden rules

- **Never kill Taletape by name** (`Stop-Process -Name`, `taskkill /im`): the user may be listening to a book. Test with
  `tools\dev.ps1`, which builds into `scratch\build` and only kills the processes it started, by PID.
- **Never touch `app\Data\`** (the user's real library, positions and lyric sheets) or `app\Models\`. Test runs use
  `--data <folder>` with a throwaway library under `scratch\`.
- **Lyric sheets are only written for books the user picks** (the per-book button or the queue). Never transcribe automatically
  or in bulk.
- **The user's audiobooks are copyrighted** (on the user's own drives): use them for local tests only, never in commits, screenshots
  for the website, or anything shared. Public material uses `Samples\` (The Lighthouse Radio, made by `tools\MakeSamples`) and
  public-domain titles.
- **Nothing leaves the PC** unless the user turns it on: the Whisper model downloads only on a button press (checked against its
  SHA-256), the phone remote is off by default and LAN-only with a PIN, sync only copies positions to a folder the user picks, the update check (off by default) only asks GitHub's Releases page for the
  newest version and downloads the installer only on a key press, checked against GitHub's SHA-256.
- **Git: public repo** `github.com/DigitalImmersiveBox/Povestitor`. `main` is protected (only Alexandru-F1 can push; no force
  pushes or deletion). **Every push to `main` publishes a release** (`.github/workflows/release.yml`: version
  `<major.minor of the .csproj>.<run number>`, portable zip + installer), so ask before pushing anything (see the global rules).
  Anything committed is public: no audiobooks, libraries, models, keys or personal paths.
- No new NuGet package without asking. Today: Whisper.net (+ Runtime, Runtime.Vulkan) 1.9.1 and z440.atl.core.
  A new dependency also needs a line in `THIRD-PARTY-NOTICES.txt`.
- **Every word in the UI comes from `Strings\*.xaml`** (`Loc.cs`): XAML uses `{DynamicResource s.Area.Key}`, code uses
  `Loc.T` / `Loc.F` / `Loc.P` (counted phrases: `.One` / `.Many`, Romanian also `.Few`). A new string goes in `en.xaml` **and**
  `ro.xaml`, `de.xaml`, `fr.xaml`; text code sets on screen is set again in that partial's `Relabel<Feature>()` (wired in
  `MainWindow.Language.cs`). Internal codes (settings values, `TextBadge`, chapter names saved in `library.json`) stay English.
- The name **Taletape** is for people; the GitHub repo and the OneDrive sync folder keep the old name `Povestitor`, and the
  installer keeps its AppId, so older copies still update and sync. Never "fix" those.
- Copy in the UI is short, plain English, in the deck's voice (keys in CAPITALS like `WRITE THE LYRIC SHEET`). No em dashes.

## Map

| Where | What |
|---|---|
| `src\Taletape\MainWindow.xaml` | The whole main window: rack (left), deck (right), popups (Settings, Room, Sleep, Speed, Diary), welcome card. `Window.Resources` has the shared book context menu and the rack templates (`SpineTemplate`, `CassetteTemplate`) |
| `MainWindow.xaml.cs` | Core: library binding, playback wiring, timeline, keys, sleep timer, bookmarks, command-line switches (`HandleArgumentsAsync`), short messages (`ShowToast`: the LCD's top line, floating only when the deck is hidden) |
| `MainWindow.Text.cs` | Lyric sheet: search with spoiler lock, sentence keys, follow mode, Aa size, quote clips, model download offer, transcription queue, room follows the story |
| `MainWindow.Welcome.cs` | Welcome-back and drift-off card, lights down after the sleep timer (`DimDeck`), room tail after the sleep timer |
| `MainWindow.Deck.cs` | Transport row that stays whole in narrow windows, keyboard focus helpers, GPU chips, rack view (spines / cassettes), mini deck, taskbar thumbnail buttons |
| `MainWindow.Reels.cs` | The deck's moving parts: reels that wind with the book and follow the speed (one frame loop, eased, still when minimised or with animations off), breathing PLAY and rack LEDs, the ROOM light, the tape swap when books change (label and reels change while the tape is out), the cassette label (`LabelTape`: book colour, side A / B) |
| `MainWindow.Shelf.cs` | Odometer (rolling digits) and listening diary, the END OF TAPE card (with next in series), Find chapters |
| `MainWindow.Wave.cs` | Waveform on the tape, loudness levelling |
| `MainWindow.Remote.cs` | Phone remote and position sync glue |
| `MainWindow.Updates.cs`, `Services\Updates.cs` | Update check (opt-in): latest release from the GitHub API, dot on Settings, UPDATE TO key; `Download.ToFileAsync` (in `ModelDownload.cs`) fetches with a SHA-256 check |
| `MiniDeck.xaml(.cs)`, `EditBookWindow.xaml(.cs)`, `TapeWave.cs`, `LevelMeter.cs` | Mini player window, Edit details dialog, waveform control, the LCD's level meter |
| `Loc.cs`, `MainWindow.Language.cs`, `Strings\*.xaml` | UI language: string tables, Settings → Language chips, relabelling on a change; `--lang <code>` for test runs |
| `Models.cs` | `Book`, `Chapter`, `Bookmark`, `AppSettings` (every persisted setting), `LibraryData` |
| `Services\LibraryStore.cs` | `library.json` load/save with backup; `DataDir` (next to the exe, or `%LocalAppData%\Taletape\Data` when installed, or `--data`) |
| `Services\PlayerEngine.cs` | `Windows.Media.Playback.MediaPlayer` wrapper: speed, fades, gain, smart rewind |
| `Services\Importer.cs`, `Shelf.cs` | Import (tags, chapters, series), `ChapterNames.Tidy`, `Series`, `Diary`, `ChapterFinder` |
| `Services\Transcriber.cs` | Whisper.net transcription to `Data\Transcripts`; `Services\GpuList.cs` picks the Vulkan device; `ModelDownload.cs` |
| `Services\RoomAmbience.cs` | Generated fire / rain / night sounds (no sound files) |
| `Services\FlacDecoder.cs`, `Waveform.cs`, `Clips.cs`, `PhoneRemote.cs` (embedded HTML page), `PositionSync.cs` | One feature each |
| `Themes\Bobina.xaml` | Every colour, font and control style |
| `DevTools.cs` | Screenshots and test helpers behind the command-line switches |
| `build.ps1` / `release.ps1` / `installer\` | Rebuild `app\` (refuses while Taletape runs) / portable zip + Inno Setup installer + optional signing |

## Adding a feature

1. **Code**: a new `MainWindow.<Feature>.cs` partial if it is more than a few methods; logic with no UI goes in `Services\`.
   Follow the existing pattern: fields at the top, `private` handlers named `Thing_Click`, early returns.
2. **UI**: in `MainWindow.xaml`, using only `Bobina.xaml` resources. Colours: `Text`, `Dim`, `Faint`, `Accent`, `Lcd`, `Cream`,
   `Paper`, `Ink`, `Tape`, `Danger`, `Line`, `Well`. Fonts: `UiFont`, `MonoFont`, `IconFont` (Segoe Fluent Icons), `HandFont` (Ink Free, only the deck's cassette label). Styles:
   `KeyButton`, `FlatButton`, `PillButton`, `AccentButton`, `Chip`, `Input`, `Row`, `PopupCard`, `DeckPanel`, `LcdPanel`,
   `TapeLabel`, `Label`, `Heading`, `Mono`. Never hard-code a colour; a new one goes in `Bobina.xaml`. Windows fonts only.
   A new key template fades its hover colour like the others: a `Glow` layer with the `GlowIn` / `GlowOut` storyboards.
   Motion (reels, swaps, pop-ups, rolls) is skipped when `SystemParameters.ClientAreaAnimation` is off.
3. **Accessibility**: every new control is reachable with Tab (`Focusable` + the `FocusRing` style come from the shared styles)
   and has `AutomationProperties.Name` when it shows only an icon. `--a11ytest` must stay clean.
4. **Settings**: add a property with a default to `AppSettings` in `Models.cs`; it is saved with the library automatically.
   Old `library.json` files must still load (new fields need defaults, never rename existing ones).
5. **Long work** (decoding, measuring, transcribing) runs off the UI thread with a `CancellationToken`, and caches its result
   under `DataDir` keyed by the book id or file stamp, like `Waves\` and `Transcripts\`.
6. **A test switch**: anything not obvious from a screenshot gets a `--<feature>test <report.txt>` switch in
   `HandleArgumentsAsync` that writes a plain-text report and closes the window. Add it to the list at the end of `README.md`.
7. **Docs**: a row in the README feature table, and the Keyboard table if it has a key.
8. **Check** (below), then commit (conventional commits: `feat:`, `fix:`, `chore:`, `refactor:`, `docs:`).

## Building and checking

```powershell
# Build into scratch\build (doesn't touch app\ or a running Taletape); prints only errors and warnings
.\tools\dev.ps1

# Build, then run test invocations (each is killed after -Timeout seconds, by PID)
.\tools\dev.ps1 -Runs @(,@('--data','scratch\lib','--selftest','scratch\self.txt'))
.\tools\dev.ps1 -NoBuild -Runs @(,@('--data','scratch\lib','--screenshot','scratch\deck.png','--shot-size','1280x720'))
```

An unattended run (`--screenshot`, `--selftest`) on an empty `--data` folder imports nothing, so pass the sample as a path to
seed a test library: `-Runs @(,@('--data','scratch\lib','Samples\The Lighthouse Radio.m4b','--screenshot','scratch\a.png'))`.
Several runs: `-Runs @(@(...), @(...))`. (A single run needs the leading comma, or PowerShell flattens it into loose strings.)

Look at the result in the app, not on the desktop: `--screenshot <png>` renders the window itself (never drive or record the
screen). Screenshot options: `--shot-size WxH`, `--shot-scale 2.5`, `--tab-lyrics`, `--tab-bookmarks`, `--popup <PopupName>`
with `--over-window`, `--mini`, `--search <words>` (with `--search-all`), `--seek <seconds>`, `--end-of-tape` (the card shown when a book runs out), `--transcribe` (writes the
sample's lyric sheet first; needs a `ggml-*.bin` in `scratch\build\Models` or `<data>\Models`: copy the user's
`app\Models\ggml-large-v3-turbo-q5_0.bin` there, never move it).

Report switches (each writes the file and closes): `--selftest`, `--langtest`, `--nametest`, `--a11ytest`, `--cliptest`, `--chaptertest`,
`--wavetest`, `--gputest`, `--roomtest`, `--updatetest`, `--flactest <report> <files…>`, `--whispertest <report> <file>`.
Test-only switches: `--remote-loopback` (phone remote on 127.0.0.1), `--device <name>` (pretend to be another PC for sync).

Before calling a change done: `dev.ps1` builds with no new warnings, `--selftest` passes, `--a11ytest` is clean, and a
screenshot of the changed screen looks right. `.\build.ps1` (only when the user has closed Taletape) updates their `app\`.
