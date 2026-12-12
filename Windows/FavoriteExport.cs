using System.IO;
using System.Windows.Media.Imaging;

namespace AutoSlideshow.Desktop;

internal static class FavoriteExport
{
    private const string Prefix = "AS-Favorite_";

    public static bool IsExport(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name[(name.LastIndexOf('_') + 1)..], "N", out _);
    }

    public static void Save(string folder, SlidePage page, BitmapSource bitmap)
    {
        Directory.CreateDirectory(folder);
        var stem = Path.GetFileNameWithoutExtension(page.Name);
        var invalid = Path.GetInvalidFileNameChars();
        stem = string.Concat(stem.Take(70).Select(character => invalid.Contains(character) ? '_' : character));
        var name = $"{Prefix}{stem}_p{page.Page + 1:D4}_{DateTime.Now:yyyyMMdd-HHmmss}_{Guid.NewGuid():N}.png";
        var destination = Path.Combine(folder, name);
        var temporary = destination + ".tmp";
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                encoder.Save(output);
            File.Move(temporary, destination);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
