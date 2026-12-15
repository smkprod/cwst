using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Авто-отчёт в чат клана после каждого военного дня (всем кланам —
/// это «пассивный онбординг»: весь клан регулярно видит бота в своём чате).
/// Воркер вызывает каждые 30 минут; день считается закрытым, когда финальный
/// снимок дня перестал быть текущим периодом. Отчёт шлём один раз — окно 2 часа
/// после последнего обновления снимка + дедуп по ключу (переживает почти всё,
/// кроме рестарта воркера прямо внутри окна).
/// </summary>
public class SendDailyReportUseCase(
    IClashRoyaleApi crApi,
    IClanRepository clans,
    IPlayerRepository players,
    IWarSnapshotRepository snapshots,
    INotificationSender notifier,
    ICardUrls cardUrls)
{
    /// <summary>Не репостим день, чей финальный снимок старше этого окна.</summary>
    private static readonly TimeSpan FreshnessWindow = TimeSpan.FromHours(2);

    /// <param name="reportedKeys">Дедуп между тиками: "clanId:season:section:period".</param>
    /// <returns>Сколько отчётов отправлено.</returns>
    public async Task<int> ExecuteAsync(ISet<string> reportedKeys, CancellationToken ct = default)
    {
        var sent = 0;
        var now = DateTime.UtcNow;

        foreach (var clan in await clans.GetAllAsync(ct))
        {
            if (clan.TelegramChatId == 0) continue;

            WarStatus? war;
            try { war = await crApi.GetCurrentWarAsync(clan.ClanTag, ct); }
            catch { continue; } // CR API лежит — попробуем в следующем тике

            if (war is null) continue;

            var settings = NotificationSettings.Parse(clan.NotificationSettingsJson);
            if (!settings.DailyReport.Enabled) continue;

            // Последняя неделя с данными; финальный снимок последнего военного дня
            var lastWeek = await snapshots.GetByClanAsync(clan.Id, weeks: 1, ct);
            var final = lastWeek
                .OrderByDescending(s => s.SeasonId)
                .ThenByDescending(s => s.SectionIndex)
                .ThenByDescending(s => s.PeriodIndex)
                .FirstOrDefault();
            if (final is null) continue;

            // День ещё идёт? (снимок совпадает с текущим периодом войны)
            var isCurrentPeriod = war.IsWarDay &&
                final.SeasonId == war.SeasonId &&
                final.SectionIndex == war.SectionIndex &&
                final.PeriodIndex == war.PeriodIndex;
            if (isCurrentPeriod) continue;

            // Старые новости не постим (день закончился давно)
            if (now - final.CapturedAtUtc > FreshnessWindow) continue;

            var key = $"{clan.Id}:{final.SeasonId}:{final.SectionIndex}:{final.PeriodIndex}";
            if (!reportedKeys.Add(key)) continue;

            try
            {
                var (text, caption, card) = await BuildReportAsync(clan, final, settings.Text, ct);
                if (text is null) continue;   // нечем посчитать день — молчим

                // Одним сообщением: картинка-итог, под ней подпись с упоминаниями. Лучшие уже
                // на картинке - в подписи их не повторяем. Не дошла картинка - уйдёт текст.
                var photo = card is null ? null : cardUrls.Summary(card);
                await ChatPhoto.PostAsync(notifier, clan.TelegramChatId, clan.TelegramMessageThreadId,
                    photo, caption ?? text, card?.Badge ?? "",
                    () => notifier.SendToChatWithAppButtonAsync(
                        clan.TelegramChatId, text, clan.TelegramMessageThreadId, html: true, ct: ct), ct);
                sent++;
            }
            catch
            {
                reportedKeys.Remove(key); // сбой отправки — попробуем в следующий тик (окно 2ч)
            }
        }
        return sent;
    }

    /// <returns>Текст отчёта и картинка-итог; текст null, если день посчитать нечем (нет вчерашнего снимка).</returns>
    /// <returns>Текст отчёта, подпись к картинке (без того, что уже на ней) и картинка-итог.</returns>
    private async Task<(string? Text, string? Caption, SummaryCard? Card)> BuildReportAsync(Clan clan, WarSnapshot final, BotText t, CancellationToken ct)
    {
        var dayNumber = final.PeriodIndex - 2;          // 3..6 -> 1..4
        var isWeekFinal = final.PeriodIndex >= 6;
        var isColosseum = final.PeriodType == "colosseum";

        // Все записи клана: и упоминания в отчёте, и аватары на картинке
        var clanPlayers = await players.GetByClanIdAsync(clan.Id, ct);
        var avatars = clanPlayers
            .Where(p => Avatars.Normalize(p.AvatarKey) is not null)
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Avatars.Normalize(g.First().AvatarKey), StringComparer.OrdinalIgnoreCase);

        // Финал недели — отдельный праздничный итог с MVP (по накопленной за неделю славе).
        if (isWeekFinal)
        {
            var recap = BuildWeeklyRecap(final, isColosseum, t);
            return (recap, recap, WeekCard(clan, final, isColosseum, t, avatars));
        }

        // Слава и колоды за день считаем дельтой накопительных полей относительно
        // снимка предыдущего дня — а не берём DecksUsedToday "как есть". У CR API
        // суточный счётчик сбрасывается по своим часам, не синхронизированным с
        // переходом periodIndex: на стыке дней игрок, который только отыграл и уже
        // получил медали, может на мгновение показать DecksUsedToday=0.
        //
        // Без вчерашнего снимка дельту посчитать нельзя, а подстановка нуля превращает
        // недельную славу в «за день» и раздувает весь отчёт (см. SendPerfectDayUseCase).
        // Лучше не прислать отчёт, чем прислать с выдуманными числами.
        var prevDay = final.PeriodIndex > 3
            ? await snapshots.GetSnapshotAsync(clan.Id, final.SeasonId, final.SectionIndex,
                final.PeriodIndex - 1, ct)
            : null;
        if (final.PeriodIndex > 3 && prevDay is null) return (null, null, null);
        // GroupBy: у одного тега может быть несколько записей — берём первую (защита от дубль-ключа).
        var prevFameByTag = (prevDay?.Players ?? [])
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Fame, StringComparer.OrdinalIgnoreCase);
        var prevDecksByTag = (prevDay?.Players ?? [])
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().DecksUsed, StringComparer.OrdinalIgnoreCase);

        var dayResults = final.Players
            // Игроков, которых вчера в клане не было, пропускаем: их вчерашняя слава
            // неизвестна, а ноль вместо неё засчитал бы им всю неделю как один день.
            .Where(p => prevDay is null || prevFameByTag.ContainsKey(p.PlayerTag))
            .Select(p => (p.PlayerTag, p.Name,
                // Первый военный день (нет вчерашнего снимка): дельта недельного DecksUsed
                // включала бы тренировочные бои — берём суточный счётчик из снимка.
                DecksToday: prevDay is null
                    ? Math.Clamp(p.DecksUsedToday, 0, 4)
                    : Math.Clamp(p.DecksUsed - prevDecksByTag.GetValueOrDefault(p.PlayerTag, 0), 0, 4),
                DayFame: p.Fame - prevFameByTag.GetValueOrDefault(p.PlayerTag, 0)))
            .ToList();

        var dayFame = dayResults.Sum(r => r.DayFame);
        var top = dayResults.Where(r => r.DayFame > 0).OrderByDescending(r => r.DayFame).Take(3).ToList();

        // Лентяи — только из текущего состава клана: снимок недели содержит и ушедших
        // (их медали в итогах дня остаются — они честно заработаны для клана).
        Dictionary<string, string> memberRoles;
        try { memberRoles = await crApi.GetClanMemberRolesAsync(clan.ClanTag, ct); }
        catch { memberRoles = new(StringComparer.OrdinalIgnoreCase); } // пустой = показываем всех из снимка
        var slackers = dayResults
            .Where(r => r.DecksToday < 4 &&
                        (memberRoles.Count == 0 || memberRoles.ContainsKey(r.PlayerTag)))
            .OrderByDescending(r => 4 - r.DecksToday)
            .Take(50)
            .ToList();

        // Привязанных к Telegram игроков клана — чтобы упомянуть лентяев напрямую в чате.
        var linked = clanPlayers
            .Where(p => p.TelegramUserId is not null || !string.IsNullOrEmpty(p.TelegramUsername))
            .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var medals = new[] { "🥇", "🥈", "🥉" };
        var lines = new List<string>
        {
            string.Format(t.DayDone, dayNumber),
            string.Format(t.DayMedals, dayFame.ToString("N0")),
        };

        if (top.Count > 0)
        {
            lines.Add("");
            lines.Add(t.TopOfDay);
            lines.AddRange(top.Select((r, i) =>
                $"{medals[i]} {TelegramMention.Escape(r.Name)} — {r.DayFame:N0}"));
        }

        if (slackers.Count > 0)
        {
            lines.Add("");
            lines.Add(t.NotFinishedTitle);
            lines.AddRange(slackers.Take(15).Select(s =>
            {
                var p = linked.GetValueOrDefault(s.PlayerTag);
                return string.Format(t.DaySlackerRow,
                    TelegramMention.Mention(s.Name, p?.TelegramUserId, p?.TelegramUsername), s.DecksToday);
            }));
            if (slackers.Count > 15) lines.Add(string.Format(t.AndMore, slackers.Count - 15));
        }
        else
        {
            lines.Add("");
            lines.Add(t.PerfectDayAll);
        }

        lines.Add("");
        lines.Add(t.FooterDay);

        // Подпись под картинкой: всё, кроме тройки лучших - они крупно на самой картинке
        var topBlock = top.Count > 0 ? top.Count + 2 : 0;
        var caption = string.Join("\n", lines.Take(2).Concat(lines.Skip(2 + topBlock)));

        var decks = dayResults.Sum(r => r.DecksToday);
        var full = dayResults.Count(r => r.DecksToday >= 4);
        var l = CardLabels.For(t);
        var card = new SummaryCard(
            string.Format(l.DayBadge, dayNumber), clan.Name, string.Format(l.DaySub, dayNumber),
            dayFame.ToString("N0").Replace('\u00a0', ' ').Replace(',', ' '), l.DayBig,
            [
                new($"{full}/{dayResults.Count}", l.FullDecks),
                new($"{decks}", l.Decks),
                new(decks > 0 ? $"{dayFame / decks}" : "—", l.PerDeck),
            ],
            top.Select(r => new SummaryCard.Row(r.Name, r.DayFame.ToString("N0").Replace('\u00a0', ' ').Replace(',', ' '),
                avatars.GetValueOrDefault(r.PlayerTag))).ToList(),
            Bg: CardBackgrounds.Day(clan.Id, dayNumber, DateTime.UtcNow),
            Avatar: top.Count > 0 ? avatars.GetValueOrDefault(top[0].PlayerTag) : null,
            AvatarLabel: ChatCardText.For(t).Mvp);

        return (string.Join("\n", lines), caption, card);
    }

    private static SummaryCard WeekCard(Clan clan, WarSnapshot final, bool isColosseum, BotText t,
        IReadOnlyDictionary<string, string?> avatars)
    {
        var l = CardLabels.For(t);
        var ranked = final.Players.Where(p => p.Fame > 0).OrderByDescending(p => p.Fame).ToList();
        var total = final.Players.Sum(p => p.Fame);
        static string N(int n) => n.ToString("N0").Replace('\u00a0', ' ').Replace(',', ' ');
        return new SummaryCard(
            isColosseum ? l.ColosseumBadge : l.WeekBadge, clan.Name,
            ranked.Count > 0 ? string.Format(l.Mvp, ranked[0].Name) : l.WeekSub,
            N(total), l.WeekBig,
            [
                new($"{ranked.Count}", l.Played),
                new(ranked.Count > 0 ? N(ranked[0].Fame) : "—", l.MvpFame),
                new(ranked.Count > 0 ? N(total / ranked.Count) : "—", l.PerPlayer),
            ],
            ranked.Take(3).Select(p => new SummaryCard.Row(p.Name, N(p.Fame), avatars.GetValueOrDefault(p.PlayerTag))).ToList(),
            Bg: CardBackgrounds.Seasonal(isColosseum ? CardBackgrounds.Colosseum : CardBackgrounds.Week, DateTime.UtcNow),
            Avatar: ranked.Count > 0 ? avatars.GetValueOrDefault(ranked[0].PlayerTag) : null,
            AvatarLabel: ChatCardText.For(t).Mvp);
    }

    /// <summary>Подписи картинки-итога на языке клана.</summary>
    private sealed record CardLabels(
        string DayBadge, string DaySub, string DayBig, string FullDecks, string Decks, string PerDeck,
        string WeekBadge, string ColosseumBadge, string WeekSub, string Mvp, string WeekBig, string Played, string MvpFame, string PerPlayer)
    {
        public static CardLabels For(BotText t) =>
            ReferenceEquals(t, BotText.Uk) ? Uk : ReferenceEquals(t, BotText.En) ? En : Ru;

        private static readonly CardLabels Ru = new("Итог дня {0}", "Клановая война · день {0} из 4", "медалей клана за день",
            "сыграли 4/4", "колод за день", "медалей за колоду",
            "Итог недели", "Итог колизея", "Клановая война", "MVP недели — {0}", "медалей за неделю",
            "участвовали", "у MVP", "в среднем на игрока");
        private static readonly CardLabels Uk = new("Підсумок дня {0}", "Кланова війна · день {0} з 4", "медалей клану за день",
            "зіграли 4/4", "колод за день", "медалей за колоду",
            "Підсумок тижня", "Підсумок колізею", "Кланова війна", "MVP тижня — {0}", "медалей за тиждень",
            "брали участь", "у MVP", "в середньому на гравця");
        private static readonly CardLabels En = new("Day {0} recap", "Clan war · day {0} of 4", "clan medals today",
            "played 4/4", "decks today", "medals per deck",
            "Week recap", "Colosseum recap", "Clan war", "Week MVP — {0}", "medals this week",
            "took part", "MVP medals", "average per player");
    }

    /// <summary>Итог недели: MVP и топ-3 по накопленной за неделю славе (final.Players.Fame —
    /// уже суммарная слава игрока за неделю).</summary>
    private static string BuildWeeklyRecap(WarSnapshot final, bool isColosseum, BotText t)
    {
        var ranked = final.Players
            .Where(p => p.Fame > 0)
            .OrderByDescending(p => p.Fame)
            .ToList();
        var totalFame = final.Players.Sum(p => p.Fame);
        var played = final.Players.Count(p => p.Fame > 0);

        var lines = new List<string>
        {
            isColosseum ? t.WeekDoneColosseum : t.WeekDoneWar,
            string.Format(t.WeekMedals, totalFame.ToString("N0"), played),
        };

        if (ranked.Count > 0)
        {
            lines.Add("");
            lines.Add(string.Format(t.WeekMvp,
                TelegramMention.Escape(ranked[0].Name), ranked[0].Fame.ToString("N0")));

            if (ranked.Count > 1)
            {
                var medals = new[] { "🥇", "🥈", "🥉" };
                lines.Add("");
                lines.Add(t.TopOfWeek);
                lines.AddRange(ranked.Take(3).Select((p, i) =>
                    $"{medals[i]} {TelegramMention.Escape(p.Name)} — {p.Fame:N0}"));
            }
        }

        lines.Add("");
        lines.Add(t.FooterWeek);

        return string.Join("\n", lines);
    }
}
