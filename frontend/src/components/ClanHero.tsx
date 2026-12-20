import { useEffect, useMemo, useRef, useState } from 'react'
import { api } from '../lib/api'
import { useT } from '../lib/i18n'
import { haptic } from '../lib/telegram'
import { useCountUp } from '../lib/anim'
import { PlayerAvatar } from '../lib/sponsorMarks'
import type { ClanOverview, ClanStatus } from '../types'
import { Icon } from './ui/Icon'

type C = ReturnType<typeof useT>['t']['clanPage']
const fmt = (n: number) => Math.round(n).toLocaleString('ru-RU').replace(/,/g, ' ')

/** Лиги клановой войны по КВ-трофеям: бронза, серебро, золото, легенда - по три ступени. */
const LEAGUE_AT = [0, 200, 400, 600, 900, 1200, 1500, 2000, 2500, 3000, 4000, 5000]
const leagueIndex = (trophies: number) => LEAGUE_AT.reduce((acc, at, i) => (trophies >= at ? i : acc), 0)
const ROMAN = ['I', 'II', 'III']
const TIER_COLORS: [string, string][] = [['#e0a874', '#8a4b22'], ['#dfe6f0', '#7d8aa0'], ['#ffd36b', '#c27a0e'], ['#d3a6ff', '#6b2fd6']]

/** Эмблема лиги КВ: щит цвета лиги, номер ступени; у легенды - корона и радужный обод. */
export function ClanLeagueEmblem({ i, size = 56, dim = false }: { i: number; size?: number; dim?: boolean }) {
  const tier = Math.floor(i / 3)
  const [a, b] = TIER_COLORS[tier]
  const legend = tier === 3
  const id = `cl${i}${dim ? 'd' : ''}`
  return (
    <svg className={`lg-emblem ${legend ? 'lg-ultimate' : ''} ${dim ? 'lg-dim' : ''}`} width={size} height={size * 1.12} viewBox="0 0 100 112" aria-hidden="true">
      <defs>
        <linearGradient id={`${id}f`} x1="0" y1="0" x2="0" y2="1"><stop offset="0" stopColor={a} /><stop offset="1" stopColor={b} /></linearGradient>
        <linearGradient id={`${id}r`} x1="0" y1="0" x2="1" y2="1">
          {legend ? <><stop offset="0" stopColor="#ffd36b" /><stop offset=".5" stopColor="#ff5a9e" /><stop offset="1" stopColor="#7c8bff" /></>
            : <><stop offset="0" stopColor="#fff" stopOpacity=".9" /><stop offset="1" stopColor={b} /></>}
        </linearGradient>
      </defs>
      <path d="M50 4 92 20v34c0 26-18 44-42 54C26 98 8 80 8 54V20Z" fill={`url(#${id}r)`} />
      <path d="M50 12 84 25v29c0 21-14 36-34 45C30 90 16 75 16 54V25Z" fill={`url(#${id}f)`} />
      <path d="M50 12 84 25v12L50 26 16 37V25Z" fill="#fff" opacity=".22" />
      {/* Скрещённые мечи - клановая война */}
      <path d="M32 40 66 74M68 40 34 74" stroke="#fff" strokeWidth="6" strokeLinecap="round" opacity=".9" />
      <text x="50" y="100" textAnchor="middle" fontSize="18" fontWeight="900" fill="#fff" stroke="rgba(0,0,0,.35)" strokeWidth="1"
        fontFamily="system-ui, sans-serif">{legend ? '♛' : ROMAN[i % 3]}</text>
    </svg>
  )
}

const leagueTitle = (i: number, c: C) => `${c.leagues[Math.floor(i / 3)]} ${ROMAN[i % 3]}`

/** Фон шапки: тема спонсора клана, зимой - новогодняя сцена, иначе королевство. */
function heroBg(key?: string | null) {
  if (key) return `/bg/${key}.webp`
  const d = new Date()
  return d.getMonth() === 11 || (d.getMonth() === 0 && d.getDate() <= 14) ? '/ny/scene.webp' : '/bg/kingdom2.webp'
}

/**
 * Страница клана сверху вкладки «Клан»: эмблема лиги КВ, название, кубки КВ с путём
 * по лигам, места в стране и мире, цифры клана, описание из игры, история войн и
 * лучшие недели.
 */
