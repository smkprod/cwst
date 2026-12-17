import { useCallback, useEffect, useRef, useState } from 'react'
import { api, ApiError, adminClan } from '../lib/api'
import type { OwnerEngagement, OwnerFeedback, OwnerFunnel, FunnelTotals, MenuTab, BroadcastTarget, Moderator, OwnerClan, OwnerClanDetail, OwnerPlus, OwnerJar, ClanProspect, OwnerChallenge, OwnerFoundPlayer, OwnerSponsor, OwnerStats, ServiceIdentity, ServicePermission, SponsorSales, TopStatus, CampaignFunnel, ScheduledBroadcast } from '../types'

/** «Можно ли мне вот это». Прокидывается вниз, чтобы правила жили в одном месте. */
type Can = (p: ServicePermission) => boolean
import { botStartLink, copyText, haptic, hapticNotify, openExternalLink, openTelegramLink } from '../lib/telegram'
import { useT, type Translations } from '../lib/i18n'
import { SignupsChart } from './SignupsChart'
import { StudioView } from './StudioView'
import { ChannelSection } from './ChannelSection'
import { CHALLENGE_RULES } from './StudioChallenges'
import { Icon, type IconName } from './ui/Icon'
import { IconTile, SectionHead, type Tone } from './ui/Section'
import { TabBar, type BarTab } from './AppChrome'
import { withShop } from '../lib/menu'

type State =
  | { kind: 'loading' }
  | { kind: 'error' }
  | { kind: 'ready'; clans: OwnerClan[]; stats: OwnerStats }

/** Лидер в клане ровно один, соруков может быть много — значки обязаны различаться. */
const ROLE_LABEL: Record<string, { icon: IconName; label: string }> = {
  leader: { icon: 'crown', label: 'Глава' },
  coLeader: { icon: 'shield', label: 'Сорук' },
  elder: { icon: 'star', label: 'Старейшина' },
}

/** «★ Спонсоры» → «Спонсоры»: звезда в переводе осталась, а иконка теперь в плитке. */
const noStar = (s: string) => s.replace(/^\u2605\s*/, '')

/** Звёзды Telegram: число и маленькая золотая звезда вместо эмодзи. */
function Stars({ n }: { n: number }) {
  return <span className="ow-stars">{n}<Icon name="star" size={12} /></span>
}

type Section = 'overview' | 'clans' | 'challenge' | 'prospects' | 'find' | 'broadcast' | 'channel' | 'moderators' | 'plus' | 'sponsors' | 'settings' | 'top' | 'campaigns' | 'studio'
type ClanFilter = 'all' | 'silent'

/** Сколько дней назад (для «активность» и «подключён»). null — даты нет. */
function daysAgo(iso: string | null): number | null {
  if (!iso) return null
  return Math.floor((Date.now() - new Date(iso).getTime()) / 86_400_000)
}

function ago(iso: string | null): string {
  const d = daysAgo(iso)
  if (d === null) return '—'
  if (d === 0) return 'сегодня'
  if (d === 1) return 'вчера'
  return `${d} дн. назад`
}

export function OwnerPanel({ me }: { me: ServiceIdentity }) {
  const [state, setState] = useState<State>({ kind: 'loading' })
  const [section, setSection] = useState<Section>(() => {
    try { return (localStorage.getItem('cwst_owner_section') as Section | null) ?? 'overview' } catch { return 'overview' }
  })
  const [menuOpen, setMenuOpen] = useState(false)
  const { t } = useT()

  // Права разбираются здесь один раз и дальше передаются вниз. Сервер всё равно
  // проверяет сам — это только про то, чтобы не рисовать кнопку, которая
  // гарантированно ответит отказом.
  const can = useCallback(
    (p: ServicePermission) => me.role === 'owner' || me.permissions.includes(p),
    [me],
  )

  const load = useCallback(() => {
    Promise.all([api.ownerGetClans(), api.ownerGetStats()])
      .then(([clans, stats]) => setState({ kind: 'ready', clans, stats }))
      .catch(() => setState({ kind: 'error' }))
  }, [])

  useEffect(load, [load])

  if (state.kind === 'loading') return <div className="center"><div className="spinner" /></div>
  if (state.kind === 'error') return <p className="center muted">{t.owner.error}</p>

  const { stats, clans } = state
  // Рассылка и модераторы — только владельцу. Разделы, которые всё равно
  // ответят отказом, лучше не рисовать вовсе.
  type Item = { key: Section; icon: IconName; tone: Tone; label: string; hint: string }
  const sections: Item[] = [
    { key: 'overview', icon: 'dashboard', tone: 'blue', label: 'Сводка', hint: 'Игроки, кланы, активность' },
    { key: 'clans', icon: 'castle', tone: 'violet', label: `Кланы · ${clans.length}`, hint: 'Список, вход в клан, удаление' },
    // Личные данные — только владельцу
    ...(me.role === 'owner' ? [{ key: 'find', icon: 'search', tone: 'blue', label: 'Найти игрока', hint: 'Telegram по тегу из игры' } as Item] : []),
    ...(can('Broadcast') ? [{ key: 'prospects', icon: 'target', tone: 'green', label: 'Поиск кланов', hint: 'Топ страны с Telegram — кому предложить бота' } as Item] : []),
    ...(can('Broadcast') ? [{ key: 'broadcast', icon: 'megaphone', tone: 'orange', label: 'Рассылка', hint: 'Текст и скрины всем' } as Item] : []),
    ...(can('Broadcast') ? [{ key: 'channel', icon: 'send', tone: 'blue', label: 'Канал', hint: 'Автопосты, новости CR, черновики' } as Item] : []),
    ...(can('Sponsors') ? [{ key: 'plus', icon: 'gem', tone: 'violet', label: 'Плюс', hint: 'Цены, продажи, трекер' } as Item] : []),
    ...(can('Sponsors') ? [{ key: 'sponsors', icon: 'crown', tone: 'gold', label: 'Клан Про', hint: 'Выдача и оплаты' } as Item] : []),
    ...(can('AppSettings') ? [{ key: 'challenge', icon: 'ticket', tone: 'orange', label: 'Челлендж', hint: 'Создать, приз, рассылка' } as Item] : []),
    ...(can('AppSettings') ? [{ key: 'settings', icon: 'menu', tone: 'gray', label: 'Меню', hint: 'Нижнее меню и «Донат»' } as Item] : []),
    ...(can('AppSettings') ? [{ key: 'campaigns', icon: 'trendUp', tone: 'green', label: 'Кампании', hint: 'Реклама и ссылки' } as Item] : []),
    ...(can('Maintenance') ? [{ key: 'top', icon: 'globe', tone: 'blue', label: 'Топ', hint: 'Снимок и мета' } as Item] : []),
    // Студия и здесь: владелец без клана попадает сразу в панель, и другого входа у него нет
    ...(can('Creator') ? [{ key: 'studio', icon: 'rocket', tone: 'orange', label: 'Студия', hint: 'Турниры и виджеты OBS' } as Item] : []),
    ...(can('ManageModerators') ? [{ key: 'moderators', icon: 'shield', tone: 'red', label: 'Модераторы', hint: 'Права помощников' } as Item] : []),
  ]
  // Запомненный раздел мог пропасть (права сняли) — тогда сводка
  const current = sections.find(s => s.key === section) ?? sections[0]
  const pick = (key: Section) => {
    haptic('light')
    setSection(key)
    setMenuOpen(false)
    try { localStorage.setItem('cwst_owner_section', key) } catch { /* без памяти — не страшно */ }
    window.scrollTo({ top: 0, behavior: 'smooth' })
  }

  return (
    <div>
      <div className="adm-head">
        <h2 className="section-title" style={{ margin: 0 }}>{t.owner.title}</h2>
        <button className={`adm-burger ${menuOpen ? 'adm-burger-on' : ''}`} aria-expanded={menuOpen}
          onClick={() => { haptic('light'); setMenuOpen(o => !o) }}>
          {/* Одна иконка — плитка текущего раздела; полоски бургера рядом с ней были лишними */}
          <IconTile name={current.icon} tone={current.tone} size={22} />
          <span className="adm-burger-cur">{current.label}</span>
          <span className="adm-burger-chev"><Icon name="chevronDown" size={14} /></span>
        </button>
      </div>

      {me.role !== 'owner' && <p className="muted small adm-role-note">{t.owner.moderatorNote}</p>}

      {menuOpen && (
        <>
          <div className="adm-menu-backdrop" onClick={() => setMenuOpen(false)} />
          <nav className="adm-menu fade-up">
            {sections.map(s => (
              <button key={s.key} className={`adm-menu-item ${current.key === s.key ? 'adm-menu-on' : ''}`}
                onClick={() => pick(s.key)}>
                <span className="adm-menu-ic"><IconTile name={s.icon} tone={s.tone} size={34} /></span>
                <span className="adm-menu-text">
                  <b>{s.label}</b>
                  <span className="muted small">{s.hint}</span>
                </span>
              </button>
            ))}
          </nav>
        </>
      )}

      {current.key === 'overview' && <Overview stats={stats} clans={clans} showFunnel={can('Sponsors')} />}
      {current.key === 'find' && me.role === 'owner' && <FindPlayerSection />}
      {current.key === 'clans' && <ClansSection clans={clans} onChanged={load} can={can} t={t} />}
      {current.key === 'prospects' && can('Broadcast') && <ProspectsSection />}
      {current.key === 'broadcast' && can('Broadcast') && (
        <BroadcastBox dmCount={stats.usersReachableByDm} chatCount={stats.chatsWithBot} t={t} />
      )}
      {current.key === 'channel' && can('Broadcast') && <ChannelSection />}
      {current.key === 'plus' && can('Sponsors') && <><PlusSection t={t} /><JarSection t={t} /></>}
      {current.key === 'sponsors' && can('Sponsors') && <><SponsorSalesCard t={t} /><SponsorsSection t={t} /></>}
      {current.key === 'moderators' && can('ManageModerators') && <ModeratorsSection can={can} t={t} />}
      {current.key === 'challenge' && can('AppSettings') && <div className="card"><ChallengeSettings t={t} /></div>}
      {current.key === 'settings' && can('AppSettings') && <TabsSection t={t} />}
      {current.key === 'top' && can('Maintenance') && <TopSection t={t} />}
      {current.key === 'campaigns' && can('AppSettings') && <CampaignsSection t={t} />}
      {current.key === 'studio' && can('Creator') && <StudioView />}
    </div>
  )
}

/* ---------- Сводка ---------- */

