namespace AutoSlideshow;

internal static class PageNavigation
{
    internal static int AutomaticStep(bool spread) => spread ? 2 : 1;

    internal static int Advance(int index, int step, int count, bool automatic = false)
    {
        var next = (long)index + step;
        if (automatic && next >= count)
            return 0;

        var remainder = next % count;
        return (int)(remainder < 0 ? remainder + count : remainder);
    }
}

internal sealed class PreviewSequence
{
    private readonly List<int> pages = [];
    private int cursor;

    internal int? Previous => cursor > 0 ? pages[cursor - 1] : null;
    internal int? Next => cursor + 1 < pages.Count ? pages[cursor + 1] : null;

    internal void Reset()
    {
        pages.Clear();
        cursor = 0;
    }

    internal void Present(int page, int direction, bool redraw, Func<int> next)
    {
        if (pages.Count == 0)
            pages.Add(page);
        else if (!redraw && direction < 0 && Previous == page)
            cursor--;
        else if (!redraw && direction > 0 && Next == page)
            cursor++;
        else if (!redraw || pages[cursor] != page)
        {
            Reset();
            pages.Add(page);
        }

        if (!Next.HasValue)
        {
            if (pages.Count == 513)
            {
                pages.RemoveAt(0);
                cursor--;
            }
            pages.Add(next());
        }
    }
}

internal enum PlaybackOrder { Sequential, Reverse, RandomPage, RandomFour, Shuffle, ShuffleFour }

internal sealed class AutomaticOrder
{
    internal static readonly string[] Names =
        ["順送り", "逆順", "1枚ごとにランダム", "4枚ごとにランダム", "シャッフル", "4枚ごとにシャッフル"];

    private readonly Queue<int> blocks = new();
    private int remaining;
    private int last = -1;
    private int previousCount;

    internal int Next(PlaybackOrder order, int index, int step, int count)
    {
        if (order == PlaybackOrder.Sequential)
            return index < 0 ? 0 : PageNavigation.Advance(index, step, count, automatic: true);
        if (order == PlaybackOrder.Reverse)
            return index >= step ? index - step : ((count - 1) / step) * step;
        if (order == PlaybackOrder.RandomPage)
            return Random.Shared.Next(count);

        if (previousCount != count || last != index)
        {
            blocks.Clear();
            remaining = 0;
        }
        previousCount = count;

        if (remaining > 0 && index + step < count)
        {
            remaining -= step;
            return last = index + step;
        }

        if (order == PlaybackOrder.RandomFour)
        {
            var start = Random.Shared.Next(count);
            remaining = Math.Min(4, count - start) - step;
            return last = start;
        }

        var size = order == PlaybackOrder.ShuffleFour ? 4 : step;
        if (blocks.Count == 0)
        {
            var indexes = Enumerable.Range(0, (count - 1) / size + 1).ToArray();
            Random.Shared.Shuffle(indexes.AsSpan());
            foreach (var block in indexes)
                blocks.Enqueue(block * size);
        }
        var next = blocks.Dequeue();
        remaining = Math.Min(size, count - next) - step;
        return last = next;
    }
}

