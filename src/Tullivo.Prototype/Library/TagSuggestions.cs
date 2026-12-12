namespace Tullivo.Prototype;

// Existing Advanced review results are optional. Checking their content hash is
// essential because cameras reuse names and clocks can be reset. Model guesses
// stay separate from user tags until someone explicitly picks one.
internal sealed class TagSuggestions
{
    private readonly string? _directory;
    private readonly string? _nested;
    internal TagSuggestions(string source)
    {
        var directory = AnalysisStore.DirectoryFor(source);
        if (Directory.Exists(directory)) _directory = directory;
        var nested = AnalysisStore.DirectoryFor(Path.Combine(source, "DCIM"));
        if (Directory.Exists(nested)) _nested = nested;
    }

    public string[] Read(MediaItem item, string sha)
    {
        if (_directory == null && _nested == null) return [];
        try
        {
            AnalysisResult? result = null;
            if (_directory != null && File.Exists(AnalysisStore.ResultPath(_directory, item.Identity)))
                result = AnalysisStore.Read(_directory, item.Identity);
            string prefix = "DCIM" + Path.DirectorySeparatorChar;
            if (result == null && _nested != null && item.RelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                result = AnalysisStore.Read(_nested, item.Identity[prefix.Length..]);
            if (result == null || result.Error != null || !string.Equals(result.Sha256, sha, StringComparison.OrdinalIgnoreCase)) return [];
            var results = result.Frames.SelectMany(f => AnalysisStore.Visible(f, true).Concat(AnalysisStore.Visible(f, false)))
                .Where(x => x.ClassId is 0 or 1 && !string.IsNullOrWhiteSpace(x.Label) && x.Score <= 1).ToArray();
            var labels = results.GroupBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x => x.Max(b => b.Score)).Select(x => x.Key.ToLowerInvariant() switch
                {
                    "bird" => "Bird", "cat" => "Cat", "dog" => "Dog", "horse" => "Horse",
                    "sheep" => "Sheep", "cow" => "Cow", "person" => "Person", "animal" => "Animal",
                    _ => null
                }).OfType<string>().ToList();
            if (labels.Exists(label => label is not ("Animal" or "Person"))) labels.Remove("Animal");
            return labels.Take(3).ToArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Missing, partial and incompatible analysis files must never block
            // importing a good original.
            return [];
        }
    }
}
