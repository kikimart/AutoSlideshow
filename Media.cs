using Android.Content;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.Provider;
using Path = System.IO.Path;
using Uri = Android.Net.Uri;

namespace AutoSlideshow;

internal static class Media
{
    public static List<MediaItem> Scan(ContentResolver resolver, Uri tree, CancellationToken token)
    {
        var result = new List<MediaItem>();
        var root = DocumentsContract.GetTreeDocumentId(tree)!;
        var folders = new Stack<(string Id, string Prefix)>();
        var visited = new HashSet<string>();
        folders.Push((root, ""));
        while (folders.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(folder.Id))
                continue;
            var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, folder.Id)!;
            using var cursor = resolver.Query(children, ["document_id", "_display_name", "mime_type"],
                null, null, null) ?? throw new IOException("フォルダーを読み込めません。");
            while (cursor.MoveToNext())
            {
                token.ThrowIfCancellationRequested();
                var id = cursor.GetString(0)!;
                var name = folder.Prefix + cursor.GetString(1);
                if (cursor.GetString(2) == "vnd.android.document/directory")
                    folders.Push((id, name + "/"));
                else if (MediaItem.Supports(name) && !AndroidFavorites.IsExport(name))
                    result.Add(new(name, DocumentsContract.BuildDocumentUriUsingTree(tree, id)!.ToString()!, true));
            }
        }
        return result.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Name, StringComparer.Ordinal).ToList();
    }

    public static string DisplayName(ContentResolver resolver, Uri uri, string fallback)
    {
        using var cursor = resolver.Query(uri, ["_display_name"], null, null, null);
        return cursor?.MoveToFirst() == true ? cursor.GetString(0) ?? fallback : fallback;
    }

    public static Bitmap DecodeImage(Func<Stream> open, int width, int height)
    {
        using var options = new BitmapFactory.Options { InJustDecodeBounds = true };
        using (var input = open())
            BitmapFactory.DecodeStream(input, null, options)?.Dispose();
        if (options.OutWidth <= 0 || options.OutHeight <= 0)
            throw new IOException("画像を読み込めません。");

        options.InSampleSize = 1;
        while (options.OutWidth / options.InSampleSize > width * 2 ||
               options.OutHeight / options.InSampleSize > height * 2)
            options.InSampleSize *= 2;
        options.InJustDecodeBounds = false;
        using var stream = open();
        return BitmapFactory.DecodeStream(stream, null, options)
            ?? throw new IOException("画像を読み込めません。");
    }

    public static PdfRenderer OpenPdf(ContentResolver resolver, MediaItem item, string scratch, out string? temporary)
    {
        temporary = null;
        if (item.Local)
        {
            var uri = Uri.Parse(item.Location)!;
            var descriptor = resolver.OpenFileDescriptor(uri, "r") ?? throw new IOException();
            try
            {
                return new PdfRenderer(descriptor);
            }
            catch (Java.Lang.IllegalArgumentException)
            {
                descriptor.Close();
                descriptor.Dispose();
                temporary = Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".pdf");
                using var source = resolver.OpenInputStream(uri) ?? throw new IOException();
                using var output = File.Create(temporary);
                source.CopyTo(output);
            }
            catch
            {
                descriptor.Close();
                descriptor.Dispose();
                throw;
            }
        }

        using var file = new Java.IO.File(temporary ?? item.Location);
        var local = ParcelFileDescriptor.Open(file, ParcelFileMode.ReadOnly)!;
        try
        {
            return new PdfRenderer(local);
        }
        catch
        {
            local.Close();
            local.Dispose();
            throw;
        }
    }

    public static Bitmap RenderPage(PdfRenderer pdf, int index, int width, int height)
    {
        using var page = pdf.OpenPage(index)!;
        Bitmap? bitmap = null;
        try
        {
            try
            {
                var scale = Math.Min((double)width / page.Width, (double)height / page.Height);
                bitmap = Bitmap.CreateBitmap(Math.Max(1, (int)(page.Width * scale)),
                    Math.Max(1, (int)(page.Height * scale)), Bitmap.Config.Argb8888!)!;
                bitmap.EraseColor(Color.White);
                page.Render(bitmap, null, null, PdfRenderMode.ForDisplay);
            }
            finally
            {
                page.Close();
            }
            return bitmap;
        }
        catch
        {
            bitmap?.Dispose();
            throw;
        }
    }
}
