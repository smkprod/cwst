using ClanWarTracker.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ClanWarTracker.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Clan> Clans => Set<Clan>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<WarSnapshot> WarSnapshots => Set<WarSnapshot>();
    public DbSet<PlayerWarSnapshot> PlayerWarSnapshots => Set<PlayerWarSnapshot>();
    public DbSet<RecruitmentProfile> RecruitmentProfiles => Set<RecruitmentProfile>();
    public DbSet<Tournament> Tournaments => Set<Tournament>();
    public DbSet<TournamentParticipant> TournamentParticipants => Set<TournamentParticipant>();
    public DbSet<TournamentMatch> TournamentMatches => Set<TournamentMatch>();
    public DbSet<GameTournament> GameTournaments => Set<GameTournament>();
    public DbSet<WarBattle> WarBattles => Set<WarBattle>();
    public DbSet<Respect> Respects => Set<Respect>();
    public DbSet<SentNotification> SentNotifications => Set<SentNotification>();
    public DbSet<ActivityDay> ActivityDays => Set<ActivityDay>();
    public DbSet<TopPlayer> TopPlayers => Set<TopPlayer>();
    public DbSet<MetaDeckDay> MetaDeckDays => Set<MetaDeckDay>();
    public DbSet<MetaMatchupDay> MetaMatchupDays => Set<MetaMatchupDay>();
    public DbSet<MetaBattle> MetaBattles => Set<MetaBattle>();
    public DbSet<ChallengeEntry> ChallengeEntries => Set<ChallengeEntry>();
    public DbSet<DuelProfile> DuelProfiles => Set<DuelProfile>();
    public DbSet<CreatorChallenge> CreatorChallenges => Set<CreatorChallenge>();
    public DbSet<Duel> Duels => Set<Duel>();
    public DbSet<ChannelPost> ChannelPosts => Set<ChannelPost>();
    public DbSet<AppOpen> AppOpens => Set<AppOpen>();
    public DbSet<FunnelEvent> FunnelEvents => Set<FunnelEvent>();
    public DbSet<FeedbackAnswer> FeedbackAnswers => Set<FeedbackAnswer>();
    public DbSet<RaceTick> RaceTicks => Set<RaceTick>();
    public DbSet<RacePlayerDay> RacePlayerDays => Set<RacePlayerDay>();
    public DbSet<QuestDay> QuestDays => Set<QuestDay>();
    public DbSet<JarOrder> JarOrders => Set<JarOrder>();
    public DbSet<WarWidget> WarWidgets => Set<WarWidget>();
    public DbSet<RaceLogPlayerWeek> RaceLogPlayerWeeks => Set<RaceLogPlayerWeek>();
    public DbSet<AdventOpen> AdventOpens => Set<AdventOpen>();
    public DbSet<ClanFunEvent> ClanFunEvents => Set<ClanFunEvent>();
    public DbSet<ClanChallenge> ClanChallenges => Set<ClanChallenge>();
    public DbSet<PlayerAccount> PlayerAccounts => Set<PlayerAccount>();
    public DbSet<ScheduledBroadcast> ScheduledBroadcasts => Set<ScheduledBroadcast>();
    public DbSet<JarIncoming> JarIncomings => Set<JarIncoming>();
    public DbSet<PlayerBattle> PlayerBattles => Set<PlayerBattle>();
    public DbSet<Entitlement> Entitlements => Set<Entitlement>();
    public DbSet<PlayerAlertPrefs> PlayerAlertPrefs => Set<PlayerAlertPrefs>();
    public DbSet<TiltAlert> TiltAlerts => Set<TiltAlert>();
    public DbSet<ServiceModerator> ServiceModerators => Set<ServiceModerator>();
    public DbSet<ServiceSetting> ServiceSettings => Set<ServiceSetting>();
    public DbSet<ClanMessage> ClanMessages => Set<ClanMessage>();
    public DbSet<SponsorPayment> SponsorPayments => Set<SponsorPayment>();
    public DbSet<Acquisition> Acquisitions => Set<Acquisition>();
    public DbSet<Campaign> Campaigns => Set<Campaign>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<AdventOpen>(e => e.HasIndex(a => new { a.TelegramUserId, a.Day }).IsUnique());
        mb.Entity<ClanFunEvent>(e => e.HasIndex(f => new { f.ClanId, f.CreatedUtc }));
        mb.Entity<ClanChallenge>(e => e.HasIndex(c => c.ClanId));
        mb.Entity<PlayerAccount>(e => e.HasIndex(a => new { a.TelegramUserId, a.PlayerTag }).IsUnique());
        mb.Entity<Clan>(e =>
        {
            // Индекс частичный: ноль означает «чат не привязан», и таких кланов много.
            // Бот заводит клан сам, когда игрок присылает свой тег в личку, — чтобы
            // приложение показало войну без участия главы. Со сплошным уникальным
            // индексом второй такой клан падал с duplicate key, и сырая ошибка базы
            // летела игроку в ответ. Настоящие chat id нулём не бывают.
            e.HasIndex(c => c.TelegramChatId).IsUnique().HasFilter("\"TelegramChatId\" <> 0");
            e.HasIndex(c => c.ClanTag).IsUnique();
            e.Property(c => c.ClanTag).HasMaxLength(16);
            e.Ignore(c => c.PingThread);
            e.Property(c => c.PageDesignKey).HasMaxLength(32);
            // 160, а не 120: предел девиза задаёт ClanPageDesign, а колонка держит
            // запас — иначе поднятие предела превратится в миграцию базы.
            e.Property(c => c.Motto).HasMaxLength(160);
        });

        mb.Entity<WarSnapshot>(e =>
        {
            e.HasIndex(s => new { s.ClanId, s.SeasonId, s.SectionIndex, s.PeriodIndex }).IsUnique();
            e.Property(s => s.PeriodType).HasMaxLength(16);
            e.Property(s => s.Source).HasMaxLength(8).HasDefaultValue("live");
            e.HasOne(s => s.Clan)
             .WithMany()
             .HasForeignKey(s => s.ClanId);
        });

        mb.Entity<PlayerWarSnapshot>(e =>
        {
            e.HasIndex(p => new { p.WarSnapshotId, p.PlayerTag }).IsUnique();
            e.HasIndex(p => p.PlayerTag);
            e.Property(p => p.PlayerTag).HasMaxLength(16);
            e.HasOne(p => p.Snapshot)
             .WithMany(s => s.Players)
             .HasForeignKey(p => p.WarSnapshotId);
        });

        mb.Entity<Player>(e =>
        {
            e.HasIndex(p => p.TelegramUserId).IsUnique();
            e.HasIndex(p => p.PlayerTag);
            e.Property(p => p.PlayerTag).HasMaxLength(16);
            e.HasOne(p => p.Clan)
             .WithMany(c => c.Players)
             .HasForeignKey(p => p.ClanId)
             .IsRequired(false);
        });

        mb.Entity<SentNotification>(e =>
        {
            // Уникальность — это и есть защита от повтора: вторая вставка того же
            // события упадёт на индексе, а не уйдёт вторым сообщением в чат.
            e.HasIndex(n => new { n.Kind, n.Key }).IsUnique();
            e.HasIndex(n => n.SentAtUtc);   // по нему чистим старое
            e.Property(n => n.Kind).HasMaxLength(32);
            e.Property(n => n.Key).HasMaxLength(200);
        });

        mb.Entity<TopPlayer>(e =>
        {
            // Одно место в один день — повторный сбор не должен раздваивать снимок
            e.HasIndex(t => new { t.DayUtc, t.Rank }).IsUnique();
            // Витрина всегда читает снимок целиком за дату
            e.HasIndex(t => t.DayUtc);
            e.Property(t => t.DayUtc).HasMaxLength(10);
            e.Property(t => t.PlayerTag).HasMaxLength(16);
            e.Property(t => t.Name).HasMaxLength(64);
            e.Property(t => t.ClanName).HasMaxLength(64);
            e.Property(t => t.DeckCardIds).HasMaxLength(128);
        });

        mb.Entity<MetaDeckDay>(e =>
        {
            e.ToTable("MetaDeckDays");
            e.HasIndex(d => new { d.DayUtc, d.DeckKey }).IsUnique();
            e.Property(d => d.DayUtc).HasMaxLength(10);
            e.Property(d => d.DeckKey).HasMaxLength(128);
        });

        mb.Entity<PlayerBattle>(e =>
        {
            // Один бой игрока - одна строка: повторное чтение журнала не удваивает
            e.HasIndex(b => new { b.PlayerTag, b.BattleTimeUtc }).IsUnique();
            e.HasIndex(b => b.BattleTimeUtc);   // по нему чистим старое
            e.Property(b => b.PlayerTag).HasMaxLength(16);
            e.Property(b => b.Type).HasMaxLength(48);
            e.Property(b => b.DeckKey).HasMaxLength(128);
            e.Property(b => b.OppDeckKey).HasMaxLength(128);
            e.Property(b => b.OppTag).HasMaxLength(16);
            e.Property(b => b.OppName).HasMaxLength(32);
            e.Property(b => b.DeckSelection).HasMaxLength(24);
            e.Property(b => b.OppArchetype).HasMaxLength(24);
        });

        mb.Entity<ChallengeEntry>(e =>
        {
            // Один человек - одна запись на событие: двойное нажатие не удваивает участника.
            e.HasIndex(x => new { x.EventId, x.TelegramUserId }).IsUnique();
            e.Property(x => x.EventId).HasMaxLength(32);
            e.Property(x => x.PlayerTag).HasMaxLength(16);
            e.Property(x => x.Name).HasMaxLength(64);
        });

        mb.Entity<CreatorChallenge>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.CreatorTelegramUserId);
            e.Property(x => x.Code).HasMaxLength(16);
            e.Property(x => x.CreatorName).HasMaxLength(64);
            e.Property(x => x.Title).HasMaxLength(60);
            e.Property(x => x.Prize).HasMaxLength(60);
            e.Property(x => x.Rule).HasMaxLength(16);
            e.Ignore(x => x.EventId);
        });

        mb.Entity<ChannelPost>(e =>
        {
            // Одна новость из ленты - один черновик, сколько бы раз лента её ни отдала.
            e.HasIndex(x => x.SourceKey).IsUnique();
            e.HasIndex(x => new { x.State, x.CreatedUtc });
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.SourceKey).HasMaxLength(300);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.PhotoUrl).HasMaxLength(500);
            e.Property(x => x.LinkUrl).HasMaxLength(500);
            e.Property(x => x.ButtonText).HasMaxLength(40);
            e.Property(x => x.ButtonUrl).HasMaxLength(300);
            e.Property(x => x.Error).HasMaxLength(200);
        });

        mb.Entity<DuelProfile>(e =>
        {
            e.HasIndex(x => x.TelegramUserId).IsUnique();
            e.HasIndex(x => x.Rating);
            e.Property(x => x.PlayerTag).HasMaxLength(16);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.FriendLink).HasMaxLength(400);
            e.Property(x => x.Lang).HasMaxLength(8);
        });

        mb.Entity<Duel>(e =>
        {
            // Одну карточку вызова принимают один раз: двойное нажатие или два
            // соперника разом упираются в индекс, а не плодят две дуэли.
            e.HasIndex(x => x.InlineMessageId).IsUnique();
            e.HasIndex(x => new { x.ChatId, x.MessageId }).IsUnique();
            e.HasIndex(x => x.State);
            e.HasIndex(x => x.ATelegramUserId);
            e.HasIndex(x => x.BTelegramUserId);
            e.Property(x => x.ATag).HasMaxLength(16);
            e.Property(x => x.BTag).HasMaxLength(16);
            e.Property(x => x.AName).HasMaxLength(64);
            e.Property(x => x.BName).HasMaxLength(64);
            e.Property(x => x.InlineMessageId).HasMaxLength(128);
            e.Property(x => x.Mode).HasMaxLength(24);
            e.Property(x => x.Lang).HasMaxLength(8);
        });

        mb.Entity<MetaBattle>(e =>
        {
            e.ToTable("MetaBattles");
            e.HasIndex(b => b.DayUtc);
            e.Property(b => b.DayUtc).HasMaxLength(10);
            e.Property(b => b.DeckA).HasMaxLength(128);
            e.Property(b => b.DeckB).HasMaxLength(128);
        });

        mb.Entity<MetaMatchupDay>(e =>
        {
            e.ToTable("MetaMatchupDays");
            e.HasIndex(m => new { m.DayUtc, m.CardKey, m.OppCardKey }).IsUnique();
            e.Property(m => m.DayUtc).HasMaxLength(10);
        });

        mb.Entity<Acquisition>(e =>
        {
            // Один источник на человека: уникальность и есть правило «первый выигрывает»
            e.HasIndex(a => a.TelegramUserId).IsUnique();
            e.HasIndex(a => a.Source);
            e.Property(a => a.Source).HasMaxLength(64);
        });

        mb.Entity<Campaign>(e =>
        {
            e.HasIndex(c => c.Code).IsUnique();
            e.Property(c => c.Code).HasMaxLength(64);
            e.Property(c => c.Name).HasMaxLength(200);
        });

        mb.Entity<SponsorPayment>(e =>
        {
            // Уникальность номера платежа - это и есть защита от двойной выдачи:
            // повторная доставка того же платежа упрётся сюда и откатит продление.
            e.HasIndex(p => p.TelegramChargeId).IsUnique();
            e.HasIndex(p => p.PaidAtUtc);
            // Длину номера платежа не ограничиваем: номера звёзд длинные, и
            // varchar(128) ронял вставку оплаченного платежа.
            e.Property(p => p.PlayerTag).HasMaxLength(16);
            e.Property(p => p.Kind).HasMaxLength(16).HasDefaultValue(SponsorPayment.Kinds.Sponsor);
        });

        mb.Entity<Entitlement>(e =>
        {
            e.HasIndex(x => new { x.TelegramUserId, x.Sku });
            e.HasIndex(x => x.ChargeId);
            e.HasIndex(x => x.PlayerTag);
            e.Property(x => x.Sku).HasMaxLength(24);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.PlayerTag).HasMaxLength(16);
        });

        mb.Entity<PlayerAlertPrefs>(e =>
        {
            // Одни настройки на человека
            e.HasIndex(x => x.TelegramUserId).IsUnique();
            e.Property(x => x.AlertDay).HasMaxLength(10);
            e.Property(x => x.LimitAlertDay).HasMaxLength(10);
            e.Property(x => x.Lang).HasMaxLength(8);
            // Умолчаний базы у FreeSignalsLeft, LossThreshold и QuietHours в модели нет
            // намеренно: с ними EF не отправил бы при вставке значение, совпадающее с
            // умолчанием C# (0/false), и «тихие часы: выкл.» в новой строке стали бы «вкл.».
        });

        mb.Entity<TiltAlert>(e =>
        {
            e.HasIndex(x => new { x.TelegramUserId, x.SentUtc });
            e.HasIndex(x => x.SentUtc);
            e.Property(x => x.PlayerTag).HasMaxLength(16);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Lang).HasMaxLength(8);
            e.Property(x => x.Choice).HasMaxLength(8);
        });

        mb.Entity<ClanMessage>(e =>
        {
            // Ограничение «раз в сутки на пару» читает последнюю запись по паре —
            // без этого индекса проверка сканировала бы всю переписку сервиса.
            e.HasIndex(m => new { m.FromClanId, m.ToClanId, m.SentAtUtc });
            e.Property(m => m.Text).HasMaxLength(300);
            e.Property(m => m.SentByName).HasMaxLength(64);
            // Клан удаляют — переписка уходит с ним, она без него не читается.
            e.HasOne(m => m.FromClan).WithMany().HasForeignKey(m => m.FromClanId)
                .OnDelete(DeleteBehavior.Cascade);
            // А вот у получателя каскад поставить нельзя: две каскадные связи на одну
            // таблицу SQL Server и Postgres считают циклом. Чистим руками при удалении.
            e.HasOne(m => m.ToClan).WithMany().HasForeignKey(m => m.ToClanId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<ServiceSetting>(e =>
        {
            // Ключ и есть идентичность настройки: две строки на один ключ означали бы,
            // что прочитанное значение зависит от порядка выборки.
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Value).HasMaxLength(2000);
        });

        mb.Entity<ServiceModerator>(e =>
        {
            // Один юзернейм — одна запись: два модератора с одним именем это опечатка,
            // а не намерение, и ловить её лучше базой, чем разбираться потом.
            e.HasIndex(m => m.TelegramUsername).IsUnique();
            // Поиск при каждом входе идёт по id, и он же не должен задваиваться.
            // Индекс частичный: у неподтверждённых записей id пуст, и таких много.
            e.HasIndex(m => m.TelegramUserId).IsUnique().HasFilter("\"TelegramUserId\" IS NOT NULL");
            e.Property(m => m.TelegramUsername).HasMaxLength(32);
            e.Property(m => m.Note).HasMaxLength(200);
        });

        mb.Entity<AppOpen>(e =>
        {
            e.HasIndex(o => new { o.TelegramUserId, o.DayUtc, o.Source, o.Dest }).IsUnique();
            e.HasIndex(o => o.DayUtc);
            e.Property(o => o.DayUtc).HasMaxLength(10);
            e.Property(o => o.Source).HasMaxLength(8);
            e.Property(o => o.Dest).HasMaxLength(20);
        });

        mb.Entity<FeedbackAnswer>(e =>
        {
            e.HasIndex(f => f.TelegramUserId).IsUnique();
            e.Property(f => f.PlayerTag).HasMaxLength(16);
            e.Property(f => f.Segment).HasMaxLength(8);
            e.Property(f => f.Wants).HasMaxLength(200);
            e.Property(f => f.Reason).HasMaxLength(20);
            e.Property(f => f.Text).HasMaxLength(500);
        });

        mb.Entity<RaceTick>(e =>
        {
            e.HasIndex(t => new { t.ClanTag, t.SlotUtc }).IsUnique();
            e.HasIndex(t => t.SlotUtc);
            e.Property(t => t.ClanTag).HasMaxLength(16);
        });

        mb.Entity<RacePlayerDay>(e =>
        {
            e.HasIndex(d => new { d.ClanTag, d.SeasonId, d.SectionIndex, d.DayIndex, d.PlayerTag }).IsUnique();
            e.HasIndex(d => d.UpdatedUtc);
            e.Property(d => d.ClanTag).HasMaxLength(16);
            e.Property(d => d.PlayerTag).HasMaxLength(16);
            e.Property(d => d.Name).HasMaxLength(64);
        });

        mb.Entity<QuestDay>(e =>
        {
            e.HasIndex(q => new { q.TelegramUserId, q.Day }).IsUnique();
            e.HasIndex(q => new { q.ClanId, q.Day });
            e.HasIndex(q => q.Day);
            e.Property(q => q.PlayerTag).HasMaxLength(16);
            e.Property(q => q.Day).HasMaxLength(10);
            e.Property(q => q.Quests).HasMaxLength(64);
        });

        mb.Entity<WarWidget>(e =>
        {
            e.HasIndex(w => new { w.ClanId, w.Lang }).IsUnique();
            e.HasIndex(w => w.LastShownUtc);
            e.Property(w => w.Lang).HasMaxLength(4);
            e.Property(w => w.WidgetId).HasMaxLength(64);
            e.Property(w => w.LastData).HasMaxLength(2048);
        });
        mb.Entity<RaceLogPlayerWeek>(e =>
        {
            e.HasIndex(r => new { r.PlayerTag, r.ClanTag, r.SeasonId, r.SectionIndex }).IsUnique();
            e.HasIndex(r => new { r.ClanTag, r.SeasonId, r.SectionIndex });
            e.HasIndex(r => r.CreatedUtc);
            e.Property(r => r.PlayerTag).HasMaxLength(16);
            e.Property(r => r.ClanTag).HasMaxLength(16);
            e.Property(r => r.ClanName).HasMaxLength(64);
        });


        mb.Entity<JarOrder>(e =>
        {
            e.HasIndex(o => o.Code);
            e.HasIndex(o => new { o.TelegramUserId, o.CreatedUtc });
            e.HasIndex(o => o.CreatedUtc);
            e.Property(o => o.Code).HasMaxLength(8);
            e.Property(o => o.Product).HasMaxLength(8);
        });

        mb.Entity<JarIncoming>(e =>
        {
            e.HasIndex(i => i.MonoTxId).IsUnique();
            e.HasIndex(i => i.TimeUtc);
            e.Property(i => i.MonoTxId).HasMaxLength(64);
            e.Property(i => i.Comment).HasMaxLength(500);
            e.Property(i => i.Sender).HasMaxLength(200);
        });

        mb.Entity<FunnelEvent>(e =>
        {
            e.HasIndex(f => new { f.TelegramUserId, f.DayUtc, f.Product, f.Step, f.Place }).IsUnique();
            e.HasIndex(f => f.DayUtc);
            e.Property(f => f.DayUtc).HasMaxLength(10);
            e.Property(f => f.Product).HasMaxLength(10);
            e.Property(f => f.Step).HasMaxLength(8);
            e.Property(f => f.Place).HasMaxLength(12);
        });

        mb.Entity<ActivityDay>(e =>
        {
            // Одна строка на человека в день — она же защита от повторной записи
            e.HasIndex(a => new { a.PlayerId, a.DayUtc }).IsUnique();
            // Сводка считает по дням сразу по всем игрокам
            e.HasIndex(a => a.DayUtc);
            e.Property(a => a.DayUtc).HasMaxLength(10);
        });

        mb.Entity<Respect>(e =>
        {
            e.HasIndex(r => new { r.FromPlayerTag, r.DayUtc }).IsUnique(); // лимит «1 в сутки»
            e.HasIndex(r => new { r.ClanId, r.DayUtc });                   // топ дня по клану
            e.HasIndex(r => r.ToPlayerTag);                                // счётчики получателя
            e.Property(r => r.FromPlayerTag).HasMaxLength(16);
            e.Property(r => r.ToPlayerTag).HasMaxLength(16);
            e.Property(r => r.FromName).HasMaxLength(64);
            e.Property(r => r.ToName).HasMaxLength(64);
            e.Property(r => r.DayUtc).HasMaxLength(10);
        });

        mb.Entity<RecruitmentProfile>(e =>
        {
            e.HasIndex(r => r.PlayerTag).IsUnique();
            e.HasIndex(r => r.TelegramUserId).IsUnique();
            e.Property(r => r.PlayerTag).HasMaxLength(16);
            e.Property(r => r.Note).HasMaxLength(500);
            e.Property(r => r.Name).HasMaxLength(64);
        });

        mb.Entity<Tournament>(e =>
        {
            e.HasIndex(t => t.CreatorTelegramUserId);
            e.Property(t => t.Name).HasMaxLength(80);
            e.Property(t => t.Description).HasMaxLength(2000);
            e.Property(t => t.PrizeInfo).HasMaxLength(500);
            e.Property(t => t.ClanInviteLink).HasMaxLength(300);
            e.Property(t => t.CreatorPlayerTag).HasMaxLength(16);
            e.Property(t => t.CreatorName).HasMaxLength(64);
            e.Property(t => t.GameMode).HasMaxLength(24);
            e.Property(t => t.OverlayKey).HasMaxLength(32);
            e.HasIndex(t => t.OverlayKey).IsUnique();
        });

        mb.Entity<TournamentParticipant>(e =>
        {
            e.HasIndex(p => new { p.TournamentId, p.PlayerTag }).IsUnique();
            e.HasIndex(p => new { p.TournamentId, p.TelegramUserId }).IsUnique();
            e.Property(p => p.PlayerTag).HasMaxLength(16);
            e.Property(p => p.PlayerName).HasMaxLength(64);
            e.Property(p => p.TeamName).HasMaxLength(64);
            e.Property(p => p.PartnerPlayerTag).HasMaxLength(16);
            e.Property(p => p.PartnerPlayerName).HasMaxLength(64);
            e.HasOne(p => p.Tournament)
             .WithMany(t => t.Participants)
             .HasForeignKey(p => p.TournamentId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        mb.Entity<TournamentMatch>(e =>
        {
            e.HasIndex(m => new { m.TournamentId, m.Round, m.SlotIndex }).IsUnique();
            e.HasOne(m => m.Tournament)
             .WithMany(t => t.Matches)
             .HasForeignKey(m => m.TournamentId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.ParticipantA)
             .WithMany()
             .HasForeignKey(m => m.ParticipantAId)
             .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.ParticipantB)
             .WithMany()
             .HasForeignKey(m => m.ParticipantBId)
             .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.WinnerParticipant)
             .WithMany()
             .HasForeignKey(m => m.WinnerParticipantId)
             .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.NextMatch)
             .WithMany()
             .HasForeignKey(m => m.NextMatchId)
             .OnDelete(DeleteBehavior.Restrict);
        });

        mb.Entity<GameTournament>(e =>
        {
            e.HasIndex(t => t.TournamentTag).IsUnique();
            e.Property(t => t.TournamentTag).HasMaxLength(16);
            e.Property(t => t.Name).HasMaxLength(120);
            e.Property(t => t.Password).HasMaxLength(64);
            e.Property(t => t.CreatorName).HasMaxLength(64);
        });

        mb.Entity<WarBattle>(e =>
        {
            e.HasIndex(b => new { b.ClanId, b.PlayerTag, b.BattleTimeUtc }).IsUnique();
            e.HasIndex(b => new { b.ClanId, b.SeasonId, b.SectionIndex });
            e.Property(b => b.PlayerTag).HasMaxLength(16);
            e.Property(b => b.PlayerName).HasMaxLength(64);
        });
    }
}
