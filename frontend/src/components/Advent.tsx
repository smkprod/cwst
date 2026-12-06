import { useEffect, useState } from 'react'
import { useT } from '../lib/i18n'
import { api } from '../lib/api'
import { haptic, hapticNotify, initData, startParam } from '../lib/telegram'
import { afterPromo, splashDone } from '../lib/promo'
import { adventChanged, artOf, loadAdvent, nyDate, onAdventChanged, OPEN_ADVENT, openAdvent } from '../lib/advent'
import type { AdventOpenResult, AdventStatus } from '../types'
import { Icon } from './ui/Icon'

/** Статус календаря, который сам обновляется после открытия окошка. */
function useAdvent() {
  const [data, setData] = useState<AdventStatus | null>(null)
  useEffect(() => {
    let alive = true
    const load = () => loadAdvent().then(d => { if (alive) setData(d) }).catch(() => { /* нет календаря - нет и баннера */ })
    load()
    const off = onAdventChanged(load)
    return () => { alive = false; off() }
  }, [])
  return data
}

type NyT = ReturnType<typeof useT>['t']['ny']
type Ms = AdventStatus['milestones'][number]

/** «ещё 3 до +2 дн. Плюса» или «ещё 3 до Clan Pro на 7 дн.». */
function giftText(s: NyT, m: Ms) {
  return m.proDays > 0 ? s.nextGiftPro.replace('{d}', String(m.proDays)) : s.nextGift.replace('{d}', String(m.plusDays))
}

/** Подарок вехи коротко: «+1 дн. Плюса», «+7 дн. Clan Pro». */
function MsGifts({ s, m }: { s: NyT; m: Ms }) {
  return (
    <>
      {m.plusDays > 0 && <i>+{m.plusDays} {s.plusDays}</i>}
      {m.proDays > 0 && <i className="ny-pro">+{m.proDays} {s.proDays}</i>}
    </>
  )
}

/** Следующая веха серии: сколько ещё окошек до подарка. */
function nextMilestone(d: AdventStatus) {
  return d.milestones.find(m => m.count > d.opened.length) ?? null
}

/**
 * Баннер на первом экране клана и в профиле: новогодняя сцена и окошко дня.
 * Вкладку «Ещё» открывают не все, а первый экран видит каждый.
 */
export function AdventBanner() {
  const { t } = useT()
  const s = t.ny
  const d = useAdvent()
  if (!d || !d.open) return null
  const todayOpen = d.opened.includes(d.today)
  const next = nextMilestone(d)
  return (
    <button className={`nyb fade-in${todayOpen ? '' : ' nyb-hot'}`} onClick={() => { haptic('light'); openAdvent() }}>
      <div className="nyb-body">
        <span className="ny-pill">{s.title}</span>
        <b className="nyb-title">{todayOpen ? s.bannerDone : s.bannerToday.replace('{n}', String(d.today))}</b>
        <span className="nyb-sub">
          {s.progress.replace('{n}', String(d.opened.length)).replace('{total}', String(d.total))}
          {next && <> · {giftText(s, next).replace('{n}', String(next.count - d.opened.length))}</>}
        </span>
      </div>
      <img className="nyb-art" src={todayOpen ? '/ny/skeletons.webp' : '/ny/prince.webp'} alt="" />
    </button>
  )
}

/**
 * Заставка: один раз за праздники, при открытии приложения без ссылки на раздел.
 * Идёт после анонса челленджа; окно «разрешить личку» ждёт её.
 */
export function AdventSplash() {
  const { t } = useT()
  const s = t.ny
  const [data, setData] = useState<AdventStatus | null>(null)

  useEffect(() => {
    if (!initData || startParam !== '') { afterPromo().then(splashDone); return }
    let alive = true
    afterPromo()
      .then(() => loadAdvent())
      .then(d => {
        if (!alive) return
        let seen = false
        try { seen = localStorage.getItem('cwst_ny_splash_2026') === '1' } catch { /* без памяти - покажем */ }
        if (!d.open || seen) { splashDone(); return }
        try { localStorage.setItem('cwst_ny_splash_2026', '1') } catch { /* пусть так */ }
        setData(d)
        haptic('medium')
      })
      .catch(() => splashDone())
    return () => { alive = false }
  }, [])

  if (!data) return null
  const close = () => { haptic('light'); setData(null); splashDone() }
  const go = () => { haptic('medium'); setData(null); splashDone(); openAdvent() }

  return (
    <div className="nys" role="dialog" aria-modal="true">
      <div className="nys-inner fade-up">
        <div className="nys-scene" style={{ backgroundImage: 'url(/ny/scene.webp)' }} />
        <span className="ny-pill">{s.until.replace('{date}', nyDate(new Date(Date.parse(data.endUtc) - 1).toISOString(), t.dateLocale))}</span>
        <h1 className="ny-title">{s.splashTitle}</h1>
        <p className="nys-text">{s.splashText.replace('{total}', String(data.total))}</p>
        <div className="nys-feats">
          {data.milestones.map(m => (
            <div key={m.count} className="nys-feat">
              <b>{m.count}</b>
              <span>{s.windows}</span>
              <MsGifts s={s} m={m} />
            </div>
          ))}
        </div>
        <button className="ny-cta" onClick={go}><Icon name="gift" size={20} /> {s.splashGo}</button>
        <button className="nys-later" onClick={close}>{s.later}</button>
        <img className="nys-golem" src="/ny/golem.webp" alt="" />
        <img className="nys-knight" src="/ny/knight.webp" alt="" />
      </div>
    </div>
  )
}

