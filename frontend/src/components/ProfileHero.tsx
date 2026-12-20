import { useEffect, useMemo, useState } from 'react'
import { api } from '../lib/api'
import { useT, roleLabel } from '../lib/i18n'
import { haptic, hapticNotify } from '../lib/telegram'
import { useCountUp } from '../lib/anim'
import type { GameAchievement, LinkedPlayer, PlayerBadge, PlayerLadder, PlayerProfile } from '../types'
import { Icon } from './ui/Icon'
import { LeagueEmblem, PolRoad, PolStrip, TOP_LEAGUE, leagueName, tierOf } from './PolPath'

const AVATARS = ['king', 'barbarian', 'archer', 'pekka', 'skeleton', 'goblin', 'golem', 'ewiz', 'hog', 'babydragon', 'witch', 'minipekka']
const fmt = (n: number) => Math.round(n).toLocaleString('ru-RU').replace(/,/g, ' ')

/** Фон шапки: зимой - новогодняя сцена, иначе арена. */
const heroBg = () => {
  const d = new Date()
  return d.getMonth() === 11 || (d.getMonth() === 0 && d.getDate() <= 14) ? '/ny/scene.webp' : '/bg/arena.webp'
}

type P = ReturnType<typeof useT>['t']['prof']

/**
 * Профиль игрока сверху вкладки: аватар, ник, клан, уровень, кубки с ареной, Путь
 * легенд с лестницей до топа мира, значки из игры. Всё - из API Clash Royale.
 */
export function ProfileHero() {
  const { t } = useT()
  const s = t.prof
  const [me, setMe] = useState<LinkedPlayer | null>(null)
  const [profile, setProfile] = useState<PlayerProfile | null>(null)
  const [ladder, setLadder] = useState<PlayerLadder | null>(null)
  const [sheet, setSheet] = useState<'avatar' | 'ladder' | 'badges' | null>(null)

  useEffect(() => {
    api.getMe().then(m => {
      setMe(m)
      api.getPlayerProfile(m.playerTag).then(setProfile).catch(() => { /* без профиля - без шапки */ })
      api.getPlayerLadder(m.playerTag).then(setLadder).catch(() => { /* без рейтинга - без лестницы */ })
    }).catch(() => { /* не привязан */ })
  }, [])

  if (!me) return null
  if (!profile) return <div className="ph-card ph-skeleton"><div className="spinner" /></div>

  const games = profile.wins + profile.losses
  const winrate = games > 0 ? Math.round((100 * profile.wins) / games) : 0
  const role = roleLabel(profile.role ?? undefined, t) ?? (profile.role === 'member' ? s.member : undefined)
  const ranked = ladder && (ladder.league > 0 || ladder.bestLeague > 0)
  const tier = tierOf(ladder)
  const fancy = tier !== 'base' && tier !== 'champion'

  return (
    <>
      <section className={`ph-card ph-tier-${tier}`}>
        <div className="ph-bg" style={{ backgroundImage: `url(${heroBg()})` }} />
        <div className="ph-veil" />
        <span className="ph-spark ph-spark-1" /><span className="ph-spark ph-spark-2" /><span className="ph-spark ph-spark-3" />

        <div className="ph-top">
          <button className="ph-avatar" onClick={() => { haptic('light'); setSheet('avatar') }} aria-label={s.changeAvatar}>
            <span className="ph-avatar-ring" />
            {fancy && <span className="ph-crown">👑</span>}
            {me.avatarKey ? <img src={`/av/${me.avatarKey}.webp`} alt="" /> : <span className="ph-avatar-empty"><Icon name="user" size={34} /></span>}
            <span className="ph-avatar-edit"><Icon name="edit" size={12} /></span>
          </button>
          <div className="ph-id">
            <h2 className="ph-name">{profile.name}</h2>
            {fancy && <span className="ph-title">{s.tiers[tier as keyof typeof s.tiers]}</span>}
            <span className="ph-tag">{profile.playerTag}</span>
            {profile.clanName && (
              <span className="ph-clan"><Icon name="shield" size={13} /> {profile.clanName}{role && <em>{role}</em>}</span>
            )}
          </div>
          <span className="ph-level" title={s.level}><b>{profile.expLevel}</b></span>
        </div>

        <TrophyBlock profile={profile} s={s} />

        <div className="ph-stats">
          <Stat v={profile.wins} l={s.wins} d={0} />
          <Stat v={winrate} l={s.winrate} d={1} suffix="%" />
          <Stat v={profile.threeCrownWins} l={s.threeCrowns} d={2} />
          <Stat v={profile.warDayWins} l={s.warWins} d={3} />
          <Stat v={profile.totalDonations ?? 0} l={s.donations} d={4} />
          <Stat v={profile.challengeMaxWins ?? 0} l={s.challengeWins} d={5} />
        </div>
      </section>

      {ranked && <RankedCard ladder={ladder!} s={s} onOpen={() => { haptic('light'); setSheet('ladder') }} />}
      {(profile.badges?.length ?? 0) > 0 && <BadgesCard badges={profile.badges!} s={s} onAll={() => setSheet('badges')} />}
      {(profile.achievements?.length ?? 0) > 0 && <AchievementsCard list={profile.achievements!} s={s} />}

      {sheet === 'avatar' && <AvatarSheet me={me} s={s} onPick={k => setMe({ ...me, avatarKey: k })} onClose={() => setSheet(null)} />}
      {sheet === 'ladder' && ladder && <LadderSheet ladder={ladder} avatar={me.avatarKey ?? null} s={s} onClose={() => setSheet(null)} />}
      {sheet === 'badges' && <BadgesSheet badges={profile.badges!} s={s} onClose={() => setSheet(null)} />}
    </>
  )
}

