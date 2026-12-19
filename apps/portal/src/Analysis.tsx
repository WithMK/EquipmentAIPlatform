import { useEffect, useState } from 'react'
import { RefreshCw, BellRing, Files, Tags, FileWarning } from 'lucide-react'
import './analysis.css'

type Collection = {
  available: boolean
  items: {
    machine: string
    pc: string
    state: string
    day: string
    attempts: number
    checked_at: string
  }[]
}
const states: Record<string, string> = {
  OK: '게시 완료',
  RUNNING: '수집 시작',
  PENDING: '수집 보류',
  MISSING: '폴더 또는 마감 파일 없음',
  DISK: '여유 공간 부족',
  INCOMPLETE: '파일 수 불일치',
  CONFLICT: '동일 개정 변경',
  TIMEOUT: '응답 시간 초과',
  ACCESS: '접근 거부',
  LIMIT: '파일 한도 초과',
  WRITING: '작성 중',
  MACHINE: '설비 불일치',
  DATE: '날짜 불일치',
  ARCHIVE_HASH: '보관 파일 해시 불일치',
}
function CollectionStatus({ data }: { data: Collection }) {
  if (!data.available)
    return (
      <p role="alert">
        수집 상태 파일을 읽을 수 없습니다. 기존 분석 자료는 조회할 수 있습니다.
      </p>
    )
  const current = data.items.filter((x) => x.state !== 'OK')
  const latest = data.items.filter((x) => !x.pc && x.state === 'OK')
  if (!data.items.length) return null
  return (
    <div className="panel hub-collection">
      <div className="hub-line">
        <h2>DatasetHub 자동 수집</h2>
        <span>마지막 기록 · KST</span>
      </div>
      {current.length > 0 && (
        <strong>
          미완료 내역이 있습니다. 아래 분석은 게시가 끝난 개정만 사용합니다.
        </strong>
      )}
      {[...new Set(data.items.map((x) => x.machine))].map((machine) => {
        const published = latest.find((x) => x.machine === machine)
        const pending = current.filter((x) => x.machine === machine)
        return (
          <details key={machine} open={!!pending.length}>
            <summary>
              {machine}　
              {published
                ? '게시 완료 ' +
                  published.day +
                  ' · 확인 ' +
                  published.checked_at
                : '최근 게시 기록 없음'}
            </summary>
            {pending.length
              ? pending.map((x) => (
                  <div key={x.day + x.pc}>
                    {x.day} · {x.pc || '설비 전체'} ·{' '}
                    {states[x.state] ?? x.state} · 시도 {x.attempts}회 ·{' '}
                    {x.checked_at}
                  </div>
                ))
              : '표시된 수집 기록에 미완료 항목이 없습니다.'}
          </details>
        )
      })}
    </div>
  )
}
type Snapshot = {
  id: string
  machine: string
  revision: number
  start: string
  end: string
  time_zone: string
  required_pcs: string[]
  collected_at: string
  complete_through: string
  missing: string[]
  deployment: string
  synthetic: boolean
  ready: boolean
  alarm_type: string
  alarm_status: string
  previous: string | null
}
type Query = {
  snapshot: string
  page: number
  alarms_only: boolean
  code?: string
  focus?: string
  pc?: string
  exclude_lot?: string
  from?: string
  to?: string
  compare_at?: string
}
type Row = {
  id: string
  at: string
  pc: string
  line: number
  file_id: string
  type: string
  lot: string
  recipe: string
  product: string
  status: string
  scope: string
  operation: string
  phase: string
  data: string
  alarm: boolean
}
type Duration = {
  pc: string
  recipe: string
  scope: string
  operation: string
  count: number
  median: number | null
  p95: number | null
  prior_count: number
  baseline: number | null
  prior_p95: number | null
  change: number | null
}
type Result = {
  snapshot: string
  generated_at: string
  parser: string
  total: number
  alarms: number
  unique: number
  rejected: number
  pair_errors: number
  matched: number
  items: Row[]
  focus: Row | null
  context: Row[]
  nearby_count: number
  source: { revision: number; sha256: string }
  references: { code: string; action: string }[]
  rank: { code: string; count: number }[]
  duration: Duration[] | null
  groups: number
  issues: {
    reason: string
    count: number
    sample: { file_id: string; line: number }[]
  }[]
}
const reasons: Record<string, string> = {
  NOT_CONFIGURED: 'HubRoot와 HubMachines를 설정하세요.',
  INVALID_FILTER: '기간과 비교 기준 시각을 확인하세요.',
  INVALID_TIME: '시각 형식을 확인하세요.',
  HASH_MISMATCH: '파일 해시가 일치하지 않습니다.',
  UNKNOWN_SNAPSHOT: '목록을 새로고침하세요.',
  INCOMPLETE: '수집 완료를 기다리고 있습니다.',
  BUSY: '분석 중입니다. 잠시 후 다시 시도하세요.',
}
function shortId(id: string) {
  return id.length > 15 ? id.slice(0, 9) + '…' : id
}
function time(t: string) {
  const [sec, ms = ''] = t.replace('T', ' ').split('.')
  return (sec.length === 16 ? sec + ':00' : sec) + '.' + ms.padEnd(3, '0')
}
function requestFor(s: Snapshot): Query {
  return { snapshot: s.id, page: 0, alarms_only: true }
}
export function Analysis({
  token,
  csrf,
  expire,
}: {
  token: string
  csrf: string | null
  expire: () => void
}) {
  const [collection, setCollection] = useState<Collection>()
  const [batch, setBatch] = useState(0)
  const [total, setTotal] = useState(0)
  const [catalog, setCatalog] = useState<Snapshot[]>()
  const [query, setQuery] = useState<Query>()
  const [result, setResult] = useState<Result>()
  const [error, setError] = useState('')
  const [cycle, setCycle] = useState(0)
  const s = catalog?.find((x) => x.id === query?.snapshot)
  useEffect(() => {
    if (s && !s.ready) return
    const ctrl = new AbortController()
    const path = query ? 'report' : 'snapshots'
    fetch(
      '/ai/api/v1/analysis/' +
        path +
        '?project_id=local' +
        (query ? '' : '&page=' + batch),
      {
        method: query ? 'POST' : 'GET',
        cache: 'no-store',
        redirect: 'error',
        headers: {
          Authorization: 'Bearer ' + token,
          'Content-Type': 'application/json',
          'X-CSRF-Token': csrf ?? '',
        },
        body: query ? JSON.stringify(query) : undefined,
        signal: AbortSignal.any([ctrl.signal, AbortSignal.timeout(30000)]),
      },
    )
      .then(async (res) => {
        const data = await res.json()
        if (ctrl.signal.aborted) return
        if (res.status === 401) {
          expire()
          return
        }
        if (!res.ok) {
          setError(
            (reasons[data.code] ?? '입력 파일과 설정을 확인하세요.') +
              ' (' +
              data.code +
              ')',
          )
          return
        }
        if (query) setResult(data)
        else {
          setCollection(data.collection)
          setTotal(data.total)
          setCatalog(data.items)
          if (data.items.length) setQuery(requestFor(data.items[0]))
        }
      })
      .catch(() => {
        if (!ctrl.signal.aborted) setError('분석 서버 연결에 실패했습니다.')
      })
    return () => ctrl.abort()
  }, [token, csrf, cycle, query, s, batch])
  function load(next?: Query) {
    setResult(undefined)
    setError('')
    setQuery(next)
  }
  function refresh(page: number) {
    load()
    setBatch(page)
    setCatalog(undefined)
    setCollection(undefined)
    setTotal(0)
    setCycle((c) => c + 1)
  }
  return (
    <section className="hub">
      <div className="hub-line">
        <div>
          <small>DATASET HUB</small>
          <h1>로그·알람 분석</h1>
        </div>
        <button className="link" onClick={() => refresh(0)}>
          <RefreshCw size={15} />
          목록 새로고침
        </button>
      </div>
      {collection && <CollectionStatus data={collection} />}
      {total > 200 && (
        <div className="hub-line">
          <button disabled={!batch} onClick={() => refresh(batch - 1)}>
            최신 목록
          </button>
          <span>
            스냅샷 {batch + 1} / {Math.ceil(total / 200)}
          </span>
          <button
            disabled={(batch + 1) * 200 >= total}
            onClick={() => refresh(batch + 1)}
          >
            이전 목록
          </button>
        </div>
      )}
      {s && query && (
        <div className="panel">
          <div className="hub-line">
            <select
              aria-label="분석 대상"
              value={s.id}
              onChange={(e) =>
                load(requestFor(catalog!.find((x) => x.id === e.target.value)!))
              }
            >
              {catalog?.map((x) => (
                <option key={x.id} value={x.id}>
                  {x.synthetic ? '[합성] ' : ''}
                  {x.machine} · {x.start} · r{x.revision} ·{' '}
                  {x.ready ? '완료' : '대기'}
                </option>
              ))}
            </select>
            <span>
              {s.deployment || '배포 버전 미상'} · {s.time_zone}
            </span>
          </div>
          <p>
            최근 수집 {s.collected_at}　/　분석 가능 시각 {s.complete_through}
            　/　알람 {s.alarm_type} · {s.alarm_status} · Event
          </p>
          {s.ready ? (
            <form
              key={s.id}
              onSubmit={(e) => {
                e.preventDefault()
                const data = new FormData(e.currentTarget)
                const field = (k: string) =>
                  String(data.get(k) || '') || undefined
                const split = field('compare_at')
                load({
                  ...requestFor(s),
                  pc: field('pc'),
                  exclude_lot: field('lot'),
                  from: time(field('from')!),
                  to: time(field('to')!),
                  compare_at: split ? time(split) : undefined,
                })
              }}
            >
              <label>
                수집 PC
                <select name="pc">
                  <option value="">전체 PC</option>
                  {s.required_pcs.map((x) => (
                    <option key={x}>{x}</option>
                  ))}
                </select>
              </label>
              {(['from', 'to', 'compare_at'] as const).map((k, i) => (
                <label key={k}>
                  {['시작 포함', '종료 제외', '전후 비교 기준 (선택)'][i]}
                  <input
                    type="datetime-local"
                    step=".001"
                    name={k}
                    defaultValue={[s.start, s.end, ''][i].replace(' ', 'T')}
                    required={i < 2}
                  />
                </label>
              ))}
              <label>
                제외 LOT
                <input name="lot" placeholder="LOT ID" />
              </label>
              <button className="primary">분석 적용</button>
            </form>
          ) : (
            <strong>
              수집 대기 ·{' '}
              {s.missing.join(', ') || '필수 PC와 완료 범위를 확인하세요.'}
            </strong>
          )}
        </div>
      )}
      {error ? (
        <p role="alert">{error}</p>
      ) : !catalog?.length && catalog ? (
        <p>허용된 설비의 스냅샷이 없습니다.</p>
      ) : !result && s?.ready !== false ? (
        <p role="status">불러오는 중…</p>
      ) : null}
      {result && s && query && (
        <Report r={result} s={s} q={query} load={load} />
      )}
    </section>
  )
}

