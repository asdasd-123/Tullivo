using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace Tullivo.Prototype;

internal enum Subjects { Both, Animals, People }
internal enum MatchLevel { None, Possible, Likely }

internal readonly record struct Evidence(float Animal, float Person, float ZoomAnimal, float ZoomPerson,
    float GeneralAnimal = 0, float GeneralPerson = 0, float DetailAnimal = 0, float DetailPerson = 0)
{
    // These scores are model outputs, not probabilities. Crops of grass, pots
    // and similar details gave higher background scores than whole frames.
    // A clip gives the background many more chances to produce a weak hit.
    // Keep the strong and full-frame wildlife thresholds the same for both.
    private MatchLevel Animals(bool video) => Animal >= .84f || ZoomAnimal >= .94f || GeneralAnimal >= .60f || DetailAnimal >= .76f
        ? MatchLevel.Likely : Animal >= .78f || ZoomAnimal >= (video ? .88f : .84f) ||
            GeneralAnimal >= (video ? .25f : .20f) || DetailAnimal >= (video ? .60f : .55f)
        ? MatchLevel.Possible : MatchLevel.None;
    private MatchLevel People(bool video) => Person >= .80f || ZoomPerson >= .90f || GeneralPerson >= .60f || DetailPerson >= .76f
        ? MatchLevel.Likely : Person >= .65f || ZoomPerson >= (video ? .85f : .82f) ||
            GeneralPerson >= (video ? .30f : .25f) || DetailPerson >= (video ? .45f : .35f)
        ? MatchLevel.Possible : MatchLevel.None;
    public MatchLevel Level(Subjects target, bool video = false, ScanProfile profile = ScanProfile.Thorough)
    {
        // Compact has a different score distribution. In particular, it can
        // give a much lower whole-frame animal score on night photos and
        // higher person scores on vegetation. It runs one pass per sample.
        var animals = profile != ScanProfile.Compact ? Animals(video) :
            Animal >= .84f ? MatchLevel.Likely : Animal >= (video ? .76f : .55f) ? MatchLevel.Possible : MatchLevel.None;
        var people = profile != ScanProfile.Compact ? People(video) :
            Person >= .87f ? MatchLevel.Likely : Person >= (video ? .78f : .65f) ? MatchLevel.Possible : MatchLevel.None;
        return target switch
        {
            Subjects.Animals => animals,
            Subjects.People => people,
            _ => animals > people ? animals : people
        };
    }

    public bool Valid => InRange(Animal) && InRange(Person) && InRange(ZoomAnimal) && InRange(ZoomPerson) &&
        InRange(GeneralAnimal) && InRange(GeneralPerson) && InRange(DetailAnimal) && InRange(DetailPerson);
    private static bool InRange(float value) => value is >= 0 and <= 1;
    public Evidence Merge(Evidence other) =>
        new(Math.Max(Animal, other.Animal), Math.Max(Person, other.Person),
            Math.Max(ZoomAnimal, other.ZoomAnimal), Math.Max(ZoomPerson, other.ZoomPerson),
            Math.Max(GeneralAnimal, other.GeneralAnimal), Math.Max(GeneralPerson, other.GeneralPerson),
            Math.Max(DetailAnimal, other.DetailAnimal), Math.Max(DetailPerson, other.DetailPerson));

    internal static Evidence ReadGeneral(ReadOnlySpan<float> logits, bool zoom)
    {
        if (logits.Length != 300 * 80) throw new InvalidDataException("Unexpected general detector output.");
        float animal = float.NegativeInfinity, person = float.NegativeInfinity;
        // This pinned export uses contiguous COCO labels. Person is 0. The
        // ten animal classes run from bird (14) to giraffe (23). No vehicle
        // or household item can be counted, and species are never inferred.
        for (int i = 0; i < logits.Length; i += 80)
        {
            person = Math.Max(person, logits[i]);
            for (int j = 14; j <= 23; ++j) animal = Math.Max(animal, logits[i + j]);
        }
        if (!float.IsFinite(animal) || !float.IsFinite(person))
            throw new InvalidDataException("The general detector produced an invalid score.");
        static float Score(float x) => 1f / (1f + MathF.Exp(-x));
        return zoom ? new(0, 0, 0, 0, 0, 0, Score(animal), Score(person)) : new(0, 0, 0, 0, Score(animal), Score(person));
    }

    internal static Evidence Read(ReadOnlySpan<float> output, bool zoom)
    {
        if (output.Length != 300 * 6) throw new InvalidDataException("Unexpected detector output.");
        float animal = 0, person = 0;
        // Microsoft MegaDetector RT-DETR TopK rows are cx, cy, w, h, score, class.
        for (int i = 0; i < output.Length; i += 6)
        {
            var score = output[i + 4];
            var category = output[i + 5];
            if (!InRange(score) || category is not (0 or 1 or 2))
                throw new InvalidDataException("The detector produced an invalid score.");
            if (category == 0) animal = Math.Max(animal, score);
            if (category == 1) person = Math.Max(person, score);
        }
        return zoom ? new(0, 0, animal, person) : new(animal, person, 0, 0);
    }
}

internal interface IFrameDetector : IDisposable
{
    string Device { get; }
    Evidence Inspect(SKBitmap pixels, CancellationToken token);
}

internal sealed class DetectorException(string message, Exception inner) : Exception(message, inner);

