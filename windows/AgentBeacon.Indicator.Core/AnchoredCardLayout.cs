namespace AgentBeacon.Indicator.Core;

public readonly record struct CardRectangle(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool Intersects(CardRectangle other, double gap) => Left < other.Right + gap
        && Right > other.Left - gap && Top < other.Bottom + gap && Bottom > other.Top - gap;
}

public sealed record GroupedCardInput(string SessionId, string GroupId, int LampOrder,
    double GroupLeft, double GroupCenterY, double Width, double Height, long ShowOrdinal);

/// <summary>Fit newest cards first, but always render them in their lamps' reading order.</summary>
public static class AnchoredCardLayout
{
    public static IReadOnlyDictionary<string, CardRectangle> Compute(
        IReadOnlyList<GroupedCardInput> inputs, CardRectangle workArea, double lampGap, double cardGap,
        IReadOnlyList<CardRectangle>? lampRows = null)
    {
        var accepted = new List<GroupedCardInput>();
        Dictionary<string, CardRectangle> placements = new(StringComparer.Ordinal);
        foreach (var candidate in inputs.OrderByDescending(c => c.ShowOrdinal)
                     .ThenBy(c => c.SessionId, StringComparer.Ordinal))
        {
            if (candidate.Width <= 0 || candidate.Height <= 0
                || candidate.Width > workArea.Width || candidate.Height > workArea.Height) continue;
            var proposed = accepted.Append(candidate).ToArray();
            var next = new Dictionary<string, CardRectangle>(StringComparer.Ordinal);
            bool fits = true;
            foreach (var group in proposed.GroupBy(c => c.GroupId))
            {
                var cards = group.OrderBy(c => c.LampOrder).ToArray();
                var right = Math.Min(workArea.Right, cards[0].GroupLeft - lampGap);
                double left = right - cards.Sum(c => c.Width) - cardGap * (cards.Length - 1);
                if (left < workArea.Left) { fits = false; break; }
                foreach (var card in cards)
                {
                    var top = Math.Clamp(card.GroupCenterY - card.Height / 2,
                        workArea.Top, workArea.Bottom - card.Height);
                    var rectangle = new CardRectangle(left, top, card.Width, card.Height);
                    if (next.Values.Any(other => rectangle.Intersects(other, cardGap))
                        || lampRows?.Any(row => rectangle.Intersects(row, 0)) == true)
                    { fits = false; break; }
                    next.Add(card.SessionId, rectangle);
                    left += card.Width + cardGap;
                }
                if (!fits) break;
            }
            if (!fits) continue;
            accepted.Add(candidate);
            placements = next;
        }
        return placements;
    }
}