/** showFunnel - воронка с числом заплативших: это данные продаж, как и разделы «Плюс» и «Спонсоры». */
function Overview({ stats, clans, showFunnel }: { stats: OwnerStats; clans: OwnerClan[]; showFunnel: boolean }) {
  const conversion = stats.totalLinkedUsers > 0
    ? Math.round(stats.usersWithClan * 100 / stats.totalLinkedUsers)
    : 0
  // Доля живых кланов: тарифа больше нет, а то, пользуется ли
  // клан ботом на самом деле, и есть главный признак, что сервис работает.
  const activeShare = stats.totalClans > 0
    ? Math.round(stats.activeClans7d * 100 / stats.totalClans)
    : 0
  const silent = clans.filter(c => !c.isActive)

  return (
    <>
      {/* Главные три числа — то, что смотришь первым делом */}
      <div className="adm-hero">
        <HeroStat value={stats.totalClans} label="кланов" sub={`${stats.chatsWithBot} с чатом`} />
        <HeroStat value={stats.totalLinkedUsers} label="игроков" sub={`+${stats.newUsers7d} за неделю`} />
        <HeroStat value={`${activeShare}%`} label="активны" sub={`${stats.silentClans} молчат`} />
      </div>

      {/* Требует внимания */}
      {silent.length > 0 && (
        <div className="card adm-alert-card">
          <SectionHead icon="alert" tone="orange" title="Требует внимания" />
          {silent.length > 0 && (
            <p className="adm-alert-row">
              <b>{silent.length}</b> клан(ов) молчат больше недели:{' '}
              <span className="muted">{silent.slice(0, 5).map(c => c.name).join(', ')}
                {silent.length > 5 && ` и ещё ${silent.length - 5}`}</span>
            </p>
          )}
        </div>
      )}

      <SignupsChart
        title="Кто и когда приходил"
        icon="trendUp"
        tone="blue"
        // Честность: у привязавшихся до появления поля даты нет, и в график они
        // не попадут. Молча занизить прошлое хуже, чем сказать об этом — под «i».
        info={stats.totalLinkedUsers > stats.usersWithKnownDate ? (
          <p>
            {stats.totalLinkedUsers - stats.usersWithKnownDate} игроков привязались до того,
            как бот начал запоминать дату — в графике их нет.
          </p>
        ) : undefined}
        points={stats.signups ?? []}
        metrics={[
          { key: 'users', label: 'Игроки', noun: 'игроков' },
          { key: 'clans', label: 'Кланы', noun: 'кланов' },
        ]}
      />

      {/* Отдельной карточкой, а не ещё одним переключателем в графике прихода:
          «сколько пришло впервые» и «сколько заходит каждый день» — разные вопросы,
          и мешать их в одном заголовке значит путать самого себя. */}
      <SignupsChart
        title="Кто заходит каждый день"
        icon="flame"
        tone="orange"
        info={
          <p>
            Активность считается с момента, когда бот начал её записывать, — за более
            ранние дни здесь нули, а не «никого не было».
            «Разных человек» — сколько разных людей заходило за период: кто был десять дней,
            считается один раз. «Посещений» — сумма столбиков: человек на каждый день, когда заходил.
          </p>
        }
        points={stats.signups ?? []}
        metrics={[
          { key: 'active', label: 'Заходили', noun: 'человек', unique: { 30: stats.activeUnique30 ?? 0, 90: stats.activeUnique90 ?? 0 } },
          { key: 'acting', label: 'Что-то делали', noun: 'человек', unique: { 30: stats.actingUnique30 ?? 0, 90: stats.actingUnique90 ?? 0 } },
        ]}
      />

      <EngagementBlock />
      {showFunnel && <FunnelBlock />}
      <FeedbackBlock />

      <Block title="Кланы" icon="castle" tone="violet">
        <Row label="Всего подключено" value={stats.totalClans} />
        <Row label="Активны за неделю" value={stats.activeClans7d} accent={stats.silentClans > 0 ? undefined : 'good'} />
        <Row label="Молчат больше недели" value={stats.silentClans} accent={stats.silentClans > 0 ? 'bad' : undefined} />
        <Row label="Подключён чат бота" value={stats.chatsWithBot} />
        <Row label="Игроков на клан (в среднем)" value={stats.avgLinkedPerClan} />
      </Block>

      <Block title="Игроки" icon="users" tone="blue" info={stats.usersReachableByDm < stats.totalLinkedUsers ? (
        <p>
          Привязанных лидером через /bind бот тегает в чате, но написать им в личные
          сообщения не может, пока человек сам не нажмёт «Старт» — так устроен Telegram.
        </p>
      ) : undefined}>
        <Row label="Привязали аккаунт" value={stats.totalLinkedUsers} />
        <Row label="Состоят в клане" value={stats.usersWithClan} />
        <Row label="Без клана" value={stats.usersWithoutClan} accent={stats.usersWithoutClan > 0 ? 'warn' : undefined} />
        <Row label="Конверсия в клан" value={`${conversion}%`} />
        <Row
          label="Можно тегнуть (есть @username)"
          value={stats.usersWithUsername}
          accent={stats.usersWithUsername < stats.totalLinkedUsers ? 'warn' : 'good'}
        />
        <Row
          label="Дойдёт рассылка в ЛС"
          value={stats.usersReachableByDm}
          accent={stats.usersReachableByDm < stats.totalLinkedUsers ? 'warn' : 'good'}
        />
        <Row label="Пришли по приглашению" value={stats.invitedUsers} />
      </Block>

      <Block title="Рост" icon="trendUp" tone="green" info={
        <p>
          Считается только по записям с датой подключения: {stats.clansWithKnownDate} из {stats.totalClans} кланов,
          {' '}{stats.usersWithKnownDate} из {stats.totalLinkedUsers} игроков. У подключённых раньше даты нет.
        </p>
      }>
        <Row label="Новых кланов за 7 дней" value={stats.newClans7d} />
        <Row label="Новых кланов за 30 дней" value={stats.newClans30d} />
        <Row label="Новых игроков за 7 дней" value={stats.newUsers7d} />
        <Row label="Новых игроков за 30 дней" value={stats.newUsers30d} />
      </Block>

      <Block title="Вовлечённость" icon="heart" tone="red">
        <Row label="Респектов за неделю" value={stats.respects7d} />
      </Block>

      <Block title="Задания дня" icon="target" tone="violet" info={
        <p>
          День — по Киеву. Серия — сколько дней подряд человек закрывает все три задания;
          за 3-й день серии даём день Плюса, за каждый 7-й — два, но не больше 3 дней
          Плюса на человека за 30 дней.
        </p>
      }>
        <Row label="Открыли сегодня" value={stats.questsStartedToday ?? 0} />
        <Row label="Закрыли все три" value={stats.questsCompletedToday ?? 0} />
        <Row label="Серия от 3 дней" value={stats.questStreak3 ?? 0} />
        <Row label="Серия от 7 дней" value={stats.questStreak7 ?? 0} />
        <Row label="Дней Плюса за серии (30 дн.)" value={stats.questPlusDays30 ?? 0} />
      </Block>
    </>
  )
}

function HeroStat({ value, label, sub }: { value: number | string; label: string; sub?: string }) {
  return (
    <div className="card adm-hero-cell">
      <span className="adm-hero-value">{value}</span>
      <span className="adm-hero-label">{label}</span>
      {sub && <span className="muted small">{sub}</span>}
    </div>
  )
}

function Block({ title, icon, tone, info, children }: {
  title: string; icon: IconName; tone: Tone; info?: React.ReactNode; children: React.ReactNode
}) {
  return (
    <div className="card adm-block">
      <SectionHead icon={icon} tone={tone} title={title} info={info} />
      {children}
    </div>
  )
}

function Row({ label, value, accent }: {
  label: string; value: number | string; accent?: 'good' | 'bad' | 'warn'
}) {
  return (
    <div className="adm-row">
      <span className="adm-row-label">{label}</span>
      <span className={`adm-row-value ${accent ? `adm-${accent}` : ''}`}>{value}</span>
    </div>
  )
}

/* ---------- Откуда заходят ---------- */

const SOURCE_LABELS: Record<string, string> = {
  chat: 'Посты бота в чате клана',
  dm: 'Личные сообщения бота',
  bot: 'Ответы бота на команды',
  channel: 'Канал',
  share: 'Ссылки, которыми поделились',
  link: 'Прямые ссылки',
  menu: 'Кнопка меню и ярлык',
  widget: 'Живая карточка КВ',
}

const DEST_LABELS: Record<string, string> = {
  showcase: 'Витрина',
  home: 'Главный экран',
  review: 'Разбор боёв',
  matches: 'История боёв',
  m: 'Отчёт о бое',
  plus: 'Плюс',
  plus_trk: 'Плюс (из трекера)',
  builder: 'Конструктор колод',
  meta: 'Мировой топ',
  duel: 'Дуэли',
  challenge: 'Челлендж',
  ch: 'Челлендж блогера',
  link: 'Привязка аккаунта',
  invite: 'Пригласить друга',
  quests: 'Задания дня',
  warprep: 'Колоды на КВ',
  trainer: 'Тренажёр',
}

/**
 * Какие кнопки бота приводят людей в приложение и возвращаются ли новые. Своя загрузка:
 * сводка выше не должна ждать этот расчёт и падать вместе с ним.
 */
function EngagementBlock() {
  const [data, setData] = useState<OwnerEngagement | null>(null)
  const [failed, setFailed] = useState(false)
  useEffect(() => {
    api.ownerGetEngagement().then(setData).catch(() => setFailed(true))
  }, [])
  if (failed) return null
  if (!data) return <div className="card adm-block"><div className="center"><div className="spinner" /></div></div>

  const r = data.retention
  return (
    <>
      <Block title="Откуда заходят" icon="link" tone="blue" info={
        <p>
          Уникальные люди за 7 и 30 дней по тому, чем открыли приложение. «Новых» — ещё
          не привязали аккаунт: так видно, что приводит новых людей, а не только своих.
          {data.trackingSince ? ` Считаем с ${data.trackingSince}.` : ' Данные появятся после первых заходов.'}
        </p>
      }>
        {data.sources.length === 0
          ? <p className="muted small" style={{ margin: 0 }}>Пока нет заходов с метками — они пишутся с этого обновления.</p>
          : data.sources.map(s => (
            <Row key={s.source} label={SOURCE_LABELS[s.source] ?? s.source}
              value={`${s.users7} · ${s.users30}${s.newUsers30 > 0 ? ` (+${s.newUsers30} новых)` : ''}`} />
          ))}
        {data.dests.length > 0 && (
          <>
            <p className="muted small" style={{ margin: '12px 0 4px' }}>Куда вели кнопки, людей за 30 дней</p>
            {data.dests.map(d => <Row key={d.dest} label={DEST_LABELS[d.dest] ?? d.dest} value={d.users30} />)}
          </>
        )}
      </Block>

      <Block title="Возвращаются ли" icon="refresh" tone="green" info={
        <p>
          По привязанным игрокам, которые заходили в приложение. Новички — впервые зашли
          8–37 дней назад, у них уже видно, вернулись ли. Регулярность — какая доля
          месячной аудитории заходит в обычный день: 20% и выше — хорошо.
        </p>
      }>
        <Row label="Новичков в выборке" value={r.cohort} />
        <Row label="Вернулись на следующий день" value={`${r.nextDayPercent}% (${r.nextDay})`}
          accent={r.cohort === 0 ? undefined : r.nextDayPercent >= 30 ? 'good' : r.nextDayPercent < 15 ? 'bad' : 'warn'} />
        <Row label="Вернулись в течение недели" value={`${r.weekPercent}% (${r.week})`}
          accent={r.cohort === 0 ? undefined : r.weekPercent >= 50 ? 'good' : r.weekPercent < 25 ? 'bad' : 'warn'} />
        <Row label="В среднем в день (7 дней)" value={data.avgDau} />
        <Row label="За неделю / за месяц" value={`${data.wau} / ${data.mau}`} />
        <Row label="Регулярность" value={`${data.stickiness}%`}
          accent={data.mau === 0 ? undefined : data.stickiness >= 20 ? 'good' : data.stickiness < 10 ? 'bad' : 'warn'} />
      </Block>
    </>
  )
}

/* ---------- Воронка покупки ---------- */

const FUNNEL_PRODUCTS: { key: 'plus' | 'sponsor'; label: string }[] = [
  { key: 'plus', label: 'Плюс' },
  { key: 'sponsor', label: 'Клан Про' },
]

const FUNNEL_PLACES: Record<string, string> = {
  sheet: 'Окно покупки',
  showcase: 'Витрина',
  tab: 'Вкладка «Донат»',
}

const pct = (part: number, whole: number) => (whole > 0 ? Math.round((100 * part) / whole) : 0)

/**
 * На каком шаге теряем людей. Пороги грубые, но честные: при десятках человек точнее
 * не бывает, а владельцу нужен не процент, а ответ «что чинить».
 */
function funnelVerdict(m: FunnelTotals): { text: string; accent: 'good' | 'bad' | 'warn' } | null {
  if (m.seen === 0) return { text: 'Предложение никто не видит — сначала показывать, потом продавать', accent: 'bad' }
  if (m.seen < 20) return { text: 'Видят единицы — узкое место в охвате, а не в цене', accent: 'warn' }
  if (pct(m.buy, m.seen) < 5) return { text: 'Видят, но не жмут «Купить» — не цепляет ценность', accent: 'bad' }
  if (m.buy > 0 && pct(m.paid, m.buy) < 40) return { text: 'Жмут, но не платят — мешает цена или оплата звёздами', accent: 'warn' }
  if (m.paid > 0) return { text: 'Воронка работает — дальше растить охват', accent: 'good' }
  return null
}

function FunnelBlock() {
  const [data, setData] = useState<OwnerFunnel | null>(null)
  const [failed, setFailed] = useState(false)
  useEffect(() => {
    api.ownerGetFunnel().then(setData).catch(() => setFailed(true))
  }, [])
  if (failed) return null
  if (!data) return <div className="card adm-block"><div className="center"><div className="spinner" /></div></div>

  return (
    <Block title="Воронка покупки" icon="filter" tone="violet" info={
      <p>
        Разные люди за 30 дней: увидели предложение (окно покупки или витрину), нажали
        «Купить» (бот выставил счёт), заплатили. Узкое место видно по самому резкому
        обрыву: не видят — нужен охват, видят и не жмут — ценность, жмут и не платят — цена.
        {data.trackingSince ? ` «Увидели» и «нажали» считаем с ${data.trackingSince}.` : ' Шаги начнут писаться с этого обновления.'}
      </p>
    }>
      {FUNNEL_PRODUCTS.map(({ key, label }) => {
        const row = data.products.find(p => p.product === key)
        if (!row) return null
        const m = row.month
        const top = Math.max(m.seen, m.buy, m.paid, 1)
        const verdict = funnelVerdict(m)
        const days = data.days.filter(d => d.product === key)
        const dayTop = Math.max(1, ...days.map(d => d.seen))
        return (
          <div key={key} className="fn-product">
            <div className="fn-head">
              <b>{label}</b>
              <span className="muted small">неделя: {row.week.seen} → {row.week.buy} → {row.week.paid}</span>
            </div>
            {([['Увидели', m.seen, null], ['Нажали «Купить»', m.buy, m.seen], ['Заплатили', m.paid, m.buy]] as const).map(([name, v, prev]) => (
              <div key={name} className="fn-step">
                <span className="fn-label">{name}</span>
                <span className="fn-bar"><i style={{ width: `${Math.max(v > 0 ? 4 : 0, pct(v, top))}%` }} /></span>
                <span className="fn-value">{v}{prev !== null && prev > 0 ? <small> · {pct(v, prev)}%</small> : null}</span>
              </div>
            ))}
            {verdict && <p className={`fn-verdict adm-${verdict.accent}`}>{verdict.text}</p>}
            <div className="fn-days" aria-label="Две недели по дням">
              {days.map(d => (
                <span key={d.day} className="fn-day" title={`${d.day}: ${d.seen} / ${d.buy} / ${d.paid}`}>
                  <i className="fn-day-seen" style={{ height: `${pct(d.seen, dayTop)}%` }} />
                  {d.paid > 0 && <i className="fn-day-paid" />}
                </span>
              ))}
            </div>
          </div>
        )
      })}
      {data.places.length > 0 && (
        <>
          <p className="muted small" style={{ margin: '12px 0 4px' }}>Где увидели, людей за 30 дней</p>
          {data.places.map(p => (
            <Row key={`${p.product}:${p.place}`}
              label={`${p.product === 'plus' ? 'Плюс' : 'Клан Про'} · ${FUNNEL_PLACES[p.place] ?? p.place}`} value={p.users30} />
          ))}
        </>
      )}
    </Block>
  )
}