// Both models share one reusable RGB tensor. The general model only starts
// when a whole-frame wildlife pass needs a second opinion. A DirectML failure
// retries that exact view on CPU, including failures after a successful load.
internal sealed class WildlifeDetector : IFrameDetector
{
    private const int Side = 640;
    private const int Area = Side * Side;
    private readonly float[] _rgb = new float[3 * Area];
    private readonly ScanOptions _options;
    private readonly SKBitmap _square = new(Side, Side, SKColorType.Bgra8888, SKAlphaType.Opaque);
    private readonly SKPaint _linear = new() { FilterQuality = SKFilterQuality.Low, BlendMode = SKBlendMode.Src };
    private readonly SKCanvas _canvas;
    private readonly OrtValue _input;
    private readonly RunOptions _run;
    private readonly ModelSession _wildlife;
    private readonly ModelSession? _general;

    public string Device => _options.Device == ScanDevice.Cpu ? "CPU" :
        _general is { Started: true } && _general.Gpu != _wildlife.Gpu ? "GPU + CPU" :
        _wildlife.Gpu ? "GPU (DirectML)" : "CPU (GPU unavailable)";

    public WildlifeDetector(ScanOptions options)
    {
        _options = options;
        _canvas = new SKCanvas(_square);
        try
        {
            OrtEnv.Instance().DisableTelemetryEvents();
            _input = OrtValue.CreateTensorValueFromMemory(_rgb, [1, 3, Side, Side]);
            _run = new RunOptions();
            var models = options.Models;
            _wildlife = new ModelSession(models[0], options.Device, false);
            if (models.Length > 1) _general = new ModelSession(models[1], options.Device, true);
        }
        catch (Exception ex)
        {
            Dispose();
            throw new DetectorException("Windows couldn’t start the detector. Check that the Microsoft Visual C++ x64 runtime is installed, or try Compact in Settings.", ex);
        }
    }

    public Evidence Inspect(SKBitmap pixels, CancellationToken token)
    {
        var w = pixels.Width;
        var h = pixels.Height;
        Evidence best = Inspect(new(0, 0, w, h), false);
        if (_options.Profile == ScanProfile.Thorough && best.Level(_options.Target) != MatchLevel.Likely)
        {
            // The centre gets its own uninterrupted view, followed by four
            // overlapping areas. Together these cover the entire frame.
            InspectIfNeeded(.18f, .15f, .64f);
            InspectIfNeeded(0, 0, .60f);
            InspectIfNeeded(.40f, 0, .60f);
            InspectIfNeeded(0, .40f, .60f);
            InspectIfNeeded(.40f, .40f, .60f);
        }
        return best;

        void InspectIfNeeded(float left, float top, float size)
        {
            if (best.Level(_options.Target) == MatchLevel.Likely) return;
            var region = SKRect.Create(left * w, top * h, w * size, h * size);
            best = best.Merge(Inspect(region, true));
        }

        Evidence Inspect(SKRect region, bool zoom)
        {
            token.ThrowIfCancellationRequested();
            _canvas.DrawBitmap(pixels, region, new SKRect(0, 0, Side, Side), _linear);
            var src = _square.GetPixelSpan();
            for (int i = 0; i < Area; ++i)
            {
                _rgb[i] = src[i * 4 + 2] / 255f;
                _rgb[Area + i] = src[i * 4 + 1] / 255f;
                _rgb[2 * Area + i] = src[i * 4] / 255f;
            }
            var found = _wildlife.Infer(_run, _input, zoom, token);
            if (_general == null || found.Level(_options.Target) == MatchLevel.Likely) return found;
            return found.Merge(_general.Infer(_run, _input, zoom, token));
        }
    }

    public void Dispose()
    {
        _general?.Dispose();
        _wildlife?.Dispose();
        _run?.Dispose();
        _input?.Dispose();
        _canvas.Dispose();
        _square.Dispose();
        _linear.Dispose();
    }

    private sealed class ModelSession(DetectorModel model, ScanDevice device, bool general) : IDisposable
    {
        private readonly string[] _inputs = [general ? "pixel_values" : "images"];
        private readonly string[] _outputs = [general ? "logits" : "output0"];
        private InferenceSession? _session;
        public bool Started => _session != null;
        public bool Gpu { get; private set; } = device == ScanDevice.Automatic;

        private InferenceSession Open()
        {
            using var config = new SessionOptions
            {
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                EnableMemoryPattern = !Gpu,
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6),
                InterOpNumThreads = 1,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
            };
            config.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            if (general)
            {
                config.AddFreeDimensionOverrideByName("batch_size", 1);
                config.AddFreeDimensionOverrideByName("height", Side);
                config.AddFreeDimensionOverrideByName("width", Side);
            }
            if (Gpu) config.AppendExecutionProvider_DML(0);
            return new InferenceSession(model.FilePath, config);
        }

        public Evidence Infer(RunOptions run, OrtValue input, bool zoom, CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    _session ??= Open();
                    token.ThrowIfCancellationRequested();
                    using var results = _session.Run(run, _inputs, [input], _outputs);
                    var scores = results.First().GetTensorDataAsSpan<float>();
                    return general ? Evidence.ReadGeneral(scores, zoom) : Evidence.Read(scores, zoom);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (!Gpu) throw new DetectorException($"Couldn’t run {model.Name}. Try Compact in Settings. Finished results are saved.", ex);
                    Gpu = false;
                    _session?.Dispose();
                    _session = null;
                }
            }
        }

        public void Dispose() => _session?.Dispose();
    }
}
