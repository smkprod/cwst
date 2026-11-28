namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Форматы челленджа: за что даётся очко. Всё считается по журналу боёв -
/// ладдер и Путь легенд, как у уикенд-челленджа.
/// </summary>
public static class ChallengeRules
{
    /// <summary>Билеты: победа - 1, каждая третья победа подряд - 2. Формат уикенд-челленджа.</summary>
    public const string Tickets = "tickets";
    /// <summary>Очко только за победу с тремя коронами.</summary>
    public const string ThreeCrowns = "threecrowns";
    /// <summary>Очко только за победу, в которой не потеряно ни одной башни.</summary>
    public const string Flawless = "flawless";
    /// <summary>Счёт - лучшая серия побед подряд за время челленджа.</summary>
    public const string Streak = "streak";
    /// <summary>Очко за победу «тяжёлой» колодой: средний эликсир строго больше <see cref="HeavyMinAvgElixir"/>.</summary>
    public const string Heavy = "heavy";

    /// <summary>Порог «тяжёлой» колоды. Больше 7 - это почти одни семёрки и восьмёрки: челлендж на смелость.</summary>
    public const double HeavyMinAvgElixir = 7.0;

    public static readonly string[] All = [Tickets, ThreeCrowns, Flawless, Streak, Heavy];

    /// <summary>
    /// Объявление о новом челлендже для рассылки: название, правило, приз и сроки по Киеву.
    /// Простой текст - рассылка уходит без разметки.
    /// </summary>
    public static string Announcement(string? title, string? prize, string? rule, DateTime startUtc, DateTime endUtc)
    {
        var how = Normalize(rule) switch
        {
            ThreeCrowns => "Очко за каждую победу с тремя коронами",
            Flawless => "Очко за победу без единой потерянной башни",
            Streak => "Побеждает самая длинная серия побед подряд",
            Heavy => "Очко за победу колодой со средним эликсиром больше 7",
            _ => "Победа — билет, каждая третья победа подряд — два",
        };
        var lines = new List<string>
        {
            $"🏆 Новый челлендж Clanify{(string.IsNullOrWhiteSpace(title) ? "" : $": {title.Trim()}")}",
            "",
            $"⚔️ {how}. Считаются ладдер и Путь легенд — бот сам смотрит журнал боёв.",
        };
        if (!string.IsNullOrWhiteSpace(prize)) lines.Add($"🎁 Приз: {prize.Trim()}");
        lines.Add($"🗓 {Kyiv(startUtc):dd.MM HH:mm} — {Kyiv(endUtc):dd.MM HH:mm} по Киеву");
        lines.Add("");
        lines.Add("Жми кнопку и вступай — очки пойдут с первой же победы 👇");
        return string.Join("\n", lines);
    }

    private static DateTime Kyiv(DateTime utc)
    {
        foreach (var id in new[] { "Europe/Kyiv", "Europe/Kiev", "FLE Standard Time" })
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(id)); }
            catch { /* следующий вариант названия */ }
        }
        return utc.AddHours(2);
    }

    public static string Normalize(string? rule) =>
        rule is not null && All.Contains(rule) ? rule : Tickets;
}
