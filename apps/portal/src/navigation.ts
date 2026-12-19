import { useSyncExternalStore } from 'react'
export const center = '/control/services'
const fileMode =
  location.protocol === 'file:' ||
  location.pathname.endsWith('EquipmentAI-Mock.html')
export function href(path: string) {
  return fileMode ? '#' + path : import.meta.env.BASE_URL + path.substring(1)
}
function current() {
  return fileMode
    ? location.hash.substring(1) || '/'
    : '/' +
        location.pathname.slice(import.meta.env.BASE_URL.length) +
        location.search
}
function listen(fn: () => void) {
  window.addEventListener('popstate', fn)
  window.addEventListener('hashchange', fn)
  return () => {
    window.removeEventListener('popstate', fn)
    window.removeEventListener('hashchange', fn)
  }
}
export function useRoute() {
  const route = useSyncExternalStore(listen, current)
  const [path, search] = route.split('?')
  return { path, params: new URLSearchParams(search) }
}
export function go(path: string, replace = false) {
  if (replace) history.replaceState(history.state, '', href(path))
  else {
    history.replaceState(
      { ...history.state, scroll: scrollY, focus: document.activeElement?.id },
      '',
      location.href,
    )
    history.pushState({ from: current() }, '', href(path))
    window.scrollTo(0, 0)
  }
  dispatchEvent(new Event('popstate'))
}
export function back() {
  if (history.state?.from) history.back()
  else go(center, true)
}