/* ---------- Отзывы ---------- */

const FB_LABELS: Record<string, string> = {
  deep_review: 'Разбор боёв глубже', deck_for_me: 'Колода под мои карты', war_scout: 'Разведка соперников в КВ',
  share_cards: 'Карточки для чата и сторис', daily_goals: 'Ежедневные задания', tournaments: 'Турниры с призами',
  leader_tools: 'Инструменты лидера', rivals: 'Соревнование с друзьями',
  tilt: 'Стоп-тильт', review: 'Разбор боёв', tracker: 'Совет после боя', star: 'Звезда и статус', support: 'Поддержать проект',
  price: 'Дорого', unclear: 'Не понял, что даёт', no_stars: 'Неудобно платить звёздами', not_needed: 'Пока не нужно',
  didnt_see: 'Не знал, что он есть',
}

function FeedbackBlock() {
  const [data, setData] = useState<OwnerFeedback | null>(null)
  const [failed, setFailed] = useState(false)
  useEffect(() => {
    api.ownerGetFeedback().then(setData).catch(() => setFailed(true))
  }, [])
  if (failed) return null
  if (!data) return <div className="card adm-block"><div className="center"><div className="spinner" /></div></div>

  const list = (title: string, rows: { key: string; count: number }[]) => rows.length > 0 && (
    <>
      <p className="muted small" style={{ margin: '12px 0 4px' }}>{title}</p>
      {rows.map(r => <Row key={r.key} label={FB_LABELS[r.key] ?? r.key} value={r.count} />)}
    </>
  )
  return (
    <Block title="Что просят игроки" icon="message" tone="orange" info={
      <p>
        Ответы на опрос «что добавить». Бот зовёт в него лично — тех, кто платил (через сутки
        после оплаты), и самых активных, не больше 15 человек в день и раз на человека.
        В приложении у всех есть карточка. За первый ответ — 2 дня Плюса.
      </p>
    }>
      <Row label="Ответов" value={`${data.total}${data.buyers > 0 ? ` (покупателей ${data.buyers})` : ''}`} />
      {data.total === 0 && <p className="muted small" style={{ margin: '6px 0 0' }}>Ответы появятся после обновления — бот начнёт звать в опрос днём.</p>}
      {list('Чего не хватает', data.wants)}
      {list('За что купили', data.buyerReasons)}
      {list('Что мешает купить Плюс', data.playerReasons)}
      {data.recent.some(r => r.text) && (
        <>
          <p className="muted small" style={{ margin: '12px 0 4px' }}>Своими словами</p>
          {data.recent.filter(r => r.text).slice(0, 15).map((r, i) => (
            <div key={i} className="fb-quote">
              <span>{r.text}</span>
              <small className="muted">{r.segment === 'buyer' ? '💜 покупатель' : 'игрок'}{r.playerTag ? ` · ${r.playerTag}` : ''} · {r.updatedUtc.slice(0, 10)}</small>
            </div>
          ))}
        </>
      )}
    </Block>
  )
}

/* ---------- Кланы ---------- */

function ClansSection({ clans, onChanged, can, t }: {
  clans: OwnerClan[]; onChanged: () => void; can: Can; t: Translations
}) {
  const [filter, setFilter] = useState<ClanFilter>('all')
  const [query, setQuery] = useState('')

  const filters: { key: ClanFilter; label: string; count: number }[] = [
    { key: 'all', label: 'Все', count: clans.length },
    { key: 'silent', label: 'Молчат', count: clans.filter(c => !c.isActive).length },
  ]

  const q = query.trim().toLowerCase()
  const shown = clans
    .filter(c => filter === 'all' || (filter === 'silent' && !c.isActive))
    .filter(c => q === '' || c.name.toLowerCase().includes(q) || c.clanTag.toLowerCase().includes(q))

  return (
    <>
      <div className="ow-search">
        <Icon name="search" size={16} />
        <input
          className="adm-search"
          placeholder="Поиск по названию или тегу"
          value={query}
          onChange={e => setQuery(e.target.value)}
        />
      </div>

      <div className="adm-filters">
        {filters.map(f => (
          <button
            key={f.key}
            className={`btn-mini ${filter === f.key ? 'adm-filter-on' : ''}`}
            onClick={() => { haptic('light'); setFilter(f.key) }}
          >
            {f.label} {f.count}
          </button>
        ))}
      </div>

      {shown.length === 0 && <p className="center muted">Ничего не найдено</p>}

      <ul className="owner-list">
        {shown.map(c => <ClanCard key={c.id} clan={c} onChanged={onChanged} can={can} t={t} />)}
      </ul>
    </>
  )
}

function ClanCard({ clan: c, onChanged, can, t }: {
  clan: OwnerClan; onChanged: () => void; can: Can; t: Translations
}) {
  const [open, setOpen] = useState(false)
  const [detail, setDetail] = useState<OwnerClanDetail | null>(null)
  const [busy, setBusy] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)

  const toggle = () => {
    haptic('light')
    const next = !open
    setOpen(next)
    if (next && !detail) {
      api.ownerGetClanDetail(c.id).then(setDetail).catch(() => setDetail(null))
    }
  }

  const remove = async () => {
    haptic('medium')
    if (!confirmDelete) { setConfirmDelete(true); return }
    setBusy(true)
    try {
      await api.ownerDeleteClan(c.id)
      hapticNotify('success')
      onChanged()
    } catch { hapticNotify('error') } finally { setBusy(false); setConfirmDelete(false) }
  }

  return (
    <li className="card owner-card">
      <button className="adm-card-head" onClick={toggle}>
        <div className="owner-card-info">
          <span className="owner-clan-name">
            {c.name}
            {!c.isActive && <span className="adm-dot adm-dot-bad" title="нет данных больше недели" />}
          </span>
          <span className="muted small ow-meta">
            {c.clanTag}
            <span className="ow-meta-i"><Icon name="users" size={12} />{c.linkedPlayers}</span>
            {c.hasChat
              ? <span className="ow-meta-i"><Icon name="message" size={12} />чат</span>
              : <span className="ow-meta-i ow-warn"><Icon name="alert" size={12} />без чата</span>}
          </span>
          <span className="muted small">
            Активность: {ago(c.lastActivityUtc)}
            {c.createdAtUtc && ` · подключён ${ago(c.createdAtUtc)}`}
          </span>
        </div>
        <div className="adm-card-right">
          <span className="muted"><Icon name={open ? 'chevronUp' : 'chevronDown'} size={16} /></span>
        </div>
      </button>

      {open && (
        <div className="adm-card-body">
          {!detail && <div className="center"><div className="spinner" /></div>}

          {detail && (
            <>
              {/* Каждый пункт целиком, иначе перенос рвёт «без @username:» и число */}
              <p className="muted small adm-detail-meta">
                <span>В клане по CR: {detail.clanMemberCount || '—'}</span>
                <span>· привязано к боту: {detail.members.length}</span>
                {detail.members.some(m => !m.telegramUsername) && (
                  <span>· без @username: {detail.members.filter(m => !m.telegramUsername).length}</span>
                )}
                {detail.members.some(m => m.telegramUsername && m.telegramUserId === null) && (
                  <span className="ow-meta-i">· <Icon name="message" size={12} /> только тег: {detail.members.filter(m => m.telegramUsername && m.telegramUserId === null).length}</span>
                )}
              </p>

              {detail.members.length === 0 && (
                <p className="muted small">Никто ещё не привязал аккаунт.</p>
              )}

              {detail.members.map(m => (
                <div key={m.playerTag} className={`adm-member ${m.isLeader ? 'adm-member-leader' : ''}`}>
                  <span className="adm-member-name">
                    {m.role && ROLE_LABEL[m.role] && (
                      <span className={`role-badge role-${m.role}`}>
                        <Icon name={ROLE_LABEL[m.role].icon} size={11} />{ROLE_LABEL[m.role].label}
                      </span>
                    )}
                    <span className="adm-member-nick">{m.name}</span>
                  </span>
                  {m.telegramUsername ? (
                    <button
                      className="adm-member-tg"
                      onClick={() => { haptic('light'); openExternalLink(`https://t.me/${m.telegramUsername}`) }}
                    >
                      @{m.telegramUsername}
                      {/* Привязан лидером: тегнуть можно, написать в ЛС — нет */}
                      {m.telegramUserId === null && <span className="adm-tag-only" title="только тег в чате"><Icon name="message" size={12} /></span>}
                    </button>
                  ) : (
                    <span className="muted small">нет @username</span>
                  )}
                </div>
              ))}
            </>
          )}

          <div className="owner-actions">
            {/* Заход в клан — не «ещё одна кнопка тарифа», поэтому стоит отдельно
                и первым: это главное, зачем сюда открывают карточку. */}
            {can('EnterClans') && (
              <button
                className="btn-mini adm-enter-btn"
                onClick={() => { haptic('medium'); adminClan.enter(c.id); window.location.reload() }}
              >
                <Icon name="arrowRight" size={14} />{t.owner.enterClan}
              </button>
            )}
          </div>

          <div className="owner-actions">
            {can('DeleteClans') && <button
              className="btn-mini btn-mini-danger owner-delete"
              disabled={busy}
              onClick={remove}
              onBlur={() => setConfirmDelete(false)}
            >
              <Icon name="trash" size={14} />{confirmDelete ? t.owner.confirmDelete : t.owner.delete}
            </button>}
          </div>
          {confirmDelete && <p className="muted small owner-delete-hint">{t.owner.deleteHint}</p>}
        </div>
      )}
    </li>
  )
}

/* ---------- Рассылка ---------- */

