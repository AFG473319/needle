namespace Needle.Models
{
    /// <summary>One song's pre-flight data for the "Copy library tags & cover to files" review.</summary>
    public sealed record BulkWriteItemInfo(
        string Title,
        string Artist,
        int TrackNumber,
        string FilePath,
        bool TagDiffers,
        bool CoverDiffers,
        string? TagChangeSummary,
        bool Skipped,
        string? SkipReason,
        bool ReadOnly);
}
