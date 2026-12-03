using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfOpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace BingLan.App.Windows;

/// <summary>
/// Built-in music player card. Playback runs in-process through
/// <see cref="MusicPlaybackEngine"/> (WPF MediaPlayer); the card face
/// shows the current track, the synced lyric line (local tracks: the
/// same-name .lrc file next to the audio file; online tracks: LRC text
/// fetched from the companion — 「暂无歌词」 when there is none), a
/// draggable progress bar, transport controls, volume, play mode and
/// the playlist. Online search/playback goes through the hosted
/// go-music-dl companion (<see cref="MusicOnlineService"/>): results are
/// added to the same playlist as online entries whose Path is the
/// companion stream URL, so playback still flows through the engine and
/// MusicPlayerService.Publish — the dynamic island sees online tracks
/// exactly like local ones. When the companion is unavailable the search
/// row disables itself and local playback carries on untouched.
/// </summary>
public partial class MusicWidgetWindow : WidgetWindowBase
{
    private readonly DispatcherTimer _changeTimer;
    private readonly MusicPlaybackEngine _engine;
    private bool _isSyncingTitle;
    private bool _isSeeking;
    private bool _isSyncingVolume;

    // Online search state (second棒): results live in their own list,
    // shown in the same elastic row as the playlist (search view /
    // playlist view are mutually exclusive).
    private readonly ObservableCollection<OnlineResultRow> _searchResults = [];
    private readonly List<string> _failedSearchSources = [];
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _inspectCts;
    // Search race guard: every StartSearch bumps the generation and clears
    // the completion flag. Per-source callbacks are queued through
    // Dispatcher.BeginInvoke and can execute after SearchAsync has already
    // returned and the completion status was written; a callback from a
    // stale generation is dropped, and once the current search completed,
    // a late callback may still land its data (SearchAsync invokes every
    // callback before returning, so its rows/failures belong to the final
    // aggregate) but may only re-assert the completion status, never the
    // "searching" one. The flag resets at the next StartSearch.
    private int _searchGeneration;
    private bool _searchCompleted;
    private bool _showingResults;
    private bool _onlineAvailable;
    private bool _closed;
    private DateTime _lastAvailabilityCheckUtc = DateTime.MinValue;

    // Discovery (P2): the card face is a small view stack — playlist /
    // search results / discovery containers / the songs inside one
    // container — and the back button pops one level at a time.
    private enum MusicCardView
    {
        Playlist,
        SearchResults,
        DiscoverContainers,
        DiscoverSongs
    }

    private readonly ObservableCollection<DiscoverContainerRow> _discoverContainers = [];
    private readonly ObservableCollection<OnlineResultRow> _discoverSongs = [];

    /// <summary>The real history entries behind the history view's rows (same order; only meaningful while the kind is History).</summary>
    private readonly List<MusicTrackState> _historyViewEntries = [];
    private readonly List<MusicCardView> _viewBackStack = [];
    private MusicCardView _view = MusicCardView.Playlist;
    private CancellationTokenSource? _discoverCts;
    private int _discoverGeneration;

    /// <summary>Which discovery list the container view is showing (header + load path key off it).</summary>
    private enum DiscoverKind
    {
        Toplists,
        Playlists,
        Mine,
        History
    }

    private DiscoverKind _discoverKind = DiscoverKind.Toplists;
    private string _discoverContainerTitle = string.Empty;

    // 「我的歌单」platform filter (2026-12-02 13:37): every fetched
    // card stays in _mineAllContainers; the visible collection is a
    // filtered pass over it, so switching chips never refetches.
    // _mineFilter null = 「全部」. Chip sources are the logged-in ∩
    // user-playlist-capable platforms in the owner's source order
    // (MusicMineFilterRules); with none logged in there are no chips
    // and the panel stays hidden.
    private readonly List<DiscoverContainerRow> _mineAllContainers = [];
    private IReadOnlyList<string> _mineFilterSources = [];
    private string? _mineFilter;

    // Bounded online start guard (MusicStartGuardRules): the load
    // generation the engine last reported as failed (-1 = none), a
    // sequence that invalidates stale watch loops, and a re-entry gate
    // so the failure event and the watch loop never drive two
    // switch-source chains at once.
    private int _failedLoadGeneration = -1;
    private int _startWatchSequence;
    private bool _startWatchRunning;
    private bool _switchChainRunning;

    // Next-track warm-up (起播慢修复): while an online track plays in
    // Sequential mode, the deterministic next entry's stream is warmed
    // in the background (see MusicOnlineService.WarmStreamAsync) so
    // the companion's slow upstream resolve happens during playback,
    // not inside the advance gap. Keyed by the playing track so the
    // 250 ms face refresh fires it exactly once per track; a new
    // track (or closing the card) cancels the previous warm-up.
    private string? _warmKey;
    private CancellationTokenSource? _warmCts;

    public MusicWidgetWindow(MusicWidgetState state)
    {
        State = state;
        InitializeComponent();
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        WidgetCornerRadius = state.CornerRadius;

        TitleEditor.Text = state.Title;
        MusicService.ClampCurrentIndex(State);

        _engine = new MusicPlaybackEngine(state);
        _engine.Changed += RefreshFace;
        _engine.OnlinePlaybackFailed += OnEngineOnlinePlaybackFailed;
        _engine.HistoryRecorded += NotifyStateChanged;
        _engine.OnlineLyricFetcher = track =>
        {
            var service = OnlineServiceProvider?.Invoke();
            return service is null || !track.IsOnline
                ? Task.FromResult<string?>(null)
                : service.GetLyricAsync(MusicService.ToOnlineTrack(track));
        };
        SearchResultsBox.ItemsSource = _searchResults;
        DiscoverContainersBox.ItemsSource = _discoverContainers;
        DiscoverSongsBox.ItemsSource = _discoverSongs;
        PreviewMouseWheel += MusicCard_PreviewMouseWheel;
        RefreshOnlineAvailability();

        _changeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _changeTimer.Tick += (_, _) =>
        {
            _changeTimer.Stop();
            var previousTitle = State.Title;
            CommitTitle();
            NotifyStateChanged();
            if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
            {
                NotifyTitleChanged();
            }
        };

        _isSyncingVolume = true;
        VolumeSlider.Value = State.Volume;
        _isSyncingVolume = false;
        RebuildPlaylist();
        RefreshFace();
    }

    public MusicWidgetState State { get; }

    /// <summary>
    /// The online-music client, supplied by the coordinator after
    /// construction (the companion is a process-wide singleton). Null
    /// provider / null service = online features off, local playback only.
    /// </summary>
    public Func<MusicOnlineService?>? OnlineServiceProvider { get; set; }

    /// <summary>Companion health snapshot source, supplied by the coordinator.</summary>
    public Func<MusicCompanionSettingsInfo>? CompanionStatusProvider { get; set; }

    protected override System.Windows.Controls.TextBox? TitleEditorBox => TitleEditor;

