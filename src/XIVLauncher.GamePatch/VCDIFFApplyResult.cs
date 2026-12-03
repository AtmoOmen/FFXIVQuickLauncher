namespace XIVLauncher.GamePatch;

public readonly record struct VCDIFFApplyResult
{
    public bool   UsedInPlace      { get; init; }
    public long   TotalTargetBytes { get; init; }
    public long   SkippedBytes     { get; init; }
    public long   WrittenBytes     { get; init; }
    public int    TotalWindows     { get; init; }
    public int    ModifiedWindows  { get; init; }
    public byte[] Digest           { get; init; }
}
