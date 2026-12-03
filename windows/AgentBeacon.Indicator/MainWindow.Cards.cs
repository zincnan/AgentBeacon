using System.Windows;
using System.Windows.Media;
using AgentBeacon.Indicator.Core;

namespace AgentBeacon.Indicator;

public partial class MainWindow
{
    private Dictionary<string, CardRectangle> _cardPlacements = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingShows = new(StringComparer.Ordinal);
    private int _cardLayoutVersion;
    private bool _movingCardsAside;

    private void ReanchorAllCards(bool force = false)
    {
        if (_cards.Count == 0)
        {
            _cardPlacements.Clear();
            _movingCardsAside = false;
            return;
        }
        if (!IsVisible) return;

        var work = WindowScreenGeometry.GetWorkArea(this);
        var dpi = VisualTreeHelper.GetDpi(this);
        var safeTop = Math.Min(work.Bottom, work.Top + IndicatorUiConstants.LampTopSafeMargin * dpi.DpiScaleY);
        var workArea = new CardRectangle(work.Left, safeTop, work.Width, work.Bottom - safeTop);
        var inputs = new List<GroupedCardInput>();
        var lampRows = new List<CardRectangle>();
        long now = Environment.TickCount64;
        foreach (var group in _visibleGroups)
        {
            var row = _rowPanels[group.Id];
            var anchor = row.PointToScreen(new Point(0, row.ActualHeight / 2));
            var corner = row.PointToScreen(new Point());
            lampRows.Add(new CardRectangle(corner.X, corner.Y,
                row.ActualWidth * dpi.DpiScaleX, row.ActualHeight * dpi.DpiScaleY));
            for (int i = 0; i < group.Sessions.Count; i++)
            {
                string id = group.Sessions[i];
                // The stay timer is the lifetime of the notification,
                // including time spent hidden or waiting for an animation.
                if (!HasTimeLeft(id, now) || !_cards.TryGetValue(id, out var card)) continue;
                var size = card.MeasureCard();
                inputs.Add(new GroupedCardInput(id, group.Id, i, anchor.X, anchor.Y,
                    Math.Ceiling(size.Width * dpi.DpiScaleX), Math.Ceiling(size.Height * dpi.DpiScaleY),
                    _cardShowOrdinal[id]));
            }
        }

        var next = AnchoredCardLayout.Compute(inputs, workArea,
            IndicatorUiConstants.CardToModuleGap * dpi.DpiScaleX,
            IndicatorUiConstants.CardVerticalGap * dpi.DpiScaleX, lampRows);
        bool same = next.Count == _cardPlacements.Count && next.All(kv =>
            _cardPlacements.TryGetValue(kv.Key, out var slot) && slot == kv.Value);
        if (same && !force) return;

        int version = ++_cardLayoutVersion;
        var previous = _cardPlacements;
        _cardPlacements = new Dictionary<string, CardRectangle>(next, StringComparer.Ordinal);
        bool canAnimate = force && !_movingCardsAside;
        _movingCardsAside = false;

        foreach (var (id, card) in _cards.ToArray())
        {
            if (card.Phase == CardWindow.CardPhase.Retracting)
            {
                // Finish an outgoing card early if it is on the old screen
                // or reflow would occupy its slot before it finishes.
                if (previous.TryGetValue(id, out var oldSlot)
                    && (!work.Contains(new Rect(oldSlot.Left, oldSlot.Top, oldSlot.Width, oldSlot.Height))
                        || next.Values.Any(slot => slot.Intersects(oldSlot, 0)))) card.RetractImmediate();
                continue;
            }
            if (!next.ContainsKey(id) || _pendingShows.Contains(id)) card.Park();
        }

        var shown = next.Where(kv => _cards[kv.Key].IsVisible).ToArray();
        var entering = next.Where(kv => !_cards[kv.Key].IsVisible).ToArray();
        var moving = shown.Where(kv => !previous.TryGetValue(kv.Key, out var old) || old != kv.Value).ToArray();
        // Insertion translates existing cards left. Group reorder, resize,
        // removal, or a newer layout during motion takes effect immediately.
        bool slideAside = canAnimate && entering.Length > 0 && moving.Length > 0
            && CanSlideAside(shown, previous, lampRows);

        void Reveal()
        {
            if (version != _cardLayoutVersion) return;
            _movingCardsAside = false;
            foreach (var (id, slot) in entering)
            {
                if (!HasTimeLeft(id, Environment.TickCount64) || !_cards.TryGetValue(id, out var card)) continue;
                _pendingShows.Remove(id);
                card.RestartShow(slot);
            }
        }

        if (slideAside)
        {
            _movingCardsAside = true;
            int remaining = moving.Length;
            foreach (var (id, slot) in moving)
                _cards[id].MoveAside(slot, () => { if (--remaining == 0) Reveal(); });
        }
        else
        {
            foreach (var (id, slot) in shown) _cards[id].ReanchorTo(slot);
            Reveal();
        }
    }

    private static bool CanSlideAside(KeyValuePair<string, CardRectangle>[] shown,
        IReadOnlyDictionary<string, CardRectangle> previous, IReadOnlyList<CardRectangle> lampRows)
    {
        foreach (var (id, target) in shown)
        {
            if (!previous.TryGetValue(id, out var start) || start.Top != target.Top
                || start.Height != target.Height || start.Width != target.Width || target.Left > start.Left)
                return false;
            var swept = target with { Width = start.Right - target.Left };
            if (lampRows.Any(row => swept.Intersects(row, 0))) return false;
            foreach (var (otherId, otherTarget) in shown)
            {
                if (otherId == id || !previous.TryGetValue(otherId, out var otherStart)) continue;
                if (start.Top >= otherStart.Bottom || start.Bottom <= otherStart.Top) continue;
                // Both endpoints must keep the same left-to-right order.
                // A common easing curve then preserves the gap in flight.
                if ((start.Left < otherStart.Left) != (target.Left < otherTarget.Left)) return false;
            }
        }
        return true;
    }
}