function Report({
  r,
  s,
  q,
  load,
}: {
  r: Result
  s: Snapshot
  q: Query
  load: (q: Query) => void
}) {
  const f = r.focus
  const change = (patch: Partial<Query>) =>
    load({ ...q, page: 0, focus: undefined, ...patch })
  return (
    <>
      <div className="hub-stats">
        {[Files, BellRing, Tags, FileWarning].map((Icon, i) => (
          <div key={i} className="panel">
            <Icon size={19} />
            <span>
              {['유효 로그', '발생 알람', '알람 코드', '원본 오류 행'][i]}
            </span>
            <strong>
              {[r.total, r.alarms, r.unique, r.rejected][i].toLocaleString()}
            </strong>
          </div>
        ))}
      </div>
      <div className="hub-grid">
        <div className="panel">
          <h2>
            알람 빈도 <small>TOP 10</small>
          </h2>
          {r.rank.map((a) => (
            <button
              className="hub-rank"
              key={a.code}
              aria-pressed={q.code === a.code}
              onClick={() =>
                change({
                  alarms_only: true,
                  code: q.code === a.code ? undefined : a.code,
                })
              }
            >
              {a.code} <span>{a.count}건</span>
              <i style={{ width: (100 * a.count) / r.rank[0].count + '%' }} />
            </button>
          ))}
          {!r.rank.length && <p>발생 알람이 없습니다.</p>}
          <p>코드를 선택하면 해당 알람만 표시합니다.</p>
        </div>
        <div className="panel">
          <div className="hub-line">
            <h2>
              {q.code || '발생 이력'} <small>{r.matched}건</small>
            </h2>
            <div className="hub-toggle">
              <button
                aria-pressed={q.alarms_only && !q.code}
                onClick={() => change({ alarms_only: true, code: undefined })}
              >
                알람만
              </button>
              <button
                aria-pressed={!q.alarms_only}
                onClick={() => change({ alarms_only: false, code: undefined })}
              >
                전체 로그
              </button>
            </div>
          </div>
          <div className="hub-list">
            {r.items.map((x) => (
              <button
                key={x.id}
                aria-pressed={x.id === f?.id}
                onClick={() => change({ page: q.page, focus: x.id })}
              >
                <span>{time(x.at).slice(5)}</span>
                <span>{x.pc}</span>
                <b>{x.operation}</b>
                <span>{x.status}</span>
                <span>{x.lot}</span>
              </button>
            ))}
          </div>
          {!r.items.length && <p>조건에 맞는 기록이 없습니다.</p>}
          {r.matched > 20 && (
            <div className="hub-line">
              <button
                disabled={!q.page}
                onClick={() => change({ page: q.page - 1 })}
              >
                이전
              </button>
              <span>
                {q.page + 1} / {Math.ceil(r.matched / 20)}
              </span>
              <button
                disabled={(q.page + 1) * 20 >= r.matched}
                onClick={() => change({ page: q.page + 1 })}
              >
                다음
              </button>
            </div>
          )}
        </div>
      </div>
      {f && (
        <div className="hub-grid detail-grid">
          <div className="panel">
            <h2>
              원본 로그{' '}
              <small>
                {f.pc} · <span title={f.file_id}>{shortId(f.file_id)}.log</span>{' '}
                · r{r.source.revision} · {f.line}행
              </small>
            </h2>
            <pre>
              {[
                time(f.at),
                s.machine,
                f.type,
                f.lot,
                f.recipe,
                f.product,
                f.status,
                f.scope,
                f.operation,
                f.phase,
                f.data,
              ].join('\t')}
            </pre>
            <details>
              <summary>11개 필드와 원본 SHA-256</summary>
              <div>File ID　{f.file_id}</div>
              {[
                time(f.at),
                s.machine,
                f.type,
                f.lot,
                f.recipe,
                f.product,
                f.status,
                f.scope,
                f.operation,
                f.phase,
                f.data,
              ].map((value, i) => (
                <div key={i}>
                  <b>
                    {
                      [
                        'Datetime',
                        'MachineID',
                        'LogType',
                        'LotID',
                        'Recipe',
                        'ProductID',
                        'Status',
                        'Scope',
                        'OperationName',
                        'OperationStatus',
                        'Data',
                      ][i]
                    }
                  </b>
                  　{value || '(빈 값)'}
                </div>
              ))}
              {r.source.sha256}
            </details>
            {f.alarm && (
              <>
                <h3>관련 코드와 이전 조치</h3>
                {r.references.length ? (
                  r.references.map((ref, i) => (
                    <div key={i}>
                      <b>{ref.code || '코드 미등록'}</b>
                      <p>{ref.action || '조치 미등록'}</p>
                    </div>
                  ))
                ) : (
                  <p>연결된 코드·조치 이력이 없습니다.</p>
                )}
              </>
            )}
          </div>
          <div className="panel">
            <h2>
              같은 PC의 전후 60초{' '}
              <small>
                {r.context.length} / {r.nearby_count}건
              </small>
            </h2>
            <div className="hub-list">
              {r.context.map((x) => (
                <div key={x.id} className={x.id === f.id ? 'selected' : ''}>
                  <span>{time(x.at).slice(11)}</span>
                  <b>{x.operation}</b>
                  <span>
                    {x.phase} · {x.status}
                  </span>
                  <span title={x.id}>
                    {shortId(x.file_id)}:{x.line}
                  </span>
                </div>
              ))}
            </div>
          </div>
        </div>
      )}
      <div className="panel">
        <h2>
          동작 소요 시간{' '}
          <small>
            ms · {q.compare_at ? '기준 ' + q.compare_at : '전체 기간'}
          </small>
        </h2>
        {r.duration === null ? (
          <p>실행 ID 규칙이 없어 계산을 보류했습니다.</p>
        ) : !r.duration.length ? (
          <p>유효한 실행 쌍이 없습니다.</p>
        ) : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  {[
                    'PC',
                    'Recipe',
                    'Scope',
                    '동작',
                    ...(q.compare_at
                      ? ['이전 수', '이전 중앙값', '이전 p95']
                      : []),
                    '표본 수',
                    '중앙값',
                    'p95',
                    ...(q.compare_at ? ['중앙값 증감'] : []),
                  ].map((h) => (
                    <th key={h}>{h}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {r.duration.map((d, i) => (
                  <tr key={i}>
                    {[
                      d.pc,
                      d.recipe,
                      d.scope,
                      d.operation,
                      ...(q.compare_at
                        ? [d.prior_count, d.baseline, d.prior_p95]
                        : []),
                      d.count,
                      d.median,
                      d.p95,
                      ...(q.compare_at
                        ? [d.change === null ? null : d.change.toFixed(1) + '%']
                        : []),
                    ].map((v, j) => (
                      <td key={j}>{v ?? '—'}</td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
            {r.groups > 200 && <p>{r.groups}개 중 표본 상위 200개</p>}
          </div>
        )}
        <details>
          <summary>
            데이터 품질 · 전체 파일 오류 {r.rejected}행 · 실행 쌍 제외{' '}
            {r.pair_errors}건
          </summary>
          {r.issues.map((x) => (
            <p key={x.reason}>
              {x.reason} · {x.count}건　
              {x.sample.map((y) => y.file_id + ':' + y.line).join(', ')}
            </p>
          ))}
        </details>
      </div>
      <div className="stamp">
        {r.parser} · 보고서 생성 {r.generated_at} · {q.from ?? s.start} ~{' '}
        {q.to ?? s.end} · {q.pc ?? '전체 PC'} · 제외 LOT{' '}
        {q.exclude_lot ?? '없음'}
        <br />
        스냅샷 {r.snapshot}
        {s.previous && <div>이전 개정 {s.previous}</div>}
      </div>
    </>
  )
}