function TrophyBlock({ profile, s }: { profile: PlayerProfile; s: P }) {
  const trophies = useCountUp(profile.trophies, true, 1200)
  const toBest = profile.bestTrophies > 0 ? Math.min(100, Math.round((100 * profile.trophies) / profile.bestTrophies)) : 100
  return (
    <div className="ph-trophies">
      <span className="ph-trophy-ico">🏆</span>
      <div className="ph-trophy-main">
        <b>{fmt(trophies)}</b>
        <span>{profile.arenaName ?? s.trophies}</span>
      </div>
      <div className="ph-best">
        <span>{s.best}</span>
        <b>{fmt(profile.bestTrophies)}</b>
        <div className="ph-best-bar"><i style={{ width: `${toBest}%` }} /></div>
      </div>
    </div>
  )
}

function Stat({ v, l, d, suffix = '' }: { v: number; l: string; d: number; suffix?: string }) {
  const n = useCountUp(v, true, 900 + d * 120)
  return (
    <div className="ph-stat" style={{ animationDelay: `${0.15 + d * 0.06}s` }}>
      <b>{fmt(n)}{suffix}</b>
      <span>{l}</span>
    </div>
  )
}

/* ---------- Путь легенд ---------- */

function RankedCard({ ladder, s, onOpen }: { ladder: PlayerLadder; s: P; onOpen: () => void }) {
  const top = ladder.league >= TOP_LEAGUE
  const next = ladder.steps.find(x => !x.reached && x.need !== null)
  return (
    <button className={`ph-ranked fade-up ${top ? 'ph-ranked-top' : ''}`} onClick={onOpen}>
      <span className="ph-ranked-row">
        <span className="ph-ranked-emblem">{ladder.league > 0 ? <LeagueEmblem n={ladder.league} size={58} /> : <LeagueEmblem n={1} size={58} dim />}</span>
        <span className="ph-ranked-body">
          <span className="ph-ranked-kicker">{s.ranked}</span>
          <b>{ladder.league > 0 ? leagueName(ladder.league, s) : s.notRanked}</b>
          <span className="ph-ranked-sub">
            {top ? <>{s.rating}: <b>{fmt(ladder.rating)}</b>{ladder.rank ? <> · <b>#{fmt(ladder.rank)}</b> {s.inWorld}</> : null}</>
              : ladder.bestLeague > 0 ? <>{s.bestSeason}: {leagueName(ladder.bestLeague, s)}</> : null}
          </span>
          {next && <span className="ph-ranked-next">{s.toTop.replace('{n}', fmt(next.rank)).replace('{need}', fmt(next.need!))}</span>}
        </span>
      </span>
      <PolStrip ladder={ladder} />
      <span className="ph-ranked-go">{s.openPath} <Icon name="chevronRight" size={14} /></span>
    </button>
  )
}

function LadderSheet({ ladder, avatar, s, onClose }: { ladder: PlayerLadder; avatar: string | null; s: P; onClose: () => void }) {
  const top = ladder.league >= TOP_LEAGUE
  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal-sheet fade-up pr-sheet" onClick={e => e.stopPropagation()} role="dialog" aria-modal="true">
        <div className="modal-grip" />
        <div className="modal-head">
          <div className="modal-title-wrap"><h3 className="modal-name">{s.ranked}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={s.close}><Icon name="x" size={16} /></button>
        </div>
        <div className="pr-now">
          {ladder.league > 0 && <LeagueEmblem n={ladder.league} size={40} />}
          <span><b>{ladder.league > 0 ? leagueName(ladder.league, s) : s.notRanked}</b>
            {top && <small>{fmt(ladder.rating)} {s.ratingShort}{ladder.rank ? ` · #${fmt(ladder.rank)} ${s.inWorld}` : ` · ${s.outOfTop}`}</small>}</span>
        </div>
        <div className="pr-scroll"><PolRoad ladder={ladder} avatar={avatar} s={s} /></div>
        <div className="ld-seasons">
          {ladder.bestLeague > 0 && <span>{s.bestSeason}: <b>{leagueName(ladder.bestLeague, s)}</b>{ladder.bestLeague >= TOP_LEAGUE && <> · {fmt(ladder.bestRating)}{ladder.bestRank ? ` · #${fmt(ladder.bestRank)}` : ''}</>}</span>}
          {ladder.lastLeague > 0 && <span>{s.lastSeason}: <b>{leagueName(ladder.lastLeague, s)}</b>{ladder.lastLeague >= TOP_LEAGUE && <> · {fmt(ladder.lastRating)}{ladder.lastRank ? ` · #${fmt(ladder.lastRank)}` : ''}</>}</span>}
        </div>
        <p className="muted small">{top ? s.ladderNote : s.leaguesNote}</p>
      </div>
    </div>
  )
}