export function ClanHero({ status }: { status: ClanStatus }) {
  const { t } = useT()
  const c = t.clanPage
  const [ov, setOv] = useState<ClanOverview | null>(null)
  useEffect(() => { api.getClanOverview(status.clanTag).then(setOv).catch(() => { /* без обзора - из статуса */ }) }, [status.clanTag])

  const trophies = ov?.warTrophies ?? 0
  const li = leagueIndex(trophies)
  const nextAt = LEAGUE_AT[li + 1]
  const prevAt = LEAGUE_AT[li]
  const pct = nextAt ? Math.round((100 * (trophies - prevAt)) / (nextAt - prevAt)) : 100
  const shownTrophies = useCountUp(trophies, ov !== null, 1200)
  const legend = li >= 9
  const elite = (ov?.countryRank && ov.countryRank <= 10) || (ov?.globalRank && ov.globalRank <= 200)
  const tier = elite ? 'elite' : legend ? 'legend' : 'base'

  // История: место нашего клана по неделям, свежие слева
  const history = useMemo(() => status.warLog.slice(0, 10).map(w => {
    const us = w.standings.find(x => x.isOurClan)
    return { key: `${w.seasonId}-${w.sectionIndex}`, rank: us?.rank ?? 0, change: us?.trophyChange ?? 0, colosseum: w.isColosseum }
  }), [status.warLog])
  const wins = history.filter(h => h.rank === 1).length

  // Лучшие этой недели по медалям - с аватарами
  const top = useMemo(() => [...status.players].sort((a, b) => b.fame - a.fame).filter(p => p.fame > 0).slice(0, 3), [status.players])

  return (
    <>
      <section className={`ph-card ch-card ch-tier-${tier} ${tier !== 'base' ? 'ph-tier-ultimate' : ''}`}>
        <div className="ph-bg" style={{ backgroundImage: `url(${heroBg(status.clanBackgroundKey)})` }} />
        <div className="ph-veil" />
        <span className="ph-spark ph-spark-1" /><span className="ph-spark ph-spark-2" /><span className="ph-spark ph-spark-3" />

        <div className="ph-top">
          <div className="ch-emblem" aria-label={c.leaguePath}>
            {elite && <span className="ph-crown">👑</span>}
            <ClanLeagueEmblem i={li} size={74} />
          </div>
          <div className="ph-id">
            <h2 className="ph-name">{status.clanName}</h2>
            <span className="ph-tag">{status.clanTag}{ov?.countryName ? ` · ${ov.countryName}` : ''}</span>
            <span className="ch-chips">
              <em className="ch-league">{leagueTitle(li, c)}</em>
              {ov?.type && <em>{c.types[ov.type as keyof typeof c.types] ?? ov.type}</em>}
            </span>
          </div>
        </div>

        <div className="ph-trophies ch-trophies">
          <span className="ph-trophy-ico">⚔️</span>
          <div className="ph-trophy-main">
            <b>{fmt(shownTrophies)}</b>
            <span>{c.warTrophies}</span>
          </div>
          <div className="ph-best">
            <span>{nextAt ? c.toNext.replace('{league}', leagueTitle(li + 1, c)) : c.maxLeague}</span>
            <b>{nextAt ? `+${fmt(nextAt - trophies)}` : '👑'}</b>
            <div className="ph-best-bar"><i style={{ width: `${pct}%` }} /></div>
          </div>
        </div>

        {ov && <LeagueTrack trophies={trophies} li={li} c={c} />}

        <div className="ph-stats">
          <Stat v={ov?.memberCount ?? status.players.length} l={c.members} d={0} suffix="/50" />
          <Stat v={ov?.clanScore ?? 0} l={c.score} d={1} />
          <Stat v={ov?.donationsPerWeek ?? 0} l={c.donations} d={2} />
          {ov?.countryRank ? <Stat v={ov.countryRank} l={c.inCountry} d={3} prefix="#" /> : <Stat v={ov?.requiredTrophies ?? 0} l={c.required} d={3} />}
          {ov?.globalRank ? <Stat v={ov.globalRank} l={c.inWorld} d={4} prefix="#" /> : <Stat v={wins} l={c.wins} d={4} />}
          <Stat v={status.stats.totalFame} l={c.weekFame} d={5} />
        </div>

        {ov?.description && <p className="ch-desc">{ov.description}</p>}
      </section>

      {history.length > 0 && (
        <section className="card ch-hist fade-up">
          <div className="bd-head">
            <span className="bd-title"><span className="bd-title-ico">📜</span> {c.history}</span>
            <span className="ac-total">{c.firstPlaces.replace('{n}', String(wins))}</span>
          </div>
          <div className="ch-weeks">
            {history.map((h, i) => (
              <span key={h.key} className={`ch-week ch-p${Math.min(h.rank, 5)}`} style={{ animationDelay: `${i * 0.05}s` }}>
                <b>{h.rank > 0 ? h.rank : '—'}</b>
                {h.colosseum && <i>🏛</i>}
                <small className={h.change >= 0 ? 'up' : 'down'}>{h.change >= 0 ? '+' : ''}{h.change}</small>
              </span>
            ))}
          </div>
        </section>
      )}

      {top.length > 0 && (
        <section className="card ch-top fade-up">
          <div className="bd-head"><span className="bd-title"><span className="bd-title-ico">🏆</span> {c.weekBest}</span></div>
          <div className="ch-podium">
            {[top[1], top[0], top[2]].map((p, i) => p ? (
              <div key={p.playerTag} className={`ch-pod ch-pod-${i === 1 ? 1 : i === 0 ? 2 : 3}`} style={{ animationDelay: `${0.1 * i}s` }}>
                <span className="ch-pod-av">{p.avatarKey ? <PlayerAvatar k={p.avatarKey} size={i === 1 ? 64 : 48} /> : <Icon name="user" size={22} />}</span>
                <b>{p.name}</b>
                <span>{fmt(p.fame)} 🏅</span>
                <i className="ch-pod-bar">{i === 1 ? 1 : i === 0 ? 2 : 3}</i>
              </div>
            ) : <div key={i} />)}
          </div>
        </section>
      )}

    </>
  )
}

