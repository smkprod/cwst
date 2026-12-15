using ClanWarTracker.Domain.Entities;

namespace ClanWarTracker.Application.Notifications;

/// <summary>
/// Картинка к напоминанию и последнему звонку: сколько человек не доиграли и сколько
/// колод клан ещё может сыграть - крупно; кого именно - упоминаниями в подписи.
/// </summary>
public static class SlackersCard
{
    public static SummaryCard Build(Clan clan, BotText t, string badge, string bg, TimeSpan timeLeft,
        IReadOnlyCollection<WarParticipant> slackers, int rosterCount, int tagged)
    {
        var l = ChatCardText.For(t);
        var left = timeLeft < TimeSpan.Zero ? TimeSpan.Zero : timeLeft;
        var decksLeft = slackers.Sum(s => Math.Max(0, 4 - s.DecksUsedToday));
        return new SummaryCard(
            badge, clan.Name, string.Format(l.TimeLeft, (int)left.TotalHours, left.Minutes),
            slackers.Count.ToString(), l.NotDone,
            [
                new(decksLeft.ToString(), l.DecksLeft),
                new($"{Math.Max(0, rosterCount - slackers.Count)}/{rosterCount}", l.Done),
                new(tagged.ToString(), l.Linked),
            ],
            [],
            Bg: bg);
    }
}
