import { useEffect, useMemo, useRef } from 'react'
import { useT } from '../lib/i18n'
import type { PlayerLadder } from '../types'
import { Icon } from './ui/Icon'

type P = ReturnType<typeof useT>['t']['prof']
const fmt = (n: number) => Math.round(n).toLocaleString('ru-RU').replace(/,/g, ' ')
export const TOP_LEAGUE = 10

/** Оформление профиля по рангу: чем выше игрок, тем наряднее шапка. */
export type Tier = 'base' | 'champion' | 'ultimate' | 'top1000' | 'top100' | 'top10'
export function tierOf(l: PlayerLadder | null): Tier {
  if (!l) return 'base'
  if (l.rank && l.rank <= 10) return 'top10'
  if (l.rank && l.rank <= 100) return 'top100'
  if (l.rank && l.rank <= 1000) return 'top1000'
  if (l.league >= TOP_LEAGUE) return 'ultimate'
  if (l.league >= 7) return 'champion'
  return 'base'
}

export function leagueName(n: number, s: P) { return s.leagues[Math.min(Math.max(n, 1), TOP_LEAGUE) - 1] }

/** Цвета эмблем: претенденты - сталь, мастера - аметист, чемпионы - золото и огонь, абсолют - радуга. */
const LEAGUE_COLORS: [string, string, string][] = [
  ['#c7d2e0', '#6f7f99', '#e9f0fa'], ['#c7d2e0', '#6f7f99', '#e9f0fa'], ['#c7d2e0', '#6f7f99', '#e9f0fa'],
  ['#c39bff', '#6b2fd6', '#efe2ff'], ['#c39bff', '#6b2fd6', '#efe2ff'], ['#c39bff', '#6b2fd6', '#efe2ff'],
  ['#ffd36b', '#d1840f', '#fff3c4'], ['#ff8a6b', '#c0263a', '#ffe0d6'], ['#7cc8ff', '#2340b8', '#e0f1ff'], ['#ffe08a', '#b14cff', '#ffffff'],
]
const ROMAN = ['I', 'II', 'III']

/** Эмблема лиги Пути легенд: щит с огранкой, номер ступени или корона чемпиона. */
export function LeagueEmblem({ n, size = 56, dim = false }: { n: number; size?: number; dim?: boolean }) {
  const [a, b, c] = LEAGUE_COLORS[Math.min(Math.max(n, 1), TOP_LEAGUE) - 1]
  const id = `lg${n}${dim ? 'd' : ''}`
  const crown = n >= 7
  return (
    <svg className={`lg-emblem ${n >= TOP_LEAGUE ? 'lg-ultimate' : ''} ${dim ? 'lg-dim' : ''}`} width={size} height={size * 1.12} viewBox="0 0 100 112" aria-hidden="true">
      <defs>
        <linearGradient id={`${id}f`} x1="0" y1="0" x2="0" y2="1"><stop offset="0" stopColor={a} /><stop offset="1" stopColor={b} /></linearGradient>
        <linearGradient id={`${id}r`} x1="0" y1="0" x2="1" y2="1">
          {n >= TOP_LEAGUE
            ? <><stop offset="0" stopColor="#ffd36b" /><stop offset=".35" stopColor="#ff5a9e" /><stop offset=".7" stopColor="#7c8bff" /><stop offset="1" stopColor="#4be0c8" /></>
            : <><stop offset="0" stopColor={c} /><stop offset="1" stopColor={b} /></>}
        </linearGradient>
      </defs>
      <path d="M50 4 92 20v34c0 26-18 44-42 54C26 98 8 80 8 54V20Z" fill={`url(#${id}r)`} />
      <path d="M50 12 84 25v29c0 21-14 36-34 45C30 90 16 75 16 54V25Z" fill={`url(#${id}f)`} />
      <path d="M50 12 84 25v12L50 26 16 37V25Z" fill="#fff" opacity=".22" />
      {crown
        ? <path d="M30 66 26 44l12 9 12-16 12 16 12-9-4 22Z" fill="#fff" opacity=".95" stroke="rgba(0,0,0,.25)" strokeWidth="2" />
        : <text x="50" y="70" textAnchor="middle" fontSize="30" fontWeight="900" fill="#fff" stroke="rgba(0,0,0,.25)" strokeWidth="1.5"
            fontFamily="system-ui, sans-serif">{ROMAN[(n - 1) % 3]}</text>}
    </svg>
  )
}

export type RoadNode = { key: string; title: string; sub?: string; done: boolean; need?: string | null; emblem: (state: { here: boolean; next: boolean }) => React.ReactNode }

