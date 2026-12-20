import { useEffect, useMemo, useState } from 'react'
import { api } from '../lib/api'
import { useT, roleLabel } from '../lib/i18n'
import { haptic, hapticNotify } from '../lib/telegram'
import { useCountUp } from '../lib/anim'
import type { LinkedPlayer, PlayerBadge, PlayerLadder, PlayerProfile } from '../types'
import { Icon } from './ui/Icon'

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

  return (
    <>
      <section className="ph-card">
        <div className="ph-bg" style={{ backgroundImage: `url(${heroBg()})` }} />
        <div className="ph-veil" />
        <span className="ph-spark ph-spark-1" /><span className="ph-spark ph-spark-2" /><span className="ph-spark ph-spark-3" />

        <div className="ph-top">
          <button className="ph-avatar" onClick={() => { haptic('light'); setSheet('avatar') }} aria-label={s.changeAvatar}>
            <span className="ph-avatar-ring" />
            {me.avatarKey ? <img src={`/av/${me.avatarKey}.webp`} alt="" /> : <span className="ph-avatar-empty"><Icon name="user" size={34} /></span>}
            <span className="ph-avatar-edit"><Icon name="edit" size={12} /></span>
          </button>
          <div className="ph-id">
            <h2 className="ph-name">{profile.name}</h2>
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

const LEAGUES = 10
function leagueName(n: number, s: P) { return s.leagues[Math.min(Math.max(n, 1), LEAGUES) - 1] }

function RankedCard({ ladder, s, onOpen }: { ladder: PlayerLadder; s: P; onOpen: () => void }) {
  const top = ladder.league >= LEAGUES
  const next = ladder.steps.find(x => !x.reached && x.need !== null)
  return (
    <button className="ph-ranked fade-up" onClick={onOpen}>
      <span className="ph-ranked-crown">{top ? '👑' : '🛡'}</span>
      <span className="ph-ranked-body">
        <span className="ph-ranked-kicker">{s.ranked}</span>
        <b>{ladder.league > 0 ? leagueName(ladder.league, s) : s.notRanked}</b>
        <span className="ph-ranked-sub">
          {top ? <>{s.rating}: <b>{fmt(ladder.rating)}</b>{ladder.rank ? <> · <b>#{fmt(ladder.rank)}</b> {s.inWorld}</> : null}</>
            : ladder.bestLeague > 0 ? <>{s.bestSeason}: {leagueName(ladder.bestLeague, s)}</> : null}
        </span>
        {next && <span className="ph-ranked-next">{s.toTop.replace('{n}', fmt(next.rank)).replace('{need}', fmt(next.need!))}</span>}
      </span>
      <span className="ph-ranked-go">{s.ladder} <Icon name="chevronRight" size={14} /></span>
    </button>
  )
}

/** Лестница: ступеньки снизу вверх, игрок стоит на своей; следующая пульсирует. */
function LadderSheet({ ladder, avatar, s, onClose }: { ladder: PlayerLadder; avatar: string | null; s: P; onClose: () => void }) {
  const top = ladder.league >= LEAGUES
  // В высшей лиге - ступени мирового топа; ниже - лиги Пути легенд
  const steps = useMemo(() => top
    ? ladder.steps.map(x => ({ key: `r${x.rank}`, title: x.rank === 1 ? s.top1 : s.topN.replace('{n}', fmt(x.rank)),
        sub: `${fmt(x.rating)} ${s.ratingShort}`, need: x.need, reached: x.reached }))
    : Array.from({ length: LEAGUES }, (_, i) => i + 1).map(n => ({ key: `l${n}`, title: leagueName(n, s),
        sub: n === LEAGUES ? s.worldTop : '', need: null as number | null, reached: n <= ladder.league })), [ladder, s, top])
  const currentIdx = top
    ? steps.reduce((acc, x, i) => (x.reached ? i : acc), -1)
    : ladder.league - 1
  const nextIdx = currentIdx + 1 < steps.length ? currentIdx + 1 : -1

  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal-sheet fade-up ld-sheet" onClick={e => e.stopPropagation()} role="dialog" aria-modal="true">
        <div className="modal-grip" />
        <div className="modal-head">
          <div className="modal-title-wrap"><h3 className="modal-name">👑 {s.ladderTitle}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={s.close}><Icon name="x" size={16} /></button>
        </div>
        <div className="ld-now">
          <span>{ladder.league > 0 ? leagueName(ladder.league, s) : s.notRanked}</span>
          {top && <b>{fmt(ladder.rating)} <small>{s.ratingShort}</small></b>}
          {ladder.rank ? <em>#{fmt(ladder.rank)} {s.inWorld}</em> : top ? <em>{s.outOfTop}</em> : null}
        </div>
        <div className="ld-stairs">
          {[...steps].reverse().map((x, ri) => {
            const i = steps.length - 1 - ri
            const here = i === currentIdx
            const isNext = i === nextIdx
            return (
              <div key={x.key} className={`ld-step ${x.reached ? 'ld-reached' : ''} ${isNext ? 'ld-next' : ''} ${here ? 'ld-here' : ''}`}
                style={{ marginLeft: `${(i * 52) / Math.max(1, steps.length - 1)}%`, animationDelay: `${0.05 * i}s` }}>
                {here && (
                  <span className="ld-me">{avatar ? <img src={`/av/${avatar}.webp`} alt="" /> : <Icon name="user" size={18} />}</span>
                )}
                <b>{x.title}</b>
                {x.sub && <small>{x.sub}</small>}
                {isNext && x.need !== null && x.need > 0 && <span className="ld-need">+{fmt(x.need)}</span>}
                {x.reached && !here && <span className="ld-check"><Icon name="check" size={12} /></span>}
              </div>
            )
          })}
          {currentIdx < 0 && (
            <div className="ld-ground">
              <span className="ld-me">{avatar ? <img src={`/av/${avatar}.webp`} alt="" /> : <Icon name="user" size={18} />}</span>
              {top ? s.climbStart : s.notRanked}
            </div>
          )}
        </div>
        <div className="ld-seasons">
          {ladder.bestLeague > 0 && <span>{s.bestSeason}: <b>{leagueName(ladder.bestLeague, s)}</b>{ladder.bestLeague >= LEAGUES && <> · {fmt(ladder.bestRating)}{ladder.bestRank ? ` · #${fmt(ladder.bestRank)}` : ''}</>}</span>}
          {ladder.lastLeague > 0 && <span>{s.lastSeason}: <b>{leagueName(ladder.lastLeague, s)}</b>{ladder.lastLeague >= LEAGUES && <> · {fmt(ladder.lastRating)}{ladder.lastRank ? ` · #${fmt(ladder.lastRank)}` : ''}</>}</span>}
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
    <div className={`bd-tile ${maxed ? 'bd-max' : ''}`} style={{ animationDelay: `${Math.min(i, 12) * 0.04}s` }}>
      <span className="bd-ico">{b.iconUrl ? <img src={b.iconUrl} alt="" loading="lazy" /> : '🏅'}</span>
      <b>{badgeTitle(b, s)}</b>
      {b.maxLevel > 0 && <span className="bd-lvl">{s.lvl} {b.level}/{b.maxLevel}</span>}
      {!maxed && b.target > 0 && <span className="bd-bar"><i style={{ width: `${pct}%` }} /></span>}
    </div>
  )
}

function BadgesCard({ badges, s, onAll }: { badges: PlayerBadge[]; s: P; onAll: () => void }) {
  const sorted = useMemo(() => sortBadges(badges), [badges])
  const mastery = badges.filter(b => b.name.startsWith('Mastery')).length
  return (
    <section className="card bd-card fade-up">
      <div className="bd-head">
        <span className="bd-title"><span>🏅</span> {s.awards}</span>
        <button className="btn-mini" onClick={() => { haptic('light'); onAll() }}>{s.all} · {badges.length}</button>
      </div>
      <div className="bd-row">
        {sorted.slice(0, 8).map((b, i) => <BadgeTile key={b.name} b={b} s={s} i={i} />)}
      </div>
      {mastery > 0 && <p className="muted small bd-note">{s.masteryCount.replace('{n}', String(mastery))}</p>}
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
          <div className="modal-title-wrap"><h3 className="modal-name">🏅 {s.awards}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={s.close}><Icon name="x" size={16} /></button>
        </div>
        <div className="bd-grid">{sorted.map((b, i) => <BadgeTile key={b.name} b={b} s={s} i={i} />)}</div>
      </div>
    </div>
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
