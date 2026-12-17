using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoSlideshow;
using Windows.Data.Pdf;

namespace AutoSlideshow.Desktop;

internal sealed record SlidePage(string Path, int Page, int PageCount, bool IsPdf)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Label => IsPdf ? $"{Name}  ·  PDF {Page + 1}/{PageCount}" : Name;
}

internal sealed class LocalSlides
{
    private readonly List<(MediaItem Item, int Start, int Pages)> entries = [];

    public int Count { get; private set; }

    public static IEnumerable<MediaItem> FromFolder(string folder, string? favorites)
    {
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var root = DirectoryPrefix(folder);
        var excluded = favorites is null ? null : DirectoryPrefix(favorites);
        if (excluded is not null && (excluded.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            !excluded.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            excluded = null;

        return Directory.EnumerateFiles(folder, "*", enumeration)
            .Where(path => (MediaItem.Supports(path) || IsTiff(path)) && !FavoriteExport.IsExport(path) &&
                (excluded is null || !path.StartsWith(excluded, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new MediaItem(path, path, true));
    }

    private static string DirectoryPrefix(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    private static bool IsTiff(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".tif" or ".tiff";
    public static async Task<LocalSlides> ScanAsync(IEnumerable<MediaItem> items, CancellationToken token, bool collage = false)
    {
        var slides = new LocalSlides();
        foreach (var item in collage ? CollageLayout.SelectItems(items) : items)
        {
            token.ThrowIfCancellationRequested();
            int pages;
            try
            {
                using var input = Open(item.Location);
                if (item.IsPdf)
                {
                    using var stream = input.AsRandomAccessStream();
                    var pdf = await PdfDocument.LoadFromStreamAsync(stream).AsTask(token);
                    pages = checked((int)pdf.PageCount);
                }
                else
                {
                    var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    pages = decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > 0 ? 1 : 0;
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                continue;
            }

            if (pages > 0 && pages <= int.MaxValue - slides.Count)
            {
                slides.entries.Add((item, slides.Count, pages));
                slides.Count += pages;
            }
        }
        return slides;
    }

    public int Find(string path, int page)
    {
        foreach (var entry in entries)
        {
            var comparison = entry.Item.Local ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (entry.Item.Name.Equals(path, comparison))
                return entry.Start + Math.Clamp(page, 0, entry.Pages - 1);
        }
        return -1;
    }

    public SlidePage Describe(int index)
    {
        var entry = Entry(index);
        return new(entry.Item.Name, index - entry.Start, entry.Pages, entry.Item.IsPdf);
    }

    private (MediaItem Item, int Start, int Pages) Entry(int index)
    {
        var low = 0;
        var high = entries.Count - 1;
        while (low < high)
        {
            var middle = low + (high - low + 1) / 2;
            if (entries[middle].Start <= index)
                low = middle;
            else
                high = middle - 1;
        }
        return entries[low];
    }

    public async Task<BitmapSource> RenderAsync(int index, int width, int height, CancellationToken token)
    {
        var entry = Entry(index);
        using var input = Open(entry.Item.Location);
        if (!entry.Item.IsPdf)
        {
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            var fitWidth = (long)frame.PixelWidth * height >= (long)frame.PixelHeight * width;
            input.Position = 0;
            return ReadBitmap(input, fitWidth ? Math.Min(width, frame.PixelWidth) : 0,
                fitWidth ? 0 : Math.Min(height, frame.PixelHeight));
        }

        using var original = input.AsRandomAccessStream();
        var document = await PdfDocument.LoadFromStreamAsync(original).AsTask(token);
        using var page = document.GetPage((uint)(index - entry.Start));
        var size = page.Size;
        var scale = Math.Min(width / size.Width, height / size.Height);
        using var rendered = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, size.Width * scale),
            DestinationHeight = (uint)Math.Max(1, size.Height * scale)
        }).AsTask(token);
        rendered.Seek(0);
        using var stream = rendered.AsStreamForRead();
        return ReadBitmap(stream, 0, 0);
    }

    public async Task<BitmapSource> RenderCollageAsync(int index, int width, int height, int collageCount, CollageStyle style, CancellationToken token)
    {
        var photos = new List<BitmapSource>();
        for (var page = index; page < index + Math.Min(collageCount, Count - index); page++)
        {
            token.ThrowIfCancellationRequested();
            photos.Add(await Task.Run(() => RenderAsync(page, width, height, token), token));
        }
        var boxes = CollageLayout.Calculate(photos.Select(photo => (double)photo.PixelWidth / photo.PixelHeight).ToArray(), width, height, style);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            for (var i = 0; i < photos.Count; i++)
            {
                var box = boxes[i];
                drawing.DrawImage(photos[i], new Rect(box.Left, box.Top, box.Width, box.Height));
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static FileStream Open(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static BitmapSource ReadBitmap(Stream stream, int width, int height)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.DecodePixelWidth = width;
        bitmap.DecodePixelHeight = height;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
