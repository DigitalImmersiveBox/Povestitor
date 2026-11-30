using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Povestitor.Services;

namespace Povestitor;

/// <summary>One place where the searched words were said.</summary>
public sealed class FoundLine
{
    public required Book Book { get; init; }
    public double Start { get; init; }
    public string Before { get; init; } = "";
    public string Match { get; init; } = "";
    public string After { get; init; } = "";
    public string BookTitle { get; init; } = "";       // only when searching the whole rack
    public string Where => Fmt.Clock(Start);
    public override string ToString() => $"{(BookTitle.Length > 0 ? BookTitle + ", " : "")}{Where}: {Before}{Match}{After}";
}

/// <summary>
/// Everything the lyric sheet makes possible: searching what was said (without spoilers), stepping by sentence,
/// quote clips, cue marks that keep the sentence, text size and follow mode, the rack's text LEDs and queue,
/// and the room following the story.
/// </summary>
public partial class MainWindow
{
    private static readonly double[] LyricSizes = { 15, 17, 20, 24 };

    private readonly Dictionary<string, (DateTime Stamp, List<Sentence> Sentences)> _sheetCache = new();
    private readonly List<Book> _textQueue = new();
    private bool _showAhead;
    private bool _lyricsFollow = true;
    private ContextMenu? _sentenceMenu;
    private (LyricParagraph Paragraph, int Sentence) _menuTarget;

    // ---------------------------------------------------------------------- search what was said

    /// <summary>A book's sentences in time order, from the open sheet or from its file (cached until the file changes).</summary>
    private List<Sentence> SentencesOf(Book book)
    {
        if (book == Current && _lyricsComplete) return _lyrics.SelectMany(p => p.Sentences).ToList();
        var file = Transcript.FileFor(book.Id);
        if (!File.Exists(file)) return new List<Sentence>();
        var stamp = File.GetLastWriteTimeUtc(file);
        if (_sheetCache.TryGetValue(book.Id, out var cached) && cached.Stamp == stamp) return cached.Sentences;
        var transcript = Transcript.Load(book.Id);
        var sentences = transcript == null ? new List<Sentence>() : LyricSheet.Build(transcript.Lines).SelectMany(p => p).ToList();
        _sheetCache[book.Id] = (stamp, sentences);
        return sentences;
    }

