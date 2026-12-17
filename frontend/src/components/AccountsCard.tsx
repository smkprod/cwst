import { useEffect, useState } from 'react'
import { api, ApiError } from '../lib/api'
import { useT } from '../lib/i18n'
import { haptic, hapticNotify } from '../lib/telegram'
import type { PlayerAccount } from '../types'
import { Icon } from './ui/Icon'

/**
 * Твинки в настройках: сохранённые аккаунты и переключение между ними. После
 * переключения приложение перезагружается - клан, статистика и бот уже на другом теге.
 */
export function AccountsCard() {
  const { t } = useT()
  const s = t.acc
  const [list, setList] = useState<PlayerAccount[] | null>(null)
  const [tag, setTag] = useState('')
  const [busy, setBusy] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  useEffect(() => { api.getAccounts().then(setList).catch(() => { /* не привязан - твинкам не к чему */ }) }, [])
  if (!list || list.length === 0) return null

  const fail = (e: unknown) => {
    hapticNotify('error')
    const code = e instanceof ApiError ? e.code : ''
    setError(code === 'player_not_found' ? s.errNotFound : code === 'accounts_limit' ? s.errLimit : s.errGeneric)
  }
  const add = () => {
    if (!tag.trim()) return
    setBusy('add'); setError(null)
    api.addAccount(tag.trim()).then(r => { setList(r); setTag(''); hapticNotify('success') }).catch(fail).finally(() => setBusy(null))
  }
  const switchTo = (a: PlayerAccount) => {
    setBusy(a.tag); setError(null)
    haptic('medium')
    api.switchAccount(a.tag).then(() => { hapticNotify('success'); window.location.reload() }).catch(e => { fail(e); setBusy(null) })
  }
  const remove = (a: PlayerAccount) => {
    setBusy(a.tag)
    api.removeAccount(a.tag).then(setList).catch(fail).finally(() => setBusy(null))
  }

  return (
    <div className="acc-box">
      <span className="more-setting-label acc-title"><Icon name="users" size={16} /> {s.title}</span>
      <p className="muted small acc-lead">{s.lead}</p>
      <ul className="acc-list">
        {list.map(a => (
          <li key={a.tag} className={a.active ? 'acc-on' : ''}>
            <span className="acc-name"><b>{a.name}</b><small>{a.tag}</small></span>
            {a.active ? <span className="acc-badge">{s.active}</span> : (
              <>
                <button className="btn-mini" disabled={busy !== null} onClick={() => switchTo(a)}>
                  {busy === a.tag ? s.switching : s.switch}
                </button>
                <button className="acc-x" aria-label={s.remove} disabled={busy !== null} onClick={() => remove(a)}><Icon name="x" size={14} /></button>
              </>
            )}
          </li>
        ))}
      </ul>
      <div className="acc-add">
        <input className="fun-input" value={tag} placeholder={s.addPh} onChange={e => setTag(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter') add() }} />
        <button className="btn-mini" disabled={busy !== null || !tag.trim()} onClick={add}>{s.add}</button>
      </div>
      {error && <p className="fun-error">{error}</p>}
    </div>
  )
}
