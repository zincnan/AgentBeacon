using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AgentBeacon.Indicator.Core;
using WinForms = System.Windows.Forms;

namespace AgentBeacon.Indicator;

public partial class MainWindow
{
    private readonly IndicatorStateStore? _stateStore;
    private readonly IndicatorState _state;
    private readonly LampGroupLayout _groups;
    private readonly Dictionary<string, StackPanel> _rowPanels = new(StringComparer.Ordinal);
    private IReadOnlyList<LampGroup> _visibleGroups = Array.Empty<LampGroup>();
    private bool _positionRestored;
    private bool _movingPanel;
    private bool _dragWholePanel;
    private Point _originalPanelLocation;
    private bool _panelWasMoved;
    private string? _dragSessionId;
    private Point _dragStart;
    private bool _dragStarted;
    private Window? _dragGhost;
    private Border? _dragGhostBorder;
    private TextBlock? _dragWarning;
    private DispatcherTimer? _dragEscapeTimer;

    private void SaveUserState() => _stateStore?.Save(_state);

    private static void DetachModule(LampModuleView module)
    {
        if (module.Parent is Panel parent) parent.Children.Remove(module);
    }

    private void RenderGroupRows()
    {
        var groups = _groups.VisibleGroups(_modules.Keys);
        foreach (var obsolete in _rowPanels.Keys.Except(groups.Select(g => g.Id)).ToArray())
        {
            var row = _rowPanels[obsolete];
            row.Children.Clear();
            ModuleStack.Children.Remove(row);
            _rowPanels.Remove(obsolete);
        }
        for (int rowIndex = 0; rowIndex < groups.Count; rowIndex++)
        {
            var group = groups[rowIndex];
            if (!_rowPanels.TryGetValue(group.Id, out var row))
            {
                row = new StackPanel { Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right };
                _rowPanels.Add(group.Id, row);
            }
            if (ModuleStack.Children.IndexOf(row) != rowIndex)
            {
                ModuleStack.Children.Remove(row);
                ModuleStack.Children.Insert(rowIndex, row);
            }
            bool compact = group.Sessions.Count > 1;
            row.Margin = new Thickness(0, 0, compact ? IndicatorUiConstants.GroupedRowRightInset : 0,
                rowIndex == groups.Count - 1 ? 0 : IndicatorUiConstants.ModuleGap);
            for (int i = 0; i < group.Sessions.Count; i++)
            {
                var module = _modules[group.Sessions[i]];
                module.SetCompactLayout(compact);
                if (row.Children.IndexOf(module) != i)
                {
                    DetachModule(module);
                    row.Children.Insert(i, module);
                }
                module.Margin = new Thickness(0, 0,
                    i == group.Sessions.Count - 1 ? 0 : IndicatorUiConstants.GroupedModuleGap, 0);
            }
        }
        _visibleGroups = groups;
    }

