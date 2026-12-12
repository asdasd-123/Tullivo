namespace Tullivo.Prototype;

internal sealed record ScanOptions(ScanProfile Profile, ScanDevice Device, int SamplesPerSecond, Subjects Target)
{
    public DetectorModel[] Models => DetectorModel.For(Profile);
    private string Revision => Profile == ScanProfile.Compact ? "v4" : "v3";
    public string Signature => $"{Revision}-{string.Join('-', Models.Select(m => m.ModelHash[..12]))}-{Profile}-{SamplesPerSecond}-{Target}";
    public string Name => Profile switch
    {
        ScanProfile.Thorough => "Thorough · two models and close-ups",
        ScanProfile.Compact => "RT-DETR Compact",
        _ => "RT-DETR Extra"
    };
}
