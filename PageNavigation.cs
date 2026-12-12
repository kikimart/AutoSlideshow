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
