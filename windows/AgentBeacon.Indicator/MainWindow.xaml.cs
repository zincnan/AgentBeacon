using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBeacon.Indicator.Core;
using AgentBeacon.Shared;

namespace AgentBeacon.Indicator;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, LampModuleView> _modules = new(StringComparer.Ordinal);

    /// <summary>
    /// Active CardWindow per session_id (or null if no card is currently
    /// being shown). At most ONE CardWindow per session.
    /// </summary>
    private readonly Dictionary<string, CardWindow> _cards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _cardShowOrdinal = new(StringComparer.Ordinal);
    private long _nextCardShowOrdinal;

    /// <summary>
    /// Per-session auto-hide timer. At most ONE timer per session. The
    /// previous timer is cancelled and replaced on each new Show.
    /// </summary>
    private readonly Dictionary<string, DispatcherTimer> _cardTimers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _cardDeadlines = new(StringComparer.Ordinal);

    private bool HasTimeLeft(string id, long now) =>
        _cardDeadlines.TryGetValue(id, out var deadline) && now < deadline;

    /// <summary>
    /// Right-click dismissal watermarks: session_id → the updated_at of
    /// the last event the user chose to hide. The lamp is rebuilt only
    /// when the session produces a strictly newer event
    /// (<see cref="LampDismissal.ShouldShow"/>).
    /// </summary>
    private readonly Dictionary<string, DateTimeOffset> _dismissedAt = new(StringComparer.Ordinal);

    /// <summary>Last updated_at per session, refreshed on every snapshot.</summary>
    private readonly Dictionary<string, DateTimeOffset> _sessionUpdatedAt = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _customLabels;
    private bool _userMoved;

    private readonly DispatcherTimer _tickTimer;
    private readonly LampAutoCloseTracker _lampAutoClose;
    private bool _layoutRefreshQueued;

    public MainWindow(int lampAutoCloseMinutes = AgentBeaconConfig.DefaultIndicatorLampAutoCloseMinutes,
        IndicatorStateStore? stateStore = null)
    {
        InitializeComponent();
        _stateStore = stateStore;
        _state = stateStore?.Load() ?? new IndicatorState();
        _groups = new LampGroupLayout(_state);
        _customLabels = _state.Labels;
        _userMoved = _state.Panel is not null;
        _lampAutoClose = new LampAutoCloseTracker(TimeSpan.FromMinutes(lampAutoCloseMinutes));

        SourceInitialized += (_, _) => NoActivateHelper.EnsureNoActivate(this);

        SnapToRightEdge();
        SizeChanged += (_, e) =>
        {
            if (_userMoved)
            {
                // Keep the right edge where the user dragged it while
                // SizeToContent grows/shrinks the window.
                if (_positionRestored && IsVisible && !_movingPanel && !e.PreviousSize.IsEmpty)
                {
                    var bounds = WindowScreenGeometry.GetBounds(this);
                    var dpi = VisualTreeHelper.GetDpi(this);
                    var work = WindowScreenGeometry.GetWorkArea(this);
                    var left = bounds.Left + (e.PreviousSize.Width - e.NewSize.Width) * dpi.DpiScaleX;
                    double width = e.NewSize.Width * dpi.DpiScaleX;
                    if (width <= work.Width) left = Math.Clamp(left, work.Left, work.Right - width);
                    WindowScreenGeometry.Move(this, left, bounds.Top);
                }
            }
            else
            {
                SnapToRightEdge();
            }
            QueueLayoutRefresh();
        };
        // Cards are anchored to module SCREEN positions; when the whole
        // window moves (drag), they must follow.
        LocationChanged += (_, _) => QueueLayoutRefresh();
        DpiChanged += (_, _) => QueueLayoutRefresh();

        _tickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30),
        };
        _tickTimer.Tick += (_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            _host?.Tick(now);
            foreach (var sessionId in _lampAutoClose.GetExpiredSessionIds(now))
                DismissModule(sessionId);
        };
        _tickTimer.Start();

        PreviewMouseMove += OnLampDragMove;
        PreviewMouseLeftButtonUp += OnLampDragUp;
        AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(OnLampCaptureLost), handledEventsToo: true);
        Closed += (_, _) => { _tickTimer.Stop(); TeardownAll(); };
    }

    private IndicatorHost? _host;

    public void AttachHost(IndicatorHost host)
    {
        _host = host;
    }

    private void SnapToRightEdge()
    {
        var work = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : IndicatorUiConstants.ModuleWidth;
        this.Left = work.Right - width - IndicatorUiConstants.LampRightMargin;
        this.Top = work.Top + IndicatorUiConstants.LampTopSafeMargin;
    }

    public void OnSnapshotReceived(IReadOnlyList<SessionViewModel> sessions)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => OnSnapshotReceived(sessions));
            return;
        }

        // Snapshot-level diagnostics: when a user reports "a lamp
        // vanished", this line shows exactly what the Receiver sent at
        // that moment (session ids + statuses), separating
        // "receiver stopped sending the session" from
        // "indicator failed to render it". Same log file as
        // IndicatorHost's callback-error entries.
        try
        {
            var line = $"[{DateTimeOffset.UtcNow:O}] snapshot: {sessions.Count} sessions " +
                       $"[{string.Join(", ", sessions.Select(s => $"{s.SessionId}:{s.Status}"))}]{Environment.NewLine}";
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "AgentBeacon-indicator.log"), line);
        }
        catch { /* diagnostics only */ }

        if (sessions.Count == 0)
        {
            if (IsVisible) Hide();
            TeardownAll();
            return;
        }
        RebuildModules(sessions);
    }

    /// <summary>
    /// Apply current sessions and finish measuring the lamp rows before delivering card events.
    /// </summary>
    private void RebuildModules(IReadOnlyList<SessionViewModel> sessions)
    {
        // Step 1: tear down modules / cards whose session_id is gone.
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in sessions) present.Add(s.SessionId);
        var removedIds = new List<string>();
        foreach (var id in _sessionUpdatedAt.Keys)
        {
            if (!present.Contains(id)) removedIds.Add(id);
        }
        foreach (var id in removedIds)
        {
            if (_dragSessionId == id) CancelLampDrag();
            if (_modules.TryGetValue(id, out var m)) DetachModule(m);
            _modules.Remove(id);
            _sessionUpdatedAt.Remove(id);
            _dismissedAt.Remove(id);
            _lampAutoClose.Remove(id);
            ForceRetractCard(id, immediate: true);
        }

        // Step 2: filter right-click-dismissed lamps. A dismissed lamp
        // only comes back when its session produces a strictly NEWER
        // event than the one the user hid (LampDismissal.ShouldShow);
        // a full-snapshot re-broadcast of the same event stays hidden.
        var shown = new List<SessionViewModel>(sessions.Count);
        foreach (var s in sessions)
        {
            _sessionUpdatedAt[s.SessionId] = s.UpdatedAt;
            if (_dismissedAt.TryGetValue(s.SessionId, out var dismissedAt)
                && !LampDismissal.ShouldShow(dismissedAt, s.UpdatedAt))
            {
                continue; // still dismissed
            }
            _dismissedAt.Remove(s.SessionId); // reactivated by newer event
            shown.Add(s);
        }

        // Update the live controls before arranging them in the saved rows.
        var now = DateTimeOffset.UtcNow;
        if (_groups.EnsureSessions(sessions.Select(s => s.SessionId))) SaveUserState();
        foreach (var s in shown)
        {
            // Custom label wins when the user renamed this session; the
            // tooltip (driven by the VM) keeps the true agent/session/host.
            var displayLabel = _customLabels.TryGetValue(s.SessionId, out var custom)
                && !string.IsNullOrWhiteSpace(custom)
                ? custom
                : s.Agent;
            if (!_modules.TryGetValue(s.SessionId, out var module))
            {
                module = new LampModuleView
                {
                    AgentLabelText = displayLabel,
                    DefaultLabelText = s.Agent,
                    TooltipText = s.TooltipText,
                    SessionId = s.SessionId,
                };
                module.ApplyStatus(s.Status); // first appearance: no blink
                module.Dismissed += OnModuleDismissed;
                module.Renamed += OnModuleRenamed;
                module.RenameRequested += OnModuleRenameRequested;
                module.MouseLeftButtonDown += Module_MouseLeftButtonDown;
                _modules[s.SessionId] = module;
                module.ToolTip = "拖动此灯以分组、排序；Shift + 拖动移动整个面板";
            }
            else
            {
                if (!module.IsRenaming)
                {
                    module.AgentLabelText = displayLabel;
                }
                module.DefaultLabelText = s.Agent;
                module.TooltipText = s.TooltipText;
                // Status transitions to a non-running state blink the
                // newly-lit light (LampModuleView.ApplyStatus).
                module.ApplyStatus(s.Status);
            }
            _lampAutoClose.Observe(s.SessionId, s.Status, now);
        }

        RenderGroupRows();

        if (_modules.Count == 0)
        {
            if (IsVisible) Hide();
        }
        else if (!IsVisible)
        {
            ShowNoActivate();
        }

        UpdateLayout();
        RestorePanelPosition();
        ReanchorAllCards();
    }

    /// <summary>
    /// User picked 关闭此灯 on a module's context menu: tear the module
    /// down entirely (no hidden window kept), retract its card, and
    /// record the dismissal watermark. The lamp is rebuilt from scratch
    /// only when this session produces a newer event.
    /// </summary>
    private void OnModuleDismissed(object? sender, EventArgs e)
    {
        if (sender is not LampModuleView module || module.SessionId is not { } sessionId)
        {
            return;
        }
        DismissModule(sessionId);
    }

    private void DismissModule(string sessionId)
    {
        if (!_modules.TryGetValue(sessionId, out var module)) return;
        _dismissedAt[sessionId] = _sessionUpdatedAt.TryGetValue(sessionId, out var updatedAt)
            ? updatedAt
            : DateTimeOffset.UtcNow;
        ForceRetractCard(sessionId, immediate: true);
        if (_dragSessionId == sessionId) CancelLampDrag();
        DetachModule(module);
        _modules.Remove(sessionId);
        _lampAutoClose.Remove(sessionId);
        RenderGroupRows();
        if (_modules.Count == 0 && IsVisible) Hide();
        QueueLayoutRefresh();
    }

    private void Module_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => BeginLampDrag(sender, e);

    public void OnCardEvent(CardEvent ev)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => OnCardEvent(ev));
            return;
        }

        switch (ev.Kind)
        {
            case CardEventKind.Show:
                ShowCard(ev);
                break;
            case CardEventKind.Update:
                UpdateCard(ev);
                break;
            case CardEventKind.Hide:
                ForceRetractCard(ev.Session.SessionId, immediate: false);
                break;
        }
    }

    private void ShowCard(CardEvent ev)
    {
        var id = ev.Session.SessionId;
        if (ev.AutoHideAfterMs is not int stayMs)
        {
            ForceRetractCard(id, immediate: false);
            return;
        }
        if (!_modules.ContainsKey(id)) return;

        NoActivateHelper.EnsureNoActivate(this);
        if (!_cards.TryGetValue(id, out var card))
        {
            card = new CardWindow();
            card.RetractCompleted += OnCardRetractCompleted;
            card.CloseRequested += OnCardCloseRequested;
            card.SizeChanged += (_, _) => QueueLayoutRefresh();
            _cards.Add(id, card);
        }
        card.UpdateFrom(ev.Session);
        if (card.Phase == CardWindow.CardPhase.Retracting || !card.IsVisible)
            card.Park();
        _cardShowOrdinal[id] = ++_nextCardShowOrdinal;
        _pendingShows.Add(id);
        ReplaceCardTimer(id, stayMs);
        ReanchorAllCards(force: true);
    }

    private void UpdateCard(CardEvent ev)
    {
        if (!_cards.TryGetValue(ev.Session.SessionId, out var card)) return;
        card.UpdateFrom(ev.Session);
        ReanchorAllCards();
    }

    private void ForceRetractCard(string sessionId, bool immediate)
    {
        CancelCardTimer(sessionId);
        _pendingShows.Remove(sessionId);
        if (!_cards.TryGetValue(sessionId, out var card)) return;
        if (immediate || !card.IsVisible) card.RetractImmediate();
        else card.SlideBackToRightOfModule();
    }

    /// <summary>
    /// 右键 → 重命名此灯：让该模块的标签进入就地编辑模式。提交时经
    /// <see cref="OnModuleRenamed"/> 持久化。
    /// </summary>
    private void OnModuleRenameRequested(object? sender, EventArgs e)
    {
        if (sender is LampModuleView module && module.SessionId is not null)
        {
            module.BeginRename();
        }
    }

    /// <summary>
    /// 重命名提交（label 为空字符串 = 恢复默认 agent 名）。更新内存映射、
    /// 立即刷新标签文本并持久化到 indicator-state.json。
    /// </summary>
    private void OnModuleRenamed(object? sender, string label)
    {
        if (sender is not LampModuleView module || module.SessionId is not { } sessionId)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(label))
        {
            _customLabels.Remove(sessionId);
            module.AgentLabelText = module.DefaultLabelText;
        }
        else
        {
            _customLabels[sessionId] = label;
            module.AgentLabelText = label;
        }
        SaveUserState();
    }

    private void OnCardCloseRequested(object? sender, EventArgs e)
    {
        if (sender is CardWindow card && _cards.TryGetValue(card.SessionId, out var tracked)
            && ReferenceEquals(card, tracked))
            ForceRetractCard(card.SessionId, immediate: false);
    }

    private void OnCardRetractCompleted(object? sender, EventArgs e)
    {
        if (sender is not CardWindow card || !_cards.TryGetValue(card.SessionId, out var tracked)
            || !ReferenceEquals(card, tracked)) return;
        _cards.Remove(card.SessionId);
        _cardShowOrdinal.Remove(card.SessionId);
        _pendingShows.Remove(card.SessionId);
        card.Close();
        QueueLayoutRefresh();
    }

    private void TeardownAll()
    {
        CancelLampDrag();
        ++_cardLayoutVersion;
        foreach (var id in _cards.Keys.ToArray()) ForceRetractCard(id, immediate: true);
        _cardPlacements.Clear();
        _modules.Clear();
        _sessionUpdatedAt.Clear();
        _dismissedAt.Clear();
        _lampAutoClose.Clear();
        ModuleStack.Children.Clear();
        _rowPanels.Clear();
        _visibleGroups = Array.Empty<LampGroup>();
    }

    private void QueueLayoutRefresh()
    {
        if (_layoutRefreshQueued || Dispatcher.HasShutdownStarted) return;
        _layoutRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _layoutRefreshQueued = false;
            UpdateLayout();
            ReanchorAllCards();
        });
    }

    private void ShowNoActivate()
    {
        Show();
        NoActivateHelper.EnsureNoActivate(this);
    }

    private void ReplaceCardTimer(string sessionId, int? autoHideAfterMs)
    {
        CancelCardTimer(sessionId);
        if (autoHideAfterMs is not int ms) return;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            if (!_cardTimers.TryGetValue(sessionId, out var current) || !ReferenceEquals(current, timer))
            {
                return;
            }
            ForceRetractCard(sessionId, immediate: false);
        };
        _cardTimers[sessionId] = timer;
        _cardDeadlines[sessionId] = Environment.TickCount64 + ms;
        timer.Start();
    }

    private void CancelCardTimer(string sessionId)
    {
        _cardDeadlines.Remove(sessionId);
        if (_cardTimers.TryGetValue(sessionId, out var existing))
        {
            existing.Stop();
            _cardTimers.Remove(sessionId);
        }
    }
}