/* ---------- Значки ---------- */

/** «Classic12Wins» → понятное название; мастерство карт - одной строкой. */
function badgeTitle(b: PlayerBadge, s: P) {
  const known = (s.badgeNames as Record<string, string>)[b.name]
  if (known) return known
  if (b.name.startsWith('Mastery')) return `${s.mastery}: ${b.name.slice(7).replace(/([a-z])([A-Z])/g, '$1 $2')}`
  return b.name.replace(/([a-z])([A-Z0-9])/g, '$1 $2').replace(/_/g, ' ')
}

function sortBadges(badges: PlayerBadge[]) {
  // Сначала редкие и прокачанные; мастерство карт - в конец, его десятки
  return [...badges].sort((a, b) => Number(a.name.startsWith('Mastery')) - Number(b.name.startsWith('Mastery'))
    || (b.maxLevel > 0 ? b.level / b.maxLevel : 1) - (a.maxLevel > 0 ? a.level / a.maxLevel : 1))
}

function BadgeTile({ b, s, i }: { b: PlayerBadge; s: P; i: number }) {
  const pct = b.target > 0 ? Math.min(100, Math.round((100 * b.progress) / b.target)) : 100
  const maxed = b.maxLevel > 0 && b.level >= b.maxLevel
  return (
    <div className={`bd-tile ${maxed ? 'bd-max' : ''}`} style={{ animationDelay: `${Math.min(i, 12) * 0.05}s` }}>
      <span className="bd-ico">
        {b.iconUrl ? <img src={b.iconUrl} alt="" loading="lazy" onError={e => { (e.currentTarget as HTMLImageElement).style.display = 'none' }} /> : null}
        {b.maxLevel > 1 && <span className="bd-lvl-chip">{b.level}</span>}
      </span>
      <b>{badgeTitle(b, s)}</b>
      {!maxed && b.target > 0 ? <span className="bd-bar"><i style={{ width: `${pct}%` }} /></span>
        : maxed ? <span className="bd-done">{s.maxed}</span> : null}
    </div>
  )
}

function BadgesCard({ badges, s, onAll }: { badges: PlayerBadge[]; s: P; onAll: () => void }) {
  const main = useMemo(() => sortBadges(badges.filter(b => !b.name.startsWith('Mastery'))), [badges])
  const mastery = useMemo(() => sortBadges(badges.filter(b => b.name.startsWith('Mastery'))), [badges])
  return (
    <section className="card bd-card fade-up">
      <div className="bd-head">
        <span className="bd-title"><span className="bd-title-ico">🎖</span> {s.badges}</span>
        <button className="btn-mini" onClick={() => { haptic('light'); onAll() }}>{s.all} · {badges.length}</button>
      </div>
      {main.length > 0 && <div className="bd-row">{main.slice(0, 10).map((b, i) => <BadgeTile key={b.name} b={b} s={s} i={i} />)}</div>}
      {mastery.length > 0 && (
        <>
          <span className="bd-sub">{s.masteryTitle} · {mastery.length}</span>
          <div className="bd-mastery">
            {mastery.slice(0, 12).map((b, i) => (
              <span key={b.name} className={`bd-m ${b.maxLevel > 0 && b.level >= b.maxLevel ? 'bd-m-max' : ''}`} style={{ animationDelay: `${i * 0.03}s` }} title={badgeTitle(b, s)}>
                {b.iconUrl && <img src={b.iconUrl} alt="" loading="lazy" onError={e => { (e.currentTarget as HTMLImageElement).style.display = 'none' }} />}
              </span>
            ))}
          </div>
        </>
      )}
    </section>
  )
}

