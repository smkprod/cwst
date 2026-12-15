import { useEffect, useState } from 'react'
import { api } from '../lib/api'
import type { ClanStatus, GlobalTop, PlayerStatus, SeasonArchive, SeasonBreakdown, SeasonPlayer, WarLogWeek } from '../types'
import { weekKing } from '../lib/king'
import { fmt } from '../lib/format'
import { PlaceBadge, PlayerAvatar, SponsorMarks, rowBackground } from '../lib/sponsorMarks'
import { haptic } from '../lib/telegram'
import { useT } from '../lib/i18n'
import { usePlayerSheet } from '../lib/playerSheet'
import { HistoryCard } from './HistoryCard'
import { Icon } from './ui/Icon'
import { IconTile, SectionHead } from './ui/Section'

interface Props {
  players: PlayerStatus[]
  myPlayerTag?: string
  /** Тренировочные дни = война недели доиграна, первое место уже окончательное. */
  periodType: ClanStatus['periodType']
  /** Нужен, чтобы назвать короля, когда медали текущей недели уже обнулились. */
  warLog: WarLogWeek[]
  /** Лидер или админ группы: только им показываем приглашение непривязанным. */
  canManage?: boolean
}

type Selection = 'current' | 'season' | 'archive' | 'global'

type BreakdownState =
  | { kind: 'idle' }
  | { kind: 'loading' }
  | { kind: 'empty' }
  | { kind: 'ready'; data: SeasonBreakdown }
type GlobalState =
  | { kind: 'idle' }
  | { kind: 'loading' }
  | { kind: 'empty' }
  | { kind: 'ready'; data: GlobalTop }
type ArchiveState =
  | { kind: 'idle' }
  | { kind: 'loading' }
  | { kind: 'empty' }
  | { kind: 'ready'; data: SeasonArchive }

/** Ранг строки: тройке — медальный кружок, остальным — «#N». */
const rankMark = (rank: number) => (rank <= 3 ? <PlaceBadge place={rank} size={24} /> : `#${rank}`)

export function Leaderboard({ players, myPlayerTag, periodType, warLog, canManage = false }: Props) {
  const [sel, setSel] = useState<Selection>('current')
  const [breakdown, setBreakdown] = useState<BreakdownState>({ kind: 'idle' })
  const [global, setGlobal] = useState<GlobalState>({ kind: 'idle' })
  const [archive, setArchive] = useState<ArchiveState>({ kind: 'idle' })
  const openSheet = usePlayerSheet()
  const { t } = useT()

  useEffect(() => {
    if (breakdown.kind !== 'idle') return
    setBreakdown({ kind: 'loading' })
    api.getSeasonBreakdown()
      .then(data => setBreakdown(data.weeks.length === 0 ? { kind: 'empty' } : { kind: 'ready', data }))
      .catch(() => setBreakdown({ kind: 'empty' }))
  }, [breakdown.kind])

  useEffect(() => {
    if (sel !== 'global' || global.kind !== 'idle') return
    setGlobal({ kind: 'loading' })
    api.getGlobalTop()
      .then(data => setGlobal(data.players.length === 0 ? { kind: 'empty' } : { kind: 'ready', data }))
      .catch(() => setGlobal({ kind: 'empty' }))
  }, [sel, global.kind])

  useEffect(() => {
    if (sel !== 'archive' || archive.kind !== 'idle') return
    setArchive({ kind: 'loading' })
    api.getSeasonArchive()
      .then(data => setArchive(data.seasons.length === 0 ? { kind: 'empty' } : { kind: 'ready', data }))
      .catch(() => setArchive({ kind: 'empty' }))
  }, [sel, archive.kind])

  // Карточка открывается по любому тегу: тем, кто в текущем составе, сразу
  // отдаём их строку КВ, остальным карточка дозапросит всё сама.
  const openByTag = (tag: string) => {
    const p = players.find(x => x.playerTag === tag)
    openSheet(tag, p ? { warRow: p, isMe: tag === myPlayerTag, canManage } : { isMe: tag === myPlayerTag })
  }

  const onPick = (value: string) => {
    haptic('light')
    setSel(value as Selection)
  }

  return (
    <div>
      <SectionHead icon="trophy" tone="gold" title={t.leaderboard.title} className="mx-page-head pl-rating-head" aside={
        <select
          className="rating-select"
          value={sel}
          onChange={e => onPick(e.target.value)}
          aria-label={t.leaderboard.period}
        >
          <option value="current">{t.leaderboard.current}</option>
          <option value="season">{t.leaderboard.season}</option>
          <option value="archive">{t.leaderboard.archive}</option>
          <option value="global">{t.leaderboard.global}</option>
        </select>
      } />

      {sel === 'current' && (
        <WeekBoard players={players} myPlayerTag={myPlayerTag} onOpen={openByTag} periodType={periodType} warLog={warLog} />
      )}
      {sel === 'season' && <SeasonBoard state={breakdown} myPlayerTag={myPlayerTag} rosterTags={new Set(players.map(p => p.playerTag))} onOpen={openByTag} />}
      {sel === 'archive' && <ArchiveBoard state={archive} myPlayerTag={myPlayerTag} />}
      {sel === 'global' && <GlobalBoard state={global} />}

      {sel !== 'global' && sel !== 'archive' && (
        <>
          <div style={{ height: 12 }} />
          <HistoryCard />
        </>
      )}

    </div>
  )
}

