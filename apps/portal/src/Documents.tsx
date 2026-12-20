import { useEffect, useRef, useState } from 'react'
import {
  BookOpen,
  FileText,
  Search,
  Sparkles,
  X,
  ChevronDown,
} from 'lucide-react'
import './documents.css'

type Source = {
  source_id: string
  file_name: string
  revision: string
  document_type: string
  section: string
  subsection: string
  page: number
  slide: number
  sheet: string
  cell_range: string
  text: string
}
type Result = {
  hold_reason?: string
  state: 'results' | 'empty' | 'answered' | 'unverified' | 'incomplete'
  answer: string | null
  citations: string[]
  model: string
  sources: Source[]
}
const warnings = {
  unverified:
    '답변에 인용이 없거나 인용 번호가 문서와 일치하지 않아 답변을 숨겼습니다. 검색된 원문을 확인하세요.',
  incomplete:
    '답변이 길이 제한으로 중단되었습니다. 원문을 확인하거나 질문 범위를 좁혀 주세요.',
}
const holds: Record<string, string> = {
  insufficient_evidence: '질문과 일치하는 근거가 부족합니다. 설비나 알람 코드를 확인하세요.',
  revision_conflict: '적용 가능한 개정본을 확정할 수 없어 답변을 보류했습니다.',
  conflicting_values: '자료 간 기준값이 달라 답변을 보류했습니다.',
  unsupported_claim: '알람 코드, 수치 또는 조건이 원문과 일치하지 않아 답변을 숨겼습니다.',
  llm_unavailable: '답변 모델에 연결할 수 없습니다. 아래 원문을 확인하세요.',
  incomplete: '답변 생성이 정상적으로 끝나지 않았습니다. 원문을 확인하세요.',
}
const errors: Record<string, string> = {
  RAG_SCOPE: '승인된 설비·프로젝트·배포 버전 또는 읽기 권한을 확인하세요.',
  RAG_BUSY: '다른 문서 요청을 처리하고 있습니다. 잠시 후 다시 시도하세요.',
  RAG_TIMEOUT:
    '응답 시간이 초과됐습니다. 검색만 실행하거나 질문 범위를 좁혀 주세요.',
  RAG_UNAVAILABLE:
    'EquipmentRAG에 연결할 수 없습니다. 서비스 현황을 확인하세요.',
  INVALID_RAG_RESPONSE: '문서 응답의 형식 또는 출처를 확인할 수 없습니다.',
  INVALID_INPUT: '질문과 검색 조건을 확인하세요.',
}
function locationText(s: Source) {
  return (
    [
      s.section,
      s.subsection,
      s.page > 0 ? s.page + '쪽' : '',
      s.slide > 0 ? '슬라이드 ' + s.slide : '',
      s.sheet,
      s.cell_range,
    ]
      .filter(Boolean)
      .join(' › ') || '위치 정보 없음'
  )
}
export function Documents({
  token,
  csrf,
  expire,
}: {
  token: string
  csrf: string | null
  expire: () => void
}) {
  const [question, setQuestion] = useState('')
  const [unit, setUnit] = useState('')
  const [kind, setKind] = useState('')
  const [count, setCount] = useState(5)
  const [result, setResult] = useState<Result>()
  const [open, setOpen] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState('')
  const request = useRef<AbortController | null>(null)
  const clear = () => {
    setResult(undefined)
    setError('')
    setOpen('')
  }
  useEffect(() => () => request.current?.abort(), [])
  async function run(mode: 'search' | 'answer') {
    if (request.current || !question.trim()) return
    const ctrl = new AbortController()
    request.current = ctrl
    setBusy(mode)
    clear()
    try {
      const response = await fetch(
        '/ai/api/v1/documents/' + mode + '?project_id=local',
        {
          method: 'POST',
          redirect: 'error',
          cache: 'no-store',
          headers: {
            'Content-Type': 'application/json',
            Authorization: 'Bearer ' + token,
            'X-CSRF-Token': csrf ?? '',
          },
          signal: ctrl.signal,
          body: JSON.stringify({
            query_text: question.trim(),
            top_k: count,
            unit,
            document_type: kind,
          }),
        },
      )
      if (ctrl.signal.aborted) return
      if (response.status === 401 || response.status === 403) {
        expire()
        return
      }
      const data = await response.json()
      if (ctrl.signal.aborted) return
      if (!response.ok) {
        setError(
          errors[data.code] ??
            'EquipmentRAG 요청이 실패했습니다. 문서 색인과 로컬 모델 상태를 확인하세요.',
        )
        return
      }
      setResult(data)
      setOpen(data.citations[0] ?? data.sources[0]?.source_id ?? '')
    } catch {
      if (!ctrl.signal.aborted)
        setError('플랫폼 연결이 끊겼습니다. 다시 시도하세요.')
    } finally {
      request.current = null
      setBusy('')
    }
  }
  function cite(id: string) {
    setOpen(id)
    requestAnimationFrame(() =>
      document.getElementById('evidence-' + id)?.focus(),
    )
  }
  const sources = result?.sources ?? []
  return (
    <div className="documents">
      <div className="page-heading">
        <h1>문서 검색 및 답변</h1>
        <span className="stamp">
          <BookOpen size={16} />
          EquipmentRAG · 최신 활성 문서
        </span>
      </div>
      <form
        className="panel"
        onSubmit={(e) => {
          e.preventDefault()
          run('search')
        }}
        onChange={clear}
      >
        <label htmlFor="question">검색어 또는 질문</label>
        <textarea
          id="question"
          disabled={!!busy}
          value={question}
          onChange={(e) => setQuestion(e.target.value)}
          placeholder="예) 로더 진공 알람의 점검 항목은 무엇인가요?"
          maxLength={1200}
          rows={2}
        />
        <div className="doc-controls">
          <label>
            유닛
            <input
              disabled={!!busy}
              placeholder="전체"
              value={unit}
              onChange={(e) => setUnit(e.target.value)}
              maxLength={80}
            />
          </label>
          <label>
            문서 유형
            <input
              disabled={!!busy}
              placeholder="전체"
              value={kind}
              onChange={(e) => setKind(e.target.value)}
              maxLength={80}
            />
          </label>
          <label>
            검색 범위
            <select
              disabled={!!busy}
              value={count}
              onChange={(e) => setCount(Number(e.target.value))}
            >
              {[1, 3, 5, 10].map((n) => (
                <option key={n} value={n}>
                  상위 {n}건
                </option>
              ))}
            </select>
          </label>
          {busy ? (
            <button
              type="button"
              className="outline"
              onClick={() => request.current?.abort()}
            >
              <X size={16} />
              대기 취소
            </button>
          ) : (
            <>
              <button className="outline" disabled={!question.trim()}>
                <Search size={16} />
                문서 검색
              </button>
              <button
                type="button"
                className="primary"
                onClick={() => run('answer')}
                disabled={!question.trim()}
              >
                <Sparkles size={16} />
                답변 생성
              </button>
            </>
          )}
        </div>
      </form>
      {error && (
        <div role="alert" className="warning">
          {error}
        </div>
      )}
      {busy && (
        <div className="panel empty" role="status">
          {busy === 'answer'
            ? '문서를 찾아 답변을 생성하고 있습니다.'
            : '문서를 검색하고 있습니다.'}
        </div>
      )}
      {!busy && !result && !error && (
        <div className="panel empty">
          <BookOpen />
          <h2>문서에서 근거 찾기</h2>
          <p>
            문서 검색은 원문 발췌를 보여줍니다. 답변 생성은 검색한 근거를 로컬
            모델에 전달합니다.
          </p>
        </div>
      )}
      {result?.state === 'empty' && (
        <div className="panel empty" role="status">
          {holds[result.hold_reason ?? ''] ?? '검색된 문서가 없습니다. 검색어나 유닛·문서 유형을 변경하세요.'}
        </div>
      )}
      {result && sources.length > 0 && (
        <div className={'doc-results ' + (result.answer ? 'split' : '')}>
          {result.answer && (
            <article className="panel">
              <h2>
                <Sparkles size={19} />
                문서 기반 답변
              </h2>
              <div className="answer">
                {result.answer.split(/(\[S\d+\])/g).map((chunk, i) =>
                  i % 2 ? (
                    <button
                      key={i}
                      onClick={() => cite(chunk.slice(1, -1))}
                      aria-label={chunk + ' 출처 보기'}
                    >
                      {chunk}
                    </button>
                  ) : (
                    chunk
                  ),
                )}
              </div>
              <p className="note">
                {result.model} · 인용 {result.citations.length}건<br />
                인용 번호를 눌러 실제 문서의 개정과 내용을 대조하세요.
              </p>
            </article>
          )}
          <section className="panel">
            <h2>
              <FileText size={19} />
              {result.answer ? '답변 근거 및 관련 문서' : '검색 결과'}{' '}
              <span>{sources.length}건</span>
            </h2>
            {(result.state === 'unverified' ||
              result.state === 'incomplete') && (
              <div className="warning" role="alert">
                {holds[result.hold_reason ?? ''] ?? warnings[result.state]}
              </div>
            )}
            {sources.map((s) => (
              <div className="evidence" key={s.source_id}>
                <button
                  id={'evidence-' + s.source_id}
                  aria-expanded={open === s.source_id}
                  onClick={() =>
                    setOpen(open === s.source_id ? '' : s.source_id)
                  }
                >
                  <strong>{s.source_id}</strong>
                  <span>
                    {s.file_name}
                    <small>
                      {s.document_type} · {s.revision || '개정 미기재'} ·{' '}
                      {locationText(s)}
                    </small>
                  </span>
                  {result.citations.includes(s.source_id) && <em>인용</em>}
                  <ChevronDown size={16} />
                </button>
                {open === s.source_id && (
                  <div className="excerpt">{s.text}</div>
                )}
              </div>
            ))}
          </section>
        </div>
      )}
    </div>
  )
}