function BadgesSheet({ badges, s, onClose }: { badges: PlayerBadge[]; s: P; onClose: () => void }) {
  const sorted = useMemo(() => sortBadges(badges), [badges])
  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal-sheet fade-up" onClick={e => e.stopPropagation()} role="dialog" aria-modal="true">
        <div className="modal-grip" />
        <div className="modal-head">
          <div className="modal-title-wrap"><h3 className="modal-name">🎖 {s.badges}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={s.close}><Icon name="x" size={16} /></button>
        </div>
        <div className="bd-grid">{sorted.map((b, i) => <BadgeTile key={b.name} b={b} s={s} i={i} />)}</div>
      </div>
    </div>
  )
}

/** Достижения из игры: три звезды и прогресс к следующей. */
function AchievementsCard({ list, s }: { list: GameAchievement[]; s: P }) {
  const sorted = useMemo(() => [...list].sort((a, b) => b.stars - a.stars), [list])
  const total = list.reduce((sum, a) => sum + Math.min(3, a.stars), 0)
  return (
    <section className="card ac-card fade-up">
      <div className="bd-head">
        <span className="bd-title"><span className="bd-title-ico">⭐</span> {s.achievements}</span>
        <span className="ac-total">{total}/{list.length * 3} ★</span>
      </div>
      <ul className="ac-list">
        {sorted.map((a, i) => {
          const pct = a.target > 0 ? Math.min(100, Math.round((100 * a.value) / a.target)) : 100
          return (
            <li key={a.name} style={{ animationDelay: `${Math.min(i, 10) * 0.04}s` }}>
              <span className="ac-stars">{[0, 1, 2].map(k => <i key={k} className={k < a.stars ? 'on' : ''}>★</i>)}</span>
              <span className="ac-body">
                <b>{(s.achNames as Record<string, string>)[a.name] ?? a.name}</b>
                {a.info && <small>{a.info}</small>}
                {a.stars < 3 && a.target > 0 && <span className="bd-bar"><i style={{ width: `${pct}%` }} /></span>}
              </span>
              <span className="ac-val">{fmt(a.value)}{a.stars < 3 && a.target > 0 ? <small>/{fmt(a.target)}</small> : null}</span>
            </li>
          )
        })}
      </ul>
    </section>
  )
}

/* ---------- Аватар ---------- */

function AvatarSheet({ me, s, onPick, onClose }: { me: LinkedPlayer; s: P; onPick: (k: string | null) => void; onClose: () => void }) {
  const [saving, setSaving] = useState<string | null>(null)
  const pick = (key: string) => {
    const next = me.avatarKey === key ? null : key
    setSaving(key)
    haptic('light')
    api.setAvatar(next)
      .then(r => { onPick(r.avatarKey); hapticNotify('success') })
      .catch(() => hapticNotify('error'))
      .finally(() => setSaving(null))
  }
  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal-sheet fade-up" onClick={e => e.stopPropagation()} role="dialog" aria-modal="true">
        <div className="modal-grip" />
        <div className="modal-head">
          <div className="modal-title-wrap"><h3 className="modal-name">{s.changeAvatar}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={s.close}><Icon name="x" size={16} /></button>
        </div>
        <p className="muted small">{s.avatarLead}</p>
        <div className="av-grid">
          {AVATARS.map(k => (
            <button key={k} className={`av-pick ${me.avatarKey === k ? 'av-pick-on' : ''} ${saving === k ? 'av-pick-saving' : ''}`}
              onClick={() => pick(k)} aria-pressed={me.avatarKey === k}>
              <img src={`/av/${k}.webp`} alt="" />
              {me.avatarKey === k && <span className="av-check"><Icon name="check" size={14} /></span>}
            </button>
          ))}
        </div>
      </div>
    </div>
  )
}