    private void LyricsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _showAhead = false;
        RunSearch();
    }

    private void SearchAll_Click(object sender, RoutedEventArgs e)
    {
        _showAhead = false;
        RunSearch();
    }

    private void ShowAhead_Click(object sender, RoutedEventArgs e)
    {
        _showAhead = true;
        RunSearch();
    }

    private bool Searching => LyricsSearchBox.Text.Trim().Length >= 2;

    private void RunSearch()
    {
        var query = LyricsSearchBox.Text.Trim();
        LyricsSearchHint.Visibility = LyricsSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!Searching)
        {
            FoundArea.Visibility = Visibility.Collapsed;
            FoundList.ItemsSource = null;
            UpdateLyricsUi();
            return;
        }

        var wholeRack = SearchAllToggle.IsChecked == true;
        var books = wholeRack ? _store.Books.ToList() : Current is { } book ? new List<Book> { book } : new List<Book>();
        var found = new List<FoundLine>();
        int ahead = 0, sheets = 0;
        foreach (var b in books)
        {
            var sentences = SentencesOf(b);
            if (sentences.Count == 0) continue;
            sheets++;
            // Spoiler lock: places past the furthest point you have reached stay hidden until you ask.
            var reached = b.Finished ? double.MaxValue : Math.Max(b.Furthest, b == Current ? _engine.Position : b.Position);
            foreach (var sentence in sentences)
            {
                var at = sentence.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
                if (at < 0) continue;
                if (sentence.Start > reached + 1 && !_showAhead) { ahead++; continue; }
                if (found.Count >= 400) continue;
                var before = sentence.Text[..at];
                var after = sentence.Text[(at + query.Length)..];
                found.Add(new FoundLine
                {
                    Book = b,
                    Start = sentence.Start,
                    Before = before.Length > 70 ? "…" + before[^70..] : before,
                    Match = sentence.Text.Substring(at, query.Length),
                    After = after.Length > 110 ? after[..110] + "…" : after,
                    BookTitle = wholeRack ? b.Title.ToUpperInvariant() : "",
                });
            }
        }

        FoundList.ItemsSource = found;
        FoundCount.Text = sheets == 0
            ? (wholeRack ? "NO BOOK ON THE RACK HAS A LYRIC SHEET YET." : "THIS BOOK HAS NO LYRIC SHEET YET. WRITE IT FIRST, OR SEARCH ALL BOOKS.")
            : found.Count == 0
                ? (ahead > 0 ? "NOT IN WHAT YOU HAVE HEARD SO FAR." : $"NOBODY SAYS \"{query.ToUpperInvariant()}\".")
                : $"{found.Count}{(found.Count >= 400 ? "+" : "")} {(found.Count == 1 ? "PLACE" : "PLACES")}" + (wholeRack ? $" IN {found.Select(f => f.Book).Distinct().Count()} BOOKS" : "");
        AheadBar.Visibility = ahead > 0 ? Visibility.Visible : Visibility.Collapsed;
        AheadText.Text = ahead == 1 ? "1 more ahead, in a part you haven't heard yet." : $"{ahead} more ahead, in parts you haven't heard yet.";
        FoundArea.Visibility = Visibility.Visible;
        UpdateLyricsUi();
    }

    private void Found_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is FoundLine line) Found_Open(line);
    }

    private void Found_Open(FoundLine line)
    {
        if (line.Book != Current) LoadBook(line.Book, false);
        LyricsSearchBox.Clear();                  // back to the sheet, at the place that was found
        _lyricsFollow = true;
        JumpTo(line.Start);
        UpdateLyric(_engine.Position, true);
    }

    // ---------------------------------------------------------------------- sentence keys

    private void PrevSentence_Click(object sender, RoutedEventArgs e) => SentenceStep(-1);
    private void NextSentence_Click(object sender, RoutedEventArgs e) => SentenceStep(1);

    /// <summary>Back: to the start of this sentence, or the one before if it has only just begun. Forward: the next sentence.</summary>
    private void SentenceStep(int direction)
    {
        if (Current == null) return;
        if (_lyricMap.Count == 0)
        {
            ShowToast("The sentence keys need this book's lyric sheet (LYRIC SHEET tab).");
            return;
        }
        var at = _lyricAt;
        var target = direction < 0
            ? (at >= 0 && _engine.Position - _lyricMap[at].Start > 1.5 ? at : at - 1)
            : at + 1;
        target = Math.Clamp(target, 0, _lyricMap.Count - 1);
        _lyricsFollow = true;
        _engine.Seek(_lyricMap[target].Start);
        UpdateTimeline(false);
        MarkDirty();
    }

    /// <summary>The sentence being spoken at a moment, or "" without a lyric sheet.</summary>
    private string SentenceAt(double position)
    {
        var at = MapIndexAt(position);
        return at < 0 ? "" : _lyrics[_lyricMap[at].Para].Sentences[_lyricMap[at].Sentence].Text;
    }

    private int MapIndexAt(double position)
    {
        int lo = 0, hi = _lyricMap.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_lyricMap[mid].Start <= position + 0.05) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found;
    }

    /// <summary>Cue marks made before the sheet was written get their sentence once it is.</summary>
    private void FillBookmarkQuotes()
    {
        if (Current is not { } book || !_lyricsComplete) return;
        var changed = false;
        foreach (var bookmark in book.Bookmarks.Where(b => !b.HasQuote))
        {
            bookmark.Quote = SentenceAt(bookmark.Position);
            changed |= bookmark.HasQuote;
        }
        if (changed) MarkDirty();
    }

    // ---------------------------------------------------------------------- comfort: text size and follow mode

    private void TextSize_Click(object sender, RoutedEventArgs e)
    {
        var next = LyricSizes.FirstOrDefault(s => s > Settings.LyricSize + 0.5);
        Settings.LyricSize = next == 0 ? LyricSizes[0] : next;
        MarkDirty();
        foreach (var paragraph in _lyrics) paragraph.View = null;
        LyricsList.ItemsSource = null;
        LyricsList.ItemsSource = _lyrics;
        _lyricsFollow = true;
        UpdateLyric(_engine.Position, true);
        ShowToast($"Text size {Settings.LyricSize:0}");
    }

    private void ApplyLyricSize(TextBlock view)
    {
        view.FontSize = Settings.LyricSize;
        view.LineHeight = Math.Round(Settings.LyricSize * 1.65);
    }

    // Scrolling the sheet yourself stops it following the narrator until BACK TO NOW.
    private void LyricsList_PreviewMouseWheel(object sender, MouseWheelEventArgs e) => StopFollowing();

    private void LyricsList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ScrollBar) { StopFollowing(); return; }
            if (element == LyricsList) return;
        }
    }

    private void StopFollowing()
    {
        if (!_lyricsFollow) return;
        _lyricsFollow = false;
        NowButton.Visibility = Visibility.Visible;
    }

    private void LyricsNow_Click(object sender, RoutedEventArgs e)
    {
        _lyricsFollow = true;
        NowButton.Visibility = Visibility.Collapsed;
        if (_lyricAt >= 0) ScrollToParagraph(_lyrics[_lyricMap[_lyricAt].Para]);
    }

    // ---------------------------------------------------------------------- quote clips

    private void LyricRun_RightClick(object sender, MouseButtonEventArgs e)
    {
        var run = (Run)sender;
        if (run.Parent is not TextBlock { DataContext: LyricParagraph paragraph } view) return;
        _menuTarget = (paragraph, view.Inlines.ToList().IndexOf(run));
        _sentenceMenu ??= BuildSentenceMenu();
        _sentenceMenu.PlacementTarget = view;
        _sentenceMenu.Placement = PlacementMode.MousePoint;
        _sentenceMenu.IsOpen = true;
        e.Handled = true;
    }

    private ContextMenu BuildSentenceMenu()
    {
        var menu = new ContextMenu();
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Play from this sentence", () => JumpTo(Target().Start));
        Add("Save this sentence as a quote clip", () => _ = SaveClipAsync(false));
        Add("Save the whole paragraph as a quote clip", () => _ = SaveClipAsync(true));
        Add("Copy the text", () => Clipboard.SetText(Target().Text));
        Add("Add a cue mark here", () => AddBookmarkAt(Target().Start));
        return menu;
    }

    private Sentence Target() => _menuTarget.Paragraph.Sentences[Math.Clamp(_menuTarget.Sentence, 0, _menuTarget.Paragraph.Sentences.Count - 1)];

    /// <summary>Saves the sentence (or paragraph) as audio, text and a picture to share, in Data\Clips, and shows it in Explorer.</summary>
    private async Task<string?> SaveClipAsync(bool wholeParagraph, bool reveal = true)
    {
        if (Current is not { } book) return null;
        var (paragraph, index) = _menuTarget;
        var first = wholeParagraph ? 0 : Math.Max(0, index);
        var last = wholeParagraph ? paragraph.Sentences.Count - 1 : first;
        var start = paragraph.Sentences[first].Start;
        var lastStart = paragraph.Sentences[last].Start;
        var after = _lyricMap.FirstOrDefault(m => m.Start > lastStart + 0.01).Start;
        var end = after > lastStart ? after : Math.Min(book.Duration, lastStart + 12);
        end = Math.Min(end, start + 90);                       // a clip, not a chapter
        var text = string.Join(" ", paragraph.Sentences.Skip(first).Take(last - first + 1).Select(s => s.Text));

        var folder = Path.Combine(LibraryStore.DataDir, "Clips");
        Directory.CreateDirectory(folder);
        var name = Clips.SafeName($"{book.Title} {Fmt.Clock(start).Replace(':', '.')}");
        ShowToast("Making the quote clip…");
        try
        {
            await Clips.SaveAudioAsync(book, Math.Max(0, start - 0.15), end, Path.Combine(folder, name + ".m4a"));
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".txt"),
                $"“{text}”\r\n\r\n{book.Title}{(string.IsNullOrWhiteSpace(book.Author) ? "" : " by " + book.Author)}, at {Fmt.Clock(start)}\r\n");
            var card = Path.Combine(folder, name + ".png");
            Clips.SaveCard(card, text, book, start, this);
            if (reveal) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{card}\"");
            ShowToast("Quote clip saved: sound, text and a card to share.");
            return Path.Combine(folder, name);
        }
        catch (Exception ex)
        {
            ShowToast("Couldn't make the clip: " + ex.Message, true);
            return null;
        }
    }

    /// <summary>For --cliptest: saves the sentence being read as a clip and reports the files and how long the sound is.</summary>
    internal async Task<string> ClipTestAsync()
    {
        UpdateLyric(_engine.Position, true);
        if (_lyricAt < 0) return "FAIL no lyric sheet";
        var (_, p, sentence) = _lyricMap[_lyricAt];
        _menuTarget = (_lyrics[p], sentence);
        var start = _lyrics[p].Sentences[sentence].Start;
        var next = _lyricAt + 1 < _lyricMap.Count ? _lyricMap[_lyricAt + 1].Start : start + 12;
        var stem = await SaveClipAsync(false, reveal: false);
        if (stem == null) return "FAIL " + ToastText.Text;
        var music = await (await Windows.Storage.StorageFile.GetFileFromPathAsync(stem + ".m4a")).Properties.GetMusicPropertiesAsync();
        var expected = next - (start - 0.15);
        var ok = Math.Abs(music.Duration.TotalSeconds - expected) < 0.6 && File.Exists(stem + ".png") && File.Exists(stem + ".txt");
        return $"{(ok ? "OK" : "FAIL")} clip of \"{_lyrics[p].Sentences[sentence].Text}\"\n" +
               $"  sound {music.Duration.TotalSeconds:0.00}s, expected {expected:0.00}s\n  {stem}.m4a / .png / .txt";
    }

    // ---------------------------------------------------------------------- the Whisper model, downloaded only when asked

    private CancellationTokenSource? _modelCts;

    /// <summary>No model yet: the button offers the download and says what, where from, how big and where it goes.</summary>
    private void ShowModelOffer()
    {
        var downloading = _modelCts != null;
        TranscribeButton.Content = downloading ? "STOP THE DOWNLOAD" : $"DOWNLOAD THE WHISPER MODEL ({ModelDownload.Size / 1e6:0} MB)";
        TranscribeButton.IsEnabled = true;
        if (!downloading)
            LyricsNote.Text = "Lyric sheets need the Whisper speech model (MIT licence) from huggingface.co/ggerganov/whisper.cpp, " +
                              "saved in Povestitor's Models folder. Nothing is downloaded until you press the button.";
    }

    private async Task DownloadModelAsync()
    {
        if (_modelCts != null) { _modelCts.Cancel(); return; }
        _modelCts = new CancellationTokenSource();
        ShowModelOffer();
        var progress = new Progress<double>(f => LyricsNote.Text = $"Downloading the Whisper model… {f:0%} of {ModelDownload.Size / 1e6:0} MB. You can keep listening.");
        try
        {
            await ModelDownload.RunAsync(progress, _modelCts.Token);
            ShowToast("The Whisper model is ready. You can write lyric sheets now.");
        }
        catch (OperationCanceledException)
        {
            ShowToast("Download stopped.");
        }
        catch (Exception ex)
        {
            ShowToast("The download failed: " + ex.Message, true);
        }
        finally
        {
            _modelCts.Dispose();
            _modelCts = null;
            UpdateLyricsUi();
            BuildGpuChipsIfEmpty();
        }
    }

    private void BuildGpuChipsIfEmpty()
    {
        if (GpuChips.Children.Count == 0) BuildGpuChips();
    }

    // ---------------------------------------------------------------------- the rack's text LEDs and the queue

    /// <summary>Sets every book's LED from its sheet file (read in the background; only the first bytes of each file).</summary>
    private void RefreshTextBadges()
    {
        var books = _store.Books.ToList();
        _ = Task.Run(() =>
        {
            foreach (var book in books)
            {
                var (_, complete) = Transcript.Peek(book.Id);
                Dispatcher.BeginInvoke(() =>
                {
                    if (book != _transcribing && !_textQueue.Contains(book)) book.TextBadge = complete ? "TEXT" : "";
                });
            }
        });
    }

    private void BookMenu_Text(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        switch (book.TextBadge)
        {
            case "QUEUE":
                _textQueue.Remove(book);
                book.TextBadge = "";
                UpdateLyricsUi();
                break;
            case "":
                QueueTranscription(book);
                break;
            default:                                   // written, or being written: show it
                if (book != Current) LoadBook(book, false);
                LyricsTab.IsChecked = true;
                break;
        }
    }

    /// <summary>Writes the book's sheet now, or after the one being written. Only ever for books the listener picked.</summary>
    private void QueueTranscription(Book book)
    {
        if (Transcriber.ModelPath == null) { ShowToast("The Whisper model is missing: put a ggml-*.bin file in the Models folder next to Povestitor.exe.", true); return; }
        if (book == _transcribing || _textQueue.Contains(book)) return;
        if (_transcribing == null) { _ = TranscribeAsync(book); return; }
        _textQueue.Add(book);
        book.TextBadge = "QUEUE";
        ShowToast($"\"{book.Title}\" is in the queue: its lyric sheet is written after \"{_transcribing.Title}\".");
        UpdateLyricsUi();
    }

    private void StartNextInQueue()
    {
        if (_transcribing != null || _textQueue.Count == 0) return;
        var next = _textQueue[0];
        _textQueue.RemoveAt(0);
        if (_store.Books.Contains(next)) _ = TranscribeAsync(next);
        else StartNextInQueue();
    }

    // ---------------------------------------------------------------------- the room follows the story

    internal static readonly (RoomAmbience.Kind Kind, Regex Words)[] SceneWords =
    {
        (RoomAmbience.Kind.Fire, new Regex(@"\b(fire|fires|fireplace|fireside|hearth|flames?|embers?|blaze|campfire|bonfire|candles?|burning|smoulder\w*|crackl\w+|foc|focul|focului|flăcăr\w*|vatr\w*|jăratic\w*|lumânar\w*|șemineu\w*)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (RoomAmbience.Kind.Rain, new Regex(@"\b(rain\w*|storm\w*|thunder\w*|drizzl\w*|downpour|showers?|raindrops?|ploai\w*|ploua|plouă|furtun\w*|tunet\w*)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (RoomAmbience.Kind.Night, new Regex(@"\b(night\w*|midnight|darkness|stars?|starlight|starry|moon\w*|crickets?|owls?|dusk|noapte|noaptea|nopți\w*|întuneric\w*|stele\w*|lun[aă]|greier\w*|bufni\w*)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    };

    private const double SceneLevel = 0.45, SceneHoldSeconds = 40;
    private readonly double[] _sceneUntil = new double[3];

    /// <summary>A new sentence is being spoken: if it mentions a fire, rain or the night, that sound comes up for a while.</summary>
    private void OnSentence(int at)
    {
        if (at < 0 || !Settings.RoomOn || !Settings.RoomFollowStory) return;
        var text = _lyrics[_lyricMap[at].Para].Sentences[_lyricMap[at].Sentence].Text;
        foreach (var (kind, words) in SceneWords)
            if (words.IsMatch(text)) _sceneUntil[(int)kind] = _clock.Elapsed.TotalSeconds + SceneHoldSeconds;
    }

    /// <summary>Called on every tick: eases each story boost in (about 2 s) and back out (about 8 s).</summary>
    private void UpdateScene(double elapsed)
    {
        var now = _clock.Elapsed.TotalSeconds;
        foreach (var kind in Enum.GetValues<RoomAmbience.Kind>())
        {
            var want = Settings.RoomOn && Settings.RoomFollowStory && _engine.IsPlaying && now < _sceneUntil[(int)kind] ? SceneLevel : 0;
            var have = _engine.Room.BoostOf(kind);
            if (Math.Abs(want - have) < 0.001) continue;
            var step = elapsed * SceneLevel / (want > have ? 2.0 : 8.0);
            _engine.Room.SetBoost(kind, want > have ? Math.Min(want, have + step) : Math.Max(want, have - step));
        }
    }

    private void RoomStory_Click(object sender, RoutedEventArgs e)
    {
        Settings.RoomFollowStory = RoomStoryCheck.IsChecked == true;
        if (!Settings.RoomFollowStory) Array.Clear(_sceneUntil);
        MarkDirty();
    }
}
