namespace Neegde.Core.Rutracker;

/// <summary>
/// Фильтр результатов поиска: только музыкальные разделы (как в neegde-tauri <c>search_music</c> / <c>is_music_category</c>).
/// </summary>
public static class RutrackerMusicCategoryFilter
{
    static readonly string[] MusicKeywords =
    [
        "музык",
        "lossless",
        "дискограф",
        "саундтрек",
        "soundtrack",
        "рок", "rock",
        "метал", "metal",
        "поп", "pop",
        "джаз", "jazz",
        "блюз", "blues",
        "панк", "punk",
        "шансон", "chanson",
        "электрон", "electronic",
        "классич", "classical",
        "фолк", "folk",
        "хип", "rap", "реп",
        "инди", "indie",
        "регги", "reggae",
        "alternative", "альтернатив",
        "отечествен", "зарубежн",
        "r&b", "soul", "соул",
        "flac", "mp3", "aac", "alac", "opus", "ogg",
        "vinyl", "винил",
        "сингл", "альбом", "album",
        "ost", "hi-res", "hq ",
    ];

    static readonly string[] ExcludeKeywords =
    [
        "аудиокниг", "audiobook", "радиоспект",
    ];

    /// <summary>
    /// Пустая категория (не распарсили) — оставляем строку: узкий запрос пользователя снижает ложные срабатывания.
    /// </summary>
    public static bool IsMusicCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return true;

        var lower = category.ToLowerInvariant();
        foreach (var kw in ExcludeKeywords)
        {
            if (lower.Contains(kw, StringComparison.Ordinal))
                return false;
        }

        foreach (var kw in MusicKeywords)
        {
            if (lower.Contains(kw, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
