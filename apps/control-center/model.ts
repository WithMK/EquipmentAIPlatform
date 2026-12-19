export const statusText = {
  not_ready: '준비 실패',
  unreachable: '미연결',
  unsupported: '미지원',
  reachable: '응답 확인',
  stale: '갱신 지연',
  ready: '정상',
  unknown: '미확인',
}
export type Status = keyof typeof statusText
export type Service = {
  id: string
  name: string
  status: Status
  live: 'up' | 'down' | 'unknown'
  ready: 'pass' | 'fail' | 'unknown' | 'unsupported'
  scope: 'worker' | 'inference' | 'none' | 'http'
  checked_at: string | null
  last_ok_at: string | null
  version: string | null
  interval_seconds: number
  latency_ms: number | null
  reason: string
  state_revision: number
  restart_allowed: boolean
}
export type Snapshot = { mode: 'mock'; observed_at: string; items: Service[] }
export type Role = 'operator' | 'viewer' | 'engineer'
export const groups = {
  all: '전체 서비스',
  alert: '조치 필요',
  check: '확인 필요',
  good: '정상',
}
export function group(s: Status) {
  if (s === 'ready') return 'good'
  if (s === 'not_ready' || s === 'unreachable') return 'alert'
  return 'check'
}
export function totals(items: Service[]) {
  const counts = { all: items.length, alert: 0, check: 0, good: 0 }
  for (const s of items) counts[group(s.status)]++
  return counts
}
export function filter(items: Service[], query: string, state: string) {
  return items.filter(
    (s) =>
      (state === 'all' || group(s.status) === state || s.status === state) &&
      s.name.toLowerCase().includes(query.trim().toLowerCase()),
  )
}
export function permits(role: Role, resource: 'services' | 'logs') {
  return role === 'operator' || (resource === 'services' && role === 'viewer')
}
export const time = (s: string | null) => s?.slice(11, 19) ?? '—'
export const liveText = { up: '응답', down: '무응답', unknown: '미확인' }
export const readyText = {
  pass: '통과',
  fail: '실패',
  unknown: '미확인',
  unsupported: '미지원',
}
export const scopeText = {
  worker: '작업 스레드',
  http: 'HTTP 응답',
  inference: '추론 서비스',
  none: '점검 계약 없음',
}
