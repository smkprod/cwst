import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { api } from '../lib/api'
import { useT } from '../lib/i18n'
import { useCardArt } from '../lib/cardArt'
import { botAppLink, haptic, hapticNotify, shareToTelegram } from '../lib/telegram'
import type { Wrapped } from '../types'
import { Icon } from './ui/Icon'
import kingMe from '../assets/keepers/king-me.webp'
import kingFoe from '../assets/keepers/king-foe.webp'
import princess from '../assets/keepers/princess.webp'

/** Сколько длится слайд, пока его не перелистнули сами. */
const SLIDE_MS = 6500

/** Открыть сторис из любого места приложения. */
export const OPEN_WRAPPED = 'cwst:open-wrapped'
export const openWrapped = () => window.dispatchEvent(new Event(OPEN_WRAPPED))

/**
 * «Clanify Wrapped»: итоги года сторис на весь экран, как у Spotify. Слайд листается
 * сам, тап справа - дальше, слева - назад, удержание - пауза. Каждый слайд - своя
 * палитра, плывущие пятна фона и числа, которые «набегают» с нуля.
 */
export function WrappedHost() {
  const [open, setOpen] = useState(false)
  useEffect(() => {
    const on = () => setOpen(true)
    window.addEventListener(OPEN_WRAPPED, on)
    return () => window.removeEventListener(OPEN_WRAPPED, on)
  }, [])
  return open ? <WrappedStories onClose={() => setOpen(false)} /> : null
}

/** bg - арт Clash Royale за слайдом (из public/bg): медленно «наезжает», поверх - цветная дымка палитры. */
type Slide = { key: string; tone: string; bg: string; body: ReactNode; share?: string }