function WeekBoard({ players, myPlayerTag, onOpen, periodType, warLog }: {
  players: PlayerStatus[]; myPlayerTag?: string; onOpen: (tag: string) => void
  periodType: ClanStatus['periodType']; warLog: WarLogWeek[]
}) {
  const { t } = useT()
  const sorted = [...players].sort((a, b) => a.rank - b.rank)
  const podium = sorted.slice(0, 3)
  const rest = sorted.slice(3)

  // Пока идут военные дни, первое место ещё может смениться — это «MVP на сейчас».
  // Когда война доиграна, тот же человек становится королём недели окончательно:
  // другая формулировка и парадный фон, чтобы разницу было видно.
  const king = weekKing(players, warLog, periodType)

  if (sorted.length === 0) {
    return <p className="center muted">{t.leaderboard.noDataCurrent}</p>
  }

  return (
    <>
      {king && (
        <div className={`mvp-banner ${king.final ? 'mvp-banner-king' : ''}`}>
          {king.final ? t.leaderboard.kingOfWeek : t.leaderboard.mvpWeek}{' '}
          <strong>{king.name}</strong> — {fmt(king.fame)} {t.leaderboard.medals}
        </div>
      )}

      <div className="podium">
        {[podium[1], podium[0], podium[2]].map((p, i) =>
          p ? (
            <button
              key={p.playerTag}
              onClick={() => onOpen(p.playerTag)}
              className={`podium-spot podium-${i === 1 ? 1 : i === 0 ? 2 : 3} ${p.playerTag === myPlayerTag ? 'podium-me' : ''} ${rowBackground(p).className}`}
              style={rowBackground(p).style}
            >
              {p.backgroundKey && <span className="sponsor-bg-veil" />}
              <span className="podium-medal">{p.rank <= 3 ? <PlaceBadge place={p.rank} size={30} /> : null}</span>
              <PlayerAvatar k={p.avatarKey} size={34} />
              <span className="podium-name">{p.name}<SponsorMarks of={p} /></span>
              <span className="podium-fame">{fmt(p.fame)}</span>
              <div className="podium-bar" />
            </button>
          ) : (
            <div key={`empty-${i}`} className="podium-spot" />
          ),
        )}
      </div>

      <ul className="rating-list">
        {rest.map(p => (
          <li key={p.playerTag}>
            <button
              className={`rating-row ${p.playerTag === myPlayerTag ? 'rating-me' : ''} ${rowBackground(p).className}`}
              style={rowBackground(p).style}
              onClick={() => onOpen(p.playerTag)}
            >
              {p.backgroundKey && <span className="sponsor-bg-veil" />}
              <span className="rating-rank">#{p.rank}</span>
              <span className="rating-name">
                <span className="rating-name-row">
                  <PlayerAvatar k={p.avatarKey} />
                  <span className="rating-name-text">{p.name}</span>
                  <SponsorMarks of={p} />
                  {p.playerTag === myPlayerTag && <span className="me-badge">{t.leaderboard.you}</span>}
                  {p.consecutiveWars >= 3 && (
                    <span className="streak-badge pl-inline"><Icon name="flame" size={12} />{p.consecutiveWars}</span>
                  )}
                </span>
              </span>
              <span className="rating-avg muted">{p.avgFamePerAttack > 0 ? `${Math.round(p.avgFamePerAttack)}${t.leaderboard.perAttack}` : ''}</span>
              <span className="rating-fame pl-inline">{fmt(p.fame)} <Icon name="medal" size={13} /></span>
            </button>
          </li>
        ))}
      </ul>
    </>
  )
}

function GlobalBoard({ state }: { state: GlobalState }) {
  const openSheet = usePlayerSheet()
  const { t } = useT()

  if (state.kind === 'loading' || state.kind === 'idle') {
    return <div className="center"><div className="spinner" /></div>
  }

  if (state.kind === 'empty') {
    return <p className="center muted">{t.leaderboard.globalEmpty}</p>
  }

  const { data } = state
  const mvp = data.players[0]

  return (
    <>
      <p className="muted small season-meta">
        {t.leaderboard.globalMeta} {data.weeksWindow} {t.leaderboard.globalMetaWeeks} {data.playersTracked}
      </p>

      {mvp && mvp.totalFame > 0 && (
        <div className="mvp-banner">
          {t.leaderboard.mvpBot} <strong>{mvp.name}</strong> — {fmt(mvp.totalFame)} {t.leaderboard.medals}
        </div>
      )}

      <ul className="rating-list">
        {data.players.map(p => (
          <li key={p.playerTag}>
            <div className={`rating-row row-tap ${p.isMe ? 'rating-me' : ''}`} onClick={() => openSheet(p.playerTag, { isMe: p.isMe })}>
              <span className="rating-rank">{rankMark(p.rank)}</span>
              <span className="rating-name">
                <span className="rating-name-row">
                  <span className="rating-name-text">{p.name}</span>
                  {p.isMe && <span className="me-badge">{t.leaderboard.you}</span>}
                </span>
                <span className="rating-name-sub muted small">{p.clanName}</span>
              </span>
              <span className="rating-avg muted">
                {p.weeksParticipated} {t.leaderboard.weeks}{p.avgFamePerAttack > 0 ? ` · ${Math.round(p.avgFamePerAttack)}${t.leaderboard.perAttack}` : ''}
              </span>
              <span className="rating-fame pl-inline">{fmt(p.totalFame)} <Icon name="medal" size={13} /></span>
            </div>
          </li>
        ))}
      </ul>
    </>
  )
}

