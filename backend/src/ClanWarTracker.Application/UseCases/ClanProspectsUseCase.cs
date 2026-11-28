using System.Text.RegularExpressions;
using ClanWarTracker.Domain.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Кланы для приглашения: топ страны по КВ-трофеям и контакты из их описаний -
/// Telegram и Discord. Глава с открытым чатом - тот, кому можно написать и предложить
/// подключить бота. Описания тянутся по одному клану, поэтому итог кэшируется.
/// </summary>
public static partial class ClanContacts
{
    /// <param name="Kind">tg - явная ссылка или «тг: ник»; tg? - просто @ник в описании; discord.</param>
    public record Contact(string Kind, string Label, string Url);

    public static List<Contact> Extract(string? description)
    {
        var result = new List<Contact>();
        if (string.IsNullOrWhiteSpace(description)) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string kind, string label, string url)
        {
            if (seen.Add(url)) result.Add(new Contact(kind, label, url));
        }

        foreach (Match m in TgLinkRx().Matches(description))
        {
            var path = m.Groups[1].Value.TrimEnd('/', '.', ',');
            Add("tg", path.StartsWith('+') || path.StartsWith("joinchat", StringComparison.OrdinalIgnoreCase) ? "t.me/" + path : "@" + path,
                "https://t.me/" + path);
        }
        foreach (Match m in DiscordRx().Matches(description))
            Add("discord", "discord.gg/" + m.Groups[1].Value, "https://discord.gg/" + m.Groups[1].Value);
        foreach (Match m in TgWordRx().Matches(description))
            Add("tg", "@" + m.Groups[1].Value, "https://t.me/" + m.Groups[1].Value);
        // Просто @ник: у кланов это почти всегда Telegram, но бывает и инстаграм - помечаем как «возможно»
        foreach (Match m in HandleRx().Matches(description))
            Add("tg?", "@" + m.Groups[1].Value, "https://t.me/" + m.Groups[1].Value);
        return result;
    }

    [GeneratedRegex(@"(?:https?://)?(?:t|telegram)\.me/(\+?[A-Za-z0-9_/]{3,64})", RegexOptions.IgnoreCase)]
    private static partial Regex TgLinkRx();

    [GeneratedRegex(@"discord(?:\.gg|app\.com/invite|\.com/invite)/([A-Za-z0-9\-]{2,32})", RegexOptions.IgnoreCase)]
    private static partial Regex DiscordRx();

    [GeneratedRegex(@"(?:\btg|\bтг|телеграм\w*|телега|telegram|\bteleg)\s*[:\-–—=]?\s*@?([A-Za-z][A-Za-z0-9_]{4,31})\b", RegexOptions.IgnoreCase)]
    private static partial Regex TgWordRx();

    [GeneratedRegex(@"(?<![A-Za-z0-9_./])@([A-Za-z][A-Za-z0-9_]{4,31})\b")]
    private static partial Regex HandleRx();
}

public class ClanProspectsUseCase(IClashRoyaleApi crApi, IClanRepository clans, IMemoryCache cache)
{
    public record Prospect(int Rank, string Tag, string Name, int WarTrophies, int Members, string? Description,
        bool Connected, List<ClanContacts.Contact> Contacts);

    /// <summary>Страны, которые есть в панели: английское название для API и подпись.</summary>
    public static readonly string[] Countries = ["Ukraine", "Russia", "Kazakhstan", "Belarus", "Poland", "Germany"];

    public async Task<List<Prospect>> ExecuteAsync(string country, int limit, CancellationToken ct = default)
    {
        if (!Countries.Contains(country)) country = "Ukraine";
        limit = Math.Clamp(limit, 10, 200);
        var list = await cache.GetOrCreateAsync($"prospects:{country}:{limit}", async entry =>
        {
            entry.Size = 50;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(6);
            var top = await crApi.GetCountryWarTopAsync(country, limit, ct);
            if (top.Count == 0) entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);

            // Описания - по четыре запроса разом: API игры терпит, а 200 кланов по одному - минута ожидания
            var infos = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(top.Select(async c =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var info = await crApi.GetClanInfoAsync(c.Tag, ct);
                    lock (infos) infos[c.Tag] = info?.Description;
                }
                catch { /* без описания - клан всё равно в списке */ }
                finally { gate.Release(); }
            }));

            return top.Select(c =>
            {
                var desc = infos.GetValueOrDefault(c.Tag);
                return new Prospect(c.Rank, c.Tag, c.Name, c.WarTrophies, c.Members, desc, false, ClanContacts.Extract(desc));
            }).ToList();
        }) ?? [];

        // Кто уже с ботом - свежим запросом, не из кэша: подключиться могли час назад
        var ours = (await clans.GetAllAsync(ct)).Select(c => c.ClanTag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return list.Select(p => p with { Connected = ours.Contains(p.Tag) }).ToList();
    }
}
