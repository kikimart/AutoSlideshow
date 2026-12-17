using System.IO;
using System.Text.Json;
using Jint;

namespace AutoSlideshow;

internal enum CollageStyle { Flickr, Featured, FullWidth }

internal static class CollageLayout
{
    private static readonly string Script = LoadScript();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    internal static readonly string[] StyleNames = ["Flickr組写真", "Flickr組写真（メイン＋サブ）", "全幅メイン＋余白サブ"];

    internal const int DefaultCount = 3;
    internal const int MinCount = 2;
    internal const int MaxCount = 12;
    internal static readonly int[] Counts = Enumerable.Range(MinCount, MaxCount - MinCount + 1).ToArray();
    internal static int Start(int index, int size) => index / size * size;
    internal static int Advance(int index, int step, int count, int size) =>
        PageNavigation.Advance(index / size, step, (count - 1) / size + 1) * size;

    internal static MediaItem[] SelectItems(IEnumerable<MediaItem> source)
    {
        var items = source.ToArray();
        var photos = items.Where(item => !item.IsPdf).ToArray();
        if (photos.Length == 0)
            return items;

        Random.Shared.Shuffle(photos.AsSpan());
        return photos;
    }

    internal sealed record Box(double Left, double Top, double Width, double Height);
    private sealed record Layout(double ContainerHeight, Box[] Boxes);

    internal static Box[] Calculate(double[] ratios, int width, int height, CollageStyle style)
    {
        if (style == CollageStyle.Flickr || ratios.Length < 2)
            return CalculateRows(ratios, width, height, false);

        const double mainShare = 0.68;
        const double inset = 0.012;
        var fullWidth = style == CollageStyle.FullWidth;
        var sideBySide = !fullWidth && width >= height;
        var mainHeight = fullWidth ? 0.76 : mainShare;
        var main = sideBySide
            ? new Box(width * inset, height * inset, width * (mainShare - 2 * inset), height * (1 - 2 * inset))
            : new Box(width * inset, height * inset, width * (1 - 2 * inset), height * (mainHeight - 2 * inset));
        var side = sideBySide
            ? new Box(width * mainShare, height * inset, width * (1 - mainShare - inset), height * (1 - 2 * inset))
            : new Box(width * inset, height * mainHeight, width * (1 - 2 * inset), height * (1 - mainHeight - inset));
        var sideWidth = Math.Max(1, (int)Math.Round(side.Width));
        var sideHeight = Math.Max(1, (int)Math.Round(side.Height));
        var tiles = CalculateRows(ratios[1..], sideWidth, sideHeight, true);
        var lead = Fit(main, ratios[0]);
        var largestTile = tiles.Max(tile => tile.Width * side.Width / sideWidth * tile.Height * side.Height / sideHeight);
        var scale = Math.Min(1, Math.Sqrt(0.65 * lead.Width * lead.Height / largestTile));
        return [lead, .. tiles.Select((tile, index) => Fit(new Box(
            side.Left + side.Width * (0.5 + (tile.Left / sideWidth - 0.5) * scale),
            side.Top + side.Height * (0.5 + (tile.Top / sideHeight - 0.5) * scale),
            side.Width * tile.Width / sideWidth * scale,
            side.Height * tile.Height / sideHeight * scale), ratios[index + 1]))];
    }

    private static Box Fit(Box frame, double ratio)
    {
        var width = Math.Min(frame.Width, frame.Height * ratio);
        var height = width / ratio;
        return new Box(frame.Left + (frame.Width - width) / 2, frame.Top + (frame.Height - height) / 2, width, height);
    }

    private static Box[] CalculateRows(double[] ratios, int width, int height, bool featured)
    {
        var engine = new Engine().Execute(Script).Execute("""
            function layoutPhotos(ratios, width, height, featured) {
                const layoutWidth = featured ? 1200 : width;
                return JSON.stringify(justifiedLayout(JSON.parse(ratios), {
                    containerWidth: layoutWidth, containerPadding: featured ? 12 : 0,
                    boxSpacing: featured ? 8 : Math.min(12, width * 0.015),
                    targetRowHeight: featured ? Math.max(80, Math.min(1100, layoutWidth * height / width * 0.46)) : height * 0.48,
                    showWidows: true, widowLayoutStyle: 'justify'
                }));
            }
            """);
        var json = engine.Invoke("layoutPhotos", JsonSerializer.Serialize(ratios), width, height, featured).AsString();
        var layout = JsonSerializer.Deserialize<Layout>(json, JsonOptions)
            ?? throw new InvalidDataException("Flickr layout returned no geometry.");
        var layoutWidth = featured ? 1200 : width;
        var scale = Math.Min((double)width / layoutWidth, height / layout.ContainerHeight);
        var x = (width - layoutWidth * scale) / 2;
        var y = (height - layout.ContainerHeight * scale) / 2;
        return layout.Boxes.Select(box => new Box(x + box.Left * scale, y + box.Top * scale,
            box.Width * scale, box.Height * scale)).ToArray();
    }

    private static string LoadScript()
    {
        using var stream = typeof(CollageLayout).Assembly.GetManifestResourceStream("AutoSlideshow.JustifiedLayout")
            ?? throw new InvalidOperationException("Flickr layout is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
