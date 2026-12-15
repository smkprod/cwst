import { useEffect, useMemo, useRef, useState } from 'react'
import { api, ApiError } from '../lib/api'
import { useT } from '../lib/i18n'
import { haptic, hapticNotify } from '../lib/telegram'
import { AWARD_EMOJI, AWARD_KINDS, PlayerAvatar } from '../lib/sponsorMarks'
import type { ClanFun, LinkedPlayer, PlayerStatus, WheelResult } from '../types'
import { SectionHead } from './ui/Section'
import { Icon } from './ui/Icon'
import { ClanChallengeSheet } from './ClanChallenge'

const AVATARS = ['king', 'barbarian', 'archer', 'pekka', 'skeleton', 'goblin', 'golem', 'ewiz', 'hog', 'babydragon', 'witch', 'minipekka']

/**
 * «Развлечения клана» для главы и соруководителей: колесо удачи и награды игрокам.
 * Результат уходит в чат клана картинкой с упоминанием героя.
 */
export function ClanFunCard({ players }: { players: PlayerStatus[] }) {
  const { t } = useT()
  const s = t.fun
  const [fun, setFun] = useState<ClanFun | null>(null)
  const [open, setOpen] = useState<'wheel' | 'award' | 'challenge' | null>(null)
  const reload = () => api.getClanFun().then(setFun).catch(() => { /* без истории - тоже можно крутить */ })
  useEffect(() => { reload() }, [])

  return (
    <section className="card fun-card fade-in">
      <SectionHead icon="sparkles" tone="violet" title={s.title} />
      <p className="muted small fun-lead">{s.lead}</p>
      <div className="fun-actions">
        <button className="fun-btn fun-btn-wheel" onClick={() => { haptic('light'); setOpen('wheel') }}>
          <span className="fun-btn-emoji">🎡</span><b>{s.wheel}</b><small>{s.wheelHint}</small>
        </button>
        <button className="fun-btn fun-btn-award" onClick={() => { haptic('light'); setOpen('award') }}>
          <span className="fun-btn-emoji">🏅</span><b>{s.award}</b><small>{s.awardHint}</small>
        </button>
        <button className="fun-btn fun-btn-challenge" onClick={() => { haptic('light'); setOpen('challenge') }}>
          <span className="fun-btn-emoji">🏁</span><b>{t.cch.create}</b><small>{t.cch.createHint}</small>
        </button>
      </div>
      <p className="muted small fun-cmds">{s.chatCmds}</p>
      {fun && fun.events.length > 0 && (
        <ul className="fun-log">
          {fun.events.slice(0, 4).map((e, i) => (
            <li key={i}>
              <span>{e.type === 'wheel' ? '🎡' : AWARD_EMOJI[e.kind] ?? '🏅'}</span>
              <b>{e.playerName}</b>
              <em>{e.type === 'wheel' ? (e.note ?? s.wheel) : s.kinds[e.kind as keyof typeof s.kinds] ?? e.kind}</em>
            </li>
          ))}
        </ul>
      )}
      {fun && <p className="muted small fun-left">{s.leftToday.replace('{n}', String(fun.leftToday))}</p>}
      {open === 'wheel' && <WheelSheet onClose={() => { setOpen(null); reload() }} />}
      {open === 'award' && <AwardSheet players={players} onClose={() => { setOpen(null); reload() }} />}
      {open === 'challenge' && <ClanChallengeSheet onClose={() => setOpen(null)} />}
    </section>
  )
}

function errorText(e: unknown, s: ReturnType<typeof useT>['t']['fun']) {
  const code = e instanceof ApiError ? e.code : ''
  return code === 'fun_limit' ? s.errLimit : code === 'empty_pool' ? s.errEmpty : code === 'not_leader' ? s.errLeader : s.errGeneric
}

function Sheet({ title, onClose, children }: { title: string; onClose: () => void; children: React.ReactNode }) {
  const { t } = useT()
  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="modal-sheet fade-up fun-sheet" onClick={e => e.stopPropagation()} role="dialog" aria-modal="true">
        <div className="modal-grip" />
        <div className="modal-head">
          <div className="modal-title-wrap"><h3 className="modal-name">{title}</h3></div>
          <button className="modal-close" onClick={onClose} aria-label={t.fun.close}><Icon name="x" size={16} /></button>
        </div>
        {children}
      </div>
    </div>
  )
}

/** Колесо: имена мелькают всё медленнее и останавливаются на победителе. */
function WheelSheet({ onClose }: { onClose: () => void }) {
  const { t } = useT()
  const s = t.fun
  const [pool, setPool] = useState('played')
  const [prize, setPrize] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [shown, setShown] = useState<string | null>(null)
  const [result, setResult] = useState<WheelResult | null>(null)
  const timer = useRef<number | null>(null)
  useEffect(() => () => { if (timer.current) window.clearTimeout(timer.current) }, [])

  const spin = () => {
    setBusy(true); setError(null); setResult(null)
    haptic('medium')
    api.spinWheel(pool, prize.trim())
      .then(r => {
        const names = r.names.length > 0 ? r.names : [r.name]
        let step = 0
        const total = 26
        const tick = () => {
          step++
          setShown(step >= total ? r.name : names[step % names.length])
          haptic('light')
          if (step >= total) { setResult(r); setBusy(false); hapticNotify('success'); return }
          timer.current = window.setTimeout(tick, 40 + step * step * 0.55)
        }
        tick()
      })
      .catch(e => { setError(errorText(e, s)); setBusy(false) })
  }

  return (
    <Sheet title={`🎡 ${s.wheel}`} onClose={onClose}>
      <div className={`fun-wheel ${busy ? 'fun-wheel-spin' : ''} ${result ? 'fun-wheel-done' : ''}`}>
        {result?.avatar && <PlayerAvatar k={result.avatar} size={72} />}
        <span className="fun-wheel-name">{shown ?? '?'}</span>
        {result && <span className="fun-wheel-sub">{result.posted ? s.posted : s.notPosted}</span>}
      </div>
      {!result && (
        <>
          <span className="fun-label">{s.pool}</span>
          <div className="fun-chips">
            {(['played', 'all', 'linked'] as const).map(p => (
              <button key={p} className={`fun-chip ${pool === p ? 'fun-chip-on' : ''}`} onClick={() => setPool(p)} disabled={busy}>{s.pools[p]}</button>
            ))}
          </div>
          <span className="fun-label">{s.prize}</span>
          <input className="fun-input" value={prize} maxLength={80} placeholder={s.prizePh} onChange={e => setPrize(e.target.value)} disabled={busy} />
        </>
      )}
      {error && <p className="fun-error">{error}</p>}
      <button className="fun-go" onClick={result ? onClose : spin} disabled={busy}>
        {result ? s.done : busy ? s.spinning : s.spin}
      </button>
    </Sheet>
  )
}

