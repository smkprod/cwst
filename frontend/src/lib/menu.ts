import type { AppConfig, MenuTab } from '../types'
import type { MoreSection } from '../components/MoreView'

/**
 * Нижнее меню по настройкам владельца: что он спрятал, тому место в «Ещё». «Донат»
 * ставим в середину меню - так он сразу на глазах, а не в углу среди прочих.
 */

/**
 * Спрятано насовсем: бот - про клановую войну, а тренажёр с фишками и дуэли с
 * турнирами - нет. Код на месте: вернуть - убрать отсюда (и Retired на сервере).
 */
export const RETIRED_TRAINER = true
export const RETIRED_DUELS = true

export function hiddenTabs(config: AppConfig | null | undefined): Set<MenuTab> {
  const set = new Set(config?.hiddenTabs ?? [])
  if (RETIRED_TRAINER) set.add('trainer')
  return set
}

/**
 * Разделы «Ещё», которые уже стоят в меню режима игрока. Вкладку спрятали - её
 * разделы снова видны в «Ещё», иначе до них было бы не дойти.
 */
export function moreInBar(hidden: Set<MenuTab>): MoreSection[] {
  return [
    ...(hidden.has('trainer') && !RETIRED_TRAINER ? [] : ['trainer', 'tips'] as MoreSection[]),
    ...(hidden.has('decks') ? [] : ['builder', 'worldTop'] as MoreSection[]),
    ...(hidden.has('play') ? [] : ['challenge'] as MoreSection[]),
    ...(hidden.has('play') && !RETIRED_DUELS ? [] : ['duel', 'tournament'] as MoreSection[]),
  ]
}

/** «Донат» в середину набора вкладок режима (до «Ещё» и панели, они всегда в конце). */
export function withShop<T>(tabs: T[], shop: T | null): T[] {
  if (!shop) return tabs
  const at = Math.ceil(tabs.length / 2)
  return [...tabs.slice(0, at), shop, ...tabs.slice(at)]
}
