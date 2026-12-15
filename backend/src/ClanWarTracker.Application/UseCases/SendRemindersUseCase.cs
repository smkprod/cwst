using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Enums;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

public class SendRemindersUseCase(
    IClashRoyaleApi crApi,
    IClanRepository clans,
    IPlayerRepository players,
    INotificationSender notifier,
    WarPepTalkUseCase pepTalk,
    ICardUrls cardUrls)
{
    /// <summary>Минимальный интервал между напоминаниями одному игроку.</summary>
    private static readonly TimeSpan ReminderCooldown = TimeSpan.FromHours(6);

    /// <param name="chatPostedKeys">
    /// Дедуп сводки в чат: "clanId:season:section:period". Без него сводка уходила бы
    /// каждые 30 минут всё окно напоминания (до 6 одинаковых сообщений подряд).
    /// </param>
    public async Task ExecuteAsync(ISet<string> chatPostedKeys, CancellationToken ct = default)
    {
        foreach (var clan in await clans.GetAllAsync(ct))
        {
            WarStatus? war;
            try { war = await crApi.GetCurrentWarAsync(clan.ClanTag, ct); }
            catch { continue; } // CR API прилёг — не роняем цикл для остальных кланов
            if (war is null || !war.IsWarDay) continue;

            var settings = NotificationSettings.Parse(clan.NotificationSettingsJson);
            if (!settings.Reminders.Enabled) continue;
            var t = settings.Text;

            var now = DateTime.UtcNow;
            // Конец дня: время, заданное главой в настройках, иначе допущение (10:00 UTC).
            var dayEnd = settings.NextWarEndUtc(now) ?? war.DayEndsAtUtc;
            var timeLeft = dayEnd - now;

            // Шлём только в окне "X часов до конца"
            if (timeLeft > TimeSpan.FromHours(clan.ReminderHoursBeforeEnd) || timeLeft <= TimeSpan.Zero)
                continue;

            // Все привязанные игроки клана, отсортированы по Id (стабильный порядок)
            // Тег в чате работает по @username; для ЛС ниже отдельно нужен TelegramUserId
            var allLinked = (await players.GetByClanIdAsync(clan.Id, ct))
                .Where(p => p.TelegramUserId is not null || !string.IsNullOrEmpty(p.TelegramUsername))
                .OrderBy(p => p.Id)
                .GroupBy(p => p.PlayerTag, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Личные напоминания — если канал включает ЛС.
            // В ЛС Telegram не даёт писать первым — нужен подтверждённый TelegramUserId
            var allowedForDm = settings.Reminders.Channel.WantsDm()
                ? allLinked.Where(kv => kv.Value.TelegramUserId is not null)
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, Domain.Entities.Player>(StringComparer.OrdinalIgnoreCase);

            // Только текущий состав: в списке войны CR API держит и ушедших (за неделю >50).
            Dictionary<string, string> members;
            try { members = await crApi.GetClanMemberRolesAsync(clan.ClanTag, ct); }
            catch { members = new(StringComparer.OrdinalIgnoreCase); } // фолбэк — топ-50 в WarRoster
            var roster = WarRoster.CurrentMemberTags(war, members);
            var slackers = war.Participants
                .Where(p => p.DecksUsedToday < 4 && roster.Contains(p.PlayerTag))
                .ToList();

            // Кого в этот тик реально напомнили (ЛС или тег в чате) — +1 к счётчику пинков,
            // не больше одного на игрока за тик, даже если достали и туда и туда.
            var nudgedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var slacker in slackers)
            {
                if (!allowedForDm.TryGetValue(slacker.PlayerTag, out var player)) continue;
                if (now - player.LastReminderSentAt < ReminderCooldown) continue; // анти-спам

                var decksLeft = 4 - slacker.DecksUsedToday;
                await notifier.SendToUserAsync(
                    player.TelegramUserId!.Value,
                    string.Format(t.ReminderDm, decksLeft, (int)timeLeft.TotalHours, timeLeft.Minutes), ct);

                player.LastReminderSentAt = now;
                nudgedTags.Add(slacker.PlayerTag);
            }

            // Сводка в групповой чат: все лентяи, привязанные — кликабельным упоминанием
            // (уведомляет их напрямую, даже без username), плюс up-sell DM для Free.
            var parts = new List<string>();

            // Тегаем только тех, кого реально можно тегнуть (привязан Telegram). Непривязанных
            // не перечисляем — их имя из CR не пингует и превращает сводку в стену имён.
            var taggable = slackers.Where(s => allLinked.ContainsKey(s.PlayerTag)).ToList();
            if (taggable.Count > 0)
            {
                var names = string.Join("\n", taggable.Select(s =>
                {
                    var p = allLinked[s.PlayerTag];
                    return string.Format(t.SlackerRow,
                        TelegramMention.Mention(s.Name, p.TelegramUserId, p.TelegramUsername),
                        4 - s.DecksUsedToday);
                }));
                var unlinked = slackers.Count - taggable.Count;
                var note = unlinked > 0 ? "\n\n" + string.Format(t.ReminderUnlinked, unlinked) : "";
                parts.Add($"{t.ReminderChatTitle}\n\n{names}{note}");
            }

            // Сводка в чат — один раз за военный день (ключ дня), а не каждый тик окна.
            var chatKey = $"{clan.Id}:{war.SeasonId}:{war.SectionIndex}:{war.PeriodIndex}";
            if (parts.Count > 0 && clan.TelegramChatId != 0 && settings.Reminders.Channel.WantsChat()
                && chatPostedKeys.Add(chatKey))
            {
                // Напутствие от нейросети - над списком; не вышло - список как раньше
                var intro = await pepTalk.IntroAsync(clan, settings, war, roster, timeLeft, PepMoment.Reminder, ct);
                if (intro is not null) parts.Insert(0, intro);
                try
                {
                    // Картинкой: сколько не доиграли и сколько колод осталось - крупно, упоминания - подписью
                    var text = string.Join("\n\n", parts);
                    var card = SlackersCard.Build(clan, t, ChatCardText.For(t).ReminderBadge, CardBackgrounds.Reminder,
                        timeLeft, slackers, roster.Count, taggable.Count);
                    await ChatPhoto.PostAsync(notifier, clan.TelegramChatId, clan.PingThread,
                        cardUrls.Summary(card), text, card.Badge,
                        () => notifier.SendToChatAsync(clan.TelegramChatId, text, clan.PingThread, html: true, ct: ct), ct);
                    // Сводка ушла — тегнутым тоже засчитываем «пинок» (один раз за военный день)
                    foreach (var s in taggable) nudgedTags.Add(s.PlayerTag);
                }
                catch
                {
                    chatPostedKeys.Remove(chatKey); // не отправилось — попробуем в следующий тик
                }
            }

            foreach (var tag in nudgedTags)
                if (allLinked.TryGetValue(tag, out var p)) p.NudgeCount++;
            await players.SaveChangesAsync(ct);
        }
    }
}
