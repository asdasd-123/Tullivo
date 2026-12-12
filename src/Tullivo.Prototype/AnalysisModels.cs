using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tullivo.Prototype;

internal sealed record DetectionBox(double[] Xyxy, double Score, int ClassId, string Label);
internal sealed record DetectionFrame(int Index, double Time, int Width, int Height,
    List<DetectionBox> Redwood, List<DetectionBox> Yolo, string? Preview);
internal sealed record AnalysisResult(string Profile, string Identity, string Sha256,
    List<DetectionFrame> Frames, string? Error);
internal sealed record AnalysisSummary(bool Animal, bool Person, bool Disagreement, string? Error)
{
    public bool Detected => Animal || Person;
    public string Label => Error is not null ? "Analysis failed — retry available" :
        string.Join(" + ", new[] { Animal ? "Animal detected" : null, Person ? "Person detected" : null }.OfType<string>()) is { Length: > 0 } text
            ? text + (Disagreement ? " · models differ" : "") : "No subject detected · sampled frames for videos";
}

internal static class AnalysisStore
{
    // Change this whenever weights, decoding, sampling or inference settings change.
    public const string Profile = "redwood-yolo26x-1280-2fps-jpeg95-v1";
    public const double RedwoodThreshold = .30, YoloThreshold = .25;
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    public static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public static string DirectoryFor(string root) => Path.Combine(AppFiles.Root, "Analysis", Profile,
        Path.GetFileNameWithoutExtension(SessionStore.GetPath(root)));
    public static string ResultPath(string directory, string identity) => Path.Combine(directory, Key(identity), "result.json");
    public static AnalysisResult? Read(string directory, string identity)
    {
        try
        {
            var result = JsonSerializer.Deserialize<AnalysisResult>(File.ReadAllText(ResultPath(directory, identity)), Json);
            return result is { Frames: not null } && result.Identity == identity && result.Profile == Profile ? result : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
    public static IEnumerable<DetectionBox> Visible(DetectionFrame frame, bool redwood) =>
        (redwood ? frame.Redwood : frame.Yolo).Where(b => b.ClassId < 2 && b.Score >= (redwood ? RedwoodThreshold : YoloThreshold));
    public static AnalysisSummary Summarize(AnalysisResult result)
    {
        var redwood = result.Frames.SelectMany(f => Visible(f, true)).Select(b => b.ClassId).ToHashSet();
        var yolo = result.Frames.SelectMany(f => Visible(f, false)).Select(b => b.ClassId).ToHashSet();
        return new(redwood.Contains(0) || yolo.Contains(0), redwood.Contains(1) || yolo.Contains(1), !redwood.SetEquals(yolo), result.Error);
    }
}
