using System.Text.Json;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Отложенная рассылка: владелец пишет текст (и картинки) сейчас, а уйдёт она в
/// выбранное время. Картинки загружаются в Telegram при создании - хранятся только
/// их file_id. Воркер раз в минуту отправляет созревшие и пишет владельцу итог.
/// </summary>
public class ScheduledBroadcastUseCase(
    IScheduledBroadcastRepository repo,
    OwnerBroadcastUseCase broadcast,
    INotificationSender notifier)
{
    /// <summary>Дальше этого планировать незачем - да и забудется.</summary>
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(60);

    public record Dto(int Id, string Text, bool ToDm, bool ToChats, int Photos, DateTime SendAtUtc, string Status,
        int SentDm, int SentChats, int FailedDm, int FailedChats);

    public async Task<Dto?> ScheduleAsync(string text, bool toDm, bool toChats, IReadOnlyList<string>? photoIds,
        DateTime sendAtUtc, long byTg, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (sendAtUtc <= now || sendAtUtc > now + MaxAhead) return null;
        var b = new ScheduledBroadcast
        {
            Text = text, ToDm = toDm, ToChats = toChats,
            PhotoIdsJson = photoIds is { Count: > 0 } ? JsonSerializer.Serialize(photoIds) : null,
            SendAtUtc = sendAtUtc, CreatedByTelegramUserId = byTg, CreatedUtc = now,
        };
        await repo.AddAsync(b, ct);
        return ToDto(b);
    }

    public async Task<List<Dto>> ListAsync(CancellationToken ct = default) =>
        (await repo.RecentAsync(20, ct)).Where(b => b.Status != "cancelled").Select(ToDto).ToList();

    public async Task<bool> CancelAsync(int id, CancellationToken ct = default)
    {
        var b = await repo.GetAsync(id, ct);
        if (b is not { Status: "pending" }) return false;
        b.Status = "cancelled";
        await repo.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Отправить созревшие. «sending» ставится до отправки: перезапуск посреди рассылки не разошлёт её второй раз.</summary>
    public async Task<int> TickAsync(CancellationToken ct = default)
    {
        var sent = 0;
        foreach (var b in await repo.DueAsync(DateTime.UtcNow, ct))
        {
            b.Status = "sending";
            await repo.SaveChangesAsync(ct);

            var photos = b.PhotoIdsJson is null ? null : JsonSerializer.Deserialize<List<string>>(b.PhotoIdsJson);
            var r = await broadcast.ExecuteAsync(b.Text, b.ToDm, b.ToChats, ct, photos);
            b.Status = "sent";
            b.SentUtc = DateTime.UtcNow;
            (b.SentDm, b.SentChats, b.FailedDm, b.FailedChats) = (r.SentDm, r.SentChats, r.FailedDm, r.FailedChats);
            await repo.SaveChangesAsync(ct);
            await notifier.TrySendToUserAsync(b.CreatedByTelegramUserId,
                $"⏰ Запланированная рассылка ушла: в личку {r.SentDm} (не дошло {r.FailedDm}), в чаты {r.SentChats} (не дошло {r.FailedChats}).", ct);
            sent++;
        }
        return sent;
    }

    private static Dto ToDto(ScheduledBroadcast b) => new(b.Id, b.Text, b.ToDm, b.ToChats,
        b.PhotoIdsJson is null ? 0 : (JsonSerializer.Deserialize<List<string>>(b.PhotoIdsJson)?.Count ?? 0),
        b.SendAtUtc, b.Status, b.SentDm, b.SentChats, b.FailedDm, b.FailedChats);
}
