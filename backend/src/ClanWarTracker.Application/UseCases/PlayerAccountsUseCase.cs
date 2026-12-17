using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Твинки: человек сохраняет несколько аккаунтов Clash Royale и переключается между
/// ними в настройках. Привязка в боте по-прежнему одна на Telegram - переключение
/// переносит её на выбранный тег (как /link) и сразу ставит клан этого аккаунта,
/// чтобы приложение не показывало клан прошлого.
/// </summary>
public class PlayerAccountsUseCase(
    IPlayerAccountRepository accounts,
    IPlayerRepository players,
    IClanRepository clans,
    IClashRoyaleApi crApi,
    LinkPlayerUseCase link)
{
    public const int MaxAccounts = 6;

    public enum Outcome { Ok, NotFound, Limit, NotLinked, Active }

    public record AccountDto(string Tag, string Name, bool Active);

    /// <summary>Аккаунты человека; активный - всегда в списке и первым.</summary>
    public async Task<List<AccountDto>> ListAsync(long tg, CancellationToken ct = default)
    {
        var me = await players.GetByTelegramIdAsync(tg, ct);
        // Активный - в сохранённые сам: человек, привязанный ещё до твинков, увидит его в списке
        if (me is not null) await accounts.UpsertAsync(tg, me.PlayerTag, me.Name, ct);
        var list = await accounts.GetAsync(tg, ct);
        return list
            .Select(a => new AccountDto(a.PlayerTag, a.Name, string.Equals(a.PlayerTag, me?.PlayerTag, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(a => a.Active)
            .ToList();
    }

    /// <summary>Сохранить твинк по тегу (без переключения).</summary>
    public async Task<(Outcome Outcome, List<AccountDto> List)> AddAsync(long tg, string tag, CancellationToken ct = default)
    {
        tag = LinkPlayerUseCase.Normalize(tag);
        var current = await ListAsync(tg, ct);
        if (current.Any(a => string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase))) return (Outcome.Ok, current);
        if (current.Count >= MaxAccounts) return (Outcome.Limit, current);
        var name = await crApi.GetPlayerNameAsync(tag, ct);
        if (name is null) return (Outcome.NotFound, current);
        await accounts.UpsertAsync(tg, tag, name, ct);
        return (Outcome.Ok, await ListAsync(tg, ct));
    }

    /// <summary>Сделать аккаунт активным: привязка и клан - на него.</summary>
    public async Task<(Outcome Outcome, List<AccountDto> List)> SwitchAsync(long tg, string tag, CancellationToken ct = default)
    {
        tag = LinkPlayerUseCase.Normalize(tag);
        var saved = await ListAsync(tg, ct);
        if (!saved.Any(a => string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase))) return (Outcome.NotFound, saved);

        var name = await link.ExecuteAsync(tg, tag, chatId: null, ct: ct);
        if (name is null) return (Outcome.NotFound, saved);

        // Клан - тот, где этот аккаунт сейчас, если клан подключён к боту; иначе без клана
        var me = await players.GetByTelegramIdAsync(tg, ct);
        if (me is not null)
        {
            int? clanId = null;
            try
            {
                var clanTag = await crApi.GetPlayerClanTagAsync(tag, ct);
                if (clanTag is not null) clanId = (await clans.GetByTagAsync(clanTag, ct))?.Id;
            }
            catch { clanId = me.ClanId; } // CR API лежит - клан подтянется при следующем заходе
            me.ClanId = clanId;
            await players.SaveChangesAsync(ct);
        }
        return (Outcome.Ok, await ListAsync(tg, ct));
    }

    public async Task<(Outcome Outcome, List<AccountDto> List)> RemoveAsync(long tg, string tag, CancellationToken ct = default)
    {
        tag = LinkPlayerUseCase.Normalize(tag);
        var me = await players.GetByTelegramIdAsync(tg, ct);
        if (string.Equals(me?.PlayerTag, tag, StringComparison.OrdinalIgnoreCase)) return (Outcome.Active, await ListAsync(tg, ct));
        var removed = await accounts.RemoveAsync(tg, tag, ct);
        return (removed ? Outcome.Ok : Outcome.NotFound, await ListAsync(tg, ct));
    }
}