    private void RestorePanelPosition()
    {
        if (_positionRestored || !IsVisible) return;
        _positionRestored = true;
        if (_state.Panel is not { } saved) return;
        var screen = WinForms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == saved.Monitor)
            ?? WinForms.Screen.PrimaryScreen;
        if (screen is null) return;
        var work = screen.WorkingArea;
        // Establish DPI well inside the target screen before applying the
        // saved offsets. A right-edge staging point can put most of a wide
        // group on the adjoining screen, especially when restoring left.
        var bounds = WindowScreenGeometry.GetBounds(this);
        WindowScreenGeometry.Move(this, work.Left + Math.Max(0, (work.Width - bounds.Width) / 2),
            work.Top + Math.Max(0, (work.Height - bounds.Height) / 2));
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = ActualWidth * dpi.DpiScaleX;
        double height = ActualHeight * dpi.DpiScaleY;
        var left = Math.Clamp(work.Right - saved.RightDip * dpi.DpiScaleX - width,
            work.Left, Math.Max(work.Left, work.Right - width));
        var top = Math.Clamp(work.Top + saved.TopDip * dpi.DpiScaleY,
            work.Top, Math.Max(work.Top, work.Bottom - Math.Min(height, IndicatorUiConstants.ModuleHeight * dpi.DpiScaleY)));
        WindowScreenGeometry.Move(this, left, top);
    }

    private void SavePanelPosition()
    {
        var bounds = WindowScreenGeometry.GetBounds(this);
        var screen = WinForms.Screen.FromRectangle(new System.Drawing.Rectangle(
            (int)bounds.Left, (int)bounds.Top, (int)bounds.Width, (int)bounds.Height));
        var dpi = VisualTreeHelper.GetDpi(this);
        _state.Panel = new PanelPosition { Monitor = screen.DeviceName,
            RightDip = (screen.WorkingArea.Right - bounds.Right) / dpi.DpiScaleX,
            TopDip = (bounds.Top - screen.WorkingArea.Top) / dpi.DpiScaleY };
        SaveUserState();
    }

    private void BeginLampDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || sender is not LampModuleView module
            || module.IsRenaming || module.SessionId is null) return;
        e.Handled = true;
        CancelLampDrag();
        _dragSessionId = module.SessionId;
        _dragWholePanel = WindowScreenGeometry.ShiftPressed;
        _originalPanelLocation = WindowScreenGeometry.GetBounds(this).TopLeft;
        _panelWasMoved = _userMoved;
        _dragStart = PointToScreen(e.GetPosition(this));
        if (!Mouse.Capture(this, CaptureMode.SubTree)) { CancelLampDrag(); return; }
        // Escape must work while the foreground editor retains keyboard focus.
        // Poll only for the lifetime of this mouse gesture, never while idle.
        _dragEscapeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _dragEscapeTimer.Tick += (_, _) => { if (WindowScreenGeometry.EscapePressed) CancelLampDrag(); };
        _dragEscapeTimer.Start();
    }

    private void OnLampDragMove(object sender, MouseEventArgs e)
    {
        if (_dragSessionId is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { CancelLampDrag(); return; }
        var position = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        var delta = position - _dragStart;
        if (!_dragStarted)
        {
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY) return;
            if (!_modules.TryGetValue(_dragSessionId, out var module)) { CancelLampDrag(); return; }
            _dragStarted = true;
            if (_dragWholePanel)
            {
                _movingPanel = _userMoved = true;
            }
            else
            {
                ShowDragGhost(module);
            }
        }
        if (_movingPanel)
        {
            MovePanelBy(delta);
        }
        else
        {
            DrawDropPreview(position);
            var work = WinForms.Screen.FromPoint(new System.Drawing.Point((int)position.X, (int)position.Y)).WorkingArea;
            WindowScreenGeometry.Move(_dragGhost!, Math.Min(position.X + 12 * dpi.DpiScaleX, work.Right - 135 * dpi.DpiScaleX),
                Math.Min(position.Y + 12 * dpi.DpiScaleY, work.Bottom - 140 * dpi.DpiScaleY));
        }
        e.Handled = true;
    }

    private void ShowDragGhost(LampModuleView module)
    {
        _dragGhostBorder = new Border { BorderThickness = new Thickness(2), BorderBrush = Brushes.DodgerBlue,
            Child = new Rectangle { Width = module.ActualWidth, Height = module.ActualHeight,
                Fill = new VisualBrush(module) }, IsHitTestVisible = false };
        _dragWarning = new TextBlock { Text = "这一排放不下更多灯", Foreground = Brushes.White,
            Background = Brushes.DarkRed, Padding = new Thickness(6), Visibility = Visibility.Collapsed };
        var preview = new StackPanel();
        preview.Children.Add(_dragGhostBorder);
        preview.Children.Add(_dragWarning);
        _dragGhost = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowActivated = false, Focusable = false,
            ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual, IsHitTestVisible = false,
            Title = "AgentBeacon Drag", Content = preview, Opacity = 0.8 };
        _dragGhost.Left = Left;
        _dragGhost.Top = Top;
        _dragGhost.Show();
        NoActivateHelper.EnsureNoActivate(_dragGhost);
        WindowScreenGeometry.MakeClickThrough(_dragGhost);
    }

    private sealed record LampDrop(string? GroupId, string? BeforeSession, string? BeforeGroup,
        Rect Marker, bool Valid);

    private LampDrop FindDrop(Point screenPoint)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = WindowScreenGeometry.GetWorkArea(this);
        // The actual gap between two rows remains a split target even
        // though each row has a forgiving snap area on its outer edges.
        for (int i = 1; i < _visibleGroups.Count; i++)
        {
            var previous = _rowPanels[_visibleGroups[i - 1].Id];
            var following = _rowPanels[_visibleGroups[i].Id];
            double bottom = previous.PointToScreen(new Point(0, previous.ActualHeight)).Y;
            double top = following.PointToScreen(new Point()).Y;
            if (screenPoint.Y >= bottom && screenPoint.Y < top)
                return SplitDrop(_visibleGroups[i].Id);
        }
        foreach (var group in _visibleGroups)
        {
            var row = _rowPanels[group.Id];
            var origin = row.PointToScreen(new Point());
            var bounds = new Rect(origin, new Size(row.ActualWidth * dpi.DpiScaleX,
                row.ActualHeight * dpi.DpiScaleY));
            var snap = bounds;
            snap.Inflate(24 * dpi.DpiScaleX, 12 * dpi.DpiScaleY);
            if (!snap.Contains(screenPoint)) continue;
            var otherIds = group.Sessions.Where(id => id != _dragSessionId).ToArray();
            string? before = otherIds.FirstOrDefault(id => screenPoint.X <
                _modules[id].PointToScreen(new Point(_modules[id].ActualWidth / 2, 0)).X);
            double x = before is null ? bounds.Right : _modules[before].PointToScreen(new Point()).X;
            if (before is not null && before != group.Sessions[0])
                x -= IndicatorUiConstants.GroupedModuleGap * dpi.DpiScaleX / 2;
            int count = otherIds.Length + 1;
            double width = count == 1 ? IndicatorUiConstants.ModuleWidth :
                count * IndicatorUiConstants.GroupedModuleWidth + (count - 1) * IndicatorUiConstants.GroupedModuleGap
                + IndicatorUiConstants.GroupedRowRightInset;
            bool valid = (width + 2 * IndicatorUiConstants.LampRightMargin) * dpi.DpiScaleX <= work.Width;
            var markerStart = LayoutRoot.PointFromScreen(new Point(x, bounds.Top));
            return new LampDrop(group.Id, before, null,
                new Rect(Math.Clamp(markerStart.X - 1.5, 0, Math.Max(0, ActualWidth - 3)),
                    markerStart.Y, 3, row.ActualHeight), valid);
        }
        string? next = _visibleGroups.FirstOrDefault(g => screenPoint.Y <
            _rowPanels[g.Id].PointToScreen(new Point(0, _rowPanels[g.Id].ActualHeight / 2)).Y)?.Id;
        return SplitDrop(next);
    }

    private LampDrop SplitDrop(string? beforeGroup)
    {
        double y = beforeGroup is null ? ModuleStack.ActualHeight - 3 :
            _rowPanels[beforeGroup].TranslatePoint(new Point(), LayoutRoot).Y - IndicatorUiConstants.ModuleGap / 2;
        return new LampDrop(null, null, beforeGroup,
            new Rect(0, Math.Max(0, y), Math.Max(ActualWidth, 3), 3), true);
    }

    private void DrawDropPreview(Point point)
    {
        var drop = FindDrop(point);
        DropOverlay.Children.Clear();
        var marker = new Rectangle { Width = drop.Marker.Width, Height = drop.Marker.Height,
            Fill = drop.Valid ? Brushes.DodgerBlue : Brushes.IndianRed };
        Canvas.SetLeft(marker, drop.Marker.Left);
        Canvas.SetTop(marker, drop.Marker.Top);
        DropOverlay.Children.Add(marker);
        if (_dragGhostBorder is not null)
            _dragGhostBorder.BorderBrush = drop.Valid ? Brushes.DodgerBlue : Brushes.IndianRed;
        if (_dragWarning is not null)
            _dragWarning.Visibility = drop.Valid ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnLampDragUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragSessionId is null) return;
        e.Handled = true;
        var id = _dragSessionId;
        if (!_dragStarted || !IsMouseCaptured || WindowScreenGeometry.EscapePressed)
        {
            CancelLampDrag();
            return;
        }
        if (_movingPanel)
        {
            MovePanelBy(PointToScreen(e.GetPosition(this)) - _dragStart);
            _movingPanel = false;
            CancelLampDrag();
            SavePanelPosition();
            return;
        }
        var drop = FindDrop(PointToScreen(e.GetPosition(this)));
        CancelLampDrag();
        ApplyLampDrop(id, drop);
    }

    private void OnLampCaptureLost(object sender, MouseEventArgs e)
    {
        if (_dragSessionId is not null && !IsMouseCaptured) CancelLampDrag();
    }

    private void MovePanelBy(Vector delta) => WindowScreenGeometry.Move(this,
        _originalPanelLocation.X + delta.X, _originalPanelLocation.Y + delta.Y);

    private void ApplyLampDrop(string id, LampDrop? drop)
    {
        if (drop is not { Valid: true } || !_modules.ContainsKey(id)) return;
        bool changed = drop.GroupId is not null ? _groups.Join(id, drop.GroupId, drop.BeforeSession)
            : _groups.Split(id, drop.BeforeGroup);
        if (changed)
        {
            RenderGroupRows();
            UpdateLayout();
            SaveUserState();
            ReanchorAllCards();
        }
    }

    private void CancelLampDrag()
    {
        _dragSessionId = null;
        _dragStarted = false;
        _dragWholePanel = false;
        if (_movingPanel)
        {
            if (IsVisible) WindowScreenGeometry.Move(this, _originalPanelLocation.X, _originalPanelLocation.Y);
            _userMoved = _panelWasMoved;
            _movingPanel = false;
        }
        _dragEscapeTimer?.Stop();
        _dragEscapeTimer = null;
        _dragGhost?.Close();
        _dragGhost = null;
        _dragGhostBorder = null;
        _dragWarning = null;
        DropOverlay.Children.Clear();
        if (Mouse.Captured == this) Mouse.Capture(null);
    }
}
