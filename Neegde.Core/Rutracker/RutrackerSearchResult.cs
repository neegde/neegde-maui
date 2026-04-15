namespace Neegde.Core.Rutracker;

public sealed record RutrackerSearchResult(
    int TopicId,
    string Title,
    string? Category,
    long Seeders,
    string? SizeText,
    string? SeedsText,
    string? CoverUrl);
