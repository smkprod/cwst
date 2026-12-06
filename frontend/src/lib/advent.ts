import { api } from './api'
import type { AdventStatus } from '../types'

/**
 * Новогодний календарь: общая загрузка для баннера, заставки и самого календаря.
 * Три места на одном экране - три одинаковых запроса, поэтому ответ живёт минуту.
 */
export const OPEN_ADVENT = 'cwst:open-advent'
const CHANGED = 'cwst:advent-changed'

const TTL_MS = 60_000
let cached: { at: number; promise: Promise<AdventStatus> } | null = null

export function loadAdvent(force = false): Promise<AdventStatus> {
  if (!force && cached && Date.now() - cached.at < TTL_MS) return cached.promise
  const promise = api.getAdvent()
  cached = { at: Date.now(), promise }
  promise.catch(() => { if (cached?.promise === promise) cached = null })
  return promise
}

/** Окошко открыто: баннер и календарь берут свежий ответ. */
export function adventChanged(next: AdventStatus) {
  cached = { at: Date.now(), promise: Promise.resolve(next) }
  window.dispatchEvent(new Event(CHANGED))
}

export function onAdventChanged(cb: () => void) {
  window.addEventListener(CHANGED, cb)
  return () => window.removeEventListener(CHANGED, cb)
}

export function openAdvent() {
  window.dispatchEvent(new Event(OPEN_ADVENT))
}

/** Кто сидит в окошке: по кругу, у каждого дня свой. */
export const ADVENT_ART = ['/ny/king.webp', '/ny/prince.webp', '/ny/skeletons.webp', '/ny/knight.webp', '/ny/golem.webp']
export const artOf = (day: number) => ADVENT_ART[(day - 1) % ADVENT_ART.length]

/** «31 декабря» на языке интерфейса, по Киеву - как в сообщениях бота. */
export function nyDate(utc: string, locale: string): string {
  return new Date(utc).toLocaleDateString(locale, { day: 'numeric', month: 'long', timeZone: 'Europe/Kyiv' })
}
