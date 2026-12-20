import { useEffect, useState, useRef } from 'react'
import { Bot, Send, Plus, Database } from 'lucide-react'
import { go } from './navigation'
import './log-assistant.css'

type Plan = {
  machine: string
  from: string
  to: string
  pc: string | null
  code: string | null
  operation: string | null
  exclude_lot: string | null
  kind: string
}
type Row = {
  id: string
  at: string
  pc: string
  operation: string
  phase: string
  lot: string
  recipe: string
  data: string
  status: string
  line: number
  file_id: string
}
type Result = {
  preceding: string | null
  plan: Plan
  answer: string
  total: number
  rank: { code: string; count: number }[]
  trend: {
    day: string
    pc: string
    recipe: string
    scope: string
    operation: string
    count: number
    median: number
    p95: number
    change: number | null
  }[]
  days: {
    snapshot: string
    start: string
    end: string
    revision: number
    collected_at: string
    matched: number
    rejected: number
  }[]
  excluded: number
  rejected: number
  pair_errors: number
  synthetic: boolean
  deployment: string
  focus: Row | null
  nearby: Row[]
  nearby_count: number
  source: { sha256: string; revision: number } | null
  references: { code: string; action: string }[]
}
type Turn = {
  pending: boolean
  question: string
  result: Result
  advice?: {
    status: string
    answer: string
    evidence: { id: string; label: string }[]
    task_id: string
  }
}
const problems: Record<string, string> = {
  NOT_CONFIGURED: 'HubRoot와 허용 설비를 설정하세요.',
  NO_DATA: '이 설비의 분석 자료가 없습니다.',
  GAP: '요청한 날짜의 자료가 없거나 기간이 비어 있습니다. 최신 자료로 질문하거나 수집 상태를 확인하세요.',
  AMBIGUOUS:
    '같은 날짜에 분석 범위가 겹치거나 개정이 중복됩니다. 로그·알람 분석에서 개별 자료를 확인하세요.',
  INCOMPATIBLE:
    '기간 중 배포 버전, PC, 합성 여부 또는 판정 규칙이 다릅니다. 기간을 좁혀 주세요.',
  DATE_RANGE:
    'YYYY-MM-DD 형식으로 최대 7일을 지정하세요. 어제, 최근 일주일도 사용할 수 있습니다.',
  NO_RULE: '실행 ID 규칙이 없어 소요 시간을 계산할 수 없습니다.',
  WINDOW: '한국 시간 기준 하루 안에 있는 자료만 조회할 수 있습니다.',
  INCOMPLETE: '수집이 완료되지 않았습니다.',
  HASH_MISMATCH: '원본 검증에 실패했습니다. 파일 해시를 확인하세요.',
  BUSY: '분석 중입니다. 잠시 후 다시 시도하세요.',
  CLARIFY:
    '질문 조건을 확인하세요. 알람 빈도, 알람 코드 전후 로그, 유효 로그 수, 동작 시간 중 하나와 날짜·PC·제외 LOT를 지정할 수 있습니다.',
  TOO_MANY: '동작 그룹이 100개를 넘습니다. PC 또는 동작명을 지정하세요.',
}
const examples = [
  '가장 많이 발생한 알람은?',
  'E-024 직전 로그와 조치 이력',
  'LOT-A 제외하고 알람 순위',
  'Align 동작 시간과 p95',
  '최근 일주일 알람 추이',
]
function Response({ turn }: { turn: Turn }) {
  const { result: r, advice } = turn
  const p = r.plan
  return (
    <article className="qa-turn">
      <div className="qa-question">{turn.question}</div>
      <div className="panel">
        <div className="hub-line">
          <small>
            <Bot size={17} /> DatasetHub 분석
          </small>
          <span>
            {r.synthetic ? '합성 데이터 · ' : ''}
            {p.machine} · {r.deployment}
          </span>
        </div>
        <h2>{r.answer}</h2>
        {turn.pending && (
          <p role="alert">
            설비 수집 기록에 미완료 항목이 있거나 상태를 확인할 수 없습니다.
            아래 게시 범위를 확인하세요.
          </p>
        )}
        {r.preceding && (
          <p>{r.preceding} 시간 순서만으로 원인을 확정할 수 없습니다.</p>
        )}
        <div className="qa-meta">
          {r.days[0].start.slice(0, 19)} ~ {r.days.at(-1)!.end.slice(0, 19)} KST
          · {p.pc ?? '전체 PC'} ·{' '}
          {p.exclude_lot
            ? '제외 ' + p.exclude_lot + ' (' + r.excluded + '행)'
            : '전체 LOT'}{' '}
          {p.operation && ' · ' + p.operation}
        </div>
        {r.rank.length > 0 && (
          <div className="qa-bars">
            {r.rank.map((x) => (
              <div key={x.code}>
                <b>{x.code}</b>
                <span>
                  <i
                    style={{ width: (x.count / r.rank[0].count) * 100 + '%' }}
                  />
                </span>
                <b>{x.count.toLocaleString()}건</b>
              </div>
            ))}
          </div>
        )}
        {r.days.length > 1 && (
          <p>
            {r.days
              .map((x) => x.start.slice(5, 10) + '  ' + x.matched + '건')
              .join('　 /　 ')}
          </p>
        )}
        {r.trend.length > 0 && (
          <>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    {[
                      '일자',
                      'PC',
                      'Recipe',
                      'Scope',
                      '동작',
                      '표본',
                      '중앙값',
                      'p95',
                      '증감',
                    ].map((h) => (
                      <th key={h}>{h}</th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {r.trend.map((x, i) => (
                    <tr key={i}>
                      {[
                        x.day,
                        x.pc,
                        x.recipe,
                        x.scope,
                        x.operation,
                        x.count,
                        x.median + ' ms',
                        x.p95 + ' ms',
                        x.change === null ? '—' : x.change.toFixed(1) + '%',
                      ].map((v, j) => (
                        <td key={j}>{v}</td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <p>증감은 같은 그룹의 첫 유효 일자 중앙값 기준입니다.</p>
          </>
        )}
        {r.focus && (
          <details open={!!p.code}>
            <summary>
              마지막 일치 행 · {r.focus.pc} · {r.focus.at.replace('T', ' ')} ·{' '}
              {r.focus.line}행
            </summary>
            <h3>
              같은 PC 전후 60초 · {r.nearby.length} / {r.nearby_count}행
            </h3>
            <div className="qa-context">
              {r.nearby.map((x) => (
                <div
                  key={x.id}
                  className={x.id === r.focus?.id ? 'selected' : ''}
                >
                  <span>{x.at.slice(11)}</span>
                  <b>{x.operation}</b>
                  <span>
                    {x.status} · {x.phase}
                  </span>
                  <span>{x.data}</span>
                </div>
              ))}
            </div>
            <div>
              {r.focus.lot} · {r.focus.recipe} · {r.focus.file_id}.log · r
              {r.source?.revision} · {r.focus.line}행
            </div>
            <div>SHA-256　{r.source?.sha256}</div>
            {p.code &&
              (r.references.length ? (
                r.references.map((x, i) => (
                  <p key={i}>
                    {x.code}　{x.action}
                  </p>
                ))
              ) : (
                <p>이 배포 버전에 등록된 코드·조치 이력이 없습니다.</p>
              ))}
          </details>
        )}
        <details>
          <summary>
            분석 근거 {r.days.length}개 · 원본 오류 {r.rejected}행 ·{' '}
            {p.kind === 'duration'
              ? '실행 쌍 오류 ' + r.pair_errors + '건'
              : '원본 개정'}
          </summary>
          {r.days.map((d) => (
            <div key={d.snapshot}>
              {d.start} ~ {d.end} · r{d.revision} · 수집 {d.collected_at} · 오류{' '}
              {d.rejected}행<br />
              {d.snapshot}
            </div>
          ))}
        </details>
        {advice && (
          <div className="qa-advice">
            <h3>Hermes · 관련 코드와 문서</h3>
            {advice.status === 'ok' ? (
              <>
                <small>원문 발췌 · 실제 알람 원인과 조치 여부는 별도로 확인하세요.</small>
                <div style={{ whiteSpace: 'pre-wrap' }}>{advice.answer}</div>
                {advice.evidence.map((e) => (
                  <p key={e.id}>
                    [{e.id}] {e.label}
                  </p>
                ))}
                <small>{advice.task_id}</small>
              </>
            ) : (
              <p>
                {advice.status === 'NEED_CODE'
                  ? '실제 발생한 알람 코드를 지정하세요.'
                  : advice.status === 'SCOPE_MISMATCH'
                    ? '설비와 배포 버전의 승인 범위를 확인할 수 없어 근거 조회를 보류했습니다.'
                    : advice.status === 'UNVERIFIED'
                      ? '인용한 원문과 답변이 일치하지 않아 표시하지 않았습니다.'
                      : '인용 가능한 답변을 받지 못했습니다. (' +
                    advice.status +
                    ')'}
              </p>
            )}
          </div>
        )}
      </div>
    </article>
  )
}
export function LogAssistant({
  token,
  csrf,
  expire,
}: {
  token: string
  csrf: string | null
  expire: () => void
}) {
  const [machines, setMachines] = useState<string[]>([])
  const [machine, setMachine] = useState('')
  const [enabled, setEnabled] = useState(false)
  const [review, setReview] = useState(false)
  const [draft, setDraft] = useState('')
  const [turns, setTurns] = useState<Turn[]>([])
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(true)
  const ref = useRef<AbortController | null>(null)
  const last = turns.at(-1)?.result.plan
  async function call(path: string, body?: object) {
    const controller = new AbortController()
    ref.current = controller
    const response = await fetch(
      '/ai/api/v1/analysis/' + path + '?project_id=local',
      {
        method: body ? 'POST' : 'GET',
        body: body ? JSON.stringify(body) : undefined,
        signal: AbortSignal.any([
          controller.signal,
          AbortSignal.timeout(610000),
        ]),
        cache: 'no-store',
        redirect: 'error',
        headers: {
          Authorization: 'Bearer ' + token,
          'Content-Type': 'application/json',
          'X-CSRF-Token': csrf ?? '',
        },
      },
    )
    if (response.status === 401) {
      expire()
      throw Error('LOGIN_REQUIRED')
    }
    const data = await response.json()
    if (!response.ok) throw Error(data.code)
    return data
  }
  function problem(e: Error) {
    if (e.name !== 'AbortError')
      setError(
        problems[e.message] ??
          '분석을 완료하지 못했습니다. 수집 파일과 연결을 확인하세요.',
      )
  }
  useEffect(() => {
    call('snapshots')
      .then((data) => {
        setMachines(data.machines)
        setMachine(data.machines[0] ?? '')
        setEnabled(data.hermes)
        if (!data.machines.length) setError(problems.NO_DATA)
      })
      .catch(problem)
      .finally(() => setBusy(false))
    return () => ref.current?.abort()
  }, [token])
  function reset() {
    setDraft('')
    setError('')
    setReview(false)
    setTurns([])
  }
  async function ask(question: string) {
    if (!machine || busy || !question.trim()) return
    setBusy(true)
    setDraft(question)
    setError('')
    try {
      const data = await call('ask', {
        machine,
        question,
        previous: last,
        review,
      })
      setTurns((t) => [...t.slice(-9), { ...data, question }])
      setDraft('')
    } catch (e) {
      problem(e as Error)
    } finally {
      setBusy(false)
    }
  }
  return (
    <section className="hub qa">
      <div className="hub-line">
        <div>
          <small>AI ASSISTANT　 /　 DATASET HUB</small>
          <h1>설비 로그에 질문하기</h1>
        </div>
        <button className="link" onClick={() => go('/analysis')}>
          <Database size={15} />
          수집 상태와 원본 보기
        </button>
      </div>
      <div className="panel qa-compose">
        <div className="hub-line">
          <select
            aria-label="분석 설비"
            disabled={busy}
            value={machine}
            onChange={(e) => {
              reset()
              setMachine(e.target.value)
            }}
          >
            {machines.map((m) => (
              <option key={m}>{m}</option>
            ))}
          </select>
          <button className="link" disabled={busy} onClick={reset}>
            <Plus size={16} />새 질문 시작
          </button>
        </div>
        <p>
          {last
            ? '이어지는 조건 · ' +
              last.from +
              ' ~ ' +
              last.to +
              ' · ' +
              (last.pc ?? '전체 PC') +
              ' · ' +
              (last.exclude_lot ? '제외 ' + last.exclude_lot : '전체 LOT') +
              ' · ' +
              (last.code ?? last.operation ?? '')
            : '날짜를 생략하면 최신 수집일을 사용합니다. 최근 7일은 어제까지입니다.'}
        </p>
        <form
          onSubmit={(e) => {
            e.preventDefault()
            ask(draft)
          }}
        >
          <input
            aria-label="설비 분석 질문"
            placeholder="예시　어제 가장 많이 발생한 알람은?"
            value={draft}
            disabled={busy || !machine}
            maxLength={500}
            onChange={(e) => setDraft(e.target.value)}
          />
          <button
            className="primary"
            disabled={!draft.trim() || busy || !machine}
          >
            <Send size={15} />
            질문하기
          </button>
        </form>
        <div className="qa-chips">
          {examples.map((x) => (
            <button disabled={busy || !machine} key={x} onClick={() => ask(x)}>
              {x}
            </button>
          ))}
        </div>
        {enabled && (
          <label>
            <input
              type="checkbox"
              disabled={busy}
              checked={review}
              onChange={(e) => setReview(e.target.checked)}
            />
            관련 문서 검색 · 확인된 알람 코드만 Hermes로 전달
          </label>
        )}
      </div>
      {busy && <p role="status">자료를 확인하고 있습니다…</p>}
      {error && <p role="alert">{error}</p>}
      {turns
        .slice()
        .reverse()
        .map((t, i) => (
          <Response key={turns.length - i + t.question} turn={t} />
        ))}
      <div className="stamp">
        이 화면에서만 최근 10개 문답을 유지합니다. 조건을 바꾸려면 새 질문을
        시작하세요.
      </div>
    </section>
  )
}
