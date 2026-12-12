using System.Globalization;
using System.Text;

namespace Tullivo.Prototype;

// Paths in the catalogue are relative to the chosen folder. The library can move
// with its .tullivo subfolder without rewriting any stored paths.
internal sealed class LibraryEntry
{
    public string Id { get; set; } = ""; // SHA-256 of the original bytes
    public string RelativePath { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public bool IsVideo { get; set; }
    public long Length { get; set; }
    public long ModifiedTicks { get; set; }
    public long CameraTicks { get; set; }
    public long ImportedTicks { get; set; }
    public string Batch { get; set; } = "";
    public string[] Tags { get; set; } = [];
    public string[] Suggestions { get; set; } = [];
    public bool Favourite { get; set; }
    private string? _note;
    public string Note { get => _note ?? ""; set => _note = value; }

    [LiteDB.BsonIgnore] public DateTime Captured => new(CameraTicks, DateTimeKind.Unspecified);
    [LiteDB.BsonIgnore] public DateTime Imported => new DateTime(ImportedTicks, DateTimeKind.Utc).ToLocalTime();

    public MediaItem Media(string root) =>
        new(LibraryPaths.Resolve(root, RelativePath), RelativePath, Length, new DateTime(ModifiedTicks, DateTimeKind.Utc), IsVideo);

    public LibraryEntry Edited(string[] tags, bool favourite, string note)
    {
        var copy = (LibraryEntry)MemberwiseClone();
        copy.Tags = tags;
        copy.Favourite = favourite;
        copy.Note = note;
        return copy;
    }
}

internal static class WildlifeTags
{
    public static readonly string[] Animals = ["Deer", "Bird", "Fox", "Badger", "Hedgehog", "Rabbit", "Squirrel", "Cat", "Dog", "Person"];
    public static readonly string[] Places = ["Garden", "Woods", "Field", "Pond"];
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    public static string[] Parse(string? text) => Normalise((text ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    public static string[] Normalise(IEnumerable<string> tags) => tags
        .Select(x => string.Join(" ", x.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        .Where(x => x.Length > 0).Select(x => x.Normalize(NormalizationForm.FormC)).Distinct(Comparer).ToArray();
    public static string[] Toggle(string[] tags, string tag) => tags.Contains(tag, Comparer)
        ? tags.Where(x => !Comparer.Equals(tag, x)).ToArray()
        : Normalise(tags.Append(tag));
}

internal enum MediaFilter { All, Photos, Videos, Favourites, Untagged }
internal enum LibrarySort { Newest, Oldest, Imported, Name }

internal sealed record LibraryQuery(string Search = "", MediaFilter Type = MediaFilter.All, string? Tag = null,
    DateTime? From = null, DateTime? To = null, LibrarySort Sort = LibrarySort.Newest,
    IReadOnlySet<string>? Selection = null)
{
    public List<LibraryEntry> Apply(IEnumerable<LibraryEntry> source)
    {
        var words = Search.Trim().Normalize().Split([' ', '\t', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
        var matches = source.Where(entry =>
        {
            if (Selection is not null && !Selection.Contains(entry.Id)) return false;
            if (Tag is not null && !entry.Tags.Contains(Tag, WildlifeTags.Comparer)) return false;
            if (From.HasValue && entry.Captured.Date < From.Value.Date || To.HasValue && entry.Captured.Date > To.Value.Date) return false;
            if (Type switch
            {
                MediaFilter.Photos => entry.IsVideo,
                MediaFilter.Videos => !entry.IsVideo,
                MediaFilter.Favourites => !entry.Favourite,
                MediaFilter.Untagged => entry.Tags.Length > 0,
                _ => false
            }) return false;
            if (words.Length == 0) return true;
            var date = entry.Captured.ToString("yyyy-MM-dd dd/MM/yyyy d MMMM yyyy dddd", CultureInfo.GetCultureInfo("en-GB"));
            var text = $"{entry.OriginalName} {entry.RelativePath} {entry.Note} {string.Join(' ', entry.Tags)} {date} {(entry.IsVideo ? "video" : "photo")}";
            return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
        });
        var ordered = Sort switch
        {
            LibrarySort.Oldest => matches.OrderBy(x => x.CameraTicks),
            LibrarySort.Imported => matches.OrderByDescending(x => x.ImportedTicks).ThenByDescending(x => x.CameraTicks),
            LibrarySort.Name => matches.OrderBy(x => x.OriginalName, StringComparer.OrdinalIgnoreCase),
            _ => matches.OrderByDescending(x => x.CameraTicks)
        };
        return ordered.ThenBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