function WrappedStories({ onClose }: { onClose: () => void }) {
  const { t, lang } = useT()
  const s = t.wr
  const art = useCardArt()
  const [data, setData] = useState<Wrapped | null>(null)
  const [failed, setFailed] = useState(false)
  const [i, setI] = useState(0)
  const [paused, setPaused] = useState(false)
  const [progress, setProgress] = useState(0)
  const held = useRef<number | null>(null)

  useEffect(() => {
    const prev = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    api.getWrapped().then(setData).catch(() => setFailed(true))
    return () => { document.body.style.overflow = prev }
  }, [])

  const n = (x: number) => x.toLocaleString(lang === 'en' ? 'en-US' : 'ru-RU').replace(/,/g, ' ')
  // Иконка с сервера (каталог игры) надёжнее: каталог в приложении грузится отдельно и может не успеть
  const cardArt = (name?: string | null, icon?: string | null) => icon ?? (name ? art[name] : undefined)

  const slides = useMemo<Slide[]>(() => {
    if (!data) return []
    const d = data
    const list: Slide[] = []
    list.push({ key: 'intro', tone: 'violet', bg: 'kingdom', body: (
      <>
        {d.topCards.length > 0 && (
          <div className="wr-collage" aria-hidden="true">
            {d.topCards.map((c, k) => cardArt(c.name, c.iconUrl)
              ? <img key={c.id} className={`wr-collage-${k}`} src={cardArt(c.name, c.iconUrl)} alt="" onError={hideBroken} /> : null)}
          </div>
        )}
        <img className="wr-hero wr-hero-right wr-pop" src={kingMe} alt="" />
        <span className="wr-kicker wr-in">{s.introKicker.replace('{year}', String(d.year))}</span>
        <h1 className="wr-huge wr-in wr-d1">{s.introTitle}</h1>
        <p className="wr-lead wr-in wr-d2">{d.name}{d.clanName ? ` · ${d.clanName}` : ''}</p>
        <p className="wr-sub wr-in wr-d3">{s.introHint}</p>
      </>
    ) })
    if (d.weeks > 0) list.push({ key: 'war', tone: 'gold', bg: 'kingdomFire', body: (
      <>
        <span className="wr-kicker wr-in">{s.warKicker}</span>
        <Count className="wr-num wr-in wr-d1" to={d.fame} fmt={n} />
        <p className="wr-lead wr-in wr-d2">{s.warFame}</p>
        <div className="wr-chips wr-in wr-d3">
          <Chip v={n(d.weeks)} l={s.warWeeks} /><Chip v={n(d.decks)} l={s.warDecks} /><Chip v={String(Math.round(d.famePerDeck))} l={s.warPerDeck} />
        </div>
        {d.clansCount > 1 && <p className="wr-sub wr-in wr-d4">{s.warClans.replace('{n}', String(d.clansCount))}</p>}
      </>
    ) })
    if (d.bestWeek) list.push({ key: 'best', tone: 'fire', bg: 'lava', body: (
      <>
        <div className="wr-trophy wr-pop">🏆</div>
        <span className="wr-kicker wr-in">{s.bestKicker}</span>
        <Count className="wr-num wr-in wr-d1" to={d.bestWeek.fame} fmt={n} />
        <p className="wr-lead wr-in wr-d2">{s.bestText.replace('{season}', String(d.bestWeek.seasonId)).replace('{week}', String(d.bestWeek.sectionIndex + 1))}</p>
        <p className="wr-sub wr-in wr-d3">{d.bestWeek.fame >= 3600 ? s.bestPerfect : d.bestWeek.fame >= 3000 ? s.bestGreat : s.bestOk}</p>
      </>
    ) })
    if (d.perfectDays > 0 || d.mvpWeeks > 0) list.push({ key: 'perfect', tone: 'mint', bg: 'sky', body: (
      <>
        <span className="wr-kicker wr-in">{s.perfectKicker}</span>
        {d.perfectDays > 0 && <><Count className="wr-num wr-in wr-d1" to={d.perfectDays} fmt={n} /><p className="wr-lead wr-in wr-d2">{s.perfectDays}</p></>}
        <div className="wr-chips wr-in wr-d3">
          {d.mvpWeeks > 0 && <Chip v={`👑 ${d.mvpWeeks}`} l={s.mvpWeeks} />}
          {d.weekStreak > 1 && <Chip v={`🔥 ${d.weekStreak}`} l={s.weekStreak} />}
        </div>
      </>
    ) })
    if (d.battles > 0) list.push({ key: 'battles', tone: 'blue', bg: 'arena', body: (
      <>
        <span className="wr-kicker wr-in">{s.battlesKicker}</span>
        <Count className="wr-num wr-in wr-d1" to={d.battles} fmt={n} />
        <p className="wr-lead wr-in wr-d2">{s.battlesText}</p>
        <Ring pct={d.winRate} label={s.winRate} />
        <div className="wr-chips wr-in wr-d4">
          <Chip v={n(d.wins)} l={s.wins} /><Chip v={n(d.threeCrowns)} l={s.threeCrowns} /><Chip v={String(d.bestStreak)} l={s.bestStreak} />
        </div>
      </>
    ) })
    if (d.topCard) list.push({ key: 'card', tone: 'pink', bg: 'sunset', body: (
      <>
        <span className="wr-kicker wr-in">{s.cardKicker}</span>
        <div className="wr-card wr-pop">
          {cardArt(d.topCard.name, d.topCard.iconUrl) ? <img src={cardArt(d.topCard.name, d.topCard.iconUrl)} alt="" onError={hideBroken} /> : <span className="wr-card-ph">🃏</span>}
        </div>
        <h2 className="wr-title wr-in wr-d2">{d.topCard.name}</h2>
        <p className="wr-lead wr-in wr-d3">{s.cardText.replace('{n}', String(d.topCard.count))}</p>
        {d.topCards.length > 1 && (
          <div className="wr-mini wr-in wr-d4">
            {d.topCards.slice(1).map(c => cardArt(c.name, c.iconUrl) ? <img key={c.id} src={cardArt(c.name, c.iconUrl)} alt="" onError={hideBroken} /> : null)}
          </div>
        )}
      </>
    ) })
    if (d.nemesis) list.push({ key: 'nemesis', tone: 'blood', bg: 'night', body: (
      <>
        <img className="wr-hero wr-hero-right wr-pop" src={kingFoe} alt="" />
        <span className="wr-kicker wr-in">{s.nemesisKicker}</span>
        {d.nemesisIcon && <div className="wr-card wr-card-foe wr-pop"><img src={d.nemesisIcon} alt="" onError={hideBroken} /></div>}
        <h2 className="wr-title wr-big wr-in wr-d1">{d.nemesis}</h2>
        <p className="wr-lead wr-in wr-d2">{s.nemesisText.replace('{n}', String(d.nemesisLosses))}</p>
        <p className="wr-sub wr-in wr-d3">{s.nemesisHint}</p>
      </>
    ) })
    if (d.peakHour !== null) list.push({ key: 'hour', tone: d.peakHour < 6 || d.peakHour >= 22 ? 'night' : 'sun', bg: d.peakHour < 6 || d.peakHour >= 20 ? 'night' : 'kingdomSun', body: (
      <>
        <div className="wr-trophy wr-pop">{d.peakHour < 6 || d.peakHour >= 20 ? '🌙' : '☀️'}</div>
        <span className="wr-kicker wr-in">{s.hourKicker}</span>
        <p className="wr-num wr-in wr-d1">{String(d.peakHour).padStart(2, '0')}:00</p>
        <p className="wr-lead wr-in wr-d2">{d.peakHour < 6 ? s.hourNight : d.peakHour < 12 ? s.hourMorning : d.peakHour < 18 ? s.hourDay : s.hourEvening}</p>
      </>
    ) })
    if (d.clanName && d.clanFame > 0) list.push({ key: 'clan', tone: 'teal', bg: 'kingdom2', body: (
      <>
        <img className="wr-hero wr-hero-right wr-pop" src={princess} alt="" />
        <span className="wr-kicker wr-in">{s.clanKicker.replace('{clan}', d.clanName)}</span>
        <Count className="wr-num wr-in wr-d1" to={d.clanFame} fmt={n} />
        <p className="wr-lead wr-in wr-d2">{s.clanFame.replace('{weeks}', String(d.clanWeeks))}</p>
        {d.clanTop.length > 0 && (
          <ol className="wr-podium wr-in wr-d3">
            {d.clanTop.map((m, k) => <li key={k}><b>{['🥇', '🥈', '🥉'][k]} {m.name}</b><span>{n(m.fame)}</span></li>)}
          </ol>
        )}
        {d.clanRank !== null && <p className="wr-sub wr-in wr-d4">{s.clanRank.replace('{rank}', String(d.clanRank)).replace('{of}', String(d.clanSize))}</p>}
      </>
    ) })
    if (d.famePercentile !== null) list.push({ key: 'top', tone: 'gold', bg: 'kingdomSun', body: (
      <>
        <div className="wr-trophy wr-pop">👑</div>
        <span className="wr-kicker wr-in">{s.topKicker}</span>
        <p className="wr-num wr-in wr-d1">{s.topValue.replace('{p}', String(d.famePercentile))}</p>
        <p className="wr-lead wr-in wr-d2">{s.topText.replace('{n}', String(d.players))}</p>
      </>
    ) })
    const kind = s.kinds[d.kind as keyof typeof s.kinds] ?? s.kinds.rising
    list.push({ key: 'final', tone: 'rainbow', bg: 'sunset', body: (
      <>
        <Confetti />
        <span className="wr-kicker wr-in">{s.finalKicker.replace('{year}', String(d.year))}</span>
        <div className="wr-badge wr-pop">{kind.emoji}</div>
        <h2 className="wr-title wr-big wr-in wr-d2">{kind.title}</h2>
        <p className="wr-lead wr-in wr-d3">{kind.text}</p>
        <button className="wr-share wr-in wr-d4" onClick={e => {
          e.stopPropagation()
          haptic('medium')
          const link = botAppLink('wrapped')
          shareToTelegram(s.shareText.replace('{kind}', kind.title).replace('{fame}', n(d.fame)), link || undefined)
        }}>
          <Icon name="share" size={17} /> {s.share}
        </button>
      </>
    ) })
    // Чем поделиться с каждого слайда: его главная цифра одной строкой
    const what: Record<string, string> = {
      intro: s.introTitle,
      war: `${n(d.fame)} ${s.warFame}`,
      best: d.bestWeek ? `${s.bestKicker}: ${n(d.bestWeek.fame)}` : '',
      perfect: d.perfectDays > 0 ? `${d.perfectDays} ${s.perfectDays}` : `👑 ${d.mvpWeeks} ${s.mvpWeeks}`,
      battles: `${n(d.battles)} ${s.battlesText} · ${d.winRate}% ${s.winRate}`,
      card: d.topCard ? `${s.cardKicker}: ${d.topCard.name}` : '',
      nemesis: d.nemesis ? `${s.nemesisKicker}: ${d.nemesis}` : '',
      hour: d.peakHour !== null ? `${s.hourKicker}: ${String(d.peakHour).padStart(2, '0')}:00` : '',
      clan: d.clanName ? `${d.clanName}: ${n(d.clanFame)} ${s.clanFame.replace('{weeks}', String(d.clanWeeks))}` : '',
      top: d.famePercentile !== null ? `${s.topValue.replace('{p}', String(d.famePercentile))} ${s.topText.replace('{n}', String(d.players))}` : '',
    }
    return list.map(x => x.key === 'final' || !what[x.key] ? x
      : { ...x, share: s.shareSlide.replace('{what}', what[x.key]).replace('{year}', String(d.year)) })
  }, [data, s, art, lang])

  const shareSlide = (text: string) => {
    haptic('medium')
    shareToTelegram(text, botAppLink('wrapped') || undefined)
  }

  // Таймер слайда: прогресс-бар растёт, в конце - следующий слайд; на последнем стоим
  useEffect(() => {
    if (slides.length === 0 || paused) return
    const started = Date.now() - progress * SLIDE_MS
    const id = window.setInterval(() => {
      const p = Math.min(1, (Date.now() - started) / SLIDE_MS)
      setProgress(p)
      if (p >= 1) {
        window.clearInterval(id)
        if (i < slides.length - 1) { setI(i + 1); setProgress(0) }
      }
    }, 50)
    return () => window.clearInterval(id)
    // progress - стартовая точка после паузы, не зависимость таймера
  }, [i, paused, slides.length])

  useEffect(() => { if (slides.length > 0 && i === slides.length - 1) hapticNotify('success') }, [i, slides.length])

  const go = (dir: 1 | -1) => {
    haptic('light')
    setProgress(0)
    setI(x => Math.max(0, Math.min(slides.length - 1, x + dir)))
  }

  const down = () => { held.current = window.setTimeout(() => setPaused(true), 180) }
  const up = (e: React.PointerEvent) => {
    if (held.current) window.clearTimeout(held.current)
    if (paused) { setPaused(false); return }
    const x = e.clientX / window.innerWidth
    go(x < 0.3 ? -1 : 1)
  }

  const slide = slides[i]
  return (
    <div className={`wr wr-${slide?.tone ?? 'violet'}`} role="dialog" aria-modal="true">
      <div className="wr-bg">
        {slide && <div key={slide.bg + slide.key} className="wr-photo" style={{ backgroundImage: `url(/bg/${slide.bg}.webp)` }} />}
        <i /><i /><i /><div className="wr-grain" />
      </div>
      <div className="wr-bars">
        {slides.map((x, k) => (
          <span key={x.key}><i style={{ width: `${k < i ? 100 : k === i ? progress * 100 : 0}%` }} /></span>
        ))}
      </div>
      <div className="wr-top">
        <span className="wr-logo">Clanify <b>Wrapped</b></span>
        <button className="wr-x" aria-label="×" onClick={() => { haptic('light'); onClose() }}><Icon name="x" size={20} /></button>
      </div>
      {!data && !failed && <div className="wr-stage"><div className="wr-loader" /><p className="wr-sub">{s.loading}</p></div>}
      {failed && <div className="wr-stage"><p className="wr-lead">{s.error}</p></div>}
      {slide && (
        <div key={slide.key} className="wr-stage" onPointerDown={down} onPointerUp={up}>
          {slide.body}
          {slide.share && (
            // Свои pointer-события: тап по кнопке не должен листать сторис
            <button className="wr-share-mini" aria-label={s.share}
              onPointerDown={e => e.stopPropagation()} onPointerUp={e => e.stopPropagation()}
              onClick={e => { e.stopPropagation(); shareSlide(slide.share!) }}>
              <Icon name="share" size={16} /> {s.share}
            </button>
          )}
        </div>
      )}
    </div>
  )
}

