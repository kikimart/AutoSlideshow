using Android.Content;
using Android.Graphics;
using Android.Graphics.Pdf;
using Uri = Android.Net.Uri;

namespace AutoSlideshow;

internal sealed class SlideDeck(ContentResolver resolver, string scratch) : IDisposable
{
    private PdfRenderer? pdf;
    private MediaItem? pdfItem;
    private string? temporary;
    private readonly List<(MediaItem Item, int Start, int Pages)> entries = [];

    public int Count { get; private set; }

    public void Load(IEnumerable<MediaItem> items, CancellationToken token)
    {
        Dispose();
        entries.Clear();
        Count = 0;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            int pages;
            try
            {
                if (item.IsPdf)
                {
                    string? copy = null;
                    try
                    {
                        using var document = Media.OpenPdf(resolver, item, scratch, out copy);
                        try { pages = document.PageCount; }
                        finally { document.Close(); }
                    }
                    finally
                    {
                        DeleteTemporary(copy);
                    }
                }
                else
                {
                    using var input = OpenImage(item);
                    using var options = new BitmapFactory.Options { InJustDecodeBounds = true };
                    BitmapFactory.DecodeStream(input, null, options)?.Dispose();
                    pages = options.OutWidth > 0 && options.OutHeight > 0 ? 1 : 0;
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                continue;
            }

            if (pages > 0 && pages <= int.MaxValue - Count)
            {
                entries.Add((item, Count, pages));
                Count += pages;
            }
        }
    }

    public int Find(string key, int page)
    {
        foreach (var entry in entries)
        {
            if (string.Equals(entry.Item.Local ? entry.Item.Location : entry.Item.Name, key, StringComparison.Ordinal))
                return entry.Start + Math.Clamp(page, 0, entry.Pages - 1);
        }

        return -1;
    }

    public AndroidPage Describe(int index)
    {
        var entry = Entry(index);
        return new(entry.Item, index - entry.Start, entry.Pages);
    }

    private (MediaItem Item, int Start, int Pages) Entry(int index)
    {
        var low = 0;
        var high = entries.Count - 1;
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            if (entries[mid].Start <= index)
                low = mid;
            else
                high = mid - 1;
        }

        return entries[low];
    }

    public Bitmap Render(int index, int width, int height)
    {
        var (item, start, _) = Entry(index);
        if (pdfItem != item)
            Dispose();
        if (!item.IsPdf)
            return Media.DecodeImage(() => OpenImage(item), width, height);

        if (pdf is null)
        {
            DeleteTemporary(temporary);
            pdf = Media.OpenPdf(resolver, item, scratch, out temporary);
            pdfItem = item;
        }
        return Media.RenderPage(pdf, index - start, width, height);
    }

    public Bitmap RenderCollage(int index, int width, int height, int collageCount, CollageStyle style, CancellationToken token)
    {
        var photos = new List<Bitmap>();
        try
        {
            for (var page = index; page < index + Math.Min(collageCount, Count - index); page++)
            {
                token.ThrowIfCancellationRequested();
                photos.Add(Render(page, width, height));
            }
            var boxes = CollageLayout.Calculate(photos.Select(photo => (double)photo.Width / photo.Height).ToArray(), width, height, style);
            var result = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!)!;
            try
            {
                using var canvas = new Canvas(result);
                using var paint = new Paint(PaintFlags.FilterBitmap);
                canvas.DrawColor(Color.Black);
                for (var i = 0; i < photos.Count; i++)
                {
                    var box = boxes[i];
                    using var rect = new RectF((float)box.Left, (float)box.Top, (float)(box.Left + box.Width), (float)(box.Top + box.Height));
                    canvas.DrawBitmap(photos[i], null, rect, paint);
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
        finally
        {
            foreach (var photo in photos)
                photo.Dispose();
        }
    }

    private Stream OpenImage(MediaItem item) => item.Local
        ? resolver.OpenInputStream(Uri.Parse(item.Location)!) ?? throw new IOException()
        : File.OpenRead(item.Location);

    public void Dispose()
    {
        if (pdf is not null)
        {
            pdf.Close();
            pdf.Dispose();
        }
        pdf = null;
        pdfItem = null;
        DeleteTemporary(temporary);
        temporary = null;
    }

    private static void DeleteTemporary(string? file)
    {
        if (file is null)
            return;
        try { File.Delete(file); }
        catch (IOException) { }
    }
}
