import { useEffect, useState } from 'react'
import { api, ApiError } from '../lib/api'
import { useT } from '../lib/i18n'
import { haptic, hapticNotify } from '../lib/telegram'
import { PlayerAvatar } from '../lib/sponsorMarks'
import type { ClanChallengeStatus } from '../types'
import { Icon } from './ui/Icon'

const CHANGED = 'cwst:clan-challenge'
const fmt = (n: number) => n.toLocaleString('ru-RU').replace(/,/g, ' ')

/** Сколько осталось: «5 ч 20 мин» / «2 дн 4 ч». */
function left(endUtc: string, s: ReturnType<typeof useT>['t']['cch']) {
  const ms = Math.max(0, Date.parse(endUtc) - Date.now())
  const h = Math.floor(ms / 3_600_000), m = Math.floor((ms % 3_600_000) / 60_000)
  return h >= 24 ? s.leftDays.replace('{d}', String(Math.floor(h / 24))).replace('{h}', String(h % 24))
    : s.leftHours.replace('{h}', String(h)).replace('{m}', String(m))
}

/**
 * Челлендж клана на экране войны: таблица гонки или прогресс общей цели. Видят все;
 * глава может отменить. Нет челленджа - карточки нет.
 */
export function ClanChallengeCard({ canManage }: { canManage: boolean }) {
  const { t } = useT()
  const s = t.cch
  const [c, setC] = useState<ClanChallengeStatus | null>(null)
  const load = () => api.getClanChallenge().then(r => setC(r ?? null)).catch(() => { /* нет - и не надо */ })
  useEffect(() => {
    load()
    const on = () => load()
    window.addEventListener(CHANGED, on)
    return () => window.removeEventListener(CHANGED, on)
  }, [])
  if (!c) return null

  const done = c.status === 'done'
  const pct = c.type === 'goal' && c.goal > 0 ? Math.min(100, Math.round((100 * c.total) / c.goal)) : 0
  const cancel = () => {
    if (!window.confirm(s.cancelConfirm)) return
    haptic('medium')
    api.cancelClanChallenge().then(() => setC(null)).catch(() => hapticNotify('error'))
  }

  return (
    <section className={`card cch-card fade-in ${done ? 'cch-done' : ''}`}>
      <div className="cch-head">
        <span className="cch-pill">{done ? s.finished : s.live}</span>
        <span className="cch-time"><Icon name="clock" size={13} /> {done ? s.ended : left(c.endUtc, s)}</span>
      </div>
      <h3 className="cch-title">{c.type === 'goal' ? s.goalTitle.replace('{n}', fmt(c.goal)) : s.raceTitle}</h3>
      <p className="cch-sub">{c.type === 'goal' ? s.goalRules : s.raceRules}{c.prize && <> · 🎁 <b>{c.prize}</b></>}</p>

      {c.type === 'goal' && (
        <div className="cch-goal">
          <div className="cch-bar"><i style={{ width: `${pct}%` }} /></div>
          <span><b>{fmt(c.total)}</b> / {fmt(c.goal)} · {pct}%</span>
        </div>
      )}

      {c.leaders.length > 0 ? (
        <ol className="cch-top">
          {c.leaders.slice(0, 5).map((l, i) => (
            <li key={l.tag} className={i === 0 ? 'cch-first' : ''}>
              <span className="cch-place">{i + 1}</span>
              <PlayerAvatar k={l.avatar} />
              <span className="cch-name">{l.name}</span>
              <b>+{fmt(l.gain)}</b>
            </li>
          ))}
        </ol>
      ) : <p className="muted small">{s.noneYet}</p>}
      <p className="muted small cch-foot">{s.by.replace('{name}', c.byName)} · {s.players.replace('{n}', String(c.players))}</p>
      {canManage && !done && <button className="cch-cancel" onClick={cancel}>{s.cancel}</button>}
    </section>
  )
}

/** Запуск челленджа главой: вид, срок, цель, приз. */
export function ClanChallengeSheet({ onClose }: { onClose: () => void }) {
  const { t } = useT()
  const s = t.cch
  const [type, setType] = useState<'race' | 'goal'>('race')
  const [hours, setHours] = useState(24)
  const [goal, setGoal] = useState(30000)
  const [prize, setPrize] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const start = () => {
    setBusy(true); setError(null)
    haptic('medium')
    api.startClanChallenge(type, hours, type === 'goal' ? goal : 0, prize.trim())
      .then(() => { hapticNotify('success'); window.dispatchEvent(new Event(CHANGED)); onClose() })
      .catch(e => {
        const code = e instanceof ApiError ? e.code : ''
        setError(code === 'already_active' ? s.errActive : code === 'no_war' ? s.errNoWar : code === 'not_leader' ? t.fun.errLeader : t.fun.errGeneric)
      })
      .finally(() => setBusy(false))
  }

  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal-sheet fade-up fun-sheet" onClick={e => e.stopPropagation()} role="dialog" aria-modal="true">
        <div className="modal-grip" />
        <div className="modal-head">
          <div className="modal-title-wrap"><h3 className="modal-name">🏁 {s.create}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={t.fun.close}><Icon name="x" size={16} /></button>
        </div>
        <span className="fun-label">{s.kind}</span>
        <div className="fun-kinds">
          <button className={`fun-kind ${type === 'race' ? 'fun-kind-on' : ''}`} onClick={() => setType('race')}>
            <span>🏆</span><span className="cch-kind-text"><b>{s.raceTitle}</b><small>{s.raceRules}</small></span>
          </button>
          <button className={`fun-kind ${type === 'goal' ? 'fun-kind-on' : ''}`} onClick={() => setType('goal')}>
            <span>🎯</span><span className="cch-kind-text"><b>{s.goalShort}</b><small>{s.goalRules}</small></span>
          </button>
        </div>
        {type === 'goal' && (
          <>
            <span className="fun-label">{s.goalLabel}</span>
            <div className="fun-chips">
              {[20000, 30000, 40000, 50000].map(g => (
                <button key={g} className={`fun-chip ${goal === g ? 'fun-chip-on' : ''}`} onClick={() => setGoal(g)}>{fmt(g)}</button>
              ))}
            </div>
            <input className="fun-input" type="number" inputMode="numeric" min={1000} max={1000000} value={goal}
              onChange={e => setGoal(Math.max(0, Number(e.target.value) || 0))} />
          </>
        )}
        <span className="fun-label">{s.duration}</span>
        <div className="fun-chips">
          {[24, 48, 72, 0].map(h => (
            <button key={h} className={`fun-chip ${hours === h ? 'fun-chip-on' : ''}`} onClick={() => setHours(h)}>
              {h === 0 ? s.weekEnd : s.hours.replace('{h}', String(h))}
            </button>
          ))}
        </div>
        <span className="fun-label">{t.fun.prize}</span>
        <input className="fun-input" value={prize} maxLength={80} placeholder={t.fun.prizePh} onChange={e => setPrize(e.target.value)} />
        <p className="muted small">{s.howItWorks}</p>
        {error && <p className="fun-error">{error}</p>}
        <button className="fun-go" onClick={start} disabled={busy || (type === 'goal' && goal < 1000)}>{busy ? t.fun.sending : s.start}</button>
      </div>
    </div>
  )
}
