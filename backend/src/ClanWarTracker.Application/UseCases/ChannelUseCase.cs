using System.Text.Json;
using ClanWarTracker.Application.Meta;
using ClanWarTracker.Application.Notifications;
using ClanWarTracker.Domain.Entities;
using ClanWarTracker.Domain.Interfaces;

namespace ClanWarTracker.Application.UseCases;

/// <summary>
/// Канал бота: автопосты из наших данных (мировой топ дня, неделя лиги 1×1, старт и
/// итоги челленджа, новые карты в игре), новости Clash Royale из лент и ручные посты
/// владельца.
///
/// Свои данные публикуются сразу - они проверены, их считал сам бот. Чужие новости
/// по умолчанию ждут владельца черновиком: лента может отдать мем, слух или рекламу,
/// и одна такая публикация от имени бота стоит дороже десятка пропущенных новостей.
///
/// Дедуп - уникальный SourceKey поста («daily:2026-10-11»): запись поста и есть
/// отметка «уже сделано», поэтому ни рестарт воркера, ни вторая его копия не
/// публикуют одно и то же дважды.
/// </summary>
public partial class ChannelUseCase(
    IServiceSettingRepository settings,
    IChannelPostRepository posts,
    IChannelPublisher publisher,
    ITopPlayerRepository top,
    IDuelRepository duels,
    ChallengeUseCase challenge,
    IClashRoyaleApi crApi,
    INewsFeedReader feeds,
    INewsTranslator translator,
    IMetaRepository meta,
    ICardUrls cardUrls)
{
    public const string KeyId = "channel.id";
    public const string KeyTitle = "channel.title";
    public const string KeyUsername = "channel.username";
    public const string KeyFeeds = "channel.feeds";
    public const string KeyFeedStatus = "channel.feedstatus";
    public const string KeyKnownCards = "channel.cards.known";
    private const string TogglePrefix = "channel.auto.";

    /// <summary>
    /// Ленты по умолчанию: официальный блог Supercell (полные статьи - баланс, события,
    /// патчноуты; ленты у него нет, читаем страницу) и YouTube Clash Royale (трейлеры обнов).
    /// </summary>
    public static readonly string[] DefaultFeeds =
    [
        "https://supercell.com/en/games/clashroyale/blog/",
        "https://www.youtube.com/feeds/videos.xml?channel_id=UC_F8DoJf9MZogEOU51TpTbQ",
    ];

    /// <summary>Ленты, архив которых уже отмечен просмотренным (см. FetchNewsAsync).</summary>
    public const string KeyFeedInit = "channel.feedinit";

    /// <summary>Рубильники автопостов. newsauto - публиковать новости без проверки (только пересказанные).</summary>
    public static readonly string[] Toggles = ["daily", "weekly", "challenge", "cards", "news", "newsauto", "recapai", "remindai", "warprep", "column", "columnauto"];
    // Авторская колонка по умолчанию пишется черновиком: в канал сама - только если владелец включит
    private static readonly HashSet<string> OffByDefault = ["newsauto", "recapai", "columnauto"];

    /// <summary>Посты - по Киеву, как и остальные расписания бота.</summary>
    private const int TzOffsetMinutes = 180;
    private const int DailyHour = 19;
    private const int WeeklyHour = 12;

    /// <summary>Новости старше этого не берём: первое включение ленты не должно вывалить архив.</summary>
    private static readonly TimeSpan NewsWindow = TimeSpan.FromDays(4);
    private const int NewsPerFeedPerRun = 5;

    private static DateTime _lastNewsUtc = DateTime.MinValue;
    private static DateTime _lastCardsUtc = DateTime.MinValue;
    private static readonly TimeSpan NewsInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan CardsInterval = TimeSpan.FromHours(6);

    public const string DefaultButton = "Открыть Clanify";

    /* ---------------- Настройки ---------------- */

    /// <param name="New">Сколько записей стало черновиками или постами за эту проверку.</param>
    /// <param name="Rejected">Сколько нейросеть отсеяла как не новость об игре.</param>
    /// <param name="Skipped">Сколько не прошло по апвоутам (Reddit).</param>
    /// <param name="Note">Пояснение: как читается источник, упёрлись ли в дневной лимит.</param>
    public record FeedStatus(string Url, bool Ok, int Items, string? Error, DateTime AtUtc,
        int New = 0, int Rejected = 0, int Skipped = 0, string? Note = null);

    public record PostDto(int Id, string Kind, string State, string? Title, string Text, string? PhotoUrl, string? LinkUrl,
        string? ButtonText, string? ButtonUrl, DateTime CreatedUtc, DateTime? PublishedUtc, string? PostUrl, string? Error);

    public record StateDto(long? Id, string? Title, string? Username, Dictionary<string, bool> Toggles, List<string> Feeds,
        List<FeedStatus> FeedStatus, bool Translator, List<PostDto> Drafts, List<PostDto> Recent,
        int RedditMinScore, int RedditPerDay, AiStatus Ai, AnalystInfo? Analyst);

    /// <summary>Разбор меты для билдера колод: за какой день и сколько колод отмечено.</summary>
    public record AnalystInfo(string Day, int Picks, DateTime AtUtc);

    /// <param name="Provider">DeepSeek, Claude или пусто - ключа на сервере нет.</param>
    /// <param name="Ok">Последний запрос к нейросети прошёл; null - запросов ещё не было.</param>
    public record AiStatus(string Provider, bool Enabled, bool? Ok, string? Error, DateTime? AtUtc);

    private record AiState(bool Ok, string? Error, DateTime AtUtc);
    public const string KeyAiStatus = "channel.ai.status";

    /// <summary>Статус нейросети: какая подключена и чем кончился последний запрос к ней.</summary>
    private async Task<AiStatus> AiStatusAsync(CancellationToken ct)
    {
        AiState? last = null;
        try { last = JsonSerializer.Deserialize<AiState>(await settings.GetAsync(KeyAiStatus, ct) ?? "null"); }
        catch (JsonException) { }
        // Статус от прежнего ключа ничего не говорит о нынешнем: сменили провайдера - ждём новой проверки
        if (!translator.Enabled) return new AiStatus("", false, null, null, null);
        return new AiStatus(translator.Provider, true, last?.Ok, last?.Error, last?.AtUtc);
    }

    private async Task<AnalystInfo?> AnalystInfoAsync(CancellationToken ct)
    {
        try
        {
            var r = JsonSerializer.Deserialize<MetaAnalystUseCase.Report>(await settings.GetAsync(MetaAnalystUseCase.SettingKey, ct) ?? "null");
            return r is null ? null : new AnalystInfo(r.Day, r.Picks.Count, r.AtUtc);
        }
        catch (JsonException) { return null; }
    }

    private Task SaveAiStatusAsync(bool ok, string? error, CancellationToken ct) =>
        settings.SetAsync(KeyAiStatus, JsonSerializer.Serialize(new AiState(ok, error, DateTime.UtcNow)), ct);

    /// <summary>Пробный запрос к нейросети по кнопке «Проверить» в панели.</summary>
    public async Task<StateDto> CheckAiAsync(CancellationToken ct = default)
    {
        if (translator.Enabled)
        {
            var error = await translator.CheckAsync(ct);
            await SaveAiStatusAsync(error is null, error, ct);
        }
        return await GetAsync(ct);
    }

    public async Task<long?> ChannelIdAsync(CancellationToken ct) =>
        long.TryParse(await settings.GetAsync(KeyId, ct), out var id) && id != 0 ? id : null;

    public async Task<bool> OnAsync(string toggle, CancellationToken ct)
    {
        var v = await settings.GetAsync(TogglePrefix + toggle, ct);
        return string.IsNullOrEmpty(v) ? !OffByDefault.Contains(toggle) : v == "on";
    }

    public async Task<List<string>> FeedsAsync(CancellationToken ct)
    {
        var raw = await settings.GetAsync(KeyFeeds, ct);
        if (raw is null) return [.. DefaultFeeds];
        return raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeFeed).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Адрес Reddit - всегда в виде https://www.reddit.com/r/Сабреддит: бот сам решает,
    /// как его читать (топ дня, JSON или RSS), а хвосты «/.rss», «/top», «?…» только путают.
    /// Остальные адреса - как есть.
    /// </summary>
    public static string NormalizeFeed(string url)
    {
        var m = RedditFeedRegex().Match(url.Trim());
        if (m.Success) return $"https://www.reddit.com/r/{m.Groups[1].Value}";
        // Telegram-канал: «@имя», «t.me/имя», «https://t.me/s/имя» - всё в веб-версию t.me/s/имя
        var tg = TelegramFeedRegex().Match(url.Trim());
        return tg.Success ? $"https://t.me/s/{tg.Groups[1].Value}" : url.Trim();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:@|(?:https?://)?(?:t|telegram)\.me/(?:s/)?)([A-Za-z][A-Za-z0-9_]{3,31})/?$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex TelegramFeedRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:https?://)?(?:www\.|old\.|m\.)?reddit\.com/r/([A-Za-z0-9_]{2,40})",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex RedditFeedRegex();

    public async Task<StateDto> GetAsync(CancellationToken ct = default)
    {
        var id = await ChannelIdAsync(ct);
        var username = await settings.GetAsync(KeyUsername, ct);
        var toggles = new Dictionary<string, bool>();
        foreach (var t in Toggles) toggles[t] = await OnAsync(t, ct);
        List<FeedStatus> status = [];
        try { status = JsonSerializer.Deserialize<List<FeedStatus>>(await settings.GetAsync(KeyFeedStatus, ct) ?? "[]") ?? []; }
        catch (JsonException) { }

        var drafts = await posts.ListAsync([ChannelPostState.Draft, ChannelPostState.Failed], 40, ct);
        var recent = await posts.ListAsync([ChannelPostState.Published], 20, ct);
        var reddit = await RedditLimitsAsync(ct);
        return new StateDto(id, await settings.GetAsync(KeyTitle, ct), string.IsNullOrEmpty(username) ? null : username,
            toggles, await FeedsAsync(ct), status, translator.Enabled,
            drafts.Select(p => Dto(p, id, username)).ToList(),
            recent.OrderByDescending(p => p.PublishedUtc).Select(p => Dto(p, id, username)).ToList(),
            reddit.MinScore, reddit.PerDay, await AiStatusAsync(ct), await AnalystInfoAsync(ct));
    }

    private static PostDto Dto(ChannelPost p, long? channelId, string? username)
    {
        string? url = null;
        if (p.MessageId is int mid)
        {
            if (!string.IsNullOrEmpty(username)) url = $"https://t.me/{username}/{mid}";
            else if (channelId is long cid && cid.ToString().StartsWith("-100")) url = $"https://t.me/c/{cid.ToString()[4..]}/{mid}";
        }
        return new PostDto(p.Id, p.Kind, p.State.ToString().ToLowerInvariant(), p.Title, p.Text, p.PhotoUrl, p.LinkUrl,
            p.ButtonText, p.ButtonUrl, p.CreatedUtc, p.PublishedUtc, url, p.Error);
    }

    public enum ConnectResult { Ok, NotFound, NotAdmin }

    public async Task<ConnectResult> ConnectAsync(string handle, CancellationToken ct = default)
    {
        var info = await publisher.ResolveAsync(handle, ct);
        if (info is null) return ConnectResult.NotFound;
        if (!info.CanPost) return ConnectResult.NotAdmin;
        await settings.SetAsync(KeyId, info.Id.ToString(), ct);
        await settings.SetAsync(KeyTitle, info.Title, ct);
        await settings.SetAsync(KeyUsername, info.Username ?? "", ct);
        return ConnectResult.Ok;
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        await settings.SetAsync(KeyId, "", ct);
        await settings.SetAsync(KeyTitle, "", ct);
        await settings.SetAsync(KeyUsername, "", ct);
    }

    public async Task SaveSettingsAsync(IReadOnlyDictionary<string, bool>? toggles, IReadOnlyList<string>? feedList,
        int? redditMinScore = null, int? redditPerDay = null, CancellationToken ct = default)
    {
        if (redditMinScore is int min) await settings.SetAsync(KeyRedditMinScore, Math.Clamp(min, 0, 100_000).ToString(), ct);
        if (redditPerDay is int per) await settings.SetAsync(KeyRedditPerDay, Math.Clamp(per, 0, 20).ToString(), ct);
        foreach (var (k, v) in toggles ?? new Dictionary<string, bool>())
            if (Toggles.Contains(k)) await settings.SetAsync(TogglePrefix + k, v ? "on" : "off", ct);
        if (feedList is not null)
        {
            var clean = feedList
                .Select(NormalizeFeed)
                .Where(f => Uri.TryCreate(f, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();
            await settings.SetAsync(KeyFeeds, string.Join('\n', clean), ct);
        }
    }

    /* ---------------- Публикация ---------------- */

    /// <summary>Публикует уже записанный пост и отмечает итог в нём же.</summary>
    /// <summary>Опубликовать готовый пост (черновик) - для колонки и других сценариев вне такта.</summary>
    public Task<bool> PublishPostAsync(ChannelPost post, long channelId, CancellationToken ct) =>
        PublishAsync(post, channelId, ct);

    private async Task<bool> PublishAsync(ChannelPost post, long channelId, CancellationToken ct)
    {
        var rows = Rows(post);
        var id = await publisher.PublishAsync(channelId, ChannelText.ToHtml(post.Text), post.PhotoUrl, rows, ct);
        if (id is null && post.PhotoUrl is not null)
        {
            // Telegram не смог скачать картинку - пост без неё лучше, чем никакого
            id = await publisher.PublishAsync(channelId, ChannelText.ToHtml(post.Text), null, rows, ct);
            // Картинка в канал не ушла - и в записи её быть не должно, иначе правка поста
            // потом искала бы у него подпись к фото
            if (id is not null) post.PhotoUrl = null;
        }
        post.MessageId = id;
        post.State = id is null ? ChannelPostState.Failed : ChannelPostState.Published;
        post.PublishedUtc = id is null ? null : DateTime.UtcNow;
        post.Error = id is null ? "Telegram не принял пост: проверьте, что бот - админ канала с правом публикации" : null;
        await posts.SaveChangesAsync(ct);
        return id is not null;
    }

    private static List<IReadOnlyList<BotButton>> Rows(ChannelPost post)
    {
        var rows = new List<IReadOnlyList<BotButton>>();
        if (!string.IsNullOrWhiteSpace(post.ButtonText) && !string.IsNullOrWhiteSpace(post.ButtonUrl))
            rows.Add(new[] { new BotButton(post.ButtonText.Trim(), Url: post.ButtonUrl.Trim()) });
        return rows;
    }

    public enum PostResult { Ok, NoChannel, Empty, NotFound, Failed, TooLongForCaption }

    /// <summary>Сохранить правки черновика, не публикуя: доделать потом или скопировать.</summary>
    public async Task<PostResult> SaveDraftAsync(int id, string? text, string? photoUrl, CancellationToken ct = default)
    {
        var post = await posts.GetAsync(id, ct);
        if (post is null || post.State == ChannelPostState.Published) return PostResult.NotFound;
        if (text is not null)
        {
            if (string.IsNullOrWhiteSpace(text)) return PostResult.Empty;
            post.Text = text.Trim();
        }
        if (photoUrl is not null) post.PhotoUrl = CleanUrl(photoUrl);
        await posts.SaveChangesAsync(ct);
        return PostResult.Ok;
    }

    /// <summary>
    /// Исправить уже опубликованный пост прямо в канале. Картинку и кнопку не трогаем:
    /// Telegram не даёт превратить текстовый пост в фото и обратно.
    /// </summary>
    public async Task<PostResult> EditPublishedAsync(int id, string? text, CancellationToken ct = default)
    {
        var channelId = await ChannelIdAsync(ct);
        if (channelId is null) return PostResult.NoChannel;
        var post = await posts.GetAsync(id, ct);
        if (post is not { State: ChannelPostState.Published, MessageId: int messageId }) return PostResult.NotFound;
        if (string.IsNullOrWhiteSpace(text)) return PostResult.Empty;

        var r = await publisher.EditAsync(channelId.Value, messageId, ChannelText.ToHtml(text.Trim()), post.PhotoUrl, Rows(post), ct);
        if (r == ChannelEditResult.TooLongForCaption) return PostResult.TooLongForCaption;
        if (r != ChannelEditResult.Ok) return PostResult.Failed;
        post.Text = text.Trim();
        post.Title = post.Kind == "manual" ? FirstLine(post.Text) : post.Title;
        await posts.SaveChangesAsync(ct);
        return PostResult.Ok;
    }

    /// <summary>Ручной пост владельца - сразу в канал.</summary>
    public async Task<PostResult> ComposeAsync(string? text, string? photoUrl, string? buttonText, string? buttonUrl,
        CancellationToken ct = default)
    {
        var channelId = await ChannelIdAsync(ct);
        if (channelId is null) return PostResult.NoChannel;
        if (string.IsNullOrWhiteSpace(text)) return PostResult.Empty;
        var post = new ChannelPost
        {
            Kind = "manual",
            State = ChannelPostState.Draft,
            Title = FirstLine(text),
            Text = text.Trim(),
            PhotoUrl = CleanUrl(photoUrl),
            ButtonText = string.IsNullOrWhiteSpace(buttonText) ? null : buttonText.Trim(),
            ButtonUrl = string.IsNullOrWhiteSpace(buttonText) ? null : CleanButtonUrl(buttonUrl),
            CreatedUtc = DateTime.UtcNow,
        };
        await posts.TryAddAsync(post, ct);
        return await PublishAsync(post, channelId.Value, ct) ? PostResult.Ok : PostResult.Failed;
    }

    /// <summary>Опубликовать черновик (или упавший пост), по желанию с правками владельца.</summary>
    public async Task<PostResult> PublishDraftAsync(int id, string? text, string? photoUrl, CancellationToken ct = default)
    {
        var channelId = await ChannelIdAsync(ct);
        if (channelId is null) return PostResult.NoChannel;
        var post = await posts.GetAsync(id, ct);
        if (post is null || post.State == ChannelPostState.Published) return PostResult.NotFound;
        if (text is not null)
        {
            if (string.IsNullOrWhiteSpace(text)) return PostResult.Empty;
            post.Text = text.Trim();
        }
        if (photoUrl is not null) post.PhotoUrl = CleanUrl(photoUrl);
        return await PublishAsync(post, channelId.Value, ct) ? PostResult.Ok : PostResult.Failed;
    }

    public async Task<bool> RejectAsync(int id, CancellationToken ct = default)
    {
        var post = await posts.GetAsync(id, ct);
        if (post is null || post.State == ChannelPostState.Published) return false;
        post.State = ChannelPostState.Rejected;
        await posts.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Собрать автопост прямо сейчас черновиком - посмотреть, как он выглядит, не
    /// дожидаясь расписания. В канал не уходит, пока владелец не нажмёт «Опубликовать».
    /// </summary>
    /// <param name="publicBase">Адрес, по которому открыли панель (https://домен), - запасной
    /// для картинок поста, если PUBLIC_BASE_URL на сервере не задан.</param>
    public async Task<bool> PreviewAsync(string kind, CancellationToken ct = default, string? publicBase = null)
    {
        var now = DateTime.UtcNow;
        var post = kind switch
        {
            "daily" => await BuildDailyAsync(now, ct),
            "weekly" => await BuildWeeklyAsync(now, ct),
            "links" => await BuildLinksAsync(now, ct, publicBase),
            _ => null,
        };
        if (post is null) return false;
        post.State = ChannelPostState.Draft;
        post.SourceKey = null;
        return await posts.TryAddAsync(post, ct);
    }

    private static string? FirstLine(string text)
    {
        var line = text.Trim().Split('\n')[0].Replace("**", "").Trim();
        return line.Length <= 120 ? line : line[..120] + "…";
    }

    private static string? CleanUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http")
            ? u.ToString()
            : null;

    /// <summary>Кнопка ведёт либо в раздел приложения (startapp:…), либо на обычную ссылку.</summary>
    private static string? CleanButtonUrl(string? url)
    {
        var u = url?.Trim() ?? "";
        if (u.Length == 0) return "startapp:";
        if (u.StartsWith("startapp:", StringComparison.Ordinal) && u.Length <= 80) return u;
        return CleanUrl(u);
    }

    /* ---------------- Расписание ---------------- */

    public record TickResult(int Published, int Drafts);

    /// <summary>Такт воркера: что созрело - публикуем. Без подключённого канала - ничего.</summary>
    public async Task<TickResult> TickAsync(CancellationToken ct = default)
    {
        var channelId = await ChannelIdAsync(ct);
        if (channelId is null) return new TickResult(0, 0);
        var now = DateTime.UtcNow;
        var local = now.AddMinutes(TzOffsetMinutes);
        int published = 0, drafts = 0;

        async Task Auto(string key, Func<Task<ChannelPost?>> build)
        {
            if (await posts.ExistsAsync(key, ct)) return;
            var post = await build();
            if (post is null) return; // данных ещё нет - попробуем в следующий такт
            post.SourceKey = key;
            post.State = ChannelPostState.Draft;
            if (!await posts.TryAddAsync(post, ct)) return; // другой проход успел первым
            if (await PublishAsync(post, channelId.Value, ct)) published++;
        }

        if (local.Hour >= DailyHour && local.Hour < 23 && await OnAsync("daily", ct))
            await Auto($"daily:{local:yyyy-MM-dd}", () => BuildDailyAsync(now, ct));

        // Недельный пост - итоги лиги 1×1; лига спрятана - и пост не нужен
        if (!Retired.Duels && local.DayOfWeek == DayOfWeek.Monday && local.Hour >= WeeklyHour && local.Hour < 20 && await OnAsync("weekly", ct))
            await Auto($"weekly:{local:yyyy-MM-dd}", () => BuildWeeklyAsync(now, ct));

        if (await OnAsync("challenge", ct))
        {
            var e = await challenge.CurrentAsync(ct);
            if (now >= e.StartUtc && now < e.StartUtc.AddHours(6) && now < e.EndUtc)
                await Auto($"chstart:{e.Id}", () => Task.FromResult<ChannelPost?>(BuildChallengeStart(e)));
            // Сорок пять минут после конца - бот успевает дочитать последние бои
            if (now >= e.EndUtc.AddMinutes(45) && now < e.EndUtc.AddDays(1))
                await Auto($"chend:{e.Id}", () => BuildChallengeEndAsync(e, ct));
        }

        if (now - _lastCardsUtc >= CardsInterval && await OnAsync("cards", ct)
            && await DueAsync("channel.cards.last", CardsInterval, now, ct))
        {
            _lastCardsUtc = now;
            foreach (var post in await NewCardsAsync(ct))
            {
                var key = post.SourceKey!;
                post.SourceKey = null;
                await Auto(key, () => Task.FromResult<ChannelPost?>(post));
            }
        }

        if (now - _lastNewsUtc >= NewsInterval && await OnAsync("news", ct)
            && await DueAsync("channel.news.last", NewsInterval, now, ct))
        {
            _lastNewsUtc = now;
            var r = await FetchNewsAsync(channelId.Value, ct);
            published += r.Published;
            drafts += r.Drafts;
        }

        return new TickResult(published, drafts);
    }

    /// <summary>
    /// Пора ли проход - по отметке в базе. Только в памяти время терялось при рестарте
    /// воркера, и каждый запуск заново читал все ленты, Reddit и статьи.
    /// </summary>
    private async Task<bool> DueAsync(string key, TimeSpan every, DateTime now, CancellationToken ct)
    {
        if (DateTime.TryParse(await settings.GetAsync(key, ct), null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var last) && now - last < every)
            return false;
        await settings.SetAsync(key, now.ToString("O"), ct);
        return true;
    }

    /* ---------------- Мировой топ дня ---------------- */

    public async Task<ChannelPost?> BuildDailyAsync(DateTime nowUtc, CancellationToken ct)
    {
        var local = nowUtc.AddMinutes(TzOffsetMinutes);
        var lines = new List<string?> { $"🌍 **Мировой топ · {ChannelText.Day(local)}**", "" };
        var hasTop = false;

        var days = await top.DaysAsync(2, ct);
        // Снимок не старше суток: вчерашний топ под сегодняшней датой был бы враньём
        if (days.Count > 0 && string.CompareOrdinal(days[0], nowUtc.AddDays(-1).ToString("yyyy-MM-dd")) >= 0)
        {
            var today = (await top.GetDayAsync(days[0], ct)).OrderBy(p => p.Rank).ToList();
            if (today.Count >= 3)
            {
                hasTop = true;
                foreach (var p in today.Take(3))
                    lines.Add($"{(p.Rank == 1 ? "👑" : ChannelText.Medal(p.Rank))} {ChannelText.Plain(p.Name)}"
                              + (string.IsNullOrWhiteSpace(p.ClanName) ? "" : $" · {ChannelText.Plain(p.ClanName)}")
                              + $" - {ChannelText.Num(p.Trophies)} 🏆");
                lines.Add("");

                if (days.Count > 1)
                {
                    var prev = (await top.GetDayAsync(days[1], ct)).ToDictionary(p => p.PlayerTag, p => p);
                    var climber = today
                        .Where(p => prev.ContainsKey(p.PlayerTag))
                        .Select(p => (p, Up: prev[p.PlayerTag].Rank - p.Rank))
                        .Where(x => x.Up >= 20)
                        .OrderByDescending(x => x.Up)
                        .FirstOrDefault();
                    if (climber.p is not null)
                        lines.Add($"📈 Взлёт дня: **{ChannelText.Plain(climber.p.Name)}** - с #{prev[climber.p.PlayerTag].Rank} на #{climber.p.Rank}");

                    var newcomers = today.Count(p => p.Rank <= 100
                        && (!prev.TryGetValue(p.PlayerTag, out var was) || was.Rank > 100));
                    if (newcomers > 0)
                        lines.Add($"🆕 Новых лиц в топ-100: {newcomers}");

                    var lastNow = today[^1];
                    var lastPrev = prev.Values.OrderByDescending(p => p.Rank).FirstOrDefault();
                    if (lastNow.Rank >= 900 && lastPrev is not null)
                    {
                        var diff = lastNow.Trophies - lastPrev.Trophies;
                        lines.Add($"🚪 Вход в топ-{lastNow.Rank}: {ChannelText.Num(lastNow.Trophies)} 🏆"
                                  + (diff != 0 ? $" ({ChannelText.Signed(diff)} за сутки)" : ""));
                    }
                }

                var cards = await TopCardsAsync(today.Where(p => p.Rank <= 100), ct);
                if (cards.Count > 0) lines.Add($"🃏 Чаще всего в колодах топ-100: {string.Join(", ", cards)}");
            }
        }

        // Лига 1×1 за сутки
        var dayDuels = Retired.Duels ? [] : (await duels.GetRecentAsync(300, ct))
            .Where(d => d.FinishedUtc >= nowUtc.AddDays(-1))
            .ToList();
        if (dayDuels.Count > 0)
        {
            lines.Add("");
            lines.Add($"⚔️ Лига 1×1 за сутки: {dayDuels.Count} {ChannelText.Plural(dayDuels.Count, "дуэль", "дуэли", "дуэлей")}");
            var best = BestGainer(dayDuels);
            if (best is { Gain: > 0 })
                lines.Add($"🔥 Игрок дня: **{ChannelText.Plain(best.Value.Name)}** +{best.Value.Gain} кубков лиги");
        }

        if (!hasTop && dayDuels.Count == 0) return null;
        return new ChannelPost
        {
            Kind = "daily",
            Title = $"Мировой топ · {ChannelText.Day(local)}",
            Text = ChannelText.Join(lines),
            ButtonText = hasTop ? "Мировой топ" : "Лига 1×1",
            ButtonUrl = hasTop ? "startapp:meta" : "startapp:duel",
            CreatedUtc = nowUtc,
        };
    }

    /// <summary>Самые частые карты в колодах - по именам из справочника игры.</summary>
    private async Task<List<string>> TopCardsAsync(IEnumerable<TopPlayer> players, CancellationToken ct)
    {
        var counts = players
            .Where(p => !string.IsNullOrEmpty(p.DeckCardIds))
            .SelectMany(p => p.DeckCardIds!.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .GroupBy(id => id.Trim())
            .OrderByDescending(g => g.Count())
            .Take(3)
            .ToList();
        if (counts.Count == 0) return [];
        IReadOnlyDictionary<string, CrCatalogCard> catalog;
        try { catalog = await crApi.GetAllCardsAsync(ct); }
        catch { return []; }
        var byId = catalog.Values.GroupBy(c => c.Id.ToString()).ToDictionary(g => g.Key, g => g.First().Name);
        return counts.Select(g => byId.GetValueOrDefault(g.Key)).OfType<string>().ToList();
    }

    private static (string Name, int Gain)? BestGainer(IEnumerable<Duel> list)
    {
        var gains = new Dictionary<long, (string Name, int Gain)>();
        foreach (var d in list.Where(d => d.Rated))
        {
            Add(d.ATelegramUserId, d.AName, d.DeltaA);
            Add(d.BTelegramUserId, d.BName, d.DeltaB);
        }
        return gains.Count == 0 ? null : gains.Values.OrderByDescending(g => g.Gain).First();

        void Add(long id, string name, int delta) =>
            gains[id] = (name, (gains.TryGetValue(id, out var g) ? g.Gain : 0) + delta);
    }

    /* ---------------- Связи карт ---------------- */

    /// <summary>
    /// «Связи карт недели»: большая инфографика (/api/img/links) и подпись - с кем чаще
    /// всего стоят в одной колоде самые популярные карты топа. Цифры - из колод топа за
    /// неделю, тот же расчёт, что в конструкторе колод.
    /// </summary>
    public async Task<ChannelPost?> BuildLinksAsync(DateTime nowUtc, CancellationToken ct, string? publicBase = null)
    {
        var window = await MetaWindow.LoadAsync(meta, ct);
        if (window is null) return null;
        var syn = MetaSynergy.For(window);
        var top = MetaSynergy.Top(syn, 6, 3);
        if (top.Count == 0) return null;
        var catalog = await GetMetaDecksUseCase.SafeCatalogAsync(crApi, ct);
        string Name(int id) => ChannelText.Plain(catalog.GetValueOrDefault(id)?.Name ?? $"#{id}");

        var from = DateOnly.Parse(window.FromDayUtc).ToString("dd.MM");
        var to = DateOnly.Parse(window.ToDayUtc).ToString("dd.MM");
        var lines = new List<string?>
        {
            "🔗 **Связи карт недели**",
            "",
            $"С кем чаще всего стоят в одной колоде самые популярные карты топа (бои {from}-{to}):",
            "",
        };
        foreach (var c in top)
            lines.Add($"• **{Name(c.Id)}** - " + string.Join(", ", c.Partners.Select(p => $"{Name(p.Id)} {p.Percent:0}%")));
        lines.Add("");
        lines.Add("Собери колоду с этими связками в конструкторе Clanify 👇");

        return new ChannelPost
        {
            Kind = "links",
            Title = $"Связи карт недели · {from}-{to}",
            Text = ChannelText.Join(lines),
            // Картинка рисуется на нашем же сервере (/api/img/links): Telegram скачает её по адресу.
            // Адрес - из настроек, а если их нет - тот, по которому открыли панель.
            PhotoUrl = cardUrls.Card("links", nowUtc.AddMinutes(TzOffsetMinutes).ToString("yyyyMMdd"))
                       ?? (publicBase is null ? null
                           : $"{publicBase.TrimEnd('/')}/api/img/links/{nowUtc.AddMinutes(TzOffsetMinutes):yyyyMMddHHmm}.jpg"),
            ButtonText = "Конструктор колод",
            ButtonUrl = "startapp:builder",
            CreatedUtc = nowUtc,
        };
    }

    /* ---------------- Неделя лиги 1×1 ---------------- */

    public async Task<ChannelPost?> BuildWeeklyAsync(DateTime nowUtc, CancellationToken ct)
    {
        var leaders = await duels.GetTopAsync(5, ct);
        if (leaders.Count < 3) return null;
        var week = (await duels.GetRecentAsync(1000, ct)).Where(d => d.FinishedUtc >= nowUtc.AddDays(-7)).ToList();

        var lines = new List<string?> { "⚔️ **Лига 1×1 · итоги недели**", "" };
        var rank = 0;
        foreach (var p in leaders)
        {
            rank++;
            lines.Add($"{ChannelText.Medal(rank)} {ChannelText.Plain(p.Name)} - {ChannelText.Num(p.Rating)} · {DuelUseCase.LeagueLabel(p.Rating, DuelText.Ru)}");
        }
        lines.Add("");
        lines.Add($"Дуэлей за неделю: {ChannelText.Num(week.Count)}");
        var best = BestGainer(week);
        if (best is { Gain: > 0 })
            lines.Add($"📈 Рывок недели: **{ChannelText.Plain(best.Value.Name)}** +{best.Value.Gain} кубков лиги");
        lines.Add("");
        lines.Add("Вызови любого игрока прямо в чате - бот сам засчитает счёт по журналу боёв.");

        return new ChannelPost
        {
            Kind = "weekly",
            Title = "Лига 1×1 · итоги недели",
            Text = ChannelText.Join(lines),
            ButtonText = "Вызвать на дуэль",
            ButtonUrl = "startapp:duel",
            CreatedUtc = nowUtc,
        };
    }

    /* ---------------- Челлендж ---------------- */

    private static ChannelPost BuildChallengeStart(ChallengeUseCase.Event e)
    {
        var title = string.IsNullOrWhiteSpace(e.Title) ? "Челлендж выходных" : e.Title.Trim();
        var rule = ChallengeRules.Normalize(e.Rule);
        var end = e.EndUtc.AddMinutes(TzOffsetMinutes);
        var lines = new List<string?>
        {
            $"🏁 **Стартовал челлендж: {ChannelText.Plain(title)}**",
            "",
            ChannelText.RuleLine(rule),
            string.IsNullOrWhiteSpace(e.Prize) ? null : $"🎁 Приз: {ChannelText.Plain(e.Prize)}",
            $"⏳ До {ChannelText.Day(end)}, {end:HH:mm} по Киеву",
            "",
            "Вступай в боте - очки считаются сами по журналу боёв, скриншоты не нужны.",
        };
        return new ChannelPost
        {
            Kind = "chstart",
            Title = $"Старт: {title}",
            Text = ChannelText.Join(lines),
            ButtonText = "Участвовать",
            ButtonUrl = "startapp:challenge",
            CreatedUtc = DateTime.UtcNow,
        };
    }

    private async Task<ChannelPost?> BuildChallengeEndAsync(ChallengeUseCase.Event e, CancellationToken ct)
    {
        var rows = (await challenge.ResultsAsync(e, ct)).Where(r => r.Tickets > 0).OrderBy(r => r.Rank).ToList();
        if (rows.Count == 0) return null;
        var title = string.IsNullOrWhiteSpace(e.Title) ? "Челлендж выходных" : e.Title.Trim();
        var rule = ChallengeRules.Normalize(e.Rule);
        var lines = new List<string?> { $"🏆 **Итоги челленджа: {ChannelText.Plain(title)}**", "" };
        foreach (var r in rows.Take(3))
            lines.Add($"{ChannelText.Medal(r.Rank)} {ChannelText.Plain(r.Name)} - {ChannelText.Points(r.Tickets, rule)}");
        lines.Add("");
        var total = await challenge.ParticipantsAsync(e, ct);
        lines.Add($"Участников: {ChannelText.Num(total)}. Спасибо всем, кто играл!");
        if (!string.IsNullOrWhiteSpace(e.Prize))
            lines.Add($"🎁 Приз «{ChannelText.Plain(e.Prize)}» - победителю, с ним свяжемся.");
        return new ChannelPost
        {
            Kind = "chend",
            Title = $"Итоги: {title}",
            Text = ChannelText.Join(lines),
            ButtonText = "Таблица",
            ButtonUrl = "startapp:challenge",
            CreatedUtc = DateTime.UtcNow,
        };
    }

    /* ---------------- Новые карты ---------------- */

    /// <summary>
    /// Сверка справочника карт с тем, что видели раньше: новая карта или новая эволюция -
    /// пост. Первый запуск только запоминает справочник, иначе в канал ушли бы все сто
    /// с лишним карт игры. SourceKey поста здесь - ключ дедупа, Auto его переставит.
    /// </summary>
    private async Task<List<ChannelPost>> NewCardsAsync(CancellationToken ct)
    {
        IReadOnlyDictionary<string, CrCatalogCard> catalog;
        try { catalog = await crApi.GetAllCardsAsync(ct); }
        catch { return []; }
        if (catalog.Count < 50) return []; // API ответил огрызком - не повод объявлять «новые» карты

        var current = new HashSet<string>();
        foreach (var c in catalog.Values)
        {
            current.Add(c.Id.ToString());
            if (c.MaxEvolutionLevel > 0) current.Add(c.Id + ":e");
        }

        var raw = await settings.GetAsync(KeyKnownCards, ct);
        var known = (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        await settings.SetAsync(KeyKnownCards, string.Join(',', current.Union(known).OrderBy(x => x)), ct);
        if (known.Count == 0) return [];

        var fresh = current.Except(known).ToList();
        // Десяток «новых» разом - это не обнова, а перемена в API (новые башни, переименование)
        if (fresh.Count > 4) return [];

        var result = new List<ChannelPost>();
        foreach (var key in fresh)
        {
            var evo = key.EndsWith(":e");
            var id = evo ? key[..^2] : key;
            var card = catalog.Values.FirstOrDefault(c => c.Id.ToString() == id);
            if (card is null) continue;
            // Карта вышла сразу с эволюцией - один пост про карту, а не два
            if (evo && fresh.Contains(id)) continue;
            var rarity = ChannelText.Rarity(card.Rarity);
            var lines = evo
                ? new List<string?> { $"✨ **Новая эволюция: {ChannelText.Plain(card.Name)}**", "", "Эволюция уже в игре - пора пересобирать колоды." }
                : new List<string?>
                {
                    $"🆕 **В игре новая карта: {ChannelText.Plain(card.Name)}**",
                    "",
                    string.Join(" · ", new[] { rarity, card.ElixirCost > 0 ? $"{card.ElixirCost} эликсира" : "" }.Where(s => s.Length > 0)),
                };
            result.Add(new ChannelPost
            {
                Kind = "card",
                SourceKey = (evo ? "evo:" : "card:") + id,
                Title = (evo ? "Эволюция: " : "Новая карта: ") + card.Name,
                Text = ChannelText.Join(lines),
                PhotoUrl = evo ? card.EvoIconUrl ?? card.IconUrl : card.IconUrl,
                ButtonText = DefaultButton,
                ButtonUrl = "startapp:",
                CreatedUtc = DateTime.UtcNow,
            });
        }
        return result;
    }

    /* ---------------- Новости из лент ---------------- */

    /// <summary>
    /// Читает ленты: новое - в черновики (или сразу в канал, если владелец так решил и
    /// новость удалось пересказать). Вызывается и по таймеру, и кнопкой «Проверить сейчас».
    ///
    /// По каждой новой записи бот открывает саму статью: из ленты приходят только
    /// заголовок и пара строк анонса, а пост нужен по содержанию - что поменяли и как.
    /// </summary>
    public async Task<TickResult> FetchNewsAsync(long? channelId = null, CancellationToken ct = default)
    {
        channelId ??= await ChannelIdAsync(ct);
        var auto = channelId is not null && await OnAsync("newsauto", ct) && translator.Enabled;
        var now = DateTime.UtcNow;
        int published = 0, drafts = 0;
        var status = new List<FeedStatus>();
        var initialized = ((await settings.GetAsync(KeyFeedInit, ct)) ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reddit = await RedditLimitsAsync(ct);
        var today = now.AddMinutes(TzOffsetMinutes).ToString("yyyy-MM-dd");
        var redditRaw = await settings.GetAsync(KeyRedditDay, ct) ?? "";
        var redditToday = redditRaw.StartsWith(today + ":") && int.TryParse(redditRaw[(today.Length + 1)..], out var redditN) ? redditN : 0;

        foreach (var feed in await FeedsAsync(ct))
        {
            List<NewsItem> items;
            try { items = await feeds.ReadAsync(feed, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                status.Add(new FeedStatus(feed, false, 0, ex.Message.Length > 120 ? ex.Message[..120] : ex.Message, now));
                continue;
            }
            // Страница блога без дат: при первом чтении всё, что на ней уже есть, - архив.
            // Запоминаем его как просмотренное, иначе в черновики разом упали бы тридцать
            // старых статей.
            if (!initialized.Contains(feed))
            {
                foreach (var old in items.Where(i => i.PublishedUtc is null))
                    await posts.TryAddAsync(new ChannelPost
                    {
                        Kind = "news", State = ChannelPostState.Rejected, SourceKey = NewsKey(old), Title = Cut(old.Title, 200),
                        Text = old.Title, LinkUrl = Cut(old.Link, 500), CreatedUtc = now,
                    }, ct);
                initialized.Add(feed);
                await settings.SetAsync(KeyFeedInit, string.Join('\n', initialized), ct);
            }

            var candidates = items.Where(i => i.PublishedUtc is not DateTime d || now - d <= NewsWindow);
            int added = 0, rejected = 0, skipped = 0;
            var notes = new List<string>();
            var isReddit = items.Any(i => i.IsReddit);
            // Reddit: сперва бесплатный отсев по апвоутам - до модели доходит только то, что
            // сообщество уже подняло в топ, самое заметное первым. Пост, не добравший апвоутов,
            // не запоминаем: к вечеру он может их набрать.
            if (isReddit)
            {
                var all = candidates.ToList();
                candidates = all.Where(i => i.Score is null || i.Score >= reddit.MinScore).OrderByDescending(i => i.Score ?? 0).ToList();
                skipped = all.Count - candidates.Count();
                notes.Add(items.All(i => i.Score is null)
                    ? "Reddit отдал только RSS - апвоуты не видны, берём верх топа дня"
                    : $"топ дня с апвоутами, порог {reddit.MinScore}");
            }

            var taken = 0;
            foreach (var item in candidates)
            {
                if (taken >= NewsPerFeedPerRun) break;
                if (item.IsReddit && redditToday >= reddit.PerDay)
                {
                    notes.Add($"дневной лимит {reddit.PerDay} поста с Reddit исчерпан");
                    break;
                }
                var key = NewsKey(item);
                if (await posts.ExistsAsync(key, ct)) continue;
                taken++;

                NewsArticle? article = null;
                try { article = await feeds.ReadArticleAsync(item, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* без статьи - по анонсу из ленты */ }

                var isVideo = item.VideoId is not null;
                var summary = item.Summary is { Length: > 0 } ? item.Summary : article?.Description;
                var retold = await translator.RetellAsync(
                    new NewsSource(item.Title, summary, article?.Text, isVideo, item.IsReddit, item.Score,
                        IsTelegram: item.Key.StartsWith("tg:", StringComparison.Ordinal)), ct);
                if (translator.Enabled)
                {
                    // Итог запроса - в статус панели: «работает» или почему нет (ключ, баланс)
                    if (retold is not null) await SaveAiStatusAsync(true, null, ct);
                    else if (translator.LastError is { } aiError) await SaveAiStatusAsync(false, aiError, ct);
                }
                if (retold is { Title.Length: 0 })
                {
                    // Модель сочла запись не новостью об игре - запоминаем, чтобы не спрашивать снова
                    await posts.TryAddAsync(new ChannelPost
                    {
                        Kind = "news", State = ChannelPostState.Rejected, SourceKey = key, Title = Cut(item.Title, 200),
                        Text = item.Title, LinkUrl = Cut(item.Link, 500), CreatedUtc = now,
                    }, ct);
                    rejected++;
                    continue;
                }

                // Пост из Telegram-канала - только пересказ, без ссылки на источник: подпись
                // владелец ставит сам. Без пересказа (нейросеть не ответила) чужой текст как
                // есть не берём - попробуем в следующий проход.
                var fromTelegram = item.Key.StartsWith("tg:", StringComparison.Ordinal);
                if (fromTelegram && retold is null) continue;
                var link = isVideo ? $"[▶️ Смотреть видео]({item.Link})"
                    : item.IsReddit ? $"[Обсуждение на Reddit]({item.Link})"
                    : $"[Читать полностью]({item.Link})";
                var title = retold?.Title ?? item.Title;
                var text = retold is { } r
                    ? (fromTelegram ? r.Text : ChannelText.Join([r.Text, "", link]))
                    : FallbackNews(item, article, summary, link);
                var image = article?.ImageUrl ?? item.ImageUrl;

                var post = new ChannelPost
                {
                    Kind = "news",
                    State = ChannelPostState.Draft,
                    SourceKey = key,
                    Title = Cut(title, 200),
                    Text = text,
                    PhotoUrl = image is { Length: <= 500 } && image.StartsWith("http") ? image : null,
                    LinkUrl = item.Link.Length <= 500 ? item.Link : null,
                    ButtonText = DefaultButton,
                    ButtonUrl = "startapp:",
                    CreatedUtc = now,
                };
                if (!await posts.TryAddAsync(post, ct)) continue;
                added++;
                if (item.IsReddit)
                {
                    redditToday++;
                    await settings.SetAsync(KeyRedditDay, $"{today}:{redditToday}", ct);
                }
                if (auto && retold is not null)
                {
                    if (await PublishAsync(post, channelId!.Value, ct)) published++;
                }
                else drafts++;
            }
            status.Add(new FeedStatus(feed, true, items.Count, null, now, added, rejected, skipped,
                notes.Count == 0 ? null : string.Join("; ", notes)));
        }

        await settings.SetAsync(KeyFeedStatus, JsonSerializer.Serialize(status), ct);
        return new TickResult(published, drafts);
    }

    public const string KeyRedditMinScore = "channel.reddit.minscore";
    public const string KeyRedditPerDay = "channel.reddit.perday";
    private const string KeyRedditDay = "channel.reddit.day";

    /// <summary>
    /// Порог апвоутов и потолок постов с Reddit в день. Тысяча на r/ClashRoyale - это
    /// заметный пост дня, а не чей-то вопрос; три в день - чтобы Reddit не забил канал.
    /// </summary>
    public record RedditLimits(int MinScore, int PerDay);

    public async Task<RedditLimits> RedditLimitsAsync(CancellationToken ct) => new(
        int.TryParse(await settings.GetAsync(KeyRedditMinScore, ct), out var min) && min >= 0 ? min : 1000,
        int.TryParse(await settings.GetAsync(KeyRedditPerDay, ct), out var per) && per >= 0 ? per : 3);

    private static string NewsKey(NewsItem item) => "news:" + Cut(item.Key, 290);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>
    /// Пост без пересказа: заголовок, пара первых абзацев статьи (а не анонс из ленты)
    /// и ссылка. Владелец всё равно увидит его черновиком и поправит.
    /// </summary>
    private static string FallbackNews(NewsItem item, NewsArticle? article, string? summary, string link)
    {
        var title = ChannelText.Plain(item.Title);
        if (item.IsReddit)
            return ChannelText.Join([$"🔥 **{title}**", "", ChannelText.Plain(Shorten(summary, 500)), "",
                item.Score is int up ? $"⬆️ {ChannelText.Num(up)} на Reddit · {link}" : link]);
        if (item.VideoId is not null)
            return ChannelText.Join([$"🎬 **{title}**", "", ChannelText.Plain(Sentences(summary, 2)), "", link]);

        var lead = article?.Text is { Length: > 0 } body
            ? string.Join("\n", body.Split('\n').Where(l => !l.StartsWith("## ")).Take(4))
            : summary;
        return ChannelText.Join([$"📢 **{title}**", "", ChannelText.Plain(Shorten(lead, 700)), "", link]);
    }

    private static string Sentences(string? text, int count)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var flat = text.Replace('\n', ' ');
        var end = 0;
        for (var i = 0; i < count; i++)
        {
            var next = flat.IndexOfAny(['.', '!', '?'], end);
            if (next < 0) return Shorten(flat, 300);
            end = next + 1;
        }
        return flat[..end].Trim();
    }

    private static string Shorten(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (text.Length <= max) return text.Trim();
        var cut = text[..max];
        var dot = cut.LastIndexOfAny(['.', '!', '?']);
        return (dot > max / 2 ? cut[..(dot + 1)] : cut.TrimEnd() + "…").Trim();
    }
}