function AwardSheet({ players, onClose }: { players: PlayerStatus[]; onClose: () => void }) {
  const { t } = useT()
  const s = t.fun
  const [query, setQuery] = useState('')
  const [tag, setTag] = useState<string | null>(null)
  const [kind, setKind] = useState('wall')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState<boolean | null>(null)

  const list = useMemo(() => {
    const q = query.trim().toLowerCase()
    return [...players].sort((a, b) => b.fame - a.fame).filter(p => !q || p.name.toLowerCase().includes(q)).slice(0, 30)
  }, [players, query])
  const picked = players.find(p => p.playerTag === tag)

  const give = () => {
    if (!tag) return
    setBusy(true); setError(null)
    haptic('medium')
    api.giveAward(tag, kind, note.trim())
      .then(r => { setDone(r.posted); hapticNotify('success') })
      .catch(e => setError(errorText(e, s)))
      .finally(() => setBusy(false))
  }

  if (done !== null && picked) {
    return (
      <Sheet title={`🏅 ${s.award}`} onClose={onClose}>
        <div className="fun-wheel fun-wheel-done">
          <PlayerAvatar k={picked.avatarKey} size={72} />
          <span className="fun-wheel-name">{AWARD_EMOJI[kind]} {picked.name}</span>
          <span className="fun-wheel-sub">{s.kinds[kind as keyof typeof s.kinds]} · {done ? s.posted : s.notPosted}</span>
        </div>
        <button className="fun-go" onClick={onClose}>{s.done}</button>
      </Sheet>
    )
  }

  return (
    <Sheet title={`🏅 ${s.award}`} onClose={onClose}>
      <span className="fun-label">{s.who}</span>
      {picked ? (
        <button className="fun-picked" onClick={() => setTag(null)}>
          <PlayerAvatar k={picked.avatarKey} /> <b>{picked.name}</b> <Icon name="x" size={14} />
        </button>
      ) : (
        <>
          <input className="fun-input" value={query} placeholder={s.searchPh} onChange={e => setQuery(e.target.value)} />
          <div className="fun-players">
            {list.map(p => (
              <button key={p.playerTag} onClick={() => { haptic('light'); setTag(p.playerTag) }}>
                <PlayerAvatar k={p.avatarKey} /> {p.name}
              </button>
            ))}
          </div>
        </>
      )}
      <span className="fun-label">{s.what}</span>
      <div className="fun-kinds">
        {AWARD_KINDS.map(k => (
          <button key={k} className={`fun-kind ${kind === k ? 'fun-kind-on' : ''}`} onClick={() => setKind(k)}>
            <span>{AWARD_EMOJI[k]}</span>{s.kinds[k as keyof typeof s.kinds]}
          </button>
        ))}
      </div>
      <span className="fun-label">{s.note}</span>
      <input className="fun-input" value={note} maxLength={80} placeholder={s.notePh} onChange={e => setNote(e.target.value)} />
      {error && <p className="fun-error">{error}</p>}
      <button className="fun-go" onClick={give} disabled={busy || !tag}>{busy ? s.sending : s.give}</button>
    </Sheet>
  )
}

/** Выбор аватара в профиле: персонаж виден в составе, рейтинге и на картинках бота. */
export function AvatarCard() {
  const { t } = useT()
  const s = t.fun
  const [me, setMe] = useState<LinkedPlayer | null>(null)
  const [saving, setSaving] = useState<string | null>(null)
  useEffect(() => { api.getMe().then(setMe).catch(() => { /* не привязан - выбирать нечего */ }) }, [])
  if (!me) return null

  const pick = (key: string) => {
    const next = me.avatarKey === key ? null : key
    setSaving(key)
    haptic('light')
    api.setAvatar(next)
      .then(r => { setMe({ ...me, avatarKey: r.avatarKey }); hapticNotify('success') })
      .catch(() => hapticNotify('error'))
      .finally(() => setSaving(null))
  }

  return (
    <section className="card av-card fade-in">
      <SectionHead icon="user" tone="blue" title={s.avatarTitle} />
      <p className="muted small fun-lead">{s.avatarLead}</p>
      <div className="av-grid">
        {AVATARS.map(k => (
          <button key={k} className={`av-pick ${me.avatarKey === k ? 'av-pick-on' : ''} ${saving === k ? 'av-pick-saving' : ''}`}
            onClick={() => pick(k)} aria-pressed={me.avatarKey === k}>
            <img src={`/av/${k}.webp`} alt="" />
            {me.avatarKey === k && <span className="av-check"><Icon name="check" size={14} /></span>}
          </button>
        ))}
      </div>
    </section>
  )
}
