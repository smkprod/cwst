using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Enums;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

public class SetupClanUseCase(IClashRoyaleApi crApi, IClanRepository clans)
{
    /// <param name="messageThreadId">ID темы (Topic) форума, если /setup выполнен внутри темы —
    /// тогда все напоминания/отчёты бот шлёт туда же, а не в общий чат группы.</param>
    /// <returns>Имя клана или null, если тег не найден в CR API.</returns>
    public async Task<string?> ExecuteAsync(
        long chatId, string clanTag, int? messageThreadId = null, CancellationToken ct = default)
    {
        clanTag = LinkPlayerUseCase.Normalize(clanTag);
        var name = await crApi.GetClanNameAsync(clanTag, ct);
        if (name is null) return null;

        // Клан ищем по тегу, а не по чату: чат мог быть привязан к старому клану игроков,
        // которые перешли в новый. Переименовывать старую запись в новый тег нельзя - в ней
        // история войн старого клана, а если новый клан уже есть в базе, упрёмся в
        // уникальный тег и привязка молча не сработает.
        var byTag = await clans.GetByTagAsync(clanTag, ct);
        var byChat = await clans.GetByChatIdAsync(chatId, ct);

        if (byChat is not null && byChat != byTag)
        {
            // Старый клан этого чата отпускаем: он остаётся в базе со своей историей, без чата
            byChat.TelegramChatId = 0;
            byChat.TelegramMessageThreadId = null;
            await clans.SaveChangesAsync(ct);
        }

        if (byTag is not null)
        {
            byTag.Name = name;
            byTag.TelegramChatId = chatId;
            byTag.TelegramMessageThreadId = messageThreadId;
        }
        else
        {
            await clans.AddAsync(new Clan
            {
                ClanTag = clanTag,
                Name = name,
                TelegramChatId = chatId,
                TelegramMessageThreadId = messageThreadId,
                CreatedAtUtc = DateTime.UtcNow,
            }, ct);
        }

        await clans.SaveChangesAsync(ct);
        return name;
    }
}
