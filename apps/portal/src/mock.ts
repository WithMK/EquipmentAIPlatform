import data from '../../../docs/phase1/services.example.json'
import {
  permits,
  type Role,
  type Service,
  type Snapshot,
} from '../../control-center/model'
export const roles = {
  operator: '운영자',
  viewer: '운영 조회자',
  engineer: '엔지니어',
}
export const projects = {
  trim: 'MLCC 트리밍',
  lab: '검증 라인',
  empty: '신규 프로젝트',
}
export type Project = keyof typeof projects
export const situations = {
  normal: '기본 상태',
  offline: '조회 실패',
  expired: '세션 만료',
}
export type Scenario = keyof typeof situations
export const fixture = data as Snapshot
export const info: Record<
  string,
  { job: string; description: string; advice: string; prior: string }
> = {
  hermes: {
    job: 'AI Assistant',
    description: '서버는 응답하지만 작업 스레드가 중단되었습니다.',
    advice: '작업 대기열과 스레드 종료 기록을 확인하세요.',
    prior: '작업 스레드 응답 확인',
  },
  model: {
    job: '로컬 모델 추론',
    description: '3초 안에 모델 서버에서 응답을 받지 못했습니다.',
    advice: '서버의 네트워크 연결과 모델 로딩 상태를 확인하세요.',
    prior: '모델 서버 연결 확인',
  },
  cm: {
    job: '대화 맥락 관리',
    description: '상태 점검 API가 등록되지 않았습니다.',
    advice: '서비스 담당자에게 지원하는 점검 방식을 확인하세요.',
    prior: '서비스 목록 등록',
  },
  rag: {
    job: '지식 검색',
    description: '서버가 응답했습니다. 검색 준비 여부는 확인되지 않았습니다.',
    advice: '실제 검색은 인덱스와 모델 준비 상태를 별도로 확인해야 합니다.',
    prior: 'HTTP 응답 확인',
  },
  studio: {
    job: '검사 이미지 검토',
    description: '마지막 점검 후 2분이 지났습니다.',
    advice: '점검기 실행 상태와 수집 지연을 확인하세요.',
    prior: '마지막 HTTP 응답 확인',
  },
  'test-worker': {
    job: '시험 작업 처리',
    description: '시험용 작업 스레드가 정상적으로 응답했습니다.',
    advice: '모의 환경에서만 사용하는 서비스입니다.',
    prior: '시험 작업 준비 완료',
  },
}
// A fixed observation time makes the fixture reproducible, including the stale row.
export function snapshot(project: Project): Snapshot {
  const items = fixture.items.filter(
    (s) =>
      project === 'trim' ||
      (project === 'lab' && ['rag', 'test-worker'].includes(s.id)),
  )
  return { ...fixture, items }
}
export function historyFor(s: Service, role: Role) {
  if (!permits(role, 'services')) return []
  const row = info[s.id]
  const events = [
    { at: fixture.observed_at, message: row.description, code: s.reason },
  ]
  if (s.last_ok_at && s.last_ok_at !== fixture.observed_at)
    events.push({ at: s.last_ok_at, message: row.prior, code: 'CHECK_OK' })
  events.push({
    at: '2026-12-19T09:25:00Z',
    message: '서비스를 모의 점검 목록에 등록했습니다.',
    code: 'REGISTERED',
  })
  return events
}
export function logsFor(s: Service, role: Role) {
  if (!permits(role, 'logs') || s.scope === 'none') return null
  if (s.id === 'studio') return []
  // Only allowlisted synthetic fields cross the mock log boundary.
  return historyFor(s, role).map((e) => ({
    ...e,
    message: '[대상 숨김] ' + e.message,
  }))
}