function Stat({ v, l, d, suffix = '', prefix = '' }: { v: number; l: string; d: number; suffix?: string; prefix?: string }) {
  const n = useCountUp(v, true, 900 + d * 120)
  return (
    <div className="ph-stat" style={{ animationDelay: `${0.15 + d * 0.06}s` }}>
      <b>{prefix}{fmt(n)}{suffix}</b>
      <span>{l}</span>
    </div>
  )
}

/**
 * Путь клана по лигам КВ - трасса слева направо: четыре лиги по три ступени, полоса
 * заполняется до текущих кубков, флаг клана стоит на своём месте, до следующей
 * ступени - «+N». Сразу прокручена к флагу.
 */
function LeagueTrack({ trophies, li, c }: { trophies: number; li: number; c: C }) {
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const el = box.current?.querySelector('.ct-flag') as HTMLElement | null
    el?.scrollIntoView({ inline: 'center', block: 'nearest', behavior: 'smooth' })
  }, [])
  const tiers = [0, 1, 2, 3]
  // Позиция внутри лиги: ступени I, II, III на 0%, 33%, 66%; конец лиги - начало следующей
  const posIn = (t: number) => {
    const start = LEAGUE_AT[t * 3], end = LEAGUE_AT[t * 3 + 3] ?? LEAGUE_AT[t * 3 + 2] + 1500
    if (trophies <= start) return 0
    if (trophies >= end) return 100
    const steps = [LEAGUE_AT[t * 3], LEAGUE_AT[t * 3 + 1], LEAGUE_AT[t * 3 + 2], end]
    const k = steps.findIndex((v, i) => trophies >= v && trophies < steps[i + 1])
    return (k + (trophies - steps[k]) / (steps[k + 1] - steps[k])) * 33.33
  }
  const curTier = Math.floor(li / 3)
  const nextAt = LEAGUE_AT[li + 1]
  return (
    <div className="ct-wrap">
      <div className="ct-head"><span>{c.leaguePath}</span>{nextAt && <span>{c.toNext.replace('{league}', leagueTitle(li + 1, c))}: +{fmt(nextAt - trophies)}</span>}</div>
      <div className="ct-scroll" ref={box}>
        <div className="ct-track">
          {tiers.map(t => {
            const fill = posIn(t)
            return (
              <div key={t} className={`ct-tier ct-t${t}`}>
                <span className="ct-tier-name"><ClanLeagueEmblem i={t * 3 + Math.min(2, Math.max(0, li - t * 3))} size={20} dim={t > curTier} /> {c.leagues[t]}</span>
                <div className="ct-rail">
                  <span className="ct-fill" style={{ width: `${fill}%` }} />
                  {[0, 1, 2].map(k => {
                    const i = t * 3 + k
                    return (
                      <span key={k} className={`ct-notch ${i <= li ? 'on' : ''}`} style={{ left: `${k * 33.33 + 3}%` }}>
                        {ROMAN[k]}<small>{fmt(LEAGUE_AT[i])}</small>
                      </span>
                    )
                  })}
                  {t === curTier && <span className="ct-flag" style={{ left: `${Math.max(4, fill)}%` }}>🚩</span>}
                </div>
              </div>
            )
          })}
        </div>
      </div>
    </div>
  )
}
