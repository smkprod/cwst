/**
 * Новогодняя тема: снег, гирлянда и зимние цвета на всё приложение.
 * Включается сама каждый год с 10 декабря по 14 января - убирать руками не нужно.
 */
export function winterActive(now = new Date()) {
  const m = now.getMonth(), d = now.getDate()
  return (m === 11 && d >= 10) || (m === 0 && d <= 14)
}

/** Вызывается один раз при старте - до первого рендера, чтобы тема была и на экранах загрузки. */
export function applyWinterTheme(now = new Date()) {
  if (winterActive(now) || new URLSearchParams(location.search).has('winter'))
    document.documentElement.classList.add('winter')
}