function ArchiveBoard({ state, myPlayerTag }: { state: ArchiveState; myPlayerTag?: string }) {
  const { t } = useT()

  if (state.kind === 'loading' || state.kind === 'idle') {
    return <div className="center"><div className="spinner" /></div>
  }
  if (state.kind === 'empty') {
    return <p className="center muted">{t.leaderboard.archiveEmpty}</p>
  }

  return (
    <div className="archive-list">
      {state.data.seasons.map((s, si) => {
        const mvp = s.topPlayers[0]
        return (
          <details key={s.seasonId} className="card collapse-card" open={si === 0}>
            <summary className="card-title-row collapse-summary">
              <span className="pl-head-left"><IconTile name="calendar" tone="blue" size={28} /><span className="ui-head-title">{t.leaderboard.seasonMeta}{s.seasonId}</span></span>
              <span className="muted small pl-inline">
                {s.weeksTracked} {t.leaderboard.archiveWeeks} · {fmt(s.clanTotalFame)} <Icon name="medal" size={12} />
              </span>
            </summary>

            {mvp && mvp.totalFame > 0 && (
              <div className="mvp-banner">
                {t.leaderboard.mvpSeason} <strong>{mvp.name}</strong> — {fmt(mvp.totalFame)} {t.leaderboard.medals}
              </div>
            )}

            <ul className="rating-list">
              {s.topPlayers.map(p => (
                <li key={p.playerTag}>
                  <div className={`rating-row ${p.playerTag === myPlayerTag ? 'rating-me' : ''}`}>
                    <span className="rating-rank">{rankMark(p.rank)}</span>
                    <span className="rating-name">
                      <span className="rating-name-row">
                  <span className="rating-name-text">{p.name}</span>
                        {p.playerTag === myPlayerTag && <span className="me-badge">{t.leaderboard.you}</span>}
                      </span>
                    </span>
                    <span className="rating-avg muted">{p.weeksParticipated} {t.leaderboard.weeks}</span>
                    <span className="rating-fame pl-inline">{fmt(p.totalFame)} <Icon name="medal" size={13} /></span>
                  </div>
                </li>
              ))}
            </ul>
          </details>
        )
      })}
    </div>
  )
}

function SeasonBoard({ state, myPlayerTag, rosterTags, onOpen }: {
  state: BreakdownState; myPlayerTag?: string; rosterTags: Set<string>; onOpen: (tag: string) => void
}) {
  const { t } = useT()

  if (state.kind === 'loading' || state.kind === 'idle') {
    return <div className="center"><div className="spinner" /></div>
  }
  if (state.kind === 'empty') {
    return <p className="center muted">{t.leaderboard.seasonEmpty}</p>
  }

  const { data } = state
  const total: SeasonPlayer[] = data.seasonTotal
  const mvp = total[0]

  return (
    <>
      <p className="muted small season-meta">
        {t.leaderboard.seasonMeta}{data.seasonId} {t.leaderboard.seasonMetaWeeks} {data.weeks.length} {t.leaderboard.seasonMetaSuffix}
      </p>

      {mvp && mvp.totalFame > 0 && (
        <div className="mvp-banner">
          {t.leaderboard.mvpSeason} <strong>{mvp.name}</strong> — {fmt(mvp.totalFame)} {t.leaderboard.medals}
        </div>
      )}

      <ul className="rating-list">
        {total.map(p => {
          const clickable = rosterTags.has(p.playerTag)
          const Tag = clickable ? 'button' : 'div'
          return (
            <li key={p.playerTag}>
              <Tag
                className={`rating-row ${p.playerTag === myPlayerTag ? 'rating-me' : ''}`}
                {...(clickable ? { onClick: () => onOpen(p.playerTag) } : {})}
              >
                <span className="rating-rank">{rankMark(p.rank)}</span>
                <span className="rating-name">
                  <span className="rating-name-row">
                  <span className="rating-name-text">{p.name}</span>
                    {p.playerTag === myPlayerTag && <span className="me-badge">{t.leaderboard.you}</span>}
                  </span>
                </span>
                <span className="rating-avg muted">
                  {p.weeksParticipated} {t.leaderboard.weeks} · {t.leaderboard.best} {fmt(p.bestWeekFame)}
                </span>
                <span className="rating-fame pl-inline">{fmt(p.totalFame)} <Icon name="medal" size={13} /></span>
              </Tag>
            </li>
          )
        })}
      </ul>
    </>
  )
}
