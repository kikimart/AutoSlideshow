using Android.Content;
using Android.Graphics;
using Android.Provider;
using Uri = Android.Net.Uri;
using Path = System.IO.Path;

namespace AutoSlideshow;

internal sealed record AndroidPage(MediaItem Item, int Index, int Count)
{
    public string Key => Item.Local ? Item.Location : Item.Name;
    public string CopyPath => Key;
    public string Name => Path.GetFileName(Item.Name);
    public string Label => Item.IsPdf ? $"{Name}  ·  PDF {Index + 1}/{Count}" : Name;


}

internal static class AndroidFavorites
{
    private const string Prefix = "AS-Favorite_";

    public static bool IsExport(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(stem[(stem.LastIndexOf('_') + 1)..], "N", out _);
    }

    public static void Save(ContentResolver resolver, Uri tree, AndroidPage page, Bitmap bitmap)
    {
        var stem = Path.GetFileNameWithoutExtension(page.Name);
        stem = string.Concat(stem.Take(60).Select(character => char.IsControl(character) ||
            character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : character));
        var name = $"{Prefix}{stem}_p{page.Index + 1:D4}_{DateTime.Now:yyyyMMdd-HHmmss}_{Guid.NewGuid():N}.png";
        using var parent = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree)!)!;
        using var document = DocumentsContract.CreateDocument(resolver, parent, "image/png", name)
            ?? throw new IOException("画像ファイルを作成できませんでした。");
        try
        {
            using var stream = resolver.OpenOutputStream(document, "w") ?? throw new IOException();
            if (!bitmap.Compress(Bitmap.CompressFormat.Png!, 100, stream))
                throw new IOException("画像を保存できませんでした。");
        }
        catch
        {
            try { DocumentsContract.DeleteDocument(resolver, document); }
            catch (Exception) { }
            throw;
        }
    }
}