/** Арт не загрузился - прячем, а не показываем битую картинку. */
const hideBroken = (e: React.SyntheticEvent<HTMLImageElement>) => { e.currentTarget.style.visibility = 'hidden' }

function Chip({ v, l }: { v: string; l: string }) {
  return <span className="wr-chip"><b>{v}</b><small>{l}</small></span>
}

/** Число, которое набегает с нуля за секунду - главный «вау» каждого слайда. */
function Count({ to, fmt, className }: { to: number; fmt: (x: number) => string; className: string }) {
  const [v, setV] = useState(0)
  useEffect(() => {
    const start = performance.now()
    let raf = 0
    const tick = (now: number) => {
      const p = Math.min(1, (now - start) / 1100)
      setV(Math.round(to * (1 - Math.pow(1 - p, 3))))
      if (p < 1) raf = requestAnimationFrame(tick)
    }
    raf = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(raf)
  }, [to])
  return <p className={className}>{fmt(v)}</p>
}

/** Кольцо процента побед: дуга дорисовывается анимацией. */
function Ring({ pct, label }: { pct: number; label: string }) {
  const r = 46, c = 2 * Math.PI * r
  return (
    <div className="wr-ring wr-in wr-d3">
      <svg viewBox="0 0 110 110">
        <circle cx="55" cy="55" r={r} className="wr-ring-bg" />
        <circle cx="55" cy="55" r={r} className="wr-ring-fg" style={{ strokeDasharray: c, ['--off' as string]: String(c * (1 - pct / 100)) }} />
      </svg>
      <span><b>{pct}%</b><small>{label}</small></span>
    </div>
  )
}

function Confetti() {
  const [bits] = useState(() => Array.from({ length: 36 }, (_, k) => ({
    left: (k * 29) % 100, delay: (k % 12) * 0.12, dur: 2.4 + (k % 5) * 0.35, hue: (k * 47) % 360, rot: (k * 61) % 360,
  })))
  return (
    <div className="wr-confetti" aria-hidden="true">
      {bits.map((b, k) => (
        <i key={k} style={{ left: `${b.left}%`, animationDelay: `${b.delay}s`, animationDuration: `${b.dur}s`, background: `hsl(${b.hue} 90% 62%)`, transform: `rotate(${b.rot}deg)` }} />
      ))}
    </div>
  )
}