export function BroadcastBox({ dmCount, chatCount, t }: { dmCount: number; chatCount: number; t: Translations }) {
  const [text, setText] = useState('')
  const [target, setTarget] = useState<BroadcastTarget>('both')
  const [busy, setBusy] = useState(false)
  const [confirm, setConfirm] = useState(false)
  const [result, setResult] = useState<string | null>(null)
  const [photos, setPhotos] = useState<{ blob: Blob; url: string }[]>([])
  const [preparing, setPreparing] = useState(false)
  // Отложенная отправка: время в часовом поясе владельца, на сервер - в UTC
  const [later, setLater] = useState(false)
  const [at, setAt] = useState('')
  const [planned, setPlanned] = useState<ScheduledBroadcast[]>([])
  const loadPlanned = () => api.ownerScheduled().then(setPlanned).catch(() => { /* без списка - не страшно */ })
  useEffect(() => { loadPlanned() }, [])

  // Превью живут как object URL — освобождаем, когда картинку убрали или окно закрыли.
  // Ref, а не зависимость от photos: иначе при добавлении новой гасли бы старые превью.
  const photosRef = useRef(photos)
  photosRef.current = photos
  useEffect(() => () => photosRef.current.forEach(p => URL.revokeObjectURL(p.url)), [])

  const addPhotos = async (files: FileList | null) => {
    if (!files?.length) return
    setPreparing(true)
    setConfirm(false)
    try {
      const room = 10 - photos.length
      const shrunk = await Promise.all(Array.from(files).slice(0, room).map(shrinkImage))
      setPhotos(prev => [...prev, ...shrunk.map(blob => ({ blob, url: URL.createObjectURL(blob) }))])
    } finally {
      setPreparing(false)
    }
  }
  const removePhoto = (i: number) => {
    haptic('light')
    setConfirm(false)
    setPhotos(prev => {
      URL.revokeObjectURL(prev[i].url)
      return prev.filter((_, k) => k !== i)
    })
  }

  const willDm = target === 'dm' || target === 'both'
  const willChats = target === 'chats' || target === 'both'
  const recipients = [
    willDm ? `${dmCount} ${t.owner.bcDmUnit}` : null,
    willChats ? `${chatCount} ${t.owner.bcChatsUnit}` : null,
  ].filter(Boolean).join(' · ')

  const sendAt = later && at ? new Date(at) : null
  const badTime = later && (!sendAt || isNaN(sendAt.getTime()) || sendAt.getTime() < Date.now() + 60_000)

  const send = async () => {
    haptic('medium')
    if (badTime) { setResult(t.owner.bcBadTime); return }
    if (!confirm) { setConfirm(true); return }
    setBusy(true)
    setResult(null)
    try {
      const iso = sendAt ? sendAt.toISOString() : undefined
      if (photos.length > 0) await api.ownerBroadcastMedia(text.trim(), target, photos.map(p => p.blob), iso)
      else await api.ownerBroadcast(text.trim(), target, iso)
      hapticNotify('success')
      setResult(sendAt ? t.owner.bcScheduled.replace('{date}', sendAt.toLocaleString(t.dateLocale, { day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' })) : t.owner.bcStarted)
      setText('')
      setPhotos([])
      setLater(false)
      setAt('')
      loadPlanned()
    } catch (e) {
      hapticNotify('error')
      setResult(e instanceof ApiError && e.code === 'upload_failed' ? t.owner.bcUploadFail
        : e instanceof ApiError && e.code === 'bad_send_at' ? t.owner.bcBadTime : t.owner.bcError)
    } finally {
      setBusy(false)
      setConfirm(false)
    }
  }

  const targets: { key: BroadcastTarget; label: string }[] = [
    { key: 'dm', label: t.owner.bcTargetDm },
    { key: 'chats', label: t.owner.bcTargetChats },
    { key: 'both', label: t.owner.bcTargetBoth },
  ]

  return (
    <div className="card owner-bc-card">
      <SectionHead icon="megaphone" tone="orange" title={t.owner.bcTitle} info={<p>{t.owner.bcPhotosHint}</p>} />
      <textarea
        className="owner-bc-text"
        rows={4}
        maxLength={4000}
        placeholder={t.owner.bcPlaceholder}
        value={text}
        onChange={e => { setText(e.target.value); setConfirm(false) }}
      />
      {photos.length > 0 && (
        <div className="owner-bc-photos">
          {photos.map((p, i) => (
            <span key={p.url} className="owner-bc-photo">
              <img src={p.url} alt="" />
              <button aria-label="Убрать" onClick={() => removePhoto(i)}><Icon name="x" size={12} /></button>
            </span>
          ))}
        </div>
      )}
      <label className={`btn-mini owner-bc-add ${photos.length >= 10 || preparing ? 'owner-bc-add-off' : ''}`}>
        <Icon name="image" size={14} />
        {preparing ? t.owner.bcPreparing : `${t.owner.bcAddPhotos}${photos.length ? ` · ${photos.length}/10` : ''}`}
        <input type="file" accept="image/*" multiple hidden disabled={photos.length >= 10 || preparing}
          onChange={e => { addPhotos(e.target.files); e.target.value = '' }} />
      </label>
      <div className="owner-bc-targets">
        {targets.map(tg => (
          <button
            key={tg.key}
            className={`btn-mini ${target === tg.key ? 'owner-bc-target-on' : ''}`}
            onClick={() => { haptic('light'); setTarget(tg.key); setConfirm(false) }}
          >
            {tg.label}
          </button>
        ))}
      </div>
      <div className="owner-bc-when">
        <button className={`btn-mini ${!later ? 'owner-bc-target-on' : ''}`} onClick={() => { setLater(false); setConfirm(false) }}>{t.owner.bcWhenNow}</button>
        <button className={`btn-mini ${later ? 'owner-bc-target-on' : ''}`} onClick={() => { haptic('light'); setLater(true); setConfirm(false) }}>
          <Icon name="clock" size={13} /> {t.owner.bcWhenLater}
        </button>
      </div>
      {later && (
        <>
          <p className="muted small owner-bc-recipients">{t.owner.bcWhenLabel}</p>
          <input className="owner-bc-at" type="datetime-local" value={at} onChange={e => { setAt(e.target.value); setConfirm(false) }} />
        </>
      )}
      <p className="muted small owner-bc-recipients">{t.owner.bcRecipients} {recipients}</p>
      <button
        className="btn btn-nudge"
        disabled={busy || preparing || (text.trim().length === 0 && photos.length === 0)}
        onClick={send}
        onBlur={() => setConfirm(false)}
      >
        <Icon name={confirm ? 'alert' : later ? 'clock' : 'send'} size={16} />
        {busy ? t.owner.bcSending : confirm ? t.owner.bcConfirm : later ? t.owner.bcScheduleBtn : t.owner.bcSend}
      </button>
      {result && <p className="muted small owner-bc-result">{result}</p>}
      {planned.length > 0 && (
        <>
          <p className="muted small owner-bc-recipients" style={{ marginTop: 12 }}><b>{t.owner.bcPlanned}</b></p>
          <ul className="owner-bc-plan">
            {planned.map(b => (
              <li key={b.id}>
                <b>{new Date(b.sendAtUtc).toLocaleString(t.dateLocale, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}
                  {' · '}{[b.toDm ? t.owner.bcTargetDm : null, b.toChats ? t.owner.bcTargetChats : null].filter(Boolean).join(' + ')}
                  {b.photos > 0 && <> · {t.owner.bcPhotosN.replace('{n}', String(b.photos))}</>}</b>
                {b.status === 'pending'
                  ? <button className="btn-mini" onClick={() => { haptic('light'); api.ownerCancelScheduled(b.id).then(loadPlanned).catch(() => hapticNotify('error')) }}>{t.owner.bcCancel}</button>
                  : <span className="muted small">{b.status === 'sending' ? t.owner.bcStatusSending
                      : t.owner.bcStatusSent.replace('{dm}', String(b.sentDm)).replace('{chats}', String(b.sentChats))}</span>}
                <p>{b.text || '—'}</p>
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  )
}

/* ---------- Модераторы ---------- */

/** Порядок в списке — от безобидного к опасному: галочки читают сверху вниз. */
const PERMISSIONS: ServicePermission[] = [
  'EnterClans', 'ManageClans', 'ChatAdmin',
  // 'Plans' убран: тарифов больше нет. Сам флаг остаётся в типе — права хранятся
  // числом, и выкинуть значение значило бы сдвинуть уже выданные модераторам права.
  'Sponsors', 'Broadcast', 'DeleteClans',
  'Maintenance', 'AppSettings',
  // Блогер — отдельная роль, а не ступень модератора: панель он не видит, поэтому
  // право стоит рядом с остальными, но означает только «Студию».
  'Creator',
  'ManageModerators',
]

/**
 * Назначение по юзернейму с набором прав.
 *
 * Юзернейм — единственное, чем можно назвать человека, который ещё ни разу не
 * открывал приложение: числового id у нас до этого момента просто нет. Поэтому
 * запись сначала живёт «неподтверждённой», и это состояние честно показано:
 * пока человек не зайдёт, она держится на имени, а имя в Telegram можно сменить.
 */
function ModeratorsSection({ can, t }: { can: Can; t: Translations }) {
  const [list, setList] = useState<Moderator[] | null>(null)
  const [username, setUsername] = useState('')
  const [note, setNote] = useState('')
  const [picked, setPicked] = useState<ServicePermission[]>([])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(() => {
    api.ownerGetModerators().then(setList).catch(() => setList([]))
  }, [])
  useEffect(load, [load])

  const toggle = (p: ServicePermission) => {
    haptic('light')
    setPicked(prev => prev.includes(p) ? prev.filter(x => x !== p) : [...prev, p])
  }

  const add = async () => {
    const clean = username.trim().replace(/^@/, '')
    if (clean.length < 5) { setError(t.owner.modBadUsername); return }

    haptic('medium')
    setBusy(true)
    setError(null)
    try {
      await api.ownerAddModerator(clean, note.trim() || undefined, picked)
      hapticNotify('success')
      setUsername('')
      setNote('')
      setPicked([])
      load()
    } catch (e) {
      hapticNotify('error')
      setError(e instanceof ApiError && e.code === 'already_moderator'
        ? t.owner.modAlready
        : e instanceof ApiError && e.code === 'bad_username'
          ? t.owner.modBadUsername
          : e instanceof ApiError && e.code === 'cannot_grant'
            ? t.owner.modCannotGrant
            : t.owner.error)
    } finally {
      setBusy(false)
    }
  }

  const remove = async (m: Moderator) => {
    haptic('medium')
    setBusy(true)
    try {
      await api.ownerRemoveModerator(m.id)
      hapticNotify('success')
      load()
    } catch {
      hapticNotify('error')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="card">
      <SectionHead icon="shield" tone="red" title={t.owner.modTitle} info={<p>{t.owner.modHint}</p>} />

      <div className="form-field">
        <input
          className="search-input"
          value={username}
          onChange={e => setUsername(e.target.value)}
          placeholder="@username"
          autoCapitalize="none"
          autoCorrect="off"
          spellCheck={false}
          maxLength={33}
        />
      </div>
      <div className="form-field">
        <input
          className="search-input"
          value={note}
          onChange={e => setNote(e.target.value)}
          placeholder={t.owner.modNotePlaceholder}
          maxLength={200}
        />
      </div>

      <p className="muted small adm-perm-title">{t.owner.modRights}</p>
      <PermissionPicker picked={picked} can={can} onToggle={toggle} t={t} />

      {error && <p className="form-error small">{error}</p>}

      <button className="btn" disabled={busy || username.trim().length < 5} onClick={add}>
        <Icon name="plus" size={16} />{busy ? t.owner.saving : t.owner.modAdd}
      </button>

      {list === null && <div className="center"><div className="spinner" /></div>}
      {list !== null && list.length === 0 && (
        <p className="muted small adm-mod-empty">{t.owner.modEmpty}</p>
      )}

      <ul className="owner-list adm-mod-list">
        {(list ?? []).map(m => (
          <ModeratorRow key={m.id} mod={m} can={can} onChanged={load} onRemove={() => remove(m)} t={t} />
        ))}
      </ul>
    </div>
  )
}

/**
 * Галочки прав.
 *
 * Право, которого нет у самого выдающего, показано выключенным и с подписью:
 * сервер такую выдачу всё равно отклонит, и честнее объяснить это заранее, чем
 * дать нажать и ответить отказом.
 */
function PermissionPicker({ picked, can, onToggle, t }: {
  picked: ServicePermission[]; can: Can
  onToggle: (p: ServicePermission) => void; t: Translations
}) {
  return (
    <div className="adm-perms">
      {PERMISSIONS.map(p => {
        const allowed = can(p)
        return (
          <label key={p} className={`adm-perm ${allowed ? '' : 'adm-perm-off'}`}>
            <input
              type="checkbox"
              checked={picked.includes(p)}
              disabled={!allowed}
              onChange={() => onToggle(p)}
            />
            <span className="adm-perm-text">
              <span className="adm-perm-name">{t.owner.perm[p]}</span>
              <span className="muted small">{t.owner.permHint[p]}</span>
            </span>
          </label>
        )
      })}
    </div>
  )
}

/** Строка модератора: права можно поменять на месте, не пересоздавая запись. */
function ModeratorRow({ mod, can, onChanged, onRemove, t }: {
  mod: Moderator; can: Can; onChanged: () => void; onRemove: () => void; t: Translations
}) {
  const [open, setOpen] = useState(false)
  const [picked, setPicked] = useState<ServicePermission[]>(mod.permissions)
  const [busy, setBusy] = useState(false)

  const toggle = (p: ServicePermission) => {
    haptic('light')
    setPicked(prev => prev.includes(p) ? prev.filter(x => x !== p) : [...prev, p])
  }

  const save = async () => {
    haptic('medium')
    setBusy(true)
    try {
      await api.ownerSetModeratorPermissions(mod.id, picked)
      hapticNotify('success')
      setOpen(false)
      onChanged()
    } catch {
      hapticNotify('error')
    } finally {
      setBusy(false)
    }
  }

  return (
    <li className="adm-mod-row-wrap">
      <div className="adm-mod-row">
        <div className="adm-mod-main">
          <span className="adm-mod-name">@{mod.username}</span>
          {mod.note && <span className="muted small">{mod.note}</span>}
          <span className={`muted small ow-meta-i ${mod.confirmed ? 'ow-good' : ''}`}>
            <Icon name={mod.confirmed ? 'checkCircle' : 'hourglass'} size={12} />
            {mod.confirmed ? t.owner.modConfirmed : t.owner.modPending}
          </span>
          <span className="muted small">
            {mod.permissions.length === 0
              ? t.owner.permNone
              : mod.permissions.map(p => t.owner.perm[p]).join(' · ')}
          </span>
        </div>
        <div className="adm-mod-btns">
          <button className="btn-mini" onClick={() => { haptic('light'); setOpen(o => !o) }}>
            <Icon name={open ? 'x' : 'key'} size={13} />{open ? t.owner.modClose : t.owner.modEditRights}
          </button>
          <button className="btn-mini btn-mini-danger" disabled={busy} onClick={onRemove}>
            <Icon name="trash" size={13} />{t.owner.modRemove}
          </button>
        </div>
      </div>

      {open && (
        <div className="adm-mod-edit">
          <PermissionPicker picked={picked} can={can} onToggle={toggle} t={t} />
          <button className="btn-mini btn-mini-primary" disabled={busy} onClick={save}>
            {busy ? t.owner.saving : t.owner.modSaveRights}
          </button>
        </div>
      )}
    </li>
  )
}

/* ---------- Спонсоры ---------- */

/**
 * Выдача спонсорства по тегу игрока.
 *
 * Продление именно продлевает, а не обнуляет остаток — это решено на сервере,
 * здесь только видно результат: после нажатия в списке стоит новая дата.
 */
function SponsorsSection({ t }: { t: Translations }) {
  const [list, setList] = useState<OwnerSponsor[] | null>(null)
  const [tag, setTag] = useState('')
  const [days, setDays] = useState(30)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(() => {
    api.ownerGetSponsors().then(setList).catch(() => setList([]))
  }, [])
  useEffect(load, [load])

  const grant = async (forDays: number) => {
    const clean = tag.trim()
    if (clean.length < 3) { setError(t.owner.sponsorBadTag); return }

    haptic('medium')
    setBusy(true)
    setError(null)
    try {
      await api.ownerGrantSponsor(clean, forDays)
      hapticNotify('success')
      setTag('')
      load()
    } catch (e) {
      hapticNotify('error')
      setError(e instanceof ApiError && e.code === 'player_not_found'
        ? t.owner.sponsorNotFound
        : t.owner.error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="card">
      <SectionHead icon="star" tone="gold" title={noStar(t.owner.sponsorTitle)} info={<p>{t.owner.sponsorHint}</p>} />

      <div className="form-field">
        <input
          className="search-input"
          value={tag}
          onChange={e => setTag(e.target.value)}
          placeholder="#ТЕГ игрока"
          autoCapitalize="characters"
          autoCorrect="off"
          spellCheck={false}
          maxLength={16}
        />
      </div>

      <div className="form-field">
        <label className="muted small">{t.owner.sponsorDays}</label>
        <select
          className="rating-select tournament-select"
          value={days}
          onChange={e => setDays(Number(e.target.value))}
        >
          <option value={30}>30 {t.owner.sponsorDaysUnit}</option>
          <option value={90}>90 {t.owner.sponsorDaysUnit}</option>
          <option value={365}>365 {t.owner.sponsorDaysUnit}</option>
        </select>
      </div>

      {error && <p className="form-error small">{error}</p>}

      <div className="recruit-actions">
        <button className="btn" disabled={busy || tag.trim().length < 3} onClick={() => grant(days)}>
          {busy ? t.owner.saving : t.owner.sponsorGrant}
        </button>
        <button className="btn-mini btn-mini-danger" disabled={busy || tag.trim().length < 3} onClick={() => grant(0)}>
          {t.owner.sponsorRevoke}
        </button>
      </div>

      {list === null && <div className="center"><div className="spinner" /></div>}
      {list !== null && list.length === 0 && (
        <p className="muted small adm-mod-empty">{t.owner.sponsorEmpty}</p>
      )}

      <ul className="owner-list adm-mod-list">
        {(list ?? []).map(sp => (
          <li key={sp.playerTag} className="adm-mod-row">
            <div className="adm-mod-main">
              <span className="adm-mod-name ow-meta-i"><Icon name="star" size={13} className="ow-gold" />{sp.name}</span>
              <span className="muted small">{sp.playerTag}{sp.clanName ? ` · ${sp.clanName}` : ''}</span>
              <span className="muted small">
                {t.owner.sponsorLeft}: {sp.daysLeft} {t.owner.sponsorDaysUnit}
                {sp.background ? ` · ${sp.background}` : ''}
              </span>
            </div>
          </li>
        ))}
      </ul>
    </div>
  )
}

/* ---------- Нижнее меню ---------- */

/** Строка настройки: always - вкладка есть всегда, её не выключить. */
type MenuRow = { key: MenuTab | null; icon: IconName; label: string; hint?: string }

/**
 * Нижнее меню у всех: какие вкладки показывать в режимах «Клан» и «Игрок» и «Донат».
 *
 * Хранится то, что спрятано: новая вкладка сразу появится у всех. Война, профиль и
 * «Ещё» не выключаются - без них в режиме не остаётся главного экрана и настроек, а
 * всё убранное остаётся доступным в «Ещё». Панели в списке нет: выключив её, ты
 * потерял бы доступ к этому самому экрану.
 */
function TabsSection({ t }: { t: Translations }) {
  const o = t.owner
  const [hidden, setHidden] = useState<Set<MenuTab> | null>(null)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)

  useEffect(() => {
    api.getAppConfig()
      .then(c => setHidden(new Set(c.hiddenTabs ?? [])))
      .catch(() => setHidden(new Set()))
  }, [])

  const toggle = (key: MenuTab) => {
    haptic('light')
    setSaved(false)
    setHidden(prev => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key); else next.add(key)
      return next
    })
  }

  const save = async () => {
    if (!hidden) return
    haptic('medium')
    setBusy(true)
    try {
      await api.ownerSetTabs([...hidden])
      hapticNotify('success')
      setSaved(true)
    } catch {
      hapticNotify('error')
    } finally {
      setBusy(false)
    }
  }

  if (hidden === null) return <div className="center"><div className="spinner" /></div>

  const clanRows: MenuRow[] = [
    { key: null, icon: 'swords', label: t.tabs.war },
    { key: 'hq', icon: 'crown', label: t.tabs.hq },
    { key: 'roster', icon: 'users', label: t.tabs.roster },
    { key: 'rating', icon: 'trophy', label: t.tabs.rating },
    { key: null, icon: 'gear', label: t.tabs.more },
  ]
  const playerRows: MenuRow[] = [
    { key: null, icon: 'user', label: t.tabs.profile },
    { key: 'decks', icon: 'cards', label: t.tabs.decks },
    { key: 'trainer', icon: 'target', label: t.tabs.trainer },
    { key: 'play', icon: 'ticket', label: t.tabs.play },
    { key: null, icon: 'gear', label: t.tabs.more },
  ]

  // Предпросмотр: то же меню, что увидят все, с «Донатом» посередине
  type P = string
  const bar = (rows: MenuRow[], kind: 'plus' | 'pro'): BarTab<P>[] => {
    const body = rows.filter(r => r.key === null ? r.icon !== 'gear' : !hidden.has(r.key))
      .map(r => ({ id: r.key ?? r.label, icon: r.icon, label: r.label }))
    const shop: BarTab<P> | null = hidden.has('shop') ? null : { id: 'shop', icon: kind === 'pro' ? 'crown' : 'gem', label: t.tabs.shop, shop: kind }
    return [...withShop<BarTab<P>>(body, shop), { id: 'more', icon: 'gear', label: t.tabs.more }]
  }
  const clanBar = bar(clanRows, 'pro')
  const playerBar = bar(playerRows, 'plus')
  // Переключатель режима - тоже значок
  const crowded = clanBar.length + 1 > 7

  const Group = ({ title, rows }: { title: string; rows: MenuRow[] }) => (
    <>
      <p className="adm-menu-group">{title}</p>
      <div className="adm-perms">
        {rows.map(r => (
          <label key={r.label + r.icon} className={`adm-perm ${r.key === null ? 'adm-perm-fixed' : ''}`}>
            <input type="checkbox" checked={r.key === null || !hidden.has(r.key)} disabled={r.key === null}
              onChange={() => r.key && toggle(r.key)} />
            <span className="adm-perm-text">
              <span className="adm-perm-name ow-meta-i"><Icon name={r.icon} size={15} />{r.label}</span>
              {r.key === null && <span className="muted small">{o.tabsAlways}</span>}
              {r.hint && <span className="muted small">{r.hint}</span>}
            </span>
          </label>
        ))}
      </div>
    </>
  )

  return (
    <div className="card">
      <SectionHead icon="menu" tone="gray" title={o.tabsTitle} info={<p>{o.tabsHint}</p>} />

      <Group title={o.tabsBoth} rows={[{ key: 'shop', icon: 'gem', label: t.tabs.shop, hint: o.tabsShopHint }]} />
      <Group title={o.tabsClan} rows={clanRows} />
      <Group title={o.tabsPlayer} rows={playerRows} />

      <p className="adm-menu-group">{o.tabsPreview}</p>
      <div className="menu-preview">
        <TabBar tabs={clanBar} active="war" onSelect={() => {}} mode="clan" onToggleMode={() => {}} />
      </div>
      <div className="menu-preview">
        <TabBar tabs={playerBar} active={t.tabs.profile} onSelect={() => {}} mode="player" onToggleMode={() => {}} />
      </div>
      {crowded && <p className="muted small ow-meta-i"><Icon name="info" size={13} />{o.tabsCrowded.replace('{n}', String(clanBar.length + 1))}</p>}

      {saved && <p className="muted small ow-meta-i ow-good"><Icon name="checkCircle" size={13} />{o.tabsSaved}</p>}

      <button className="btn" disabled={busy} onClick={save}>
        {busy ? o.saving : o.tabsSave}
      </button>

    </div>
  )
}

/** Время для поля datetime-local: оно понимает только местное время без зоны. */
function toLocalInput(iso: string) {
  const d = new Date(iso)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** Настройки уикенд-челленджа: название, приз и время. Время вводится по своему поясу. */
function ChallengeSettings({ t }: { t: Translations }) {
  const o = t.owner
  const [cur, setCur] = useState<OwnerChallenge | null>(null)
  const [title, setTitle] = useState('')
  const [prize, setPrize] = useState('')
  const [rule, setRule] = useState('tickets')
  const [start, setStart] = useState('')
  const [end, setEnd] = useState('')
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const [fresh, setFresh] = useState(false)
  // Новый челлендж - сразу объявление: в чаты кланов, в личку или везде
  const [announce, setAnnounce] = useState<'' | 'chats' | 'dm' | 'both'>('both')
  const [giftNote, setGiftNote] = useState<string | null>(null)

  const restore = async (id: string) => {
    haptic('medium')
    setBusy(true)
    try {
      setCur(await api.ownerRestoreChallenge(id))
      hapticNotify('success')
    } catch {
      hapticNotify('error')
    } finally {
      setBusy(false)
    }
  }

  useEffect(() => {
    api.ownerGetChallenge().then(c => {
      setCur(c)
      setTitle(c.title ?? '')
      setPrize(c.prize ?? '')
      setRule(c.rule ?? 'tickets')
      setStart(toLocalInput(c.startUtc))
      setEnd(toLocalInput(c.endUtc))
    }).catch(() => setCur(null))
  }, [])

  const save = async () => {
    haptic('medium')
    setBusy(true)
    try {
      const c = await api.ownerSetChallenge({
        title: title.trim() || null,
        prize: prize.trim() || null,
        startUtc: new Date(start).toISOString(),
        endUtc: new Date(end).toISOString(),
        newEvent: fresh,
        rule,
        announce: fresh && announce ? announce : undefined,
      })
      setCur(prev => ({ ...c, participants: fresh ? 0 : prev?.participants, others: prev?.others }))
      setFresh(false)
      setSaved(true)
      hapticNotify('success')
    } catch {
      hapticNotify('error')
    } finally {
      setBusy(false)
    }
  }

  if (!cur) return null
  return (
    <div className="tilt-rules">
      <SectionHead className="ow-subhead" icon="ticket" tone="orange" title={o.chTitle} info={<p>{o.chHint}</p>} />
      {cur.participants !== undefined && <span className="small">{o.chParticipants.replace('{n}', String(cur.participants))}</span>}
      <label className="muted small">{o.chName}</label>
      <input className="search-input" value={title} maxLength={60} onChange={e => { setTitle(e.target.value); setSaved(false) }} />
      <label className="muted small">{o.chPrize}</label>
      <input className="search-input" value={prize} maxLength={60} onChange={e => { setPrize(e.target.value); setSaved(false) }} />
      <label className="muted small">{t.studio.chRuleLabel}</label>
      {/* Посреди идущего челленджа формат не меняется (сервер оставит прежний) —
          кроме случая «начать новый челлендж» */}
      <div className="stc-rules">
        {CHALLENGE_RULES.map(r => (
          <button key={r.key} type="button" disabled={cur.status !== 'upcoming' && !fresh}
            className={`stc-rule ${rule === r.key ? 'stc-rule-on' : ''}`}
            onClick={() => { haptic('light'); setRule(r.key); setSaved(false) }}>
            <Icon name={r.icon} size={16} />
            <span>{t.ch.ruleNames[r.key]}</span>
          </button>
        ))}
      </div>
      <p className="muted small" style={{ margin: 0 }}>
        {cur.status !== 'upcoming' && !fresh ? t.studio.chRuleLocked : t.ch.ruleDescs[rule]}
      </p>
      <label className="muted small">{o.chStart}</label>
      <input className="search-input" type="datetime-local" value={start} onChange={e => { setStart(e.target.value); setSaved(false) }} />
      <label className="muted small">{o.chEnd}</label>
      <input className="search-input" type="datetime-local" value={end} onChange={e => { setEnd(e.target.value); setSaved(false) }} />
      <label className="adm-switch-row">
        <input type="checkbox" checked={fresh} onChange={e => { setFresh(e.target.checked); setSaved(false) }} />
        <span className="small">Начать новый челлендж с пустой таблицей</span>
      </label>
      {fresh && (
        <>
          <label className="muted small">Сразу разослать объявление с кнопкой «Участвовать»</label>
          <select className="search-input" value={announce} onChange={e => setAnnounce(e.target.value as typeof announce)}>
            <option value="both">Всем: в чаты кланов и в личку</option>
            <option value="chats">Только в чаты кланов</option>
            <option value="dm">Только в личку</option>
            <option value="">Не рассылать</option>
          </select>
        </>
      )}
      <button className="btn btn-ghost" disabled={busy || !start || !end} onClick={save}>{saved ? <Icon name="check" size={16} /> : o.chSave}</button>
      {cur.giftPlus
        ? <span className="small">{o.chGiftOn}</span>
        : (
          <button className="btn" disabled={busy || cur.status === 'ended'} onClick={async () => {
            haptic('medium')
            setBusy(true)
            try {
              const r = await api.ownerGiftChallengePlus()
              setCur(c => c && { ...c, giftPlus: true })
              setGiftNote(o.chGiftDone.replace('{n}', String(r.granted)))
              hapticNotify('success')
            } catch { hapticNotify('error') } finally { setBusy(false) }
          }}><Icon name="gift" size={16} />{o.chGift}</button>
        )}
      {giftNote && <span className="muted small">{giftNote}</span>}
      {(cur.others ?? []).filter(x => x.participants > 0).map(x => (
        <div key={x.id} className="adm-kv" style={{ alignItems: 'center' }}>
          <span className="small ow-meta-i ow-warn"><Icon name="alert" size={13} />В другой версии челленджа: {x.participants} участн.</span>
          <button className="btn-mini" disabled={busy} onClick={() => restore(x.id)}><Icon name="refresh" size={13} />Вернуть</button>
        </div>
      ))}
    </div>
  )
}

/**
 * Состояние снимков мирового топа.
 *
 * Причину, по которой снимок не собрался, код записывал и раньше — но записывал
 * её воркер к себе в память, а панель живёт в другом контейнере. Про поломку
 * узнавали от человека, открывшего вкладку и увидевшего вечное «ещё собираем».
 * Здесь причина лежит текстом ровно в том виде, в каком её вернул API игры.
 */
function TopSection({ t }: { t: Translations }) {
  const [status, setStatus] = useState<TopStatus | null>(null)
  const [state, setState] = useState<'loading' | 'ready' | 'error'>('loading')
  const [busy, setBusy] = useState(false)
  const [run, setRun] = useState<string | null>(null)

  const load = useCallback(() => {
    setState('loading')
    api.ownerTopStatus()
      .then(s => { setStatus(s); setState('ready') })
      .catch(() => setState('error'))
  }, [])

  useEffect(load, [load])

  // Сбор идёт в фоне минуты две: кнопка его только запускает, а итог читаем
  // из статуса, пока сервер не скажет, что закончил.
  useEffect(() => {
    if (!status?.running) return
    const timer = setTimeout(() => {
      api.ownerTopStatus()
        .then(s => {
          setStatus(s)
          if (!s.running) {
            setBusy(false)
            hapticNotify(s.lastProblem ? 'error' : 'success')
            setRun(s.lastProblem ?? [t.owner.topRunOk.replace('{n}', String(s.lastRows)), s.lastMeta].filter(Boolean).join('\n'))
          }
        })
        .catch(() => { /* следующая попытка через пару секунд */ setStatus(s => s && { ...s }) })
    }, 4000)
    return () => clearTimeout(timer)
  }, [status, t])

  const harvest = async () => {
    haptic('medium')
    setBusy(true)
    setRun(null)
    try {
      await api.ownerHarvestTop()
      setRun(t.owner.topRunning)
      setStatus(s => s && { ...s, running: true })
    } catch (e) {
      hapticNotify('error')
      setBusy(false)
      setRun(e instanceof ApiError ? `${e.code}` : t.owner.topRunFail)
    }
  }

  if (state === 'loading') return <div className="center"><div className="spinner" /></div>
  if (state === 'error' || !status) return <p className="center muted">{t.owner.error}</p>

  return (
    <section className="card">
      <SectionHead icon="globe" tone="blue" title={t.owner.topTitle} info={<p>{t.owner.topHint}</p>} />

      <div className="adm-kv">
        <span className="muted small">{t.owner.topLatestDay}</span>
        <b>{status.latestDay ?? t.owner.topNone}</b>
      </div>
      <div className="adm-kv">
        <span className="muted small">{t.owner.topDaysStored}</span>
        <b>{status.daysStored}</b>
      </div>
      <div className="adm-kv">
        <span className="muted small">{t.owner.topLastAttempt}</span>
        <b>{status.lastAttemptAtUtc
          ? new Date(status.lastAttemptAtUtc).toLocaleString()
          : t.owner.topNever}</b>
      </div>

      {status.lastProblem
        ? <p className="form-error small adm-top-problem">{status.lastProblem}</p>
        : status.lastAttemptAtUtc && (
            <p className="muted small">{t.owner.topLastOk.replace('{n}', String(status.lastRows))}</p>
          )}

      {status.lastMeta && <p className="muted small" style={{ whiteSpace: 'pre-line', wordBreak: 'break-word' }}>{status.lastMeta}</p>}

      <button className="btn" disabled={busy || status.running} onClick={harvest}>
        <Icon name={busy || status.running ? 'hourglass' : 'play'} size={16} />
        {busy || status.running ? t.owner.topRunning : t.owner.topRun}
      </button>

      {run && <p className="small adm-top-run">{run}</p>}
    </section>
  )
}

/**
 * Продажа спонсорства звёздами: цена, срок и журнал оплат.
 *
 * Журнал здесь, а не только баланс у BotFather: на «я заплатил, где звезда?»
 * отвечают по конкретной записи с номером платежа — по нему же делается возврат.
 */
function SponsorSalesCard({ t }: { t: Translations }) {
  const [sales, setSales] = useState<SponsorSales | null>(null)
  const [stars, setStars] = useState('')
  const [days, setDays] = useState('30')
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState<string | null>(null)

  const load = useCallback(() => {
    api.ownerGetSponsorSales()
      .then(s => { setSales(s); setStars(String(s.stars)); setDays(String(s.days)) })
      .catch(() => setSales(null))
  }, [])
  useEffect(load, [load])

  const save = async () => {
    const st = Number(stars), d = Number(days)
    if (!Number.isInteger(st) || st < 0 || !Number.isInteger(d) || d < 1) {
      setNote(t.owner.salesBad); return
    }
    haptic('medium')
    setBusy(true)
    setNote(null)
    try {
      await api.ownerSetSponsorSales(st, d)
      hapticNotify('success')
      setNote(st > 0 ? t.owner.salesOn : t.owner.salesOff)
      load()
    } catch {
      hapticNotify('error')
      setNote(t.owner.error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="card">
      <SectionHead icon="wallet" tone="gold" title={noStar(t.owner.salesTitle)} info={<p>{t.owner.salesHint}</p>} />

      <div className="adm-sales-row">
        <div className="form-field">
          <label className="muted small">{t.owner.salesStars}</label>
          <input className="search-input" inputMode="numeric" value={stars}
            onChange={e => setStars(e.target.value.replace(/\D/g, ''))} maxLength={6} />
        </div>
        <div className="form-field">
          <label className="muted small">{t.owner.salesDays}</label>
          <input className="search-input" inputMode="numeric" value={days}
            onChange={e => setDays(e.target.value.replace(/\D/g, ''))} maxLength={3} />
        </div>
      </div>

      <button className="btn" disabled={busy} onClick={save}>
        {busy ? t.owner.saving : t.owner.salesSave}
      </button>
      {note && <p className="small adm-top-run">{note}</p>}

      {/* Где остановилась последняя оплата. Если запрос «можно списывать?» есть,
          а подтверждения нет — оно не доходит до бота; если подтверждение есть с
          ошибкой — сломалась выдача, и текст ошибки здесь дословно. */}
      {sales && (sales.lastCheckout || sales.lastPaid) && (
        <div className="adm-trace">
          <p className="adm-block-title ow-meta-i"><Icon name="activity" size={14} />{t.owner.traceTitle}</p>
          <TraceLine label={t.owner.traceCheckout} entry={sales.lastCheckout} none={t.owner.traceNone} />
          <TraceLine label={t.owner.tracePaid} entry={sales.lastPaid} none={t.owner.traceNone} />
        </div>
      )}

      {sales && (
        <>
          <div className="adm-kv">
            <span className="muted small">{t.owner.salesTotal}</span>
            <b><Stars n={sales.totalStars} /></b>
          </div>
          {sales.payments.length === 0 ? (
            <p className="muted small">{t.owner.salesEmpty}</p>
          ) : (
            <ul className="owner-list adm-mod-list">
              {sales.payments.map(p => (
                <li key={p.telegramChargeId} className={`adm-pay ${p.refundedAtUtc ? 'adm-pay-refunded' : ''}`}>
                  <span className="adm-pay-main">
                    <b className="ow-meta-i"><Icon name={p.kind === 'plus' ? 'gem' : 'star'} size={13} className={p.kind === 'plus' ? 'ow-violet' : 'ow-gold'} />{p.playerTag || '—'}</b>
                    <span className="muted small"> · {p.kind === 'plus' ? t.owner.kindPlus : t.owner.kindSponsor} · {p.days} {t.owner.sponsorDaysUnit} · {new Date(p.paidAtUtc).toLocaleDateString()}</span>
                  </span>
                  <span className="adm-pay-stars"><Stars n={p.stars} /></span>
                  <span className="adm-pay-charge muted small">{p.telegramChargeId}</span>
                  {p.refundedAtUtc
                    ? <span className="muted small ow-meta-i"><Icon name="history" size={12} />{t.owner.refunded}</span>
                    : <RefundButton chargeId={p.telegramChargeId} stars={p.stars} onDone={load} t={t} />}
                </li>
              ))}
            </ul>
          )}
        </>
      )}
    </div>
  )
}

/**
 * Возврат звёзд за платёж. Спрашиваем подтверждение: возврат не отменить, а
 * вместе со звёздами у человека пропадает купленное.
 */
function RefundButton({ chargeId, stars, onDone, t }: {
  chargeId: string; stars: number; onDone: () => void; t: Translations
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const refund = async () => {
    if (!window.confirm(t.owner.refundConfirm.replace('{stars}', String(stars)))) return
    haptic('medium')
    setBusy(true)
    setError(null)
    try {
      await api.ownerRefund(chargeId)
      hapticNotify('success')
      onDone()
    } catch (e) {
      hapticNotify('error')
      setError(t.owner.refundFailed.replace('{msg}', e instanceof ApiError ? e.message : ''))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <button className="btn-mini adm-refund" disabled={busy} onClick={refund}><Icon name="history" size={13} />{t.owner.refund}</button>
      {error && <span className="small form-error">{error}</span>}
    </>
  )
}

/**
 * Плюс: цены, триал, аварийный выключатель, как продаётся и ручная выдача.
 * Главная цифра — звёзды за неделю: по ней видно, работает ли платное вообще.
 */
function PlusSection({ t }: { t: Translations }) {
  const o = t.owner
  const [data, setData] = useState<OwnerPlus | null>(null)
  const [paywall, setPaywall] = useState(true)
  const [price7, setPrice7] = useState('')
  const [price30, setPrice30] = useState('')
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState<string | null>(null)
  const [grantTag, setGrantTag] = useState('')
  const [grantDays, setGrantDays] = useState('30')
  const [grantNote, setGrantNote] = useState<string | null>(null)

  const load = useCallback(() => {
    api.ownerGetPlus()
      .then(d => {
        setData(d)
        setPaywall(d.paywall)
        setPrice7(String(d.price7))
        setPrice30(String(d.price30))
      })
      .catch(() => setData(null))
  }, [])
  useEffect(load, [load])

  const save = async () => {
    const p7 = Number(price7), p30 = Number(price30)
    if (!(p7 >= 1 && p30 >= 1)) { setNote(o.salesBad); return }
    haptic('medium')
    setBusy(true)
    setNote(null)
    try {
      await api.ownerSetPlus(paywall, p7, p30)
      hapticNotify('success')
      setNote(o.plusSaved)
      load()
    } catch {
      hapticNotify('error')
      setNote(o.error)
    } finally {
      setBusy(false)
    }
  }

  const grant = async () => {
    const days = Number(grantDays)
    if (!grantTag.trim() || !(days >= 1)) return
    haptic('medium')
    setGrantNote(null)
    try {
      const r = await api.ownerGrantPlus(grantTag.trim(), days)
      hapticNotify('success')
      setGrantNote(`${r.name}: ${o.plusGranted.replace('{date}', new Date(r.until).toLocaleDateString())}`)
      setGrantTag('')
      load()
    } catch (e) {
      hapticNotify('error')
      setGrantNote(e instanceof ApiError && e.code === 'player_not_linked' ? o.plusGrantNotLinked
        : e instanceof ApiError && e.code === 'player_not_found' ? o.plusGrantNotFound
        : o.error)
    }
  }

  const src = (s: string) => s === 'purchase' ? o.srcPurchase : s === 'gift' ? o.srcGift : s === 'sponsor' ? o.kindSponsor
    : s === 'jar' ? o.srcJar : o.srcGrant

  return (
    <>
      <div className="card">
        <SectionHead icon="gem" tone="violet" title={o.plusTitle} info={<p>{o.plusHint}</p>} />

        {data && (
          <div className="adm-plus-stats">
            <div className="adm-kv"><span className="muted small">{o.plusStarsWeek}</span><b><Stars n={data.starsWeek} /></b></div>
            <div className="adm-kv"><span className="muted small">{o.plusStars}</span><b><Stars n={data.stars} /></b></div>
            <div className="adm-kv"><span className="muted small">{o.plusActive}</span><b>{data.active}</b></div>
            <div className="adm-kv"><span className="muted small">{o.plusBuyers}</span><b>{data.buyers}</b></div>
            <div className="adm-kv"><span className="muted small">{o.plusGifts}</span><b>{data.gifts}</b></div>
            {/* Главное — работает ли сам «Стоп-тильт»: цель — от 30% сигналов с паузой,
                «не беспокоить» не растёт, из получивших бесплатные сигналы покупает каждый десятый */}
            <div className="adm-kv"><span className="muted small">{o.plusAlertsWeek}</span><b>{data.alertsWeek}</b></div>
            <div className="adm-kv">
              <span className="muted small">{o.plusPausedWeek}</span>
              <b>{data.pausedWeek}{data.alertsWeek > 0 ? ` · ${Math.round((data.pausedWeek / data.alertsWeek) * 100)}%` : ''}</b>
            </div>
            <div className="adm-kv"><span className="muted small">{o.plusMutedWeek}</span><b>{data.mutedWeek}</b></div>
            <div className="adm-kv"><span className="muted small">{o.plusFreeUsers}</span><b>{data.freeUsers}</b></div>
            <div className="adm-kv">
              <span className="muted small">{o.plusFreeThenBought}</span>
              <b>{data.freeThenBought}{data.freeUsers > 0 ? ` · ${Math.round((data.freeThenBought / data.freeUsers) * 100)}%` : ''}</b>
            </div>
          </div>
        )}

        {data?.tracker && <TrackerOwner tracker={data.tracker} />}

        <label className="adm-switch-row">
          <input type="checkbox" checked={paywall} onChange={e => setPaywall(e.target.checked)} />
          <span>{o.plusPaywall}</span>
        </label>

        <div className="adm-sales-row">
          <div className="form-field">
            <label className="muted small">{o.plusPrice7}</label>
            <input className="search-input" inputMode="numeric" value={price7}
              onChange={e => setPrice7(e.target.value.replace(/\D/g, ''))} maxLength={5} />
          </div>
          <div className="form-field">
            <label className="muted small">{o.plusPrice30}</label>
            <input className="search-input" inputMode="numeric" value={price30}
              onChange={e => setPrice30(e.target.value.replace(/\D/g, ''))} maxLength={5} />
          </div>
        </div>

        <button className="btn" disabled={busy} onClick={save}>{busy ? o.saving : o.plusSave}</button>
        {note && <p className="small adm-top-run">{note}</p>}
      </div>

      <div className="card">
        <SectionHead icon="gift" tone="green" title={o.plusGrantTitle} />
        <div className="adm-sales-row">
          <div className="form-field">
            <label className="muted small">{o.plusGrantTag}</label>
            <input className="search-input" value={grantTag} placeholder="#ABC123"
              onChange={e => setGrantTag(e.target.value)} autoCapitalize="characters" />
          </div>
          <div className="form-field">
            <label className="muted small">{o.plusGrantDays}</label>
            <input className="search-input" inputMode="numeric" value={grantDays}
              onChange={e => setGrantDays(e.target.value.replace(/\D/g, ''))} maxLength={3} />
          </div>
        </div>
        <button className="btn" onClick={grant}><Icon name="gift" size={16} />{o.plusGrantBtn}</button>
        {grantNote && <p className="small adm-top-run">{grantNote}</p>}
      </div>

      {data && data.recent.length > 0 && (
        <div className="card">
          <SectionHead icon="history" tone="gray" title={o.plusRecent} />
          <ul className="owner-list adm-mod-list">
            {data.recent.map((r, i) => (
              <li key={i} className={`adm-pay ${r.revoked ? 'adm-pay-refunded' : ''}`}>
                <span className="adm-pay-main">
                  <b>{r.playerTag || r.telegramUserId}</b>
                  <span className="muted small"> · {src(r.source)} · {r.days} {o.sponsorDaysUnit} · {new Date(r.createdAtUtc).toLocaleDateString()}</span>
                </span>
                {r.stars > 0 && <span className="adm-pay-stars"><Stars n={r.stars} /></span>}
                <span className="muted small">→ {new Date(r.untilUtc).toLocaleDateString()}</span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </>
  )
}

const COUNTRY_NAMES: Record<string, string> = {
  Ukraine: 'Украина', Russia: 'Россия', Kazakhstan: 'Казахстан', Belarus: 'Беларусь', Poland: 'Польша', Germany: 'Германия',
}

/**
 * Поиск кланов: топ страны по КВ-трофеям и контакты из описаний. Глава, у которого
 * в описании открытый Telegram, - тот, кому можно написать и предложить бота.
 */
function ProspectsSection() {
  const [country, setCountry] = useState('Ukraine')
  const [countries, setCountries] = useState<string[]>(Object.keys(COUNTRY_NAMES))
  const [list, setList] = useState<ClanProspect[] | null>(null)
  const [state, setState] = useState<'loading' | 'ready' | 'error'>('loading')
  const [onlyTg, setOnlyTg] = useState(true)
  const [hideOurs, setHideOurs] = useState(true)

  useEffect(() => {
    let alive = true
    setState('loading')
    api.ownerProspects(country)
      .then(r => { if (!alive) return; setList(r.clans); setCountries(r.countries); setState('ready') })
      .catch(() => { if (alive) setState('error') })
    return () => { alive = false }
  }, [country])

  const shown = (list ?? []).filter(c => (!onlyTg || c.contacts.length > 0) && (!hideOurs || !c.connected))
  const withTg = (list ?? []).filter(c => c.contacts.some(x => x.kind !== 'discord')).length

  const copyAll = async () => {
    const text = shown.map(c => `${c.rank}. ${c.name} ${c.tag} — ${c.contacts.map(x => x.url).join(' ') || 'нет контактов'}`).join('\n')
    if (await copyText(text)) hapticNotify('success')
  }

  return (
    <div className="card">
      <SectionHead icon="target" tone="green" title="Поиск кланов"
        info={<p>Топ-100 кланов страны по КВ-трофеям из официального рейтинга. Контакты взяты из описаний кланов: «tg» — явная ссылка или «тг: ник», «@?» — просто ник в описании (обычно Telegram, но бывает и Instagram). Список обновляется раз в 6 часов.</p>} />
      <div className="stc-rules" style={{ marginBottom: 8 }}>
        {countries.map(c => (
          <button key={c} type="button" className={`stc-rule ${country === c ? 'stc-rule-on' : ''}`} onClick={() => { haptic('light'); setCountry(c) }}>
            <span>{COUNTRY_NAMES[c] ?? c}</span>
          </button>
        ))}
      </div>
      <label className="adm-switch-row">
        <input type="checkbox" checked={onlyTg} onChange={e => setOnlyTg(e.target.checked)} />
        <span className="small">Только с контактами</span>
      </label>
      <label className="adm-switch-row">
        <input type="checkbox" checked={hideOurs} onChange={e => setHideOurs(e.target.checked)} />
        <span className="small">Скрыть кланы, которые уже с ботом</span>
      </label>
      {state === 'loading' && <p className="muted small">Собираю рейтинг и описания кланов… до минуты</p>}
      {state === 'error' && <p className="muted small">Не получилось загрузить рейтинг</p>}
      {state === 'ready' && list && (
        <>
          <p className="muted small">В топ-{list.length}: с Telegram — {withTg}, уже с ботом — {list.filter(c => c.connected).length}. Показано {shown.length}.</p>
          {shown.length > 0 && <button className="btn btn-ghost" onClick={copyAll}><Icon name="copy" size={15} /> Скопировать список</button>}
          <ul className="owner-list adm-prospects">
            {shown.map(c => (
              <li key={c.tag} className="adm-prospect">
                <div className="adm-prospect-head">
                  <span className="adm-prospect-rank">#{c.rank}</span>
                  <b>{c.name}</b>
                  {c.connected && <span className="adm-prospect-ours">с ботом</span>}
                </div>
                <span className="muted small">{c.tag} · {c.warTrophies.toLocaleString()} КВ-трофеев · {c.members}/50</span>
                {c.contacts.length > 0 && (
                  <div className="adm-prospect-links">
                    {c.contacts.map(x => (
                      <button key={x.url} className={`adm-prospect-link adm-prospect-${x.kind === 'discord' ? 'dc' : x.kind === 'tg?' ? 'maybe' : 'tg'}`}
                        onClick={() => { haptic('light'); if (x.kind === 'discord') openExternalLink(x.url); else openTelegramLink(x.url) }}>
                        <Icon name={x.kind === 'discord' ? 'chat' : 'send'} size={13} /> {x.label}{x.kind === 'tg?' ? ' ?' : ''}
                      </button>
                    ))}
                  </div>
                )}
                {c.description && <p className="muted small adm-prospect-desc">{c.description}</p>}
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  )
}

/**
 * Банка Монобанка: выключатель, ссылка и цены в гривнах, заказы и переводы без заказа.
 * Перевод без кода (или с недоплатой) засчитывается здесь - по коду заказа.
 */
function JarSection({ t }: { t: Translations }) {
  const o = t.owner
  const [data, setData] = useState<OwnerJar | null>(null)
  const [on, setOn] = useState(false)
  const [link, setLink] = useState('')
  const [plus7, setPlus7] = useState('')
  const [plus30, setPlus30] = useState('')
  const [pro, setPro] = useState('')
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState<string | null>(null)
  const [codes, setCodes] = useState<Record<number, string>>({})

  const load = useCallback(() => {
    api.ownerGetJar()
      .then(d => {
        setData(d)
        setOn(d.on)
        setLink(d.link ?? '')
        setPlus7(String(d.plus7))
        setPlus30(String(d.plus30))
        setPro(String(d.pro))
      })
      .catch(() => setData(null))
  }, [])
  useEffect(load, [load])

  const save = async () => {
    haptic('medium')
    setBusy(true)
    setNote(null)
    try {
      await api.ownerSetJar({ on, link: link.trim(), plus7: Number(plus7), plus30: Number(plus30), pro: Number(pro) })
      hapticNotify('success')
      setNote(o.jarSaved)
      load()
    } catch (e) {
      hapticNotify('error')
      const code = e instanceof ApiError ? e.code : ''
      setNote(code === 'bad_link' ? o.jarBadLink : code === 'no_link' ? o.jarNoLink : code === 'bad_price' ? o.salesBad : o.error)
    } finally {
      setBusy(false)
    }
  }

  const confirm = async (code: string, incomingId?: number) => {
    if (!code.trim()) return
    haptic('medium')
    try {
      await api.ownerConfirmJar(code.trim(), incomingId)
      hapticNotify('success')
      load()
    } catch {
      hapticNotify('error')
    }
  }

  const uah = (kop: number) => `${(kop / 100).toLocaleString(undefined, { maximumFractionDigits: 2 })} ₴`
  const what = (r: OwnerJar['orders'][number]) => r.product === 'pro' ? o.kindSponsor : `${o.plusTitle} · ${r.days} ${o.sponsorDaysUnit}`
  const who = (r: OwnerJar['orders'][number]) => r.name ? `${r.name} ${r.tag ?? ''}` : String(r.telegramUserId)
  const pending = data?.orders.filter(r => !r.paidUtc) ?? []
  const paid = data?.orders.filter(r => r.paidUtc) ?? []

  return (
    <>
      <div className="card">
        <SectionHead icon="wallet" tone="green" title={o.jarTitle} info={<p>{o.jarHint}</p>} />
        {data && (
          <>
            <p className={`small ${data.tokenSet ? '' : 'muted'}`}>
              {data.tokenSet ? o.jarTokenOk : o.jarTokenNo}
              {data.tokenSet && data.link && <span className="muted"> · {data.jarFound ? o.jarFoundOk : o.jarFoundNo}</span>}
            </p>
            {data.lastPollUtc && (
              <p className={`small ${data.lastPollStatus === 'ok' ? 'muted' : 'form-error'}`}>
                {o.jarLastPoll.replace('{time}', new Date(data.lastPollUtc).toLocaleString()).replace('{status}', data.lastPollStatus ?? '')}
              </p>
            )}
            <div className="adm-plus-stats">
              <div className="adm-kv"><span className="muted small">{o.jarIncome}</span><b>{uah(data.paidKop30)}</b></div>
              <div className="adm-kv"><span className="muted small">{o.jarPaidList}</span><b>{paid.length}</b></div>
              <div className="adm-kv"><span className="muted small">{o.jarPending}</span><b>{pending.length}</b></div>
            </div>
          </>
        )}

        <label className="adm-switch-row">
          <input type="checkbox" checked={on} onChange={e => setOn(e.target.checked)} />
          <span>{o.jarOn}</span>
        </label>
        <div className="form-field">
          <label className="muted small">{o.jarLink}</label>
          <input className="search-input" value={link} placeholder={o.jarLinkPh} onChange={e => setLink(e.target.value)} />
        </div>
        <div className="adm-sales-row">
          <div className="form-field">
            <label className="muted small">{o.jarPlus7}</label>
            <input className="search-input" inputMode="numeric" value={plus7} onChange={e => setPlus7(e.target.value.replace(/\D/g, ''))} maxLength={5} />
          </div>
          <div className="form-field">
            <label className="muted small">{o.jarPlus30}</label>
            <input className="search-input" inputMode="numeric" value={plus30} onChange={e => setPlus30(e.target.value.replace(/\D/g, ''))} maxLength={5} />
          </div>
          <div className="form-field">
            <label className="muted small">{o.jarPro}</label>
            <input className="search-input" inputMode="numeric" value={pro} onChange={e => setPro(e.target.value.replace(/\D/g, ''))} maxLength={5} />
          </div>
        </div>
        <button className="btn" disabled={busy} onClick={save}>{busy ? o.saving : o.jarSave}</button>
        {note && <p className="small adm-top-run">{note}</p>}
      </div>

      {data && data.unmatched.length > 0 && (
        <div className="card">
          <SectionHead icon="alert" tone="gold" title={o.jarUnmatched} info={<p>{o.jarUnmatchedHint}</p>} />
          <ul className="owner-list adm-mod-list">
            {data.unmatched.map(i => (
              <li key={i.id} className="adm-pay adm-jar-in">
                <span className="adm-pay-main">
                  <b>{uah(i.amountKop)}</b>
                  <span className="muted small"> · {new Date(i.timeUtc).toLocaleString()} · {i.sender ?? ''}</span>
                  {i.comment && <span className="small adm-jar-comment">«{i.comment}»</span>}
                </span>
                <span className="adm-jar-attach">
                  <input className="search-input" inputMode="numeric" placeholder={o.jarCodePh} maxLength={6}
                    value={codes[i.id] ?? ''} onChange={e => setCodes(c => ({ ...c, [i.id]: e.target.value.replace(/\D/g, '') }))} />
                  <button className="btn btn-ghost" disabled={(codes[i.id] ?? '').length !== 6} onClick={() => confirm(codes[i.id] ?? '', i.id)}>
                    {o.jarConfirm}
                  </button>
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}

      {data && (
        <div className="card">
          <SectionHead icon="history" tone="gray" title={`${o.jarPending} · ${o.jarPaidList}`} />
          {data.orders.length === 0 ? <p className="muted small">{o.jarNone}</p> : (
            <ul className="owner-list adm-mod-list">
              {[...pending, ...paid].map(r => (
                <li key={r.id} className={`adm-pay ${r.paidUtc ? '' : 'adm-jar-pending'}`}>
                  <span className="adm-pay-main">
                    <b>{r.code}</b>
                    <span className="muted small"> · {who(r)} · {what(r)} · {r.amountUah} ₴ · {new Date(r.createdUtc).toLocaleString()}</span>
                  </span>
                  {r.paidUtc ? (
                    <span className="small">✅ {r.paidKop != null ? uah(r.paidKop) : ''}{r.manual ? ` · ${o.jarManual}` : ''}</span>
                  ) : (
                    <button className="btn btn-ghost" onClick={() => confirm(r.code)}>{o.jarConfirm}</button>
                  )}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </>
  )
}

function TraceLine({ label, entry, none }: {
  label: string; entry: SponsorSales['lastCheckout']; none: string
}) {
  const bad = entry && /НЕ ВЫДАНО|Exception|ошибк/i.test(entry.outcome)
  return (
    <div className="adm-trace-line">
      <span className="muted small">{label}</span>
      {entry ? (
        <>
          <span className="muted small">{new Date(entry.atUtc).toLocaleString()} · {entry.payload}</span>
          <span className={`small adm-trace-outcome ${bad ? 'form-error' : ''}`}>{entry.outcome}</span>
          {entry.chargeId && <span className="adm-pay-charge muted small">{entry.chargeId}</span>}
        </>
      ) : (
        <span className="small">{none}</span>
      )}
    </div>
  )
}

/**
 * Рекламные кампании и их воронка.
 *
 * Главная колонка — подключённые кланы, а не пришедшие: один глава приводит
 * полсотни человек, а случайный игрок из рекламы бота в чат клана не добавит.
 * Реклама, давшая сотню стартов и ни одного клана, по кликам выглядит успешной,
 * а по делу — нет.
 */
function CampaignsSection({ t }: { t: Translations }) {
  const [rows, setRows] = useState<CampaignFunnel[] | null>(null)
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState<string | null>(null)
  const [copied, setCopied] = useState<string | null>(null)

  const load = useCallback(() => {
    api.ownerGetCampaigns().then(setRows).catch(() => setRows([]))
  }, [])
  useEffect(load, [load])

  const create = async () => {
    const c = code.trim().toLowerCase()
    if (!/^[a-z0-9_-]{1,32}$/.test(c)) { setNote(t.owner.campBadCode); return }
    if (name.trim().length < 1) { setNote(t.owner.campBadName); return }
    haptic('medium')
    setBusy(true)
    setNote(null)
    try {
      await api.ownerCreateCampaign(c, name.trim())
      hapticNotify('success')
      setCode(''); setName('')
      load()
    } catch (e) {
      hapticNotify('error')
      setNote(e instanceof ApiError && e.code === 'code_taken' ? t.owner.campTaken : t.owner.error)
    } finally {
      setBusy(false)
    }
  }

  const copy = async (c: string) => {
    haptic('light')
    if (await copyText(botStartLink('ad_' + c))) { setCopied(c); setTimeout(() => setCopied(null), 1500) }
  }

  const pct = (part: number, whole: number) => whole > 0 ? ` · ${Math.round(part * 100 / whole)}%` : ''

  return (
    <div className="card">
      <SectionHead icon="trendUp" tone="green" title={t.owner.campTitle} info={<p>{t.owner.campHint}</p>} />

      <div className="adm-sales-row">
        <div className="form-field">
          <label className="muted small">{t.owner.campCode}</label>
          <input className="search-input" value={code} placeholder="ua_cr1" maxLength={32}
            autoCapitalize="none" autoCorrect="off" spellCheck={false}
            onChange={e => setCode(e.target.value.toLowerCase().replace(/[^a-z0-9_-]/g, ''))} />
        </div>
        <div className="form-field">
          <label className="muted small">{t.owner.campName}</label>
          <input className="search-input" value={name} placeholder={t.owner.campNamePh} maxLength={60}
            onChange={e => setName(e.target.value)} />
        </div>
      </div>
      <button className="btn" disabled={busy} onClick={create}>
        <Icon name="plus" size={16} />{busy ? t.owner.saving : t.owner.campCreate}
      </button>
      {note && <p className="small adm-top-run">{note}</p>}

      {rows === null && <div className="center"><div className="spinner" /></div>}
      {rows !== null && (
        <ul className="owner-list adm-mod-list">
          {rows.map(r => (
            <li key={r.source} className="adm-camp">
              <div className="adm-camp-head">
                <b>{r.code === null ? t.owner.campRefs : r.name}</b>
                {r.code !== null && r.name !== r.code && <span className="muted small"> · {r.code}</span>}
              </div>
              {/* Отдельной строкой: у .form-error блочный фон, и в строке заголовка он
                  наезжал на соседний текст */}
              {!r.known && <p className="small adm-camp-warn">{t.owner.campUnknown}</p>}
              <div className="adm-camp-funnel">
                <span><b>{r.started}</b> {t.owner.campStarted}</span>
                <span><b>{r.linked}</b> {t.owner.campLinked}<span className="muted">{pct(r.linked, r.started)}</span></span>
                <span className="adm-camp-key"><b>{r.clansConnected}</b> {t.owner.campClans}</span>
                <span><b>{r.payers}</b> {t.owner.campPayers}{r.stars > 0 && <span className="muted"> · <Stars n={r.stars} /></span>}</span>
              </div>
              {r.code !== null && r.known && (
                <button className="btn-mini" onClick={() => copy(r.code!)}>
                  <Icon name={copied === r.code ? 'check' : 'link'} size={13} />
                  {copied === r.code ? t.owner.campCopied : t.owner.campCopy}
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

/** Трекер боёв в панели: как им пользуются, аварийный рубильник карточек и закрытый тест. */
function TrackerOwner({ tracker }: { tracker: NonNullable<OwnerPlus['tracker']> }) {
  const { t } = useT()
  const o = t.owner
  const [dm, setDm] = useState(tracker.dm)
  const [beta, setBeta] = useState(tracker.beta)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)

  const save = async () => {
    haptic('medium')
    setBusy(true)
    try {
      const r = await api.ownerSetTracker(dm, beta)
      setBeta(r.beta)
      setSaved(true)
      hapticNotify('success')
    } catch {
      hapticNotify('error')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="tilt-rules" style={{ marginBottom: 12 }}>
      <div className="tilt-rules-title ow-meta-i"><Icon name="crosshair" size={14} />{o.trkTitle}</div>
      <span className="small">
        {o.trkStats.replace('{on}', String(tracker.enabled)).replace('{total}', String(tracker.total))
          .replace('{off}', String(tracker.offWeek)).replace('{mutes}', String(tracker.mutesWeek))
          .replace('{cards}', String(tracker.cardsWeek))}
      </span>
      <label className="adm-switch-row">
        <input type="checkbox" checked={dm} onChange={e => { setDm(e.target.checked); setSaved(false) }} />
        <span>{o.trkDm}</span>
      </label>
      <label className="muted small">{o.trkBeta}</label>
      <input className="search-input" value={beta} inputMode="numeric"
        onChange={e => { setBeta(e.target.value); setSaved(false) }} />
      <button className="btn btn-ghost" disabled={busy} onClick={save}>{saved ? <Icon name="check" size={16} /> : o.trkSave}</button>
    </div>
  )
}

/**
 * Скрин с телефона весит 3–5 МБ: ужимаем до 1600 px по большей стороне в JPEG. Для
 * Telegram этого с запасом, а загрузка идёт секунды, а не минуту, и не упирается в
 * лимиты сервера на размер запроса.
 */
async function shrinkImage(file: File): Promise<Blob> {
  const MAX = 1600
  try {
    const bmp = await createImageBitmap(file)
    const k = Math.min(1, MAX / Math.max(bmp.width, bmp.height))
    const canvas = document.createElement('canvas')
    canvas.width = Math.round(bmp.width * k)
    canvas.height = Math.round(bmp.height * k)
    canvas.getContext('2d')!.drawImage(bmp, 0, 0, canvas.width, canvas.height)
    bmp.close()
    const blob = await new Promise<Blob | null>(res => canvas.toBlob(res, 'image/jpeg', 0.87))
    return blob ?? file
  } catch {
    return file // старый вебвью не умеет createImageBitmap — шлём как есть
  }
}

/**
 * Поиск по игровому тегу: кто это в Telegram. Нужен, чтобы связаться с победителем
 * челленджа или с тем, кто писал про оплату. Только владельцу.
 */
function FindPlayerSection() {
  const [tag, setTag] = useState('')
  const [busy, setBusy] = useState(false)
  const [found, setFound] = useState<OwnerFoundPlayer | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [copied, setCopied] = useState(false)

  const find = async () => {
    const q = tag.trim()
    if (!q) return
    haptic('light')
    setBusy(true)
    setError(null)
    setFound(null)
    setCopied(false)
    try {
      setFound(await api.ownerFindPlayer(q.startsWith('#') ? q : '#' + q))
    } catch (e) {
      setError(e instanceof ApiError && e.status === 404 ? 'Игрок с таким тегом в боте не найден' : 'Не удалось найти')
    } finally {
      setBusy(false)
    }
  }

  const write = () => {
    if (!found) return
    haptic('medium')
    if (found.telegramUsername) openTelegramLink(`https://t.me/${found.telegramUsername}`)
    else if (found.telegramUserId) window.location.href = `tg://user?id=${found.telegramUserId}`
  }

  const fmt = (iso: string | null) => iso ? new Date(iso).toLocaleDateString() : null

  return (
    <div className="card">
      <SectionHead icon="search" tone="blue" title="Найти игрока"
        info={<p>Тег из профиля в игре — покажу, кто это в Telegram.</p>} />
      <div className="adm-sales-row" style={{ alignItems: 'flex-end' }}>
        <input className="search-input" placeholder="#2VUPLPU0R" value={tag} autoCapitalize="characters"
          onChange={e => setTag(e.target.value.toUpperCase())} onKeyDown={e => { if (e.key === 'Enter') find() }} />
        <button className="btn" disabled={busy || !tag.trim()} onClick={find}>{busy ? '…' : <><Icon name="search" size={16} />Найти</>}</button>
      </div>
      {error && <p className="form-error small">{error}</p>}
      {found && (
        <div className="tilt-rules" style={{ marginTop: 12 }}>
          <div className="tilt-rules-title">{found.name} · {found.playerTag}</div>
          {found.clanName && <span className="small ow-meta-i"><Icon name="castle" size={13} />{found.clanName}</span>}
          {found.telegramUserId ? (
            <>
              <span className="small">
                Telegram: {found.telegramUsername ? <b>@{found.telegramUsername}</b> : <span className="muted">без @username</span>}
                {' · '}ID <b>{found.telegramUserId}</b>
              </span>
              {found.dmBlocked && <span className="muted small ow-meta-i ow-warn"><Icon name="alert" size={13} />Бот не может писать ему в личку</span>}
              {found.plusUntil && <span className="small ow-meta-i"><Icon name="gem" size={13} className="ow-violet" />Плюс до {fmt(found.plusUntil)}</span>}
              {found.sponsorUntil && <span className="small ow-meta-i"><Icon name="star" size={13} className="ow-gold" />Клан Про до {fmt(found.sponsorUntil)}</span>}
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                <button className="btn" onClick={write}><Icon name="send" size={16} />Написать</button>
                <button className="btn btn-ghost" onClick={async () => {
                  if (await copyText(String(found.telegramUserId))) { setCopied(true); hapticNotify('success') }
                }}>{copied ? <><Icon name="check" size={16} />Скопировано</> : <><Icon name="copy" size={16} />Скопировать ID</>}</button>
              </div>
            </>
          ) : (
            <span className="muted small">Тег привязан без Telegram — связаться через бота нельзя.</span>
          )}
        </div>
      )}
    </div>
  )
}
