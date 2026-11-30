using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Povestitor.Services;

namespace Povestitor;

/// <summary>
/// Developer helpers behind command-line switches, used to check the app without a person at the keyboard:
///   --screenshot file.png   saves a picture of the window and exits
///   --selftest report.txt   plays the first book silently for a few seconds, writes what happened and exits
/// </summary>
public static class DevTools
{
    /// <summary>
    /// --screenshot file.png, with: --tab-bookmarks / --tab-lyrics, --mini, --popup Name (the pop-up alone, or drawn over the
    /// window with --over-window), --shot-size 1280x720 (the window's inside, in Windows units) and --shot-scale 2.5 (pixels per unit).
    /// </summary>
    public static async Task ScreenshotAsync(Window window, string[] args, string file)
    {
        string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

        if (Arg("--shot-size") is { } size && size.Split('x') is [var ws, var hs])
        {
            // Grow or shrink the window until its inside is exactly that size.
            window.WindowState = WindowState.Normal;
            var inside = (FrameworkElement)window.Content;
            await Task.Delay(300);
            window.Width += double.Parse(ws) - inside.ActualWidth;
            window.Height += double.Parse(hs) - inside.ActualHeight;
            await Task.Delay(500);
        }
        await Task.Delay(1500);
        foreach (var (flag, name) in new[] { ("--tab-bookmarks", "BookmarksTab"), ("--tab-lyrics", "LyricsTab") })
        {
            if (args.Contains(flag) && window.FindName(name) is System.Windows.Controls.RadioButton tab)
            {
                tab.IsChecked = true;
                await Task.Delay(600);
            }
        }

        var root = (FrameworkElement)window.Content;
        var backdropOf = window;
        if (args.Contains("--mini") && window is MainWindow { MiniDeckWindow: { } mini })
        {
            backdropOf = mini;
            root = (FrameworkElement)mini.Content;
        }

        FrameworkElement? over = null;
        if (Arg("--popup") is { } popupName && window.FindName(popupName) is System.Windows.Controls.Primitives.Popup popup)
        {
            popup.StaysOpen = true;
            popup.IsOpen = true;
            await Task.Delay(600);
            if (args.Contains("--over-window")) over = (FrameworkElement)popup.Child;
            else root = (FrameworkElement)popup.Child;
        }

        var system = VisualTreeHelper.GetDpi(root);
        var scale = Arg("--shot-scale") is { } s ? double.Parse(s, System.Globalization.CultureInfo.InvariantCulture) : system.DpiScaleX;
        BitmapSource Picture(FrameworkElement element, Brush? background)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * scale), (int)Math.Ceiling(element.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            if (background != null)
            {
                // The window's background first; the root grid itself is transparent.
                var backdrop = new DrawingVisual();
                using (var context = backdrop.RenderOpen()) context.DrawRectangle(background, null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                bitmap.Render(backdrop);
            }
            bitmap.Render(element);
            return bitmap;
        }

        BitmapSource result = Picture(root, backdropOf.Background);
        if (over != null)
        {
            // Where the pop-up sits on the window, from both positions on the screen (in pixels, so back to Windows units).
            var offset = over.PointToScreen(new Point(0, 0)) - root.PointToScreen(new Point(0, 0));
            var composed = new DrawingVisual();
            using (var context = composed.RenderOpen())
            {
                context.DrawImage(result, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                context.DrawImage(Picture(over, null), new Rect(offset.X / system.DpiScaleX, offset.Y / system.DpiScaleY, over.ActualWidth, over.ActualHeight));
            }
            var both = new RenderTargetBitmap(result.PixelWidth, result.PixelHeight, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            both.Render(composed);
            result = both;
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(result));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        await using (var stream = File.Create(file)) encoder.Save(stream);
        window.Close();
    }

    /// <summary>
    /// --roomtest folder: checks the room sound generator (loop length, level, no invalid samples, no click at the seam),
    /// writes room-report.txt and the three loops as WAV files to listen to, then exits.
    /// </summary>
    public static void RoomTest(Window window, string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new StringBuilder();
        var ok = true;
        foreach (var kind in Enum.GetValues<RoomAmbience.Kind>())
        {
            var (left, right) = AmbienceSynth.Samples(kind);
            foreach (var (name, s) in new[] { ("L", left), ("R", right) })
            {
                var invalid = s.Any(x => float.IsNaN(x) || float.IsInfinity(x));
                var peak = s.Max(Math.Abs);
                var rms = Math.Sqrt(s.Average(x => (double)x * x));
                var maxStep = 0.0;
                for (var i = 1; i < s.Length; i++) maxStep = Math.Max(maxStep, Math.Abs(s[i] - s[i - 1]));
                var seam = Math.Abs(s[^1] - s[0]);
                var pass = !invalid && s.Length == 24 * AmbienceSynth.Rate && peak <= 0.801 && rms > 0.01 && seam <= maxStep;
                ok &= pass;
                report.AppendLine($"{kind} {name}: {(pass ? "OK" : "FAIL")}  length {s.Length / (double)AmbienceSynth.Rate:0.0}s  peak {peak:0.000}  rms {rms:0.000}  seam {seam:0.0000} (largest step {maxStep:0.0000})");
            }
            File.WriteAllBytes(Path.Combine(folder, $"room-{kind.ToString().ToLowerInvariant()}.wav"), AmbienceSynth.Wav(kind));
        }
        report.AppendLine(ok ? "ALL OK" : "SOME CHECKS FAILED");
        File.WriteAllText(Path.Combine(folder, "room-report.txt"), report.ToString());
        window.Close();
    }

    /// <summary>--nametest file: checks how collection-style names split into title and author, writes the result, exits.</summary>
    public static void NameTest(Window window, string file)
    {
        var cases = new (string Name, string? Title, string? Author)[]
        {
            ("01 - Ender's Game - Orson Scott Card - 1985", "Ender's Game", "Orson Scott Card"),
            ("03 - Book 1 - Foundation - Isaac Asimov - 1951", "Book 1 - Foundation", "Isaac Asimov"),
            ("05 - 1984 - George Orwell - 1949", "1984", "George Orwell"),
            ("48 - Flowers for Algernon - Daniel Keyes", "Flowers for Algernon", "Daniel Keyes"),
            ("98 - Gray Lensman - E E 'Doc' Smith - 1940", "Gray Lensman", "E E 'Doc' Smith"),
            ("98 - Gray Lensman", null, null),                                  // no author: leave the tags alone
            ("01 - Harry Potter - Chapter 1", null, null),                      // a chapter, not an author
            ("The Fellowship Of The Ring - Andy Serkis", null, null),           // no number: narrator, not author
            ("Amintiri din copilărie", null, null),
        };
        var report = new StringBuilder();
        var ok = true;
        foreach (var (name, title, author) in cases)
        {
            var got = Importer.SplitCollectionName(name);
            var pass = got?.Title == title && got?.Author == author;
            ok &= pass;
            report.AppendLine($"{(pass ? "OK  " : "FAIL")} {name}  ->  {(got == null ? "(unchanged)" : $"\"{got.Value.Title}\" by \"{got.Value.Author}\"")}");
        }
        foreach (var (folder, isDisc) in new[] { ("CD 2", true), ("Disc 01", true), ("The Two Towers Disc 3", true), ("Dune", false), ("Discworld", false) })
        {
            var pass = Importer.IsDiscFolder(folder) == isDisc;
            ok &= pass;
            report.AppendLine($"{(pass ? "OK  " : "FAIL")} folder \"{folder}\" is {(isDisc ? "" : "not ")}a disc");
        }
        // Whisper's breath-sized pieces become whole sentences; a long pause starts a new paragraph.
        var sheet = LyricSheet.Build(new[]
        {
            new TranscriptLine(0, 2, "What is more, I have a big"),
            new TranscriptLine(2, 4, "machine nearly finished. And when that is"),
            new TranscriptLine(4, 6, "put together, I mean to go. \"Into the future?\""),
            new TranscriptLine(9, 10, "Said Philby."),
        });
        var sentences = sheet.SelectMany(p => p).Select(s => s.Text).ToList();
        var expected = new[] { "What is more, I have a big machine nearly finished.", "And when that is put together, I mean to go.", "\"Into the future?\"", "Said Philby." };
        var sheetOk = sentences.SequenceEqual(expected) && sheet.Count == 2 && Math.Abs(sheet[0][1].Start - (2 + 2 * 25 / 41.0)) < 0.01;
        ok &= sheetOk;
        report.AppendLine($"{(sheetOk ? "OK  " : "FAIL")} lyric sheet: {sheet.Count} paragraphs, sentences: {string.Join(" | ", sentences)}");

        // Chapter names that are file names get tidied; real names stay.
        foreach (var (titles, bookTitle, want) in new[]
        {
            (new[] { "001 - Ender's Game", "002 - Ender's Game", "003 - Ender's Game" }, "Ender's Game", "Chapter 1|Chapter 2|Chapter 3"),
            (new[] { "01 - The Radio", "02 - The Storyteller", "03 - The Last Page" }, "The Lighthouse Radio", "The Radio|The Storyteller|The Last Page"),
            (new[] { "Dune - 01", "Dune - 02" }, "Dune", "Chapter 1|Chapter 2"),
            (new[] { "Prologue", "The Boy", "The Girl" }, "X", "Prologue|The Boy|The Girl"),
        })
        {
            var book = new Book { Title = bookTitle, Chapters = titles.Select((t, i) => new Chapter { Title = t, Start = i * 60 }).ToList() };
            ChapterNames.Tidy(book);
            var got = string.Join("|", book.Chapters.Select(c => c.Title));
            var pass = got == want;
            ok &= pass;
            report.AppendLine($"{(pass ? "OK  " : "FAIL")} chapters {string.Join(" / ", titles)} -> {got}");
        }
        foreach (var (title, series, index, rest) in new[]
        {
            ("The Two Towers (The Lord of the Rings #2)", "The Lord of the Rings", 2.0, "The Two Towers"),
            ("Foundation, Book 1 - Foundation", "Foundation", 1.0, "Foundation"),
            ("Dune Messiah [Dune, Book 2]", "Dune", 2.0, "Dune Messiah"),
            ("The Fellowship Of The Ring", "", 0.0, "The Fellowship Of The Ring"),
        })
        {
            var book = new Book { Title = title };
            Series.Detect(book);
            var pass = book.Series == series && (book.SeriesIndex ?? 0) == index && book.Title == rest;
            ok &= pass;
            report.AppendLine($"{(pass ? "OK  " : "FAIL")} series \"{title}\" -> \"{book.Series}\" #{book.SeriesIndex} \"{book.Title}\"");
        }

        // The room follows the story: which sounds a sentence calls up.
        foreach (var (text, want) in new[]
        {
            ("He threw another log on the fire.", "Fire"), ("The rain beat on the windows.", "Rain"),
            ("It was a cold, starry night.", "Night"), ("The knight rode on.", ""), ("Afară ploua mărunt.", "Rain"),
            ("Thunder rolled while the embers glowed.", "Fire,Rain"), ("He said nothing.", ""),
        })
        {
            var got = string.Join(",", MainWindow.SceneWords.Where(w => w.Words.IsMatch(text)).Select(w => w.Kind.ToString()));
            var pass = got == want;
            ok &= pass;
            report.AppendLine($"{(pass ? "OK  " : "FAIL")} scene \"{text}\" -> {(got.Length == 0 ? "nothing" : got)}");
        }

        report.AppendLine(ok ? "ALL OK" : "SOME CHECKS FAILED");
        File.WriteAllText(file, report.ToString());
        window.Close();
    }

    /// <summary>--a11ytest file: lists every key, switch, slider and text box in the window and its pop-ups with the name a screen reader reads, and which can take keyboard focus.</summary>
    public static async Task AccessibilityTestAsync(Window window, string file)
    {
        await Task.Delay(1200);
        var report = new StringBuilder();
        int total = 0, silent = 0, unfocusable = 0;
        void Walk(DependencyObject node)
        {
            if (node is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Slider or System.Windows.Controls.TextBox
                && node is UIElement element && node is not System.Windows.Controls.Primitives.RepeatButton
                && System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(element) is { } peer)
            {
                total++;
                var name = peer.GetName();
                if (string.IsNullOrWhiteSpace(name)) silent++;
                if (!element.Focusable) unfocusable++;
                report.AppendLine($"{(string.IsNullOrWhiteSpace(name) ? "NO NAME " : "        ")}{(element.Focusable ? "  " : "NF")} {node.GetType().Name,-14} {name}");
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(window);
        foreach (var popup in new[] { "SpeedPopup", "SleepPopup", "RoomPopup", "SettingsPopup" })
        {
            if (window.FindName(popup) is not System.Windows.Controls.Primitives.Popup p) continue;
            p.StaysOpen = true;
            p.IsOpen = true;
            await Task.Delay(300);
            report.AppendLine($"--- {popup}");
            Walk(p.Child);
            p.IsOpen = false;
        }
        report.Insert(0, $"{total} controls, {silent} without a name, {unfocusable} not reachable by keyboard" + Environment.NewLine);
        File.WriteAllText(file, report.ToString());
        window.Close();
    }

    /// <summary>--flactest out.txt file.flac ...: decodes each file to a temporary WAV, checks it against the file's own MD5, times it, exits.</summary>
    public static void FlacTest(Window window, string report, IEnumerable<string> files)
    {
        var text = new StringBuilder();
        var ok = true;
        foreach (var file in files)
        {
            var wav = Path.Combine(Path.GetTempPath(), "povestitor-flactest.wav");
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var (info, md5) = FlacDecoder.ToWav(file, wav);
                var seconds = info.TotalSamples / (double)info.SampleRate;
                var pass = md5 != false;
                ok &= pass;
                text.AppendLine($"{(pass ? "OK  " : "FAIL")} {Path.GetFileName(file)}: {info.SampleRate} Hz {info.Channels} ch {info.BitsPerSample} bit, {seconds / 60:0.0} min, " +
                                $"MD5 {(md5 == null ? "not in file" : md5 == true ? "matches" : "DIFFERS")}, decoded in {clock.Elapsed.TotalSeconds:0.0}s, wav {new FileInfo(wav).Length / 1e6:0} MB");
            }
            catch (Exception ex)
            {
                ok = false;
                text.AppendLine($"FAIL {Path.GetFileName(file)}: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                try { File.Delete(wav); } catch { }
            }
        }
        text.AppendLine(ok ? "ALL OK" : "SOME CHECKS FAILED");
        File.WriteAllText(report, text.ToString());
        window.Close();
    }

    /// <summary>--updatetest report.txt: reading GitHub's release answer and the guards around the installer, all offline.</summary>
    public static async Task UpdateTestAsync(Window window, string file)
    {
        var report = new StringBuilder();
        void Check(string what, bool ok) => report.AppendLine($"{(ok ? "OK  " : "FAIL")} {what}");
        const string sha = "f83476c701806dfcbe412b241be7aac2065df2e9a966ce86809e9103b36ace43";
        const string ours = "https://github.com/DigitalImmersiveBox/Povestitor/releases/download/v9.4.12/Povestitor-9.4.12-setup.exe";
        // Shaped like GitHub's answer for releases/latest (checked against the real one for v1.1.1).
        static string Json(string tag, string setupUrl, string? digest) => System.Text.Json.JsonSerializer.Serialize(new
        {
            tag_name = tag,
            html_url = "https://github.com/DigitalImmersiveBox/Povestitor/releases/tag/" + tag,
            assets = new object[]
            {
                new { name = "Povestitor-portable.zip", browser_download_url = "https://github.com/DigitalImmersiveBox/Povestitor/releases/download/x/p.zip" },
                new { name = "Povestitor-setup.exe", browser_download_url = setupUrl, digest, size = 1000L },
            },
        });

        var good = Updates.Parse(Json("v9.4.12", ours, "sha256:" + sha));
        Check($"reads the version, the installer and its checksum: {good?.Version}", good is { SetupUrl: ours } && good.Version == new Version(9, 4, 12) && good.SetupSha256 == sha);
        Check($"a newer version is offered to this copy ({Updates.Current})", good != null && good.Version > Updates.Current);
        Check("an older version is not offered", Updates.Parse(Json("v0.1.0", ours, "sha256:" + sha)) is { } old && !(old.Version > Updates.Current));
        Check("an installer link outside the repository is ignored", Updates.Parse(Json("v9.4.12", "https://example.com/Povestitor-setup.exe", "sha256:" + sha)) is { SetupUrl: null });
        Check("a link that climbs out with .. is ignored",
            Updates.Parse(Json("v9.4.12", "https://github.com/DigitalImmersiveBox/Povestitor/releases/download/../../../../other/repo/setup.exe", "sha256:" + sha)) is { SetupUrl: null });
        Check("a tag that isn't a version gives nothing", Updates.Parse("""{"tag_name":"nightly"}""") == null);
        Check("a found version shows the dot on Settings and the UPDATE TO key", good != null && window is MainWindow deck && deck.ShowsFoundUpdate(good));
        try
        {
            await Updates.DownloadSetupAsync(Updates.Parse(Json("v9.4.12", ours, null))!, new Progress<double>(), CancellationToken.None);
            Check("an installer without a checksum is refused", false);
        }
        catch (InvalidDataException)
        {
            Check("an installer without a checksum is refused, before anything is downloaded", true);
        }

        File.WriteAllText(file, report.ToString());
        window.Close();
    }

    public static async Task SelfTestAsync(Window window, PlayerEngine engine, LibraryStore store, string file)
    {
        var report = new StringBuilder();
        void Log(string line) => report.AppendLine(line);
        string? lastError = null;
        engine.Error += message => lastError = message;

        try
        {
            engine.Muted = true;
            engine.SmartRewind = false;
            Log($"books: {store.Books.Count}");

            foreach (var book in store.Books.ToList())
            {
                lastError = null;
                Log($"--- {book.Title} | {book.Author} | tracks {book.Tracks.Count} | chapters {book.Chapters.Count} | {book.Duration:0.0}s | cover {(book.CoverPath != null)}");
                foreach (var chapter in book.Chapters) Log($"    chapter @{chapter.Start:0.00} {chapter.Title}");

                book.Position = 0;
                book.Finished = false;
                engine.Rate = 1;
                engine.Load(book, true);
                await Task.Delay(2500);
                var first = engine.Position;
                Log($"    after 2.5s at 1x: {first:0.00}s playing={engine.IsPlaying}");
                if (window is MainWindow deck) Log("    " + await deck.ReelTestAsync());
                if (window is MainWindow moving) Log("    " + await moving.TapeMotionTestAsync());

                // Is the book visible to Windows' media controls (media keys, volume flyout)?
                try
                {
                    var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    foreach (var session in manager.GetSessions())
                    {
                        var media = await session.TryGetMediaPropertiesAsync();
                        Log($"    system media session: app={session.SourceAppUserModelId} title=\"{media.Title}\" artist=\"{media.Artist}\" status={session.GetPlaybackInfo().PlaybackStatus}");
                    }
                }
                catch (Exception ex)
                {
                    Log("    system media session check failed: " + ex.Message);
                }

                // Give a FLAC track a moment to switch to its WAV copy, then time two seconds at 2x.
                engine.Rate = 2;
                await Task.Delay(1500);
                var fast = engine.Position;
                await Task.Delay(2000);
                var moved = engine.Position - fast;
                Log($"    2s at 2x: advanced {moved:0.00}s {(moved > 3.2 ? "(speed OK)" : "(SPEED NOT APPLIED)")}");
                engine.Rate = 1;

                if (book.Chapters.Count > 1)
                {
                    var target = book.Chapters[^1].Start + 1;
                    engine.Seek(target);
                    await Task.Delay(1800);
                    Log($"    seek to last chapter {target:0.00}: now {engine.Position:0.00}s chapter index {engine.ChapterIndexAt(engine.Position)}");
                }

                // Jump close to the end and let it run out, to check the hand-over between files and the finish.
                engine.Seek(Math.Max(0, book.Duration - 2));
                await Task.Delay(4500);
                Log($"    near end: position {engine.Position:0.00}s finished={book.Finished} playing={engine.IsPlaying}");
                if (window is MainWindow ended)
                    Log($"    end of tape card: {(ended.WelcomeCard.IsVisible && ended.WelcomeTitle.Text == "END OF TAPE" ? "shown (OK)" : "NOT SHOWN")}, {ended.WelcomeLcdLabel.Text} {ended.WelcomeLcd.Text}");
                if (lastError != null) Log("    ERROR: " + lastError);
                engine.Pause();
            }
            if (window is MainWindow swap)
            {
                Log(await swap.TapeSwapTestAsync());
                Log(await swap.OdometerTestAsync());
                Log(swap.LightsTest());
            }
            Log("done");
        }
        catch (Exception ex)
        {
            Log("EXCEPTION: " + ex);
        }

        File.WriteAllText(file, report.ToString());
        window.Close();
    }
}