    public override bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null)
    {
        var committed = WidgetTitleRules.CommitUniqueTitle(
            title,
            EditableWidgetTitleKind.Music,
            otherSameKindTitles ?? SameKindOtherTitles?.Invoke());
        var changed = !string.Equals(State.Title, committed, StringComparison.Ordinal);
        State.Title = committed;
        if (!string.Equals(TitleEditor.Text, committed, StringComparison.Ordinal))
        {
            _isSyncingTitle = true;
            try
            {
                TitleEditor.Text = committed;
            }
            finally
            {
                _isSyncingTitle = false;
            }
        }
        if (changed)
        {
            NotifyStateChanged();
            NotifyTitleChanged();
        }
        return changed;
    }

    protected override void CommitTitleEdit()
    {
        var previousTitle = State.Title;
        CommitNow();
        _isSyncingTitle = true;
        try
        {
            TitleEditor.Text = State.Title;
        }
        finally
        {
            _isSyncingTitle = false;
        }
        if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override void OnLockChanged(bool locked) => State.IsLocked = locked;

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        _inspectCts = null;
        _discoverCts?.Cancel();
        _discoverCts?.Dispose();
        _discoverCts = null;
        _warmCts?.Cancel();
        _warmCts?.Dispose();
        _warmCts = null;
        _engine.Changed -= RefreshFace;
        _engine.Dispose();
        _changeTimer.Stop();
        base.OnClosed(e);
    }

    public void CaptureState()
    {
        CommitTitle();
        CopyPlacementTo(State.Placement);
        State.CornerRadius = WidgetCornerRadius;
    }

    /// <summary>Sets the timed auto-hide delay (minutes, 0 disables) and persists it.</summary>
    public void SetAutoHideMinutes(int minutes)
    {
        if (State.AutoHideMinutes == minutes)
        {
            return;
        }
        State.AutoHideMinutes = minutes;
        NotifyStateChanged();
    }

    /// <summary>
    /// The settings page edits preferences (default folder, lyrics toggle)
    /// in place on the state; this repaints the card and persists.
    /// </summary>
    public void RefreshAfterExternalEdit()
    {
        RefreshFace();
        NotifyStateChanged();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => RequestHide();

    private void TitleEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && !_isSyncingTitle)
        {
            _changeTimer.Stop();
            _changeTimer.Start();
        }
    }

    private void CommitNow()
    {
        _changeTimer.Stop();
        CommitTitle();
        NotifyStateChanged();
    }

    private void CommitTitle() =>
        MusicService.CommitTitle(State, TitleEditor.Text, SameKindOtherTitles?.Invoke());

    // ------------------------------------------------------------------
    // Transport

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (State.Playlist.Count == 0)
        {
            return;
        }
        _engine.TogglePlayPause();
        RefreshFace();
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.PlayPrevious();
        NotifyStateChanged();
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.PlayNext(autoAdvance: false);
        NotifyStateChanged();
    }

    private void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        State.PlayMode = MusicService.NextMode(State.PlayMode);
        RefreshFace();
        NotifyStateChanged();
    }

    private void VolumeSlider_ValueChanged(
        object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingVolume || !IsLoaded)
        {
            return;
        }
        _engine.SetVolume(e.NewValue);
        NotifyStateChanged();
    }

    private void ProgressSlider_DragStarted(object sender, DragStartedEventArgs e) =>
        _isSeeking = true;

    private void ProgressSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isSeeking = false;
        var duration = _engine.Duration;
        if (duration > TimeSpan.Zero)
        {
            _engine.Seek(TimeSpan.FromSeconds(ProgressSlider.Value * duration.TotalSeconds));
        }
    }

    // ------------------------------------------------------------------
    // Playlist

    private void AddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Multiselect = true,
            Filter = "音频文件|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.wma;*.ogg;*.opus|所有文件|*.*",
            Title = "添加音乐文件"
        };
        if (!string.IsNullOrWhiteSpace(State.DefaultMusicFolder)
            && Directory.Exists(State.DefaultMusicFolder))
        {
            dialog.InitialDirectory = State.DefaultMusicFolder;
        }
        if (dialog.ShowDialog(this) == true)
        {
            AddPaths(dialog.FileNames);
        }
    }

    private void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFolderDialog
        {
            Title = "添加音乐文件夹（包含子文件夹）"
        };
        if (!string.IsNullOrWhiteSpace(State.DefaultMusicFolder)
            && Directory.Exists(State.DefaultMusicFolder))
        {
            dialog.InitialDirectory = State.DefaultMusicFolder;
        }
        if (dialog.ShowDialog(this) == true)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(
                    dialog.FolderName, "*.*", SearchOption.AllDirectories);
            }
            catch (Exception)
            {
                return;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            AddPaths(files);
        }
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var added = MusicService.AddTracks(State, paths);
        if (added == 0)
        {
            return;
        }
        _engine.OnPlaylistEdited();
        RebuildPlaylist();
        RefreshFace();
        NotifyStateChanged();
    }

    private void PlaylistBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        MusicPlayLog.Write("ui.dblclick", $"chain=playlist idx={PlaylistBox.SelectedIndex}");
        if (PlaylistBox.SelectedIndex >= 0)
        {
            _engine.PlayAt(PlaylistBox.SelectedIndex);
            NotifyStateChanged();
            // Online entries get the same bounded start guard as the
            // search/discovery double-click chain: a failed or stalled
            // open must switch source or say so, never stall silently.
            if (PlaylistBox.SelectedIndex < State.Playlist.Count
                && State.Playlist[PlaylistBox.SelectedIndex] is { IsOnline: true } entry)
            {
                _ = WatchOnlineStartAsync(MusicService.ToOnlineTrack(entry), switchAttemptsUsed: 0);
            }
        }
    }

    private void RemoveTrack_Click(object sender, RoutedEventArgs e)
    {
        var index = PlaylistBox.SelectedIndex;
        if (index < 0)
        {
            return;
        }
        var wasCurrent = index == State.CurrentTrackIndex;
        MusicService.RemoveTrackAt(State, index);
        if (wasCurrent)
        {
            // Stop alone keeps the deleted track loaded in the player;
            // a later play press would resurrect it (Codex review).
            _engine.StopAndClear();
        }
        _engine.OnPlaylistEdited();
        RebuildPlaylist();
        RefreshFace();
        NotifyStateChanged();
    }

    private void RebuildPlaylist()
    {
        PlaylistBox.Items.Clear();
        foreach (var track in State.Playlist)
        {
            PlaylistBox.Items.Add(string.IsNullOrWhiteSpace(track.Artist)
                ? track.Title
                : $"{track.Artist} - {track.Title}");
        }
        if (State.CurrentTrackIndex >= 0)
        {
            PlaylistBox.SelectedIndex = State.CurrentTrackIndex;
        }
    }

    // ------------------------------------------------------------------
    // Face

    private void RefreshFace()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshFace);
            return;
        }
        var track = _engine.CurrentTrack;
        MaybeWarmNextTrack(track);
        TrackTitleText.Text = track?.Title ?? "还没有音乐";
        TrackArtistText.Text = track is null
            ? "添加文件或选择文件夹开始"
            : string.IsNullOrWhiteSpace(track.Artist)
                // 单一事实源（final5）：歌手缺失时兜底显的平台名也必须
                // 与来源图标同口径——走 AttributedEntry 的归属来源，
                // 不许拿队列槽位里替身的原始 Source 另报一个平台。
                ? track.IsOnline ? MusicOnlineRules.SourceLabel(MusicService.AttributedEntry(track).Source) : track.Path
                : track.Artist;
        RefreshNowPlayingSourceIcon(track);
        PlayPauseButton.Content = _engine.IsPlaying ? "\uE769" : "\uE768";
        ModeButton.Content = MusicService.PlayModeLabel(State.PlayMode);

        var duration = _engine.Duration;
        var position = _engine.Position;
        PositionText.Text = MusicService.FormatTime(position);
        DurationText.Text = MusicService.FormatTime(duration);
        if (!_isSeeking)
        {
            ProgressSlider.Value = duration > TimeSpan.Zero
                ? position.TotalSeconds / duration.TotalSeconds
                : 0d;
        }

        RefreshLyrics(position);
        if (PlaylistBox.SelectedIndex != State.CurrentTrackIndex)
        {
            PlaylistBox.SelectedIndex = State.CurrentTrackIndex;
        }
        // Companion health moves on its own clock; re-check availability
        // at a slow cadence piggybacked on the face refresh (no new timer).
        if (DateTime.UtcNow - _lastAvailabilityCheckUtc > TimeSpan.FromSeconds(4))
        {
            _lastAvailabilityCheckUtc = DateTime.UtcNow;
            RefreshOnlineAvailability();
        }
    }

    /// <summary>
    /// 第九条（2026-12-02 主人令）：正在播放区的来源图标。刷新时机与
    /// 歌名/歌手完全同链——RefreshFace 由引擎 Changed 驱动，切歌即
    /// 跟随更新，不另拉定时器。解析与歌曲行同一套（MusicSourceIcons）：
    /// 在线曲目显来源官标；换源替身实播时按点选的原条目显（与历史
    /// 记录同一归属口径，MusicService.AttributedEntry）；本地曲目显
    /// 本地来源图标；无曲目时整块隐藏。图标 16×16（略小于歌曲行
    /// 18×18），位于歌名左侧、与标题文字居中成组，标题不缩水、
    /// 不重叠。
    /// </summary>
    private void RefreshNowPlayingSourceIcon(MusicTrackState? track)
    {
        if (track is null)
        {
            NowPlayingSourceIcon.Visibility = Visibility.Collapsed;
            return;
        }
        var attributed = MusicService.AttributedEntry(track);
        var sourceKey = attributed.IsOnline
            ? attributed.Source
            : MusicOnlineRules.LocalSource;
        var label = MusicOnlineRules.SourceLabel(sourceKey);
        NowPlayingSourceIcon.Visibility = Visibility.Visible;
        NowPlayingSourceIcon.ToolTip = label;
        AutomationProperties.SetName(NowPlayingSourceIcon, label);
        var image = MusicSourceIcons.ImageFor(sourceKey);
        NowPlayingSourceImage.Source = image;
        NowPlayingSourceImage.Visibility = image is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        NowPlayingSourcePath.Data = MusicSourceIcons.GeometryFor(sourceKey);
        NowPlayingSourcePath.Fill = MusicSourceIcons.BrushFor(sourceKey);
        NowPlayingSourcePath.Visibility = image is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------
    // Online search & playback (companion-backed)

    /// <summary>One song row: song / artist / source icon (platform name only in tooltip + UIA name) / quality badge.</summary>
    private sealed class OnlineResultRow : INotifyPropertyChanged
    {
        private string _qualityLabel = string.Empty;

        public OnlineResultRow(MusicOnlineTrack track)
        {
            Track = track;
            Title = track.Name;
            Artist = track.Artist;
            Source = track.Source;
            SourceLabel = MusicOnlineRules.SourceLabel(track.Source);
            SourceIconImage = MusicSourceIcons.ImageFor(track.Source);
            SourceIconGeometry = MusicSourceIcons.GeometryFor(track.Source);
            SourceIconBrush = MusicSourceIcons.BrushFor(track.Source);
        }

        public MusicOnlineTrack Track { get; }
        public string Title { get; }
        public string Artist { get; }
        public string Source { get; }

        /// <summary>平台全名：不再作行内文字，只供图标 ToolTip 与 UIA 名。</summary>
        public string SourceLabel { get; }

        /// <summary>来源平台官方图标原图（资源缺失时为 null，行模板落回下方矢量兜底）。</summary>
        public ImageSource? SourceIconImage { get; }

        /// <summary>来源平台图标矢量兜底（几何＋品牌色，映射见 MusicSourceIcons）。</summary>
        public Geometry SourceIconGeometry { get; }
        public Brush SourceIconBrush { get; }

        /// <summary>
        /// Filled from InspectAsync only (preview_only → 「试听」, a real
        /// bitrate → that bitrate). Stays empty while unknown — the UI
        /// never invents a quality figure.
        /// </summary>
        public string QualityLabel
        {
            get => _qualityLabel;
            set
            {
                if (!string.Equals(_qualityLabel, value, StringComparison.Ordinal))
                {
                    _qualityLabel = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QualityLabel)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>One discovery container row: a chart or a recommended playlist.</summary>
    private sealed class DiscoverContainerRow
    {
        public DiscoverContainerRow(MusicToplistCard card)
        {
            Toplist = card;
            Source = card.Source;
            Title = card.Name;
            SourceLabel = MusicOnlineRules.SourceLabel(card.Source);
            Subtitle = JoinParts(card.UpdateFrequency, TrackCountText(card.TrackCount));
        }

        public DiscoverContainerRow(MusicPlaylistCard card)
        {
            Playlist = card;
            Source = card.Source;
            Title = card.Name;
            SourceLabel = MusicOnlineRules.SourceLabel(card.Source);
            Subtitle = JoinParts(card.Creator, TrackCountText(card.TrackCount));
        }

        public MusicToplistCard? Toplist { get; }
        public MusicPlaylistCard? Playlist { get; }
        public string Source { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public string SourceLabel { get; }

        private static string TrackCountText(int count) => count > 0 ? $"{count} 首" : string.Empty;

        private static string JoinParts(params string[] parts) =>
            string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private bool IsOnlineAvailable()
    {
        var service = OnlineServiceProvider?.Invoke();
        if (service is null || !service.Settings.OnlineEnabled)
        {
            return false;
        }
        var info = CompanionStatusProvider?.Invoke();
        return info is { Deployed: true, Healthy: true };
    }

    /// <summary>
    /// Re-evaluates whether online search can be offered right now. When
    /// the companion is not deployed / not healthy, or the online master
    /// switch is off, the search row disables itself with a plain note
    /// and the local player below it is completely untouched.
    /// </summary>
    public void RefreshOnlineAvailability()
    {
        if (_closed)
        {
            return;
        }
        var available = IsOnlineAvailable();
        _onlineAvailable = available;
        SearchBox.IsEnabled = available;
        SearchButton.IsEnabled = available;
        DiscoverToplistsButton.IsEnabled = available;
        DiscoverPlaylistsButton.IsEnabled = available;
        DiscoverMineButton.IsEnabled = available;
        if (!available)
        {
            SetSearchStatus("在线引擎未运行，仅本地播放");
        }
        else if (!_showingResults)
        {
            SetSearchStatus(null);
        }
    }

    private void SetSearchStatus(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            SearchStatusText.Text = string.Empty;
            SearchStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            SearchStatusText.Text = text;
            SearchStatusText.Visibility = Visibility.Visible;
        }
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => StartSearch();

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            StartSearch();
        }
    }

    private async void StartSearch()
    {
        var service = OnlineServiceProvider?.Invoke();
        var query = SearchBox.Text.Trim();
        if (service is null || query.Length == 0 || !_onlineAvailable)
        {
            return;
        }
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        _inspectCts = new CancellationTokenSource();
        var searchToken = _searchCts.Token;
        var inspectToken = _inspectCts.Token;
        var generation = ++_searchGeneration;
        _searchCompleted = false;

        _searchResults.Clear();
        _failedSearchSources.Clear();
        ShowResultsView();
        var wheelFlight = BeginLoadInFlight();
        UpdateSearchingStatus(done: false);
        try
        {
            await service.SearchAsync(
                query,
                (_, delta) => Dispatcher.BeginInvoke(() =>
                {
                    if (_closed || searchToken.IsCancellationRequested || generation != _searchGeneration)
                    {
                        return;
                    }
                    // The merged list is grouped by source order, so a
                    // batch lands at its group position, not at the
                    // tail: displaced lower-priority duplicates leave
                    // first, then insertions go in ascending (their
                    // indices are positions in the merged list, which
                    // this collection mirrors delta by delta).
                    foreach (var removed in delta.Removed)
                    {
                        for (var i = _searchResults.Count - 1; i >= 0; i--)
                        {
                            if (_searchResults[i].Track.Equals(removed))
                            {
                                _searchResults.RemoveAt(i);
                                break;
                            }
                        }
                    }
                    foreach (var insertion in delta.Insertions)
                    {
                        var index = Math.Min(insertion.Index, _searchResults.Count);
                        _searchResults.Insert(index, new OnlineResultRow(insertion.Track));
                    }
                    UpdateSearchingStatus(done: _searchCompleted);
                    FlushPendingWheel();
                }),
                (source, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (_closed || searchToken.IsCancellationRequested || generation != _searchGeneration)
                    {
                        return;
                    }
                    _failedSearchSources.Add(MusicOnlineRules.SourceLabel(source));
                    UpdateSearchingStatus(done: _searchCompleted);
                }),
                searchToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_closed || searchToken.IsCancellationRequested)
        {
            return;
        }
        _searchCompleted = true;
        UpdateSearchingStatus(done: true);
        EndLoadInFlight(wheelFlight);
        _ = FillQualityBadgesAsync(service, _searchResults.ToList(), inspectToken);
    }

    private void UpdateSearchingStatus(bool done)
    {
        // Once this search completed, the status line is locked to the
        // completion wording until the next StartSearch clears the flag:
        // a late per-source callback can refresh the final count/failure
        // note but can never resurrect the "searching" wording.
        if (_searchCompleted)
        {
            done = true;
        }
        var failedNote = _failedSearchSources.Count == 0
            ? string.Empty
            : $" · {string.Join("、", _failedSearchSources)} 无响应";
        SetSearchStatus(done
            ? _searchResults.Count == 0
                ? $"没有搜到结果{failedNote}"
                : $"共 {_searchResults.Count} 首（双击播放）{failedNote}"
            : $"搜索中…（已到 {_searchResults.Count} 首）{failedNote}");
    }

    /// <summary>
    /// Fills the quality badges one row at a time from InspectAsync, in
    /// arrival order. Best-effort background work: a row whose inspect
    /// fails or answers nothing keeps an empty badge (source name only).
    /// </summary>
    private async Task FillQualityBadgesAsync(
        MusicOnlineService service, IReadOnlyList<OnlineResultRow> rows, CancellationToken token)
    {
        foreach (var row in rows)
        {
            if (_closed || token.IsCancellationRequested)
            {
                return;
            }
            MusicInspectResult? result;
            try
            {
                result = await service.InspectAsync(row.Track, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (result is not null)
            {
                row.QualityLabel = QualityLabelOf(result);
            }
        }
    }

    private static string QualityLabelOf(MusicInspectResult result) =>
        result.PreviewOnly
            ? "试听"
            : !string.IsNullOrWhiteSpace(result.Bitrate)
                ? result.Bitrate!
                : string.Empty;

    private void ShowResultsView()
    {
        _viewBackStack.Clear();
        _viewBackStack.Add(MusicCardView.Playlist);
        ShowView(MusicCardView.SearchResults);
    }

    /// <summary>
    /// Switches the list area to one view of the stack. Exactly one
    /// list is visible at a time; the back button shows whenever the
    /// current view is not the playlist root.
    /// </summary>
    private void ShowView(MusicCardView view)
    {
        // A new view generation starts here: any wheel buffered for
        // the previous view is discarded (it must never land in the
        // view that replaced it), and wheels from this instant until
        // the new view's content lands buffer under the new
        // generation (F3).
        _viewGeneration++;
        _pendingWheelDelta = 0;
        _pendingFlushRetries = 0;
        _loadInFlightGeneration = 0;
        _view = view;
        _showingResults = view != MusicCardView.Playlist;
        PlaylistBox.Visibility = view == MusicCardView.Playlist ? Visibility.Visible : Visibility.Collapsed;
        SearchResultsBox.Visibility = view == MusicCardView.SearchResults ? Visibility.Visible : Visibility.Collapsed;
        DiscoverContainersBox.Visibility = view == MusicCardView.DiscoverContainers ? Visibility.Visible : Visibility.Collapsed;
        DiscoverSongsBox.Visibility = view == MusicCardView.DiscoverSongs ? Visibility.Visible : Visibility.Collapsed;
        MineFilterPanel.Visibility = view == MusicCardView.DiscoverContainers
            && _discoverKind == DiscoverKind.Mine
            && _mineFilterSources.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        BackToPlaylistButton.Visibility = view == MusicCardView.Playlist ? Visibility.Collapsed : Visibility.Visible;
        BackToPlaylistButton.Content =
            _viewBackStack.Count > 0 && _viewBackStack[^1] == MusicCardView.Playlist ? "返回列表" : "返回";
        ListHeaderText.Text = view switch
        {
            MusicCardView.SearchResults => "搜索结果（双击播放）",
            MusicCardView.DiscoverContainers => _discoverKind switch
            {
                DiscoverKind.Toplists => "排行榜",
                DiscoverKind.Playlists => "推荐歌单",
                _ => "我的歌单"
            },
            MusicCardView.DiscoverSongs => $"{_discoverContainerTitle}（双击播放）",
            _ => "播放列表（双击播放，右键移除）"
        };
    }

    // ------------------------------------------------------------------
    // Wheel fallback (scrollbar/wheel fix F2/F3, 2026-12-02; delivery
    // reworked after supp-verify): the lyric, progress and transport
    // areas have no ScrollViewer ancestor, so a wheel event there
    // bubbles to the window and dies. This preview handler forwards
    // any wheel the card did not otherwise handle to the currently
    // visible list, chosen by view state.
    //
    // F2 root cause (measured: forwarded scroll = exactly 3x the
    // list's own baseline): the first version converted delta to
    // LINES via WheelScrollMath with SystemParameters.WheelScrollLines
    // (3 on the test machine) and then called LineDown() that many
    // times per notch — applying the system wheel-line multiplier on
    // top of the amount the list's own wheel handling produces for
    // the same physical notch. The rework delivers the ORIGINAL delta
    // exactly ONCE as a fresh MouseWheel routed event raised on the
    // target ScrollViewer (WheelScrollMath.PlanForward pins this:
    // one delivery, delta unscaled), so the target's native handling
    // — the identical code path as wheeling over the list itself —
    // decides the amount. There is no second mechanism left to stack.
    //
    // F3 root cause, round two (supp2: wheel 13 ms after clicking
    // 排行榜, offsets still 0 at +500/+1500/+3500 ms after landing,
    // while the same point scrolled at rest). Two stacked defects in
    // the first buffer version:
    //  (a) STORING never happened for the actual event shape: at
    //      +13 ms the incoming view is already the visible one, so
    //      the wheel's source sits INSIDE its (still empty)
    //      ScrollViewer — and the old guard treated every
    //      in-scroller source as "its scroller owns the wheel" and
    //      excluded it from buffering. The empty scroller owned
    //      nothing; the wheel died on the spot.
    //  (b) EXPIRY raced the fetch: the buffer died after 2 s, but a
    //      discover fetch (565 KB toplist page) can run for seconds,
    //      so even a stored delta was discarded before its content
    //      existed — and the landing flush additionally required
    //      ScrollableHeight > 0 at the exact call moment, before
    //      layout had settled after the items were added.
    // The rework (decisions in WheelScrollMath.PlanAction /
    // ShouldFlushBuffer / ShouldDiscardBuffer, smoke-pinned): any
    // unconsumed wheel during the switch/load window is buffered —
    // including one sourced inside the current view's own not-yet-
    // scrollable scroller; the search box area stays excluded. The
    // buffer is scoped to the view generation (ShowView bumps it and
    // drops the old view's buffer): it lives until the content lands
    // or the next switch, with no clock expiry. FlushPendingWheel is
    // called by every load completion and retries at Render priority
    // while layout settles.
    //
    // F3 root cause, round three (supp3: wheel 12/17 ms after
    // clicking 排行榜, containers landed ~141/145 ms, offsets still
    // 0 at +500/+1500/+3500 ms; the same point scrolled at rest).
    // The STORE ring held this time — PlanAction returns Buffer for
    // exactly that event shape. The FLUSH ring broke, twice over:
    //  (a) BUDGET BURNED BEFORE LANDING: BufferWheelDelta queues a
    //      Render-priority flush immediately, and every failed
    //      attempt re-queued with NO throttling, incrementing
    //      _pendingFlushRetries toward the 600 cap. Render-priority
    //      dispatcher cycles spin as fast as the UI thread pumps
    //      them, so the whole budget was gone in a small fraction of
    //      the ~141 ms fetch window (a multi-second fetch fares no
    //      better — the budget dies in its first instants).
    //  (b) THE LANDING CALL ITSELF COULD NOT SUCCEED, AND HAD NO
    //      WAY BACK: the load completions called FlushPendingWheel
    //      synchronously right after adding the items, before any
    //      layout pass had run, so ScrollableHeight was still 0 and
    //      ShouldFlushBuffer was false at that exact moment — and
    //      the only recovery, the Render requeue, is gated by the
    //      same exhausted retry counter. (The old comment claimed
    //      load completions were "not bounded by the retry count";
    //      the code had no such exemption.) The delta stayed
    //      buffered forever: offsets 0 at every later probe.
    // The raise mechanism itself is exonerated: the identical
    // RaiseEvent on the target ScrollViewer is the F2/F1 delivery
    // verified at exactly 1.0x baseline at rest (supp3 §3/§4).
    //
    // Round four — IN-FLIGHT REPLAY: a load marks its view
    // generation in flight (BeginLoadInFlight, in the load's
    // synchronous prologue right after ShowView; the click handler
    // and ShowView run on this same UI thread before the first
    // await, so no wheel can slip between the click and the flag).
    // While in flight, PlanAction accounts EVERY wheel reaching the
    // card into the generation buffer (search box excluded) and
    // nothing is delivered live — the F2 instant path (and the F1
    // pass-down) only run when NOT in flight, so the two can never
    // stack. Flush attempts during the flight are pure no-ops: no
    // requeue, no budget spent. The load completion ends the flight
    // (EndLoadInFlight, generation-scoped so a superseded load can
    // never end its successor's flight), resets the retry budget,
    // and drives the replay: once layout settles and the target can
    // scroll, the buffered delta is delivered exactly once through
    // the same single RaiseEvent — but only while the pointer is
    // over the target list area; if it has moved away, the delta is
    // dropped instead of scrolling a list nobody is looking at.
    private int _pendingWheelDelta;
    private int _pendingWheelGeneration;
    private int _viewGeneration;
    private bool _pendingFlushQueued;
    private int _pendingFlushRetries;
    private int _loadInFlightGeneration;

    /// <summary>
    /// True while a search/discover load for the CURRENT view
    /// generation has started and its content has not landed yet.
    /// ShowView clears the mark (a bare view switch has no load),
    /// each load sets it for its own generation right after its
    /// ShowView, and only that load's completion clears it.
    /// </summary>
    private bool LoadInFlight =>
        _loadInFlightGeneration != 0 && _loadInFlightGeneration == _viewGeneration;

    /// <summary>
    /// Marks the current view generation as loading. Returns the
    /// generation so the load's completion can end exactly its own
    /// flight (see <see cref="EndLoadInFlight"/>).
    /// </summary>
    private int BeginLoadInFlight()
    {
        _loadInFlightGeneration = _viewGeneration;
        return _viewGeneration;
    }

    /// <summary>
    /// Ends the flight begun by <see cref="BeginLoadInFlight"/> and
    /// drives the in-flight replay. Generation-scoped: when a newer
    /// load has superseded this one, its flight mark belongs to the
    /// successor and this call does nothing. The retry budget is
    /// reset here — retries are only ever spent AFTER landing, while
    /// layout settles, never during the flight.
    /// </summary>
    private void EndLoadInFlight(int flightGeneration)
    {
        if (_loadInFlightGeneration != flightGeneration)
        {
            return;
        }
        _loadInFlightGeneration = 0;
        _pendingFlushRetries = 0;
        FlushPendingWheel();
    }

    private void MusicCard_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        var currentScroller = FindDescendant<ScrollViewer>(CurrentViewListBox());
        var ancestorScroller = FindAncestor<ScrollViewer>(source);
        var inCurrentScroller = ancestorScroller is not null
            && ReferenceEquals(ancestorScroller, currentScroller);
        var action = WheelScrollMath.PlanAction(
            e.Delta,
            e.Handled,
            sourceInSearchBox: IsDescendantOf(source, SearchBox),
            sourceInCurrentListScroller: inCurrentScroller,
            sourceInOtherScroller: ancestorScroller is not null && !inCurrentScroller,
            targetScrollable: currentScroller is not null && currentScroller.ScrollableHeight > 0,
            loadInFlight: LoadInFlight);
        switch (action)
        {
            case WheelEventAction.Forward:
                DeliverWheel(currentScroller!, e, e.Delta);
                e.Handled = true;
                break;
            case WheelEventAction.Buffer:
                BufferWheelDelta(e.Delta);
                e.Handled = true;
                break;
        }
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor))
            {
                return true;
            }
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>
    /// The single delivery mechanism: raises ONE MouseWheel routed
    /// event, carrying the original delta, on the target ScrollViewer,
    /// whose own class handling scrolls it by the baseline amount.
    /// </summary>
    private static void DeliverWheel(ScrollViewer scroller, MouseWheelEventArgs original, int delta)
    {
        scroller.RaiseEvent(new MouseWheelEventArgs(original.MouseDevice, original.Timestamp, delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = scroller
        });
    }

    /// <summary>
    /// F1 pass-down entry, called IN-PROCESS by the spectrum window's
    /// wheel hook when this card is the window under the spectrum at
    /// the wheel point (supp2 residual two: the PostMessage version
    /// never scrolled — see InformationWidgetWindow for the why).
    /// Delivers the delta exactly once through the same single
    /// delivery the card's own F2 fallback uses (verified at exactly
    /// 1.0x baseline in supp2 §4); when the current view cannot scroll
    /// yet (switch / load in flight) the delta joins the F3 buffer
    /// instead of dying. Returns false only for a zero delta.
    /// </summary>
    public bool TryScrollByWheelDelta(int delta)
    {
        if (delta == 0)
        {
            return false;
        }
        if (!Dispatcher.CheckAccess())
        {
            // All card windows live on the app's one UI thread, so this
            // is a safety net, not the expected path.
            _ = Dispatcher.BeginInvoke(new Action(() => TryScrollByWheelDelta(delta)));
            return true;
        }
        if (LoadInFlight)
        {
            // In-flight accounting takes priority over the instant
            // delivery (the guard that keeps F1/F2 and the replay
            // from ever stacking): the delta joins the generation
            // buffer and is replayed once when the content lands.
            BufferWheelDelta(delta);
            return true;
        }
        var scroller = FindDescendant<ScrollViewer>(CurrentViewListBox());
        if (scroller is not null && scroller.ScrollableHeight > 0)
        {
            scroller.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = scroller
            });
            return true;
        }
        BufferWheelDelta(delta);
        return true;
    }

    /// <summary>
    /// Double-click delivered in-process by an overlapping overlay
    /// window (the audio spectrum card's pass-down hook, supp6): the
    /// spectrum window covers part of this card and swallows the
    /// physical double-click before it can become a MouseDoubleClick
    /// here — the click that never arrived is what wedged online
    /// playback start (the start guard was never called at all).
    /// Hit-tests this card's own visual tree at the screen point and,
    /// when a list row is hit, runs exactly the chain the native
    /// double-click handlers run. Returns false when the point hits
    /// no row (the overlay keeps the event, as before).
    /// </summary>
    public bool TryHandleExternalDoubleClick(int screenX, int screenY)
    {
        if (!Dispatcher.CheckAccess())
        {
            // All card windows live on the app's one UI thread, so this
            // is a safety net, not the expected path.
            _ = Dispatcher.BeginInvoke(new Action(() => TryHandleExternalDoubleClick(screenX, screenY)));
            return true;
        }
        if (_closed || !IsVisible)
        {
            return false;
        }
        // Hit-test each playable list directly instead of the window:
        // a window-level hit test stops at the card's own overlay
        // surfaces (drag/selection layers above the lists), whose
        // ancestor chain never reaches a ListBoxItem — the first
        // supp6 forward build reported "no-row" for a point squarely
        // on row 0 for exactly that reason. InputHitTest on the list
        // itself only walks that list's subtree.
        var screenPoint = new System.Windows.Point(screenX, screenY);
        ListBox? listBox = null;
        ListBoxItem? item = null;
        foreach (var candidate in new[] { SearchResultsBox, DiscoverSongsBox, PlaylistBox })
        {
            if (candidate.Visibility != Visibility.Visible)
            {
                continue;
            }
            var local = candidate.PointFromScreen(screenPoint);
            if (local.X < 0 || local.Y < 0
                || local.X > candidate.ActualWidth || local.Y > candidate.ActualHeight)
            {
                continue;
            }
            var hitItem = FindAncestor<ListBoxItem>(candidate.InputHitTest(local) as DependencyObject);
            if (hitItem is not null)
            {
                listBox = candidate;
                item = hitItem;
                break;
            }
        }
        if (item is null || listBox is null)
        {
            MusicPlayLog.Write("ui.dblclick.forward-miss", $"screen=({screenX},{screenY}) no-row");
            return false;
        }
        if (ReferenceEquals(listBox, SearchResultsBox) && item.DataContext is OnlineResultRow searchRow)
        {
            SearchResultsBox.SelectedItem = searchRow;
            MusicPlayLog.Write("ui.dblclick.forwarded",
                $"chain=search {MusicPlayLog.Describe(searchRow.Track.Source, searchRow.Track.Id, searchRow.Track.Name)}");
            _ = PlayOnlineRowAsync(searchRow);
            return true;
        }
        if (ReferenceEquals(listBox, DiscoverSongsBox) && item.DataContext is OnlineResultRow discoverRow)
        {
            DiscoverSongsBox.SelectedItem = discoverRow;
            MusicPlayLog.Write("ui.dblclick.forwarded",
                $"chain=discover {MusicPlayLog.Describe(discoverRow.Track.Source, discoverRow.Track.Id, discoverRow.Track.Name)}");
            _ = PlayOnlineRowAsync(discoverRow);
            return true;
        }
        if (ReferenceEquals(listBox, PlaylistBox))
        {
            var index = PlaylistBox.ItemContainerGenerator.IndexFromContainer(item);
            if (index < 0)
            {
                return false;
            }
            PlaylistBox.SelectedIndex = index;
            MusicPlayLog.Write("ui.dblclick.forwarded", $"chain=playlist idx={index}");
            _engine.PlayAt(index);
            NotifyStateChanged();
            if (index < State.Playlist.Count && State.Playlist[index] is { IsOnline: true } entry)
            {
                _ = WatchOnlineStartAsync(MusicService.ToOnlineTrack(entry), switchAttemptsUsed: 0);
            }
            return true;
        }
        MusicPlayLog.Write("ui.dblclick.forward-miss", $"screen=({screenX},{screenY}) list-not-playable");
        return false;
    }

    private void BufferWheelDelta(int delta)
    {
        if (WheelScrollMath.ShouldDiscardBuffer(_pendingWheelGeneration, _viewGeneration))
        {
            // Left over from a view that has been switched away from
            // (ShowView normally clears it first; this is the guard).
            _pendingWheelDelta = 0;
        }
        _pendingWheelDelta += delta;
        _pendingWheelGeneration = _viewGeneration;
        _pendingFlushRetries = 0;
        QueuePendingWheelFlush();
    }

    private void QueuePendingWheelFlush()
    {
        if (_pendingFlushQueued)
        {
            return;
        }
        _pendingFlushQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _pendingFlushQueued = false;
            FlushPendingWheel();
        }));
    }

    /// <summary>
    /// Delivers any buffered wheel delta to the current view's list,
    /// exactly once, when that list can actually scroll. Driven by
    /// the load completion ending the flight (EndLoadInFlight) and
    /// by Render-priority retries AFTER landing, while layout
    /// settles. During the flight this is a pure no-op — no requeue,
    /// no retry budget spent (the round-3 defect: unthrottled Render
    /// retries burned the whole budget before landing, and the
    /// landing call, made before layout had settled, had no requeue
    /// left and stranded the delta). At landing, if the pointer is
    /// no longer over the target list area the delta is dropped
    /// rather than replayed (WheelScrollMath.ShouldDropBuffer).
    /// </summary>
    private void FlushPendingWheel()
    {
        if (_pendingWheelDelta == 0)
        {
            return;
        }
        if (WheelScrollMath.ShouldDiscardBuffer(_pendingWheelGeneration, _viewGeneration))
        {
            _pendingWheelDelta = 0;
            return;
        }
        if (LoadInFlight)
        {
            // Accounted, waiting for the landing: the load completion
            // ends the flight and calls back in. Deliberately no
            // requeue here — nothing about the target can change
            // until the content lands.
            return;
        }
        var listBox = CurrentViewListBox();
        var scroller = FindDescendant<ScrollViewer>(listBox);
        var scrollable = scroller is not null && scroller.ScrollableHeight > 0;
        var pointerOver = PointerOverElement(listBox);
        if (WheelScrollMath.ShouldDropBuffer(
                _pendingWheelDelta, _pendingWheelGeneration, _viewGeneration,
                scrollable, loadInFlight: false, pointerOver))
        {
            _pendingWheelDelta = 0;
            _pendingFlushRetries = 0;
            return;
        }
        if (!WheelScrollMath.ShouldFlushBuffer(
                _pendingWheelDelta, _pendingWheelGeneration, _viewGeneration,
                scrollable, loadInFlight: false, pointerOver))
        {
            if (_pendingFlushRetries < 600)
            {
                _pendingFlushRetries++;
                QueuePendingWheelFlush();
            }
            return;
        }
        var delta = _pendingWheelDelta;
        _pendingWheelDelta = 0;
        _pendingFlushRetries = 0;
        scroller!.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = scroller
        });
    }

    /// <summary>
    /// Whether the user's pointer currently sits over the given
    /// element's bounds — the replay gate: an in-flight wheel is
    /// replayed only into the list area it was aimed at.
    /// </summary>
    private static bool PointerOverElement(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }
        var point = Mouse.GetPosition(element);
        return point.X >= 0 && point.Y >= 0
            && point.X <= element.ActualWidth && point.Y <= element.ActualHeight;
    }

    private ListBox CurrentViewListBox() => _view switch
    {
        MusicCardView.SearchResults => SearchResultsBox,
        MusicCardView.DiscoverContainers => DiscoverContainersBox,
        MusicCardView.DiscoverSongs => DiscoverSongsBox,
        _ => PlaylistBox
    };

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
        {
            return null;
        }
        if (root is T match)
        {
            return match;
        }
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindDescendant<T>(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    private void BackToPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewBackStack.Count == 0)
        {
            ShowView(MusicCardView.Playlist);
            return;
        }
        var previous = _viewBackStack[^1];
        _viewBackStack.RemoveAt(_viewBackStack.Count - 1);
        ShowView(previous);
        if (previous == MusicCardView.Playlist && _onlineAvailable)
        {
            SetSearchStatus(null);
        }
    }

    private async void SearchResultsBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        MusicPlayLog.Write("ui.dblclick",
            $"chain=search selected={(SearchResultsBox.SelectedItem is OnlineResultRow r0 ? MusicPlayLog.Describe(r0.Track.Source, r0.Track.Id, r0.Track.Name) : "none")}");
        if (SearchResultsBox.SelectedItem is OnlineResultRow row)
        {
            await PlayOnlineRowAsync(row);
        }
    }

    // ------------------------------------------------------------------
    // Discovery (P2): charts / recommended playlists as containers,
    // their songs as ordinary online rows (same double-click playback
    // as search results). The container pages are single responses,
    // so a view fills in one go — a loading line covers the wait, a
    // small failure line covers a miss.

    private void DiscoverHistoryButton_Click(object sender, RoutedEventArgs e) =>
        LoadHistoryView();

    /// <summary>
    /// 「历史播放」: the card's own play history (State.PlayHistory,
    /// most recent first) shown in the same song-row list as discovery
    /// songs. It is local state, so it works with the companion down
    /// and fills synchronously — no fetch, no loading line. The rows
    /// are display wrappers; the real entries ride in
    /// <see cref="_historyViewEntries"/> (same order) because local
    /// entries have no companion track to wrap.
    /// </summary>
    private void LoadHistoryView()
    {
        _discoverCts?.Cancel();
        _discoverCts?.Dispose();
        _discoverCts = new CancellationTokenSource();
        _discoverGeneration++;

        _discoverKind = DiscoverKind.History;
        _discoverContainerTitle = "历史播放";
        _discoverContainers.Clear();
        _discoverSongs.Clear();
        _mineAllContainers.Clear();
        _mineFilterSources = [];
        _mineFilter = null;
        MineFilterPanel.Children.Clear();
        _historyViewEntries.Clear();
        foreach (var entry in State.PlayHistory)
        {
            _historyViewEntries.Add(entry);
            _discoverSongs.Add(new OnlineResultRow(HistoryRowTrack(entry)));
        }
        _viewBackStack.Clear();
        _viewBackStack.Add(MusicCardView.Playlist);
        ShowView(MusicCardView.DiscoverSongs);
        SetSearchStatus(_discoverSongs.Count == 0
            ? "还没有播放记录"
            : $"共 {_discoverSongs.Count} 首（双击播放）");
    }

    /// <summary>The display track for one history row: online entries rebuild their companion track; local entries wear the 本地库 badge.</summary>
    /// <remarks>
    /// 单一事实源（final5，主人 2026-12-02 令「同一首歌图标和来源在
    /// 任何地方都必须一致」）：历史行与其它任何面一样，先经
    /// MusicService.AttributedEntry 取归属条目，再从归属条目的唯一
    /// 来源字段（Source）走 OnlineResultRow → MusicSourceIcons 同一条
    /// 图标解析路径。不许在此按 URL/索引另行推断来源。
    /// </remarks>
    private static MusicOnlineTrack HistoryRowTrack(MusicTrackState entry)
    {
        var attributed = MusicService.AttributedEntry(entry);
        return attributed.IsOnline
            ? MusicService.ToOnlineTrack(attributed)
            : new MusicOnlineTrack(
                attributed.Path, MusicOnlineRules.LocalSource, attributed.Title, attributed.Artist,
                string.Empty, string.Empty, string.Empty, 0, string.Empty);
    }

    /// <summary>
    /// Double-click in the history list: the history list itself
    /// becomes the play queue (a snapshot of clones, so later history
    /// updates never disturb the playing queue) and the clicked entry
    /// starts — the same scope rule as every other list on the card.
    /// Online entries started this way get the engine failure hook's
    /// switch-source watch exactly like playlist-started ones.
    /// </summary>
    private void PlayHistoryRow(OnlineResultRow row)
    {
        var offset = _discoverSongs.IndexOf(row);
        if (offset < 0 || offset >= _historyViewEntries.Count)
        {
            return;
        }
        State.Playlist = _historyViewEntries.Select(MusicService.CloneTrackState).ToList();
        State.CurrentTrackIndex = offset;
        MusicPlayLog.Write("playhistory.play",
            $"offset={offset} queue={State.Playlist.Count} " +
            MusicPlayLog.Describe(row.Track.Source, row.Track.Id, row.Track.Name));
        RebuildPlaylist();
        _engine.PlayAt(offset);
        NotifyStateChanged();
        SetSearchStatus($"正在播放：《{row.Title}》");
    }

    private void DiscoverToplistsButton_Click(object sender, RoutedEventArgs e) =>
        _ = LoadDiscoverContainersAsync(DiscoverKind.Toplists);

    private void DiscoverPlaylistsButton_Click(object sender, RoutedEventArgs e) =>
        _ = LoadDiscoverContainersAsync(DiscoverKind.Playlists);

    private void DiscoverMineButton_Click(object sender, RoutedEventArgs e) =>
        _ = LoadDiscoverContainersAsync(DiscoverKind.Mine);

    private async Task LoadDiscoverContainersAsync(DiscoverKind kind)
    {
        var service = OnlineServiceProvider?.Invoke();
        if (service is null || !_onlineAvailable)
        {
            SetSearchStatus("在线引擎未运行，仅本地播放");
            return;
        }
        _discoverCts?.Cancel();
        _discoverCts?.Dispose();
        _discoverCts = new CancellationTokenSource();
        var token = _discoverCts.Token;
        var generation = ++_discoverGeneration;

        _discoverKind = kind;
        _discoverContainers.Clear();
        _discoverSongs.Clear();
        _mineAllContainers.Clear();
        _mineFilterSources = [];
        _mineFilter = null;
        MineFilterPanel.Children.Clear();
        _viewBackStack.Clear();
        _viewBackStack.Add(MusicCardView.Playlist);
        ShowView(MusicCardView.DiscoverContainers);
        var wheelFlight = BeginLoadInFlight();
        SetSearchStatus(kind switch
        {
            DiscoverKind.Toplists => "正在拉取排行榜…",
            DiscoverKind.Playlists => "正在拉取推荐歌单…",
            _ => "正在拉取我的歌单…"
        });
        try
        {
            switch (kind)
            {
                case DiscoverKind.Toplists:
                    foreach (var card in await service.FetchToplistsAsync(token))
                    {
                        _discoverContainers.Add(new DiscoverContainerRow(card));
                    }
                    break;
                case DiscoverKind.Playlists:
                    foreach (var card in await service.FetchPlaylistsAsync(token))
                    {
                        _discoverContainers.Add(new DiscoverContainerRow(card));
                    }
                    break;
                default:
                    await LoadMyPlaylistsAsync(service, token);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // A failed fetch ends this load's flight too, and its
            // accounted wheel is dropped (nothing landed to replay
            // into); the exception then propagates exactly as before.
            if (_loadInFlightGeneration == wheelFlight)
            {
                _loadInFlightGeneration = 0;
            }
            _pendingWheelDelta = 0;
            throw;
        }
        if (_closed || token.IsCancellationRequested || generation != _discoverGeneration)
        {
            return;
        }
        if (kind == DiscoverKind.Mine)
        {
            // LoadMyPlaylistsAsync set the terminal status itself
            // (the no-login guidance differs from a plain empty list).
            EndLoadInFlight(wheelFlight);
            return;
        }
        SetSearchStatus(_discoverContainers.Count == 0
            ? "拉取失败：跟班未返回内容"
            : $"共 {_discoverContainers.Count} 个");
        EndLoadInFlight(wheelFlight);
    }

    /// <summary>
    /// 「我的歌单」: only sources that BOTH support user playlists
    /// upstream AND have a logged-in account here take part. They are
    /// fetched one source at a time, in whitelist order, and their
    /// cards append source by source so each source's playlists stay
    /// together as a group (every row carries its source badge). When
    /// no supported source is logged in, the list stays empty and the
    /// status line points at the settings-page login instead.
    /// </summary>
    private async Task LoadMyPlaylistsAsync(MusicOnlineService service, CancellationToken token)
    {
        IReadOnlyList<string> logged;
        try
        {
            logged = await service.GetLoggedSourcesAsync(token);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TimeoutException)
        {
            // A failed login-state read is treated as "no login".
            logged = [];
        }
        var mine = MusicContainerPageUrls.UserPlaylistSources
            .Where(source => logged.Contains(source, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (mine.Count == 0)
        {
            SetSearchStatus("还没有登录任何平台：先去 设置 › 音乐 点「打开账号登录」扫码登录一个平台，这里就会出现那个账号的歌单。");
            return;
        }
        // Chips follow the owner's source order; the fetch keeps the
        // whitelist order, so 「全部」 stays the grouping it has
        // always been (cards grouped by source, page order inside).
        _mineFilterSources = MusicMineFilterRules.FilterSources(logged, service.Settings.SourceOrder);
        foreach (var source in mine)
        {
            token.ThrowIfCancellationRequested();
            foreach (var card in await service.FetchUserPlaylistsAsync(source, token))
            {
                var row = new DiscoverContainerRow(card);
                _mineAllContainers.Add(row);
                _discoverContainers.Add(row);
            }
        }
        BuildMineFilterChips();
        // Not ShowView: the load is still in flight (its wheel buffer
        // bookkeeping must survive) — the panel simply appears now
        // that there are chips to show.
        MineFilterPanel.Visibility = _mineFilterSources.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyMineFilter();
    }

    /// <summary>
    /// Rebuilds the「我的歌单」filter chips:「全部」first, then one
    /// chip per logged-in, user-playlist-capable platform in source
    /// order. Same face as the discovery buttons above the list; the
    /// selected chip gains a border and semibold text.
    /// </summary>
    private void BuildMineFilterChips()
    {
        MineFilterPanel.Children.Clear();
        AddMineFilterChip("全部", string.Empty);
        foreach (var source in _mineFilterSources)
        {
            AddMineFilterChip(MusicOnlineRules.SourceLabel(source), source);
        }
        RefreshMineFilterChipStates();
    }

    private void AddMineFilterChip(string label, string source)
    {
        var chip = new Button
        {
            Content = label,
            Tag = source,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 8, 4),
            BorderThickness = new Thickness(0),
            FontSize = (double)FindResource("CardFont.Caption")
        };
        chip.SetResourceReference(BackgroundProperty, "WidgetItemSurfaceBrush");
        var textBinding = new Binding(nameof(WidgetTextBrush))
        {
            RelativeSource = new RelativeSource(
                RelativeSourceMode.FindAncestor, typeof(WidgetWindowBase), 1)
        };
        chip.SetBinding(ForegroundProperty, textBinding);
        chip.SetBinding(BorderBrushProperty, textBinding);
        System.Windows.Automation.AutomationProperties.SetName(chip, $"筛选{label}");
        chip.Click += MineFilterChip_Click;
        MineFilterPanel.Children.Add(chip);
    }

    private void RefreshMineFilterChipStates()
    {
        foreach (var child in MineFilterPanel.Children)
        {
            if (child is not Button chip)
            {
                continue;
            }
            var selected = string.Equals(
                chip.Tag as string ?? string.Empty,
                _mineFilter ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
            chip.BorderThickness = new Thickness(selected ? 1 : 0);
            chip.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void MineFilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button chip || chip.Tag is not string tag)
        {
            return;
        }
        _mineFilter = tag.Length == 0 ? null : tag;
        RefreshMineFilterChipStates();
        ApplyMineFilter();
    }

    /// <summary>
    /// Refills the visible container list from the already-fetched
    /// 「我的歌单」cards under the current filter — a pure local pass,
    /// no refetch. A logged-in platform with no playlists gets a plain
    /// empty-state line instead of a blank list.
    /// </summary>
    private void ApplyMineFilter()
    {
        _discoverContainers.Clear();
        foreach (var row in MusicMineFilterRules.Apply(_mineAllContainers, row => row.Source, _mineFilter))
        {
            _discoverContainers.Add(row);
        }
        if (_mineFilter is null)
        {
            SetSearchStatus(_mineAllContainers.Count == 0
                ? "已登录的平台暂时没有可显示的歌单"
                : $"共 {_mineAllContainers.Count} 个");
        }
        else if (_discoverContainers.Count == 0)
        {
            SetSearchStatus($"「{MusicOnlineRules.SourceLabel(_mineFilter)}」暂无个人歌单");
        }
        else
        {
            SetSearchStatus($"共 {_discoverContainers.Count} 个");
        }
    }

    private async void DiscoverContainersBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiscoverContainersBox.SelectedItem is not DiscoverContainerRow row)
        {
            return;
        }
        // Clear the selection so coming back to this view can open the
        // same container again (and the handler ignores the null pass).
        DiscoverContainersBox.SelectedItem = null;
        await LoadDiscoverSongsAsync(row);
    }

    private async Task LoadDiscoverSongsAsync(DiscoverContainerRow row)
    {
        var service = OnlineServiceProvider?.Invoke();
        if (service is null || _closed)
        {
            return;
        }
        _discoverCts?.Cancel();
        _discoverCts?.Dispose();
        _discoverCts = new CancellationTokenSource();
        var token = _discoverCts.Token;
        var generation = ++_discoverGeneration;
        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        _inspectCts = new CancellationTokenSource();
        var inspectToken = _inspectCts.Token;

        _discoverContainerTitle = row.Title;
        _discoverSongs.Clear();
        _viewBackStack.Clear();
        _viewBackStack.Add(MusicCardView.Playlist);
        _viewBackStack.Add(MusicCardView.DiscoverContainers);
        ShowView(MusicCardView.DiscoverSongs);
        var wheelFlight = BeginLoadInFlight();
        SetSearchStatus("正在拉取歌曲…");
        IReadOnlyList<MusicOnlineTrack> tracks;
        try
        {
            tracks = row.Toplist is not null
                ? await service.FetchContainerSongsAsync(row.Toplist, token)
                : await service.FetchContainerSongsAsync(row.Playlist!, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // Same failure rule as the containers load: end the
            // flight, drop the accounted wheel, propagate as before.
            if (_loadInFlightGeneration == wheelFlight)
            {
                _loadInFlightGeneration = 0;
            }
            _pendingWheelDelta = 0;
            throw;
        }
        if (_closed || token.IsCancellationRequested || generation != _discoverGeneration)
        {
            return;
        }
        foreach (var track in tracks)
        {
            _discoverSongs.Add(new OnlineResultRow(track));
        }
        SetSearchStatus(_discoverSongs.Count == 0
            ? "拉取失败：这个容器里没有拿到歌曲"
            : $"共 {_discoverSongs.Count} 首（双击播放）");
        EndLoadInFlight(wheelFlight);
        if (_discoverSongs.Count > 0)
        {
            _ = FillQualityBadgesAsync(service, _discoverSongs.ToList(), inspectToken);
        }
    }

    private async void DiscoverSongsBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        MusicPlayLog.Write("ui.dblclick",
            $"chain=discover selected={(DiscoverSongsBox.SelectedItem is OnlineResultRow r0 ? MusicPlayLog.Describe(r0.Track.Source, r0.Track.Id, r0.Track.Name) : "none")}");
        if (DiscoverSongsBox.SelectedItem is OnlineResultRow row)
        {
            if (_discoverKind == DiscoverKind.History)
            {
                PlayHistoryRow(row);
                return;
            }
            await PlayOnlineRowAsync(row);
        }
    }

    /// <summary>
    /// Fires the next-track warm-up once per playing track. Only the
    /// sequential family (Sequential / RepeatAll) has a deterministic
    /// next entry (RepeatOne replays the current track; Shuffle
    /// re-picks at advance time, so warming a guess would mostly
    /// waste the companion's work).
    /// The warm-up never touches the engine — no pre-play, no bleed.
    /// </summary>
    private void MaybeWarmNextTrack(MusicTrackState? track)
    {
        if (track is not { IsOnline: true } || !_engine.IsPlaying || _closed)
        {
            return;
        }
        var key = $"{track.Source}\u001f{track.OnlineId}";
        if (string.Equals(key, _warmKey, StringComparison.Ordinal))
        {
            return;
        }
        _warmKey = key;
        _warmCts?.Cancel();
        _warmCts?.Dispose();
        _warmCts = null;
        if (State.PlayMode is not (MusicPlayMode.Sequential or MusicPlayMode.RepeatAll))
        {
            return;
        }
        var next = MusicService.NextIndex(State, autoAdvance: true);
        if (next < 0 || next == State.CurrentTrackIndex
            || next >= State.Playlist.Count
            || State.Playlist[next] is not { IsOnline: true } nextEntry)
        {
            return;
        }
        var service = OnlineServiceProvider?.Invoke();
        if (service is null)
        {
            return;
        }
        _warmCts = new CancellationTokenSource();
        var token = _warmCts.Token;
        var onlineNext = MusicService.ToOnlineTrack(nextEntry);
        MusicPlayLog.Write("warmstream.begin",
            MusicPlayLog.Describe(onlineNext.Source, onlineNext.Id, onlineNext.Name));
        _ = service.WarmStreamAsync(onlineNext, token);
        // The inspect verdict warms with the stream: if advance later
        // lands on this entry through the click chain, its inspect is
        // already cached instead of costing seconds again.
        _ = service.InspectAsync(onlineNext, token);
    }

    /// <summary>
    /// The queue a clicked row belongs to: the search-results list when
    /// the row is one of them, otherwise the discover-songs list (榜单 /
    /// 推荐歌单 / 我的歌单 all land their songs there), otherwise the
    /// row alone. Reference identity is used — rows are unique objects
    /// per list — so a song appearing in both lists queues from the
    /// list it was actually clicked in (search wins when ambiguous,
    /// matching the double-click forward order).
    /// </summary>
    private List<OnlineResultRow> QueueRowsFor(OnlineResultRow row)
    {
        if (_searchResults.Contains(row))
        {
            return _searchResults.ToList();
        }
        if (_discoverSongs.Contains(row))
        {
            return _discoverSongs.ToList();
        }
        return [row];
    }

    /// The point-and-play chain: inspect the row's own source first; when
    /// it cannot play, ask the companion to switch source (its scoring
    /// picks the match), inspect again, and only then give up with a
    /// plain message. The whole list the row belongs to joins the
    /// playlist as one ordered queue (see <see cref="QueueRowsFor"/>)
    /// and the clicked track plays through the engine, so MediaEnded
    /// advance / Next / Previous walk the queue like any local entries.
    /// </summary>
    private async Task PlayOnlineRowAsync(OnlineResultRow row)
    {
        MusicPlayLog.Write("playrow.enter", MusicPlayLog.Describe(row.Track.Source, row.Track.Id, row.Track.Name));
        var service = OnlineServiceProvider?.Invoke();
        if (service is null || _closed)
        {
            MusicPlayLog.Write("playrow.abort", $"serviceNull={service is null} closed={_closed}");
            return;
        }
        SetSearchStatus($"正在确认《{row.Title}》能不能播…");
        var inspect = await service.InspectAsync(row.Track);
        MusicPlayLog.Write("playrow.inspect",
            $"valid={inspect?.Valid} preview={inspect?.PreviewOnly} bitrate={inspect?.Bitrate ?? "-"}");
        if (_closed)
        {
            MusicPlayLog.Write("playrow.abort", "closed-after-inspect");
            return;
        }
        var playable = row.Track;
        if (inspect is not { Valid: true })
        {
            SetSearchStatus("原平台播不了，正在换源…");
            var switched = await service.SwitchSourceAsync(row.Track);
            if (_closed)
            {
                return;
            }
            var recheck = switched is null ? null : await service.InspectAsync(switched);
            MusicPlayLog.Write("playrow.switch",
                $"switched={(switched is null ? "null" : MusicPlayLog.Describe(switched.Source, switched.Id, switched.Name))} recheckValid={recheck?.Valid}");
            if (_closed)
            {
                return;
            }
            if (switched is null || recheck is not { Valid: true })
            {
                SetSearchStatus($"《{row.Title}》暂时播不了：原平台与换源都不可用。");
                return;
            }
            playable = switched;
            inspect = recheck;
        }
        row.QualityLabel = QualityLabelOf(inspect!);
        // Queue wiring (顺序播放修复＋跨名单串歌修复): the engine's
        // advance chain only walks State.Playlist, so the WHOLE list
        // the owner clicked in (search results / discover songs)
        // becomes the playlist, REPLACING it — adding only the clicked
        // song appended it at the playlist end, where
        // NextIndex(autoAdvance) is always -1 and sequential playback
        // stopped after one song; and leaving earlier lists' songs in
        // the playlist let list-loop wrap / shuffle bleed into a list
        // the owner had already left. Sibling entries are queued
        // un-inspected (their stream URL is deterministic); when
        // advance reaches one that cannot open, the engine's failure
        // hook runs the same bounded switch-source chain.
        var queueRows = QueueRowsFor(row);
        var startOffset = queueRows.IndexOf(row);
        var queueEntries = queueRows
            .Select(queueRow => ReferenceEquals(queueRow, row) ? playable : queueRow.Track)
            .Select(track => MusicService.CreateOnlineTrackState(track, service.BuildStreamUrl(track)))
            .ToList();
        var index = MusicService.AddOnlineQueue(State, queueEntries, startOffset);
        if (index < 0)
        {
            index = MusicService.AddOnlineTrack(
                State, MusicService.CreateOnlineTrackState(playable, service.BuildStreamUrl(playable)));
        }
        if (index < 0)
        {
            SetSearchStatus($"《{row.Title}》加入播放列表失败。");
            return;
        }
        if (!MusicStartGuardRules.IsSameOnlineTrack(
                playable.Source, playable.Id, row.Track.Source, row.Track.Id)
            && State.Playlist[index] is { } queuedEntry)
        {
            // 换源替身实播（第八条根因点）：队列槽位里坐的是替身条目，
            // 但这首歌的来源身份属于主人点选的原行——把原行整条挂到
            // 替身上，历史记录与正在播放图标都按原行归属；否则历史
            // 会把替身来源当成本曲来源落盘（《青花瓷》点酷狗行、
            // 换源酷我实播后历史落成酷我，即此病）。
            queuedEntry.PlayOrigin = MusicService.CreateOnlineTrackState(
                row.Track, service.BuildStreamUrl(row.Track));
        }
        MusicPlayLog.Write("playrow.queue",
            $"rows={queueEntries.Count} startOffset={startOffset} index={index} playlist={State.Playlist.Count}");
        RebuildPlaylist();
        MusicPlayLog.Write("playrow.playat", $"index={index} gen-before={_engine.LoadGeneration}");
        _engine.PlayAt(index);
        NotifyStateChanged();
        // "Added and playing" is only claimed once the start guard has
        // seen duration+playing; a failed or stalled open goes through
        // the bounded switch-source chain inside the watch.
        SetSearchStatus($"已加入播放列表，正在起播：《{row.Title}》");
        MusicPlayLog.Write("playrow.watch.begin", $"gen={_engine.LoadGeneration}");
        await WatchOnlineStartAsync(playable, switchAttemptsUsed: 0);
        MusicPlayLog.Write("playrow.watch.end", MusicPlayLog.Describe(playable.Source, playable.Id, playable.Name));
    }

    /// <summary>
    /// Engine failure hook: record the failed load for the running
    /// watch; when no watch is running (the entry was started from the
    /// playlist, by Next/Previous, or by a play/pause on a stale
    /// entry), start one for the failed entry so it gets the same
    /// bounded switch-source retry instead of a silent stall.
    /// </summary>
    private void OnEngineOnlinePlaybackFailed(int generation, MusicTrackState track)
    {
        _failedLoadGeneration = generation;
        MusicPlayLog.Write("guard.failed-event",
            $"gen={generation} watchRunning={_startWatchRunning} switchRunning={_switchChainRunning} closed={_closed} " +
            MusicPlayLog.Describe(track.Source, track.OnlineId, track.Title));
        if (_closed || _startWatchRunning || _switchChainRunning)
        {
            return;
        }
        if (!track.IsOnline || !ReferenceEquals(_engine.CurrentTrack, track))
        {
            return;
        }
        _ = WatchOnlineStartAsync(MusicService.ToOnlineTrack(track), switchAttemptsUsed: 0);
    }

    /// <summary>
    /// Watches one online load until it is really playing (duration
    /// known + playing), the engine reports it failed, or the guard's
    /// bounded window closes — the last two hand over to the
    /// switch-source chain. The verdict table is
    /// <see cref="MusicStartGuardRules"/> (Core, smoke-tested); this
    /// loop only supplies live values and acts on the verdict.
    /// </summary>
    private async Task WatchOnlineStartAsync(MusicOnlineTrack track, int switchAttemptsUsed)
    {
        if (_closed)
        {
            MusicPlayLog.Write("guard.watch.abort", "closed-at-entry");
            return;
        }
        var sequence = ++_startWatchSequence;
        var generation = _engine.LoadGeneration;
        var started = System.Diagnostics.Stopwatch.StartNew();
        _startWatchRunning = true;
        MusicPlayLog.Write("guard.watch.enter",
            $"seq={sequence} gen={generation} attemptsUsed={switchAttemptsUsed} " +
            MusicPlayLog.Describe(track.Source, track.Id, track.Name));
        var lastLoggedSecond = -1;
        try
        {
            while (true)
            {
                if (_closed || sequence != _startWatchSequence)
                {
                    MusicPlayLog.Write("guard.watch.exit",
                        $"seq={sequence} reason={( _closed ? "closed" : "superseded")} elapsedMs={(int)started.ElapsedMilliseconds}");
                    return;
                }
                var current = _engine.CurrentTrack;
                if (current is not { IsOnline: true }
                    || !MusicStartGuardRules.IsSameOnlineTrack(
                        current.Source, current.OnlineId, track.Source, track.Id))
                {
                    // The user moved on to another track: this watch
                    // has nothing left to guard.
                    MusicPlayLog.Write("guard.watch.exit",
                        $"seq={sequence} reason=track-mismatch elapsedMs={(int)started.ElapsedMilliseconds} " +
                        $"current={(current is null ? "null" : MusicPlayLog.Describe(current.Source, current.OnlineId, current.Title))} " +
                        $"watching={MusicPlayLog.Describe(track.Source, track.Id, track.Name)}");
                    return;
                }
                var verdict = MusicStartGuardRules.Decide(
                    started.Elapsed,
                    _engine.Duration > TimeSpan.Zero,
                    _engine.IsPlaying,
                    _failedLoadGeneration == generation,
                    switchAttemptsUsed);
                var elapsedSecond = (int)started.Elapsed.TotalSeconds;
                if (verdict != MusicStartVerdict.KeepWaiting || elapsedSecond != lastLoggedSecond)
                {
                    lastLoggedSecond = elapsedSecond;
                    MusicPlayLog.Write("guard.watch.tick",
                        $"seq={sequence} elapsedMs={(int)started.ElapsedMilliseconds} verdict={verdict} " +
                        $"dur={_engine.Duration} pos={_engine.Position} isPlaying={_engine.IsPlaying} " +
                        $"failedGen={_failedLoadGeneration} gen={generation}");
                }
                switch (verdict)
                {
                    case MusicStartVerdict.Playing:
                        SetSearchStatus($"已加入播放列表并播放：《{track.Name}》");
                        return;
                    case MusicStartVerdict.SwitchSource:
                        await SwitchAndWatchAsync(track, switchAttemptsUsed);
                        return;
                    case MusicStartVerdict.GiveUp:
                        SetSearchStatus(GiveUpText(track, switchAttemptsUsed));
                        return;
                    default:
                        await Task.Delay(MusicStartGuardRules.PollIntervalMilliseconds);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            MusicPlayLog.Write("guard.watch.exception",
                $"seq={sequence} ex={ex.GetType().Name} hr=0x{ex.HResult:X8} elapsedMs={(int)started.ElapsedMilliseconds}");
            throw;
        }
        finally
        {
            if (sequence == _startWatchSequence)
            {
                _startWatchRunning = false;
            }
            MusicPlayLog.Write("guard.watch.finally",
                $"seq={sequence} watchRunning={_startWatchRunning} elapsedMs={(int)started.ElapsedMilliseconds}");
        }
    }

    /// <summary>
    /// One switch-source attempt for a track whose start failed or
    /// stalled: ask the companion for the same song on another source,
    /// inspect the candidate, play it and watch its start too. A
    /// candidate that is the failed track itself, or that fails its
    /// inspect, consumes the attempt and the chain moves on; when the
    /// bounded attempts are spent the status line says so plainly.
    /// </summary>
    private async Task SwitchAndWatchAsync(MusicOnlineTrack failedTrack, int switchAttemptsUsed)
    {
        MusicPlayLog.Write("guard.switch.enter",
            $"attemptsUsed={switchAttemptsUsed} switchRunning={_switchChainRunning} closed={_closed} " +
            MusicPlayLog.Describe(failedTrack.Source, failedTrack.Id, failedTrack.Name));
        if (_switchChainRunning || _closed)
        {
            MusicPlayLog.Write("guard.switch.abort", "already-running-or-closed");
            return;
        }
        var service = OnlineServiceProvider?.Invoke();
        if (service is null)
        {
            SetSearchStatus(GiveUpText(failedTrack, switchAttemptsUsed));
            return;
        }
        _switchChainRunning = true;
        try
        {
            var attempt = switchAttemptsUsed + 1;
            SetSearchStatus($"《{failedTrack.Name}》起播没成功，正在自动换源（第 {attempt} 次）…");
            var switched = await service.SwitchSourceAsync(failedTrack);
            MusicPlayLog.Write("guard.switch.result",
                $"attempt={attempt} switched={(switched is null ? "null" : MusicPlayLog.Describe(switched.Source, switched.Id, switched.Name))}");
            if (_closed)
            {
                return;
            }
            if (switched is null
                || MusicStartGuardRules.IsSameOnlineTrack(
                    switched.Source, switched.Id, failedTrack.Source, failedTrack.Id))
            {
                SetSearchStatus(GiveUpText(failedTrack, switchAttemptsUsed));
                return;
            }
            var recheck = await service.InspectAsync(switched);
            MusicPlayLog.Write("guard.switch.recheck", $"attempt={attempt} valid={recheck?.Valid}");
            if (_closed)
            {
                return;
            }
            if (recheck is not { Valid: true })
            {
                // This candidate is dead too: the attempt is spent,
                // try the next source while attempts remain.
                if (attempt < MusicStartGuardRules.MaxSwitchAttempts)
                {
                    _switchChainRunning = false;
                    await SwitchAndWatchAsync(switched, attempt);
                }
                else
                {
                    SetSearchStatus(GiveUpText(failedTrack, attempt));
                }
                return;
            }
            // 第八条：替身落槽前先把失败条目的归属原条目摘出来——
            // 原位替换会把槽位身份整个换成替身，引擎 MediaOpened
            // 记历史时就只能记到替身来源（点播链的同病在
            // PlayOnlineRowAsync 里已堵）。归属取失败条目自身的
            // PlayOrigin（已有替身链时继续往源头认），没有就是它本人。
            var failedEntry = State.Playlist.FirstOrDefault(candidate =>
                candidate.IsOnline
                && string.Equals(candidate.Source, failedTrack.Source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.OnlineId, failedTrack.Id, StringComparison.Ordinal));
            var originEntry = failedEntry is null
                ? null
                : MusicService.CloneTrackState(MusicService.AttributedEntry(failedEntry));
            var entry = MusicService.CreateOnlineTrackState(switched, service.BuildStreamUrl(switched));
            // Replace the failed entry IN PLACE so it keeps its queue
            // slot: appending the switched copy at the playlist end
            // (the old behaviour) left sequential advance with nowhere
            // to go after a mid-queue switch. Fall back to append only
            // when the failed entry is no longer in the playlist.
            var index = MusicService.ReplaceOnlineTrack(State, failedTrack.Source, failedTrack.Id, entry);
            if (index < 0)
            {
                index = MusicService.AddOnlineTrack(State, entry);
            }
            if (index < 0)
            {
                SetSearchStatus(GiveUpText(failedTrack, attempt));
                return;
            }
            if (originEntry is not null && State.Playlist[index] is { } replacedEntry)
            {
                replacedEntry.PlayOrigin = originEntry;
            }
            RebuildPlaylist();
            MusicPlayLog.Write("guard.switch.playat", $"attempt={attempt} index={index}");
            _engine.PlayAt(index);
            NotifyStateChanged();
            _switchChainRunning = false;
            await WatchOnlineStartAsync(switched, attempt);
        }
        finally
        {
            _switchChainRunning = false;
        }
    }

    private static string GiveUpText(MusicOnlineTrack track, int switchAttemptsUsed) =>
        switchAttemptsUsed > 0
            ? $"《{track.Name}》暂时播不了：已自动换源 {switchAttemptsUsed} 次仍不行，请换一首。"
            : $"《{track.Name}》暂时播不了：起播失败且没有其他可用来源，请换一首。";

    private void RefreshLyrics(TimeSpan position)
    {
        var lyrics = State.LyricsEnabled ? _engine.CurrentLyrics : null;
        if (lyrics is null || lyrics.Lines.Count == 0)
        {
            LyricPrevText.Text = string.Empty;
            LyricCurrentText.Text = "暂无歌词";
            LyricNextText.Text = string.Empty;
            return;
        }
        var index = LrcParser.FindCurrentLineIndex(lyrics.Lines, position);
        LyricPrevText.Text = index > 0 ? lyrics.Lines[index - 1].Text : string.Empty;
        LyricCurrentText.Text = index >= 0 ? lyrics.Lines[index].Text : string.Empty;
        LyricNextText.Text = index + 1 < lyrics.Lines.Count
            ? lyrics.Lines[index + 1].Text
            : string.Empty;
    }
}
