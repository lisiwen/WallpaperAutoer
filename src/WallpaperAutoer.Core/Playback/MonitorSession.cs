using System.Diagnostics;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Transitions;

namespace WallpaperAutoer.Core.Playback;

public sealed class TransitionRequestEventArgs : EventArgs
{
    public required WallpaperItem TargetItem { get; init; }
    public required TransitionSpec? Transition { get; init; }
    public required FitMode FitMode { get; init; }
    public required bool BlurBackgroundOnContain { get; init; }
}

/// <summary>
/// Per-monitor independent playback engine and transition state machine.
/// Implements Personal Slideshow's exact two-stage interrupt semantics and remaining-time pause.
/// </summary>
public sealed class MonitorSession
{
    private readonly List<WallpaperItem> _sourceItems = new();
    private readonly List<WallpaperItem> _playlist = new();
    private readonly Stopwatch _countdownWatch = new();
    private readonly Stopwatch _transitionWatch = new();
    private readonly object _gate = new();
    private int _activeTransitionDurationMs = 1500;

    private TimeSpan _remainingBeforePause;
    private int _currentIndex = -1;
    private int _lastTransitionTick;

    public string MonitorId { get; }
    public ScenePreset Preset { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsTransitioning { get; private set; }
    public bool WasPausedBeforeSkip { get; private set; }

    public IReadOnlyList<WallpaperItem> Playlist
    {
        get { lock (_gate) return _playlist.ToList(); }
    }

    public WallpaperItem? CurrentItem
    {
        get
        {
            lock (_gate)
            {
                return _currentIndex >= 0 && _currentIndex < _playlist.Count ? _playlist[_currentIndex] : null;
            }
        }
    }

    public int CurrentIndex
    {
        get { lock (_gate) return _currentIndex; }
    }

    public double TransitionProgress
    {
        get
        {
            lock (_gate)
            {
                if (!IsTransitioning) return 0.0;
                return Math.Clamp(_transitionWatch.Elapsed.TotalMilliseconds / Math.Max(1, _activeTransitionDurationMs), 0.0, 1.0);
            }
        }
    }

    public TimeSpan RemainingTime
    {
        get
        {
            lock (_gate)
            {
                var target = TimeSpan.FromSeconds(Math.Max(1, Preset.DisplayDurationSeconds));
                if (IsPaused)
                    return _remainingBeforePause > TimeSpan.Zero ? _remainingBeforePause : target;

                var elapsed = _countdownWatch.Elapsed;
                var rem = _remainingBeforePause - elapsed;
                return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
            }
        }
    }

    public event EventHandler<TransitionRequestEventArgs>? TransitionRequested;
    public event EventHandler? InstantCompleteTransitionRequested;
    public event EventHandler? StateChanged;

    /// <summary>Physical pixel width of the target monitor; drives element counts for transitions.</summary>
    public int ScreenPixelWidth { get; set; } = 1920;

    private string? _temporarySourceName;
    /// <summary>
    /// Name of the temporary quick-source currently driving this monitor's playlist.
    /// Non-null means the playlist is a temporary view, not the saved preset.
    /// </summary>
    public string? TemporarySourceName
    {
        get { lock (_gate) return _temporarySourceName; }
    }
    public void SetTemporarySource(string? displayName)
    {
        lock (_gate) _temporarySourceName = displayName;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
    public bool IsTemporarySourceView => TemporarySourceName != null;

    public MonitorSession(string monitorId, ScenePreset preset, int screenPixelWidth = 1920)
    {
        MonitorId = monitorId;
        Preset = preset;
        ScreenPixelWidth = screenPixelWidth;
        _remainingBeforePause = TimeSpan.FromSeconds(Math.Max(1, preset.DisplayDurationSeconds));
    }

    public void UpdatePreset(ScenePreset preset, IReadOnlyList<WallpaperItem> items, long? preferredWallpaperId = null)
    {
        lock (_gate)
        {
            Preset = preset;
            _sourceItems.Clear();
            _sourceItems.AddRange(items);
            RebuildPlaylistLocked(preferredWallpaperId);
            ResetCountdownLocked();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);

        if (CurrentItem is { } item)
        {
            RequestShowImmediate(item);
        }
    }

    public void UpdateItems(IReadOnlyList<WallpaperItem> items)
    {
        long? currentId;
        lock (_gate)
        {
            currentId = CurrentItem?.Id;
            _sourceItems.Clear();
            _sourceItems.AddRange(items);
            RebuildPlaylistLocked(currentId);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Remove a single item in-place without re-shuffling the existing playlist,
    /// and if it was the current item, immediately advance to the next preloaded item in the queue.
    /// </summary>
    public void RemoveItemInPlaceAndAdvance(long itemId)
    {
        WallpaperItem? nextToShow = null;
        TransitionSpec? spec = null;
        FitMode fit = FitMode.Cover;
        bool blur = true;

        lock (_gate)
        {
            _sourceItems.RemoveAll(x => x.Id == itemId);
            int removedIdx = _playlist.FindIndex(x => x.Id == itemId);
            if (removedIdx >= 0)
            {
                bool wasCurrent = removedIdx == _currentIndex;
                _playlist.RemoveAt(removedIdx);

                if (_playlist.Count == 0)
                {
                    _currentIndex = -1;
                }
                else if (removedIdx < _currentIndex)
                {
                    _currentIndex--;
                }
                else if (wasCurrent)
                {
                    if (_currentIndex >= _playlist.Count)
                        _currentIndex = 0;

                    nextToShow = _playlist[_currentIndex];
                    spec = BuildTransitionSpecLocked();
                    IsTransitioning = spec != null;
                    if (IsTransitioning && spec != null)
                    {
                        _activeTransitionDurationMs = spec.DurationMs;
                        _transitionWatch.Restart();
                    }
                    else
                    {
                        ResetCountdownLocked();
                    }
                    fit = Preset.FitMode;
                    blur = Preset.BlurBackgroundOnContain;
                }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        if (nextToShow != null)
        {
            TransitionRequested?.Invoke(this, new TransitionRequestEventArgs
            {
                TargetItem = nextToShow,
                Transition = spec,
                FitMode = fit,
                BlurBackgroundOnContain = blur
            });
        }
    }

    public List<WallpaperItem> PeekUpcomingItems(int count = 2)
    {
        lock (_gate)
        {
            var result = new List<WallpaperItem>(count);
            if (_playlist.Count <= 1 || count <= 0) return result;
            int max = Math.Min(count, _playlist.Count - 1);
            for (int i = 1; i <= max; i++)
            {
                int idx = (_currentIndex + i) % _playlist.Count;
                result.Add(_playlist[idx]);
            }
            return result;
        }
    }

    public void SetSortMode(ImageSortMode sortMode)
    {
        long? currentId;
        lock (_gate)
        {
            Preset.SortMode = sortMode;
            currentId = CurrentItem?.Id;
            RebuildPlaylistLocked(currentId);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Tick()
    {
        bool shouldAdvance = false;
        lock (_gate)
        {
            if (IsPaused || IsTransitioning || _playlist.Count <= 1)
                return;

            if (!_countdownWatch.IsRunning)
            {
                _countdownWatch.Restart();
                return;
            }

            if (_countdownWatch.Elapsed >= _remainingBeforePause)
            {
                shouldAdvance = true;
            }
        }

        if (shouldAdvance)
        {
            AdvanceInternal(delta: 1, isManual: false);
        }
    }

    public void TogglePause()
    {
        lock (_gate)
        {
            if (IsPaused)
            {
                IsPaused = false;
                if (_remainingBeforePause <= TimeSpan.Zero)
                    _remainingBeforePause = TimeSpan.FromSeconds(Math.Max(1, Preset.DisplayDurationSeconds));
                _countdownWatch.Restart();
            }
            else
            {
                if (_countdownWatch.IsRunning)
                {
                    var rem = _remainingBeforePause - _countdownWatch.Elapsed;
                    _remainingBeforePause = rem > TimeSpan.Zero ? rem : TimeSpan.FromSeconds(1);
                    _countdownWatch.Stop();
                }
                IsPaused = true;
            }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetPaused(bool paused)
    {
        if (IsPaused == paused) return;
        TogglePause();
    }

    public void NavigateNext() => HandleManualNavigation(() => AdvanceInternal(1, isManual: true));
    public void NavigatePrevious() => HandleManualNavigation(() => AdvanceInternal(-1, isManual: true));
    public void NavigateFirst() => HandleManualNavigation(() => JumpToIndexInternal(0));
    public void NavigateLast() => HandleManualNavigation(() => JumpToIndexInternal(Math.Max(0, _playlist.Count - 1)));

    /// <summary>
    /// Force a fresh transition for demo/testing. Bypasses click debounce and the
    /// "snap current transition" path so the selected transition always plays.
    /// </summary>
    public void PlayTransitionDemo()
    {
        // Finish any in-flight transition on the renderer first, then start a clean one.
        InstantCompleteTransitionRequested?.Invoke(this, EventArgs.Empty);
        lock (_gate)
        {
            IsTransitioning = false;
            _lastTransitionTick = 0;
            _lastSnapTick = 0;
        }
        AdvanceInternal(1, isManual: false);
    }

    public void NavigateToItem(long wallpaperId)
    {
        HandleManualNavigation(() =>
        {
            int idx;
            lock (_gate)
            {
                idx = _playlist.FindIndex(x => x.Id == wallpaperId);
            }
            if (idx >= 0) JumpToIndexInternal(idx);
        });
    }

    /// <summary>
    /// Programmatic jump (used by QuickSwitchSource): never swallowed by manual-click
    /// snap/debounce guards; completes any in-flight transition and always switches to target.
    /// </summary>
    public void JumpToItemImmediate(long wallpaperId)
    {
        bool wasTransitioning;
        int idx;
        lock (_gate)
        {
            wasTransitioning = IsTransitioning;
            IsTransitioning = false;
            idx = _playlist.FindIndex(x => x.Id == wallpaperId);
        }
        if (wasTransitioning)
            InstantCompleteTransitionRequested?.Invoke(this, EventArgs.Empty);
        if (idx >= 0)
            JumpToIndexInternal(idx);
    }

    /// <summary>
    /// Called by renderer when transition animation reaches 100% naturally or via instant complete.
    /// </summary>
    public void NotifyTransitionCompleted()
    {
        lock (_gate)
        {
            if (!IsTransitioning) return;
            IsTransitioning = false;
            IsPaused = WasPausedBeforeSkip;
            ResetCountdownLocked();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // Timestamp of the last "snap transition to target" action. A single physical click
    // can fire more than one navigation event; after snapping A->B we must not let a
    // second event advance B->C. Guard the short window after a snap.
    // Use 0, not int.MinValue: unchecked(now - int.MinValue) overflows to a negative
    // number, which is < 350, permanently suppressing all navigation.
    private int _lastSnapTick = 0;

    private void HandleManualNavigation(Action navigateAction)
    {
        bool snapCurrentTransition;
        lock (_gate)
        {
            int now = Environment.TickCount;
            // Debounce rapid double events (40ms).
            if (unchecked(now - _lastTransitionTick) < 40) return;
            // Ignore any navigation shortly after a snap completion — that click was
            // meant to finish the transition, not to jump to the following image.
            if (unchecked(now - _lastSnapTick) < 350) return;
            _lastTransitionTick = now;

            WasPausedBeforeSkip = IsPaused;
            snapCurrentTransition = IsTransitioning;
            _countdownWatch.Stop();
        }

        Services.AppLogger.Info("Nav", $"{MonitorId} snap={snapCurrentTransition} transitioning={IsTransitioning} playlist={_playlist.Count} idx={_currentIndex}");

        if (snapCurrentTransition)
        {
            // Complete the current transition to 100% and commit the target image (B),
            // WITHOUT advancing to another image (C). Preserve pause state.
            _lastSnapTick = Environment.TickCount;
            InstantCompleteTransitionRequested?.Invoke(this, EventArgs.Empty);
            NotifyTransitionCompleted();
            return;
        }

        navigateAction();
    }

    private void AdvanceInternal(int delta, bool isManual)
    {
        WallpaperItem? target = null;
        TransitionSpec? spec = null;
        FitMode fit;
        bool blurBg;

        lock (_gate)
        {
            if (_playlist.Count == 0) return;

            int nextIdx = _currentIndex + delta;
            if (Preset.SortMode == ImageSortMode.Random && _playlist.Count > 1)
            {
                // Pick a random index that differs from the current one, WITHOUT
                // reshuffling the whole playlist. Reshuffling used to move items under
                // _currentIndex, so a manual A->B step could land on an unrelated image C.
                long? curId = _currentIndex >= 0 && _currentIndex < _playlist.Count
                    ? _playlist[_currentIndex].Id : null;
                if (nextIdx < 0 || nextIdx >= _playlist.Count || _playlist[nextIdx].Id == curId)
                {
                    int candidate = Random.Shared.Next(_playlist.Count);
                    if (_playlist.Count > 1 && _playlist[candidate].Id == curId)
                        candidate = (candidate + 1 + Random.Shared.Next(_playlist.Count - 1)) % _playlist.Count;
                    nextIdx = candidate;
                }
            }
            else if (nextIdx >= _playlist.Count)
            {
                nextIdx = 0;
            }
            else if (nextIdx < 0)
            {
                nextIdx = _playlist.Count - 1;
            }

            _currentIndex = nextIdx;
            target = _playlist[_currentIndex];
            spec = BuildTransitionSpecLocked();
            fit = Preset.FitMode;
            blurBg = Preset.BlurBackgroundOnContain;
            IsTransitioning = spec != null;
            if (IsTransitioning && spec != null)
            {
                _activeTransitionDurationMs = spec.DurationMs;
                _transitionWatch.Restart();
            }
            else
            {
                ResetCountdownLocked();
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        if (target != null)
        {
            TransitionRequested?.Invoke(this, new TransitionRequestEventArgs
            {
                TargetItem = target,
                Transition = spec,
                FitMode = fit,
                BlurBackgroundOnContain = blurBg
            });
        }
    }

    private void JumpToIndexInternal(int idx)
    {
        WallpaperItem? target = null;
        TransitionSpec? spec = null;
        FitMode fit;
        bool blurBg;

        lock (_gate)
        {
            if (_playlist.Count == 0 || idx < 0 || idx >= _playlist.Count) return;
            _currentIndex = idx;
            target = _playlist[_currentIndex];
            spec = BuildTransitionSpecLocked();
            fit = Preset.FitMode;
            blurBg = Preset.BlurBackgroundOnContain;
            IsTransitioning = spec != null;
            if (IsTransitioning && spec != null)
            {
                _activeTransitionDurationMs = spec.DurationMs;
                _transitionWatch.Restart();
            }
            else
            {
                ResetCountdownLocked();
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        if (target != null)
        {
            TransitionRequested?.Invoke(this, new TransitionRequestEventArgs
            {
                TargetItem = target,
                Transition = spec,
                FitMode = fit,
                BlurBackgroundOnContain = blurBg
            });
        }
    }

    private void RequestShowImmediate(WallpaperItem item)
    {
        TransitionSpec? spec = null;
        lock (_gate)
        {
            spec = BuildTransitionSpecLocked();
            IsTransitioning = spec != null;
            if (IsTransitioning && spec != null)
            {
                _activeTransitionDurationMs = spec.DurationMs;
                _transitionWatch.Restart();
            }
        }

        TransitionRequested?.Invoke(this, new TransitionRequestEventArgs
        {
            TargetItem = item,
            Transition = spec,
            FitMode = Preset.FitMode,
            BlurBackgroundOnContain = Preset.BlurBackgroundOnContain
        });
    }

    private TransitionSpec? BuildTransitionSpecLocked()
    {
        if (!Preset.TransitionsEnabled || Preset.TransitionDurationMs <= 0)
            return null;

        var ids = Preset.EnabledTransitionIds.Count > 0 ? Preset.EnabledTransitionIds : ["tr16"];
        var easings = Preset.EnabledEasings.Count > 0 ? Preset.EnabledEasings : [EasingCurve.EaseInOut];

        string id = ids[Random.Shared.Next(ids.Count)];
        EasingCurve easing = easings[Random.Shared.Next(easings.Count)];
        return TransitionCatalog.Create(id, Preset.TransitionDurationMs, easing, screenPixelWidth: ScreenPixelWidth);
    }

    private void ResetCountdownLocked()
    {
        _remainingBeforePause = TimeSpan.FromSeconds(Math.Max(1, Preset.DisplayDurationSeconds));
        if (!IsPaused)
            _countdownWatch.Restart();
        else
            _countdownWatch.Stop();
    }

    private void RebuildPlaylistLocked(long? preferredWallpaperId)
    {
        _playlist.Clear();
        _playlist.AddRange(_sourceItems);

        switch (Preset.SortMode)
        {
            case ImageSortMode.Sorted:
                _playlist.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
                break;
            case ImageSortMode.SortedDesc:
                _playlist.Sort((a, b) => string.Compare(b.FileName, a.FileName, StringComparison.OrdinalIgnoreCase));
                break;
            case ImageSortMode.Random:
            case ImageSortMode.RandomizeOnce:
                ShuffleLocked(avoidFirstId: null);
                break;
        }

        if (_playlist.Count == 0)
        {
            _currentIndex = -1;
            return;
        }

        if (preferredWallpaperId.HasValue)
        {
            int found = _playlist.FindIndex(x => x.Id == preferredWallpaperId.Value);
            _currentIndex = found >= 0 ? found : 0;
        }
        else
        {
            _currentIndex = 0;
        }
    }

    private void ShuffleLocked(long? avoidFirstId)
    {
        var rng = Random.Shared;
        for (int retry = 0; retry < 10; retry++)
        {
            for (int i = _playlist.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (_playlist[i], _playlist[j]) = (_playlist[j], _playlist[i]);
            }
            if (!avoidFirstId.HasValue || _playlist[0].Id != avoidFirstId.Value || _playlist.Count <= 1)
                break;
        }
    }
}
