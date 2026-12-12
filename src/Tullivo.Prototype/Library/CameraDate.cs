using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;

namespace Tullivo.Prototype;

internal static class CameraDate
{
    // Preserve the wall-clock date shown by a camera. Many trail cameras have no
    // time zone and explicitly write a zero QuickTime creation time (1904).
    public static DateTime Read(string path, DateTime originalModifiedUtc)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var metadata = ImageMetadataReader.ReadMetadata(stream);
            foreach (var data in metadata.OfType<ExifSubIfdDirectory>())
                if (data.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var recorded)
                    && recorded.Year >= 1970) return recorded;
            foreach (var data in metadata.OfType<QuickTimeMetadataHeaderDirectory>())
                if (data.TryGetDateTimeOffset(QuickTimeMetadataHeaderDirectory.TagCreationDate, out var created)
                    && created.Year >= 1970) return created.DateTime;
            foreach (var data in metadata.OfType<QuickTimeMovieHeaderDirectory>())
                if (data.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var recorded)
                    && recorded.Year >= 1970) return recorded;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Bad or absent optional metadata must never prevent a verified copy.
        }
        return originalModifiedUtc.ToLocalTime();
    }
}