/** Узлы пути: 10 лиг, а в высшей лиге - ещё места в мире до топ-1. */
function buildNodes(l: PlayerLadder, s: P): RoadNode[] {
  const nodes: RoadNode[] = Array.from({ length: TOP_LEAGUE }, (_, i) => i + 1).map(n => ({
    key: `l${n}`, title: leagueName(n, s), done: n <= l.league,
    emblem: ({ here, next }) => <LeagueEmblem n={n} size={here ? 62 : 48} dim={n > l.league && !next} />,
  }))
  for (const st of [...l.steps].sort((a, b) => b.rank - a.rank))
    nodes.push({ key: `r${st.rank}`, title: st.rank === 1 ? s.top1 : s.topN.replace('{n}', fmt(st.rank)),
      sub: `${fmt(st.rating)} ${s.ratingShort}`, done: st.reached,
      need: l.league >= TOP_LEAGUE && st.need ? `+${fmt(st.need)} ${s.ratingShort}` : null,
      emblem: () => <span className={`pr-globe ${st.reached ? 'pr-globe-on' : ''}`}>{st.rank === 1 ? '👑' : <><Icon name="globe" size={18} /><b>{st.rank}</b></>}</span> })
  return nodes
}

const ROW = 104

/** Путь легенд дорогой: снизу первая лига, вверху - топ-1 мира. */
export function PolRoad({ ladder, avatar, s }: { ladder: PlayerLadder; avatar: string | null; s: P }) {
  const nodes = useMemo(() => buildNodes(ladder, s), [ladder, s])
  return <Road nodes={nodes} avatar={avatar} startText={s.climbStart} />
}

/** Дорога-зигзаг: пройденное светится, игрок стоит на своём месте, следующая точка пульсирует. */
export function Road({ nodes, avatar, startText, marker }: { nodes: RoadNode[]; avatar: string | null; startText: string; marker?: React.ReactNode }) {
  const current = nodes.reduce((acc, n, i) => (n.done ? i : acc), -1)
  const height = nodes.length * ROW + 40
  const pts = nodes.map((_, i) => ({ x: 50 + Math.sin(i * 1.15) * 30, y: height - 40 - i * ROW }))
  const curve = (upto: number) => pts.slice(0, upto + 1).reduce((acc, p, i, arr) => {
    if (i === 0) return `M ${p.x} ${p.y}`
    const q = arr[i - 1]
    const my = (q.y + p.y) / 2
    return `${acc} C ${q.x} ${my}, ${p.x} ${my}, ${p.x} ${p.y}`
  }, '')
  const d = curve(pts.length - 1)
  // Пройденная часть - отдельной линией до своего узла: штрихи с non-scaling-stroke считаются в пикселях
  const done = current > 0 ? curve(current) : null
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const el = box.current?.querySelector('.pr-here') as HTMLElement | null
    el?.scrollIntoView({ block: 'center', behavior: 'smooth' })
  }, [])
  const me = marker ?? (avatar ? <img src={`/av/${avatar}.webp`} alt="" /> : <Icon name="user" size={16} />)

  return (
    <div className="pr-road" ref={box} style={{ height }}>
      <svg className="pr-svg" viewBox={`0 0 100 ${height}`} preserveAspectRatio="none" width="100%" height={height} aria-hidden="true">
        <defs>
          <linearGradient id="prGold" x1="0" y1="1" x2="0" y2="0">
            <stop offset="0" stopColor="#ffd36b" /><stop offset=".6" stopColor="#ff9a3d" /><stop offset="1" stopColor="#ff5a9e" />
          </linearGradient>
        </defs>
        <path d={d} className="pr-base" vectorEffect="non-scaling-stroke" />
        {done && <path d={done} className="pr-glow" vectorEffect="non-scaling-stroke" />}
      </svg>
      {nodes.map((n, i) => {
        const here = i === current
        const next = i === current + 1
        return (
          <div key={n.key} className={`pr-node ${n.done ? 'pr-done' : ''} ${here ? 'pr-here' : ''} ${next ? 'pr-next' : ''}`}
            style={{ left: `${pts[i].x}%`, top: pts[i].y, animationDelay: `${0.04 * i}s` }}>
            {n.emblem({ here, next })}
            {here && <span className="pr-me">{me}</span>}
            <span className={`pr-label ${pts[i].x > 50 ? 'pr-label-l' : 'pr-label-r'}`}>
              <b>{n.title}</b>
              {n.sub && <small>{n.sub}</small>}
              {next && n.need && <em>{n.need}</em>}
            </span>
          </div>
        )
      })}
      {current < 0 && <div className="pr-start">{startText}</div>}
    </div>
  )
}

/** Мини-путь в карточке профиля: все лиги в ряд, пройденные горят. */
export function PolStrip({ ladder }: { ladder: PlayerLadder }) {
  return (
    <div className="pr-strip">
      {Array.from({ length: TOP_LEAGUE }, (_, i) => i + 1).map(n => (
        <span key={n} className={`pr-strip-item ${n <= ladder.league ? 'on' : ''} ${n === ladder.league ? 'cur' : ''}`} style={{ animationDelay: `${n * 0.05}s` }}>
          <LeagueEmblem n={n} size={n === ladder.league ? 30 : 22} dim={n > ladder.league} />
        </span>
      ))}
    </div>
  )
}
