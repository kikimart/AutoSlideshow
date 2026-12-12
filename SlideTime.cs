using System.Globalization;

namespace AutoSlideshow;

internal static class SlideTime
{
    internal static bool TryParse(string? text, out decimal seconds)
    {
        const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        return (decimal.TryParse(text, style, CultureInfo.CurrentCulture, out seconds) ||
                decimal.TryParse(text, style, CultureInfo.InvariantCulture, out seconds)) && IsValid(seconds);
    }

    internal static bool IsValid(decimal seconds) => seconds is >= 0.1m and <= 600m &&
        decimal.Truncate(seconds * 1000) == seconds * 1000;
}