/** Сам календарь: окно поверх приложения, открывается баннером, заставкой и ссылкой startapp=advent. */
export function AdventHost() {
  const { t } = useT()
  const s = t.ny
  const [shown, setShown] = useState(startParam === 'advent')
  const [data, setData] = useState<AdventStatus | null>(null)
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<AdventOpenResult | null>(null)

  useEffect(() => {
    const go = () => setShown(true)
    window.addEventListener(OPEN_ADVENT, go)
    return () => window.removeEventListener(OPEN_ADVENT, go)
  }, [])
  useEffect(() => {
    if (!shown) return
    let alive = true
    loadAdvent(true).then(d => { if (alive) setData(d) }).catch(() => { if (alive) setShown(false) })
    return () => { alive = false }
  }, [shown])

  if (!shown) return null
  const close = () => { haptic('light'); setShown(false); setResult(null) }

  const openDoor = (day: number) => {
    if (!data || busy) return
    if (data.opened.includes(day)) { setResult({ isNew: false, day, openedCount: data.opened.length, rewardDays: null, rewardUntil: null, opened: data.opened, proDays: null, proUntil: null, proNeedsTag: false }); return }
    if (day !== data.today) { haptic('light'); return }
    setBusy(true)
    haptic('heavy')
    api.openAdvent(day)
      .then(r => {
        const next = { ...data, opened: r.opened, openersToday: data.openersToday + (r.isNew ? 1 : 0) }
        setData(next)
        adventChanged(next)
        setResult(r)
        hapticNotify('success')
      })
      .catch(() => haptic('light'))
      .finally(() => setBusy(false))
  }

  const next = data ? nextMilestone(data) : null
  return (
    <div className="nyh" role="dialog" aria-modal="true">
      <div className="nyh-top">
        <span className="ny-pill">{s.title}</span>
        <button className="nyh-close" onClick={close} aria-label={s.close}><Icon name="x" size={20} /></button>
      </div>
      <div className="nyh-scroll">
        <div className="nyh-hero" style={{ backgroundImage: 'url(/ny/scene.webp)' }}>
          <h1 className="ny-title">{s.calendarTitle}</h1>
          {data && <p>{s.progress.replace('{n}', String(data.opened.length)).replace('{total}', String(data.total))}
            {data.openersToday > 0 && <> · {s.openersToday.replace('{n}', String(data.openersToday))}</>}</p>}
        </div>
        {data && !data.open && <p className="nyh-note">{data.today === 0 && Date.now() < Date.parse(data.startUtc)
          ? s.soon.replace('{date}', nyDate(data.startUtc, t.dateLocale)) : s.ended}</p>}
        {data && (
          <div className="nyh-grid">
            {Array.from({ length: data.total }, (_, k) => k + 1).map(day => {
              const opened = data.opened.includes(day)
              const today = day === data.today
              const missed = !opened && data.today > 0 && day < data.today || !opened && !data.open && Date.now() > Date.parse(data.endUtc)
              const cls = opened ? 'ny-door-open' : today ? 'ny-door-today' : missed ? 'ny-door-missed' : 'ny-door-locked'
              return (
                <button key={day} className={`ny-door ${cls}`} onClick={() => openDoor(day)} disabled={busy && today}>
                  {opened ? <img src={artOf(day)} alt="" /> : <span className="ny-door-num">{day}</span>}
                  {!opened && !today && <Icon className="ny-door-ico" name={missed ? 'snowflake' : 'lock'} size={13} />}
                  {today && !opened && <span className="ny-door-tap">{s.tap}</span>}
                </button>
              )
            })}
          </div>
        )}
        {data && (
          <div className="nyh-rewards">
            <b>{s.rewardsTitle}</b>
            {data.milestones.map(m => (
              <div key={m.count} className={`nyh-ms${data.opened.length >= m.count ? ' nyh-ms-done' : ''}`}>
                <span>{s.milestone.replace('{n}', String(m.count))}</span>
                <span className="nyh-ms-gifts"><MsGifts s={s} m={m} /></span>
              </div>
            ))}
            <p>{next ? s.rule : s.allGifts}</p>
          </div>
        )}
      </div>

      {result && (
        <div className="nyr" onClick={() => setResult(null)}>
          <div className="nyr-card fade-up" onClick={e => e.stopPropagation()}>
            <span className="ny-pill">{s.window.replace('{n}', String(result.day))}</span>
            <img className="nyr-art" src={artOf(result.day)} alt="" />
            <b className="nyr-kicker">{s.predictionTitle}</b>
            <p className="nyr-text">{s.predictions[(result.day - 1) % s.predictions.length]}</p>
            {result.rewardDays && result.rewardUntil && (
              <div className="nyr-gift"><Icon name="gift" size={18} /> {s.reward.replace('{d}', String(result.rewardDays)).replace('{date}', nyDate(result.rewardUntil, t.dateLocale))}</div>
            )}
            {result.proDays && result.proUntil && (
              <div className="nyr-gift nyr-gift-pro"><Icon name="crown" size={18} /> {s.proReward.replace('{d}', String(result.proDays)).replace('{date}', nyDate(result.proUntil, t.dateLocale))}</div>
            )}
            {result.proNeedsTag && <p className="nyr-next">{s.proNeedsTag}</p>}
            {result.isNew && <p className="nyr-next">{s.comeBack}</p>}
            <button className="ny-cta" onClick={() => { haptic('light'); setResult(null) }}>{s.ok}</button>
          </div>
        </div>
      )}
    </div>
  )
}
