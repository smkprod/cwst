import { useEffect, useMemo, useState } from 'react'
import { useT } from '../lib/i18n'
import { haptic } from '../lib/telegram'
import { useCountUp } from '../lib/anim'
import { PlayerAvatar } from '../lib/sponsorMarks'
import { usePlayerSheet } from '../lib/playerSheet'
import type { ClanStatus, PlayerStatus } from '../types'
import { LangSwitcher } from './LangSwitcher'
import { NudgeButton } from './NudgeButton'
import { Icon } from './ui/Icon'

export type WarSection = 'today' | 'race' | 'insights' | 'history'
const fmt = (n: number) => Math.round(n).toLocaleString('ru-RU').replace(/,/g, ' ')

/** Обратный отсчёт до конца дня войны: тикает раз в секунду. */
function useCountdown(endUtc: string) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => { const id = window.setInterval(() => setNow(Date.now()), 1000); return () => window.clearInterval(id) }, [])
  const ms = Math.max(0, Date.parse(endUtc) - now)
  const h = Math.floor(ms / 3_600_000), m = Math.floor((ms % 3_600_000) / 60_000), s = Math.floor((ms % 60_000) / 1000)
  return { ms, text: `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` }
}

function bgOf() {
  const d = new Date()
  return d.getMonth() === 11 || (d.getMonth() === 0 && d.getDate() <= 14) ? '/ny/scene.webp' : '/bg/kingdomFire.webp'
}

/**
 * Шапка войны: какой день, сколько осталось до конца (живой таймер), кольцо «колод
 * сыграно сегодня», место в гонке, медали дня и твои колоды.
 */
export function WarHero({ status, canManage, onOpenSettings }: { status: ClanStatus; canManage: boolean; onOpenSettings: () => void }) {
  const { t } = useT()
  const w = t.warPage
  const isWar = status.periodType !== 'training'
  const day = status.periodIndex >= 3 ? Math.min(4, status.periodIndex - 2) : null
  const left = useCountdown(status.dayEndsAtUtc)
  const used = status.stats.totalDecksUsedToday
  const max = Math.max(1, status.stats.maxDecksToday)
  const pct = Math.min(100, Math.round((100 * used) / max))
  const ring = useCountUp(pct, true, 1200)
  const us = status.race.find(r => r.isOurClan)
  const me = status.myPlayerTag ? status.players.find(p => p.playerTag.toUpperCase() === status.myPlayerTag!.toUpperCase()) : null
  const urgent = isWar && left.ms > 0 && left.ms < 3 * 3_600_000

  const R = 46, C = 2 * Math.PI * R
  return (
    <section className={`wp-hero ${urgent ? 'wp-urgent' : ''}`}>
      <div className="ph-bg" style={{ backgroundImage: `url(${bgOf()})` }} />
      <div className="ph-veil" />
      <div className="wp-top">
        <h1 className="wp-clan">{status.clanName}</h1>
        <div className="war-header-actions">
          {canManage && <button className="cl-icon-btn" onClick={onOpenSettings} aria-label={t.notif.title}><Icon name="gear" size={18} /></button>}
          <LangSwitcher />
        </div>
      </div>
      <div className="wp-meta">
        <span className={`wp-badge ${isWar ? 'wp-badge-war' : ''}`}>
          {status.periodType === 'colosseum' ? '🏛 ' : isWar ? '⚔️ ' : '🛡 '}{t.period[status.periodType]}{isWar && day ? ` · ${w.day} ${day}/4` : ''}
        </span>
        {isWar && left.ms > 0 && <span className="wp-timer"><Icon name="clock" size={14} /> {left.text}</span>}
      </div>

      <div className="wp-main">
        <div className="wp-ring">
          <svg viewBox="0 0 110 110" width="118" height="118" aria-hidden="true">
            <defs><linearGradient id="wpRing" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stopColor="#ffd36b" /><stop offset="1" stopColor="#ff5a6e" /></linearGradient></defs>
            <circle cx="55" cy="55" r={R} className="wp-ring-bg" />
            <circle cx="55" cy="55" r={R} className="wp-ring-fg" strokeDasharray={C} strokeDashoffset={C * (1 - ring / 100)} />
          </svg>
          <span className="wp-ring-in"><b>{Math.round(ring)}%</b><small>{w.decks}</small><small>{used}/{max}</small></span>
        </div>
        <div className="wp-facts">
          {isWar && us && (
            <div className={`wp-fact wp-place wp-place-${us.position}`}>
              <b>#{us.position}</b><span>{w.racePlace.replace('{n}', String(status.race.length))}</span>
            </div>
          )}
          <div className="wp-fact"><b>{fmt(isWar && us ? (us.isColosseum ? us.fame : us.todayFame) : status.stats.totalFame)}</b>
            <span>{isWar && us && !us.isColosseum ? w.medalsToday : w.medalsWeek}</span></div>
          <div className="wp-fact"><b>{status.stats.playersPlayed}/{status.players.length}</b><span>{w.done44}</span></div>
        </div>
      </div>

      {isWar && me && (
        <div className={`wp-me ${me.decksUsedToday >= 4 ? 'wp-me-done' : ''}`}>
          <PlayerAvatar k={me.avatarKey} size={26} />
          <span>{me.decksUsedToday >= 4 ? w.meDone : w.meLeft.replace('{n}', String(4 - me.decksUsedToday))}</span>
          <span className="wp-dots">{[0, 1, 2, 3].map(i => <i key={i} className={i < me.decksUsedToday ? 'on' : ''} />)}</span>
        </div>
      )}
    </section>
  )
}

