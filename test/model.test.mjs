import { test } from 'node:test'
import assert from 'node:assert/strict'
import data from '../docs/phase1/services.example.json' with { type: 'json' }
import {
  totals,
  filter,
  permits,
  time,
  statusText,
} from '../apps/control-center/model.ts'

test('A01: uses the committed mock snapshot, without live clock drift', () => {
  assert.equal(data.mode, 'mock')
  assert.equal(time(data.observed_at), '09:30:00')
  assert.deepEqual(totals(data.items), { all: 6, alert: 2, check: 3, good: 1 })
  assert.ok(data.items.every((s) => statusText[s.status] && !s.restart_allowed))
})
test('A02/A03: a response is not a readiness check', () => {
  assert.deepEqual(
    filter(data.items, 'RAG', 'check').map((s) => s.status),
    ['reachable'],
  )
  assert.deepEqual(
    filter(data.items, 'hermes', 'alert').map((s) => s.ready),
    ['fail'],
  )
})
test('group and specific filters compose with normalized name searches', () => {
  assert.equal(filter(data.items, ' model ', 'unreachable').length, 1)
  assert.equal(filter(data.items, 'studio', 'ready').length, 0)
  assert.equal(filter(data.items, '', 'stale')[0].id, 'studio')
  assert.deepEqual(totals([]), { all: 0, alert: 0, check: 0, good: 0 })
})
test('A07: role capabilities', () => {
  assert.equal(permits('operator', 'logs'), true)
  assert.equal(permits('viewer', 'logs'), false)
  assert.equal(permits('viewer', 'services'), true)
  assert.equal(permits('engineer', 'services'), false)
  assert.equal(permits('engineer', 'logs'), false)
})
