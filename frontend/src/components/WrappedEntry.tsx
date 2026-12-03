import { useT } from '../lib/i18n'
import { haptic } from '../lib/telegram'
import { openWrapped } from './WrappedStories'

/** Показываем вход в итоги года с декабря и до конца января. */
export const wrappedSeason = (d = new Date()) => d.getMonth() === 11 || d.getMonth() === 0

/** Яркая карточка-вход в «Clanify Wrapped» в профиле: блик бежит по градиенту. */
export function WrappedEntry() {
  const { t } = useT()
  if (!wrappedSeason()) return null
  const now = new Date()
  // В январе итоги - за прошедший год
  const year = now.getMonth() === 0 ? now.getFullYear() - 1 : now.getFullYear()
  return (
    <button className="wr-entry fade-in" onClick={() => { haptic('medium'); openWrapped() }}>
      <span className="wr-entry-year">{year}</span>
      <span>
        <b>{t.wr.entryTitle.replace('{year}', String(year))}</b>
        <small>{t.wr.entryText}</small>
      </span>
    </button>
  )
}