/** Вкладки страницы войны: всё по полочкам, а не одной бесконечной лентой. */
export function WarTabs({ value, onChange, notDone }: { value: WarSection; onChange: (v: WarSection) => void; notDone: number }) {
  const { t } = useT()
  const w = t.warPage
  const items: { id: WarSection; icon: string; label: string }[] = [
    { id: 'today', icon: '🔥', label: w.tabToday }, { id: 'race', icon: '🏁', label: w.tabRace },
    { id: 'insights', icon: '📊', label: w.tabInsights }, { id: 'history', icon: '📜', label: w.tabHistory },
  ]
  return (
    <div className="wp-tabs" role="tablist">
      {items.map(x => (
        <button key={x.id} role="tab" aria-selected={value === x.id} className={`wp-tab ${value === x.id ? 'wp-tab-on' : ''}`}
          onClick={() => { haptic('light'); onChange(x.id) }}>
          <span>{x.icon}</span>{x.label}
          {x.id === 'today' && notDone > 0 && <em>{notDone}</em>}
        </button>
      ))}
    </div>
  )
}

/** Кто ещё не доиграл сегодня: аватарки с остатком колод, глава тут же может пнуть. */
export function NotFinishedCard({ status, canManage }: { status: ClanStatus; canManage: boolean }) {
  const { t } = useT()
  const w = t.warPage
  const openSheet = usePlayerSheet()
  const list = useMemo(() => status.players
    .filter(p => p.decksUsedToday < 4)
    .sort((a, b) => a.decksUsedToday - b.decksUsedToday || b.fame - a.fame), [status.players])
  if (status.periodType === 'training') return null
  if (list.length === 0) {
    return <section className="card wp-allgood fade-up"><span>🎉</span><b>{w.allDone}</b></section>
  }
  const decksLeft = list.reduce((n, p) => n + (4 - p.decksUsedToday), 0)
  return (
    <section className="card wp-nf fade-up">
      <div className="bd-head">
        <span className="bd-title"><span className="bd-title-ico">⏳</span> {w.notDone}</span>
        <span className="wp-nf-count">{list.length} · {w.decksLeft.replace('{n}', String(decksLeft))}</span>
      </div>
      <div className="wp-nf-grid">
        {list.map((p, i) => <NotDoneChip key={p.playerTag} p={p} i={i} onOpen={() => openSheet(p.playerTag)} />)}
      </div>
      {canManage && <div className="wp-nf-nudge"><NudgeButton notPlayedCount={list.length} /></div>}
    </section>
  )
}

function NotDoneChip({ p, i, onOpen }: { p: PlayerStatus; i: number; onOpen: () => void }) {
  const left = 4 - p.decksUsedToday
  return (
    <button className={`wp-chip wp-chip-${left}`} style={{ animationDelay: `${Math.min(i, 20) * 0.03}s` }} onClick={() => { haptic('light'); onOpen() }}>
      <span className="wp-chip-av">{p.avatarKey ? <PlayerAvatar k={p.avatarKey} size={30} /> : <span className="wp-chip-ini">{p.name.slice(0, 1).toUpperCase()}</span>}</span>
      <span className="wp-chip-name">{p.name}</span>
      <span className="wp-chip-left">{p.decksUsedToday}/4</span>
    </button>
  )
}

