"""Prepare an offline platform snapshot in a new directory. Never edit input logs."""
import argparse
from datetime import datetime, timedelta
import hashlib
import json
from pathlib import Path
import re


def publish(meta, output, read):
    output.mkdir(parents=True, exist_ok=False)
    remaining = 32 * 1024 * 1024
    for entry in meta['files']:
        name = entry['file_id']
        if not re.fullmatch('[a-zA-Z0-9_-]{1,80}', name):
            raise ValueError('Invalid file_id')
        data = read(name, remaining)
        remaining -= len(data)
        if remaining < 0:
            raise ValueError('Over 32 MiB')
        raw = data.decode('utf-8-sig').replace('\r\n', '\n').replace('\r', '\n')
        lines = raw.count('\n') + int(bool(raw) and not raw.endswith('\n'))
        digest = hashlib.sha256(data).hexdigest()
        if entry.get('sha256', digest).lower() != digest or entry.get('lines', lines) != lines:
            raise ValueError('Source changed')
        entry.update(sha256=digest, lines=lines)
        with (output / (name + '.log')).open('xb') as f:
            f.write(data)
    temp = output / 'snapshot.tmp'
    temp.write_text(json.dumps(meta, ensure_ascii=False, indent=2), encoding='utf8')
    temp.rename(output / 'snapshot.json')


def demo(output):
    def stamp(seconds):
        return (datetime(2026, 5, 12, 8) + timedelta(seconds=seconds)).isoformat(' ', timespec='milliseconds')

    machine = 'TRIM_DEMO_001'
    version = 'DEMO-3.1'
    logs = {key: ['SEM_LOG_Version=2.0'] for key in ['f001', 'f002']}

    def row(file, seconds, op, phase, data, kind='Process', status='Run'):
        logs[file].append('\t'.join([stamp(seconds), machine, kind, 'LOT-A' if seconds < 600 else 'LOT-B',
                         'RCP-07', '', status, 'Stage X', op, phase, data]))

    for i, duration in enumerate([1, 2, 3, 4]):
        for phase, delta in [('Start', 0), ('End', duration)]:
            row('f001', 120 + 300*i + delta, 'Align', phase, f'ExecId=A{i}')
    for i, code in enumerate(['E-024', 'W-102', 'E-024', 'E-037', 'W-102', 'E-024']):
        file = 'f002' if code == 'W-102' else 'f001'
        at = 140 + 180*i
        row(file, at-12, 'Check', 'Event', '센서 상태 확인')
        row(file, at, code, 'Event', '정렬 시간 초과' if code == 'E-024' else '입력 신호 지연', 'Alarm', 'Raised')
        row(file, at+6, code, 'Event', '', 'Alarm', 'Cleared')
    row('f002', 1100, 'Scan', 'Start', 'ExecId=S1')
    logs['f002'].append('invalid\trow')
    meta = dict(schema=1, synthetic=True, machine=machine, revision=1, time_zone='Asia/Seoul',
                start=stamp(0), end=stamp(1200), collected_at=stamp(1220), complete_through=stamp(1200),
                complete=True, missing=[], required_pcs=['CTRL01', 'SIDE01'], deployment=version,
                alarm_type='Alarm', alarm_status='Raised', execution_rule='exec-id-v1',
                files=[dict(file_id='f001', pc='CTRL01', revision=1), dict(file_id='f002', pc='SIDE01', revision=1)],
                references=[dict(alarm='E-024', deployment=version, code='DemoAlign.cs:124',
                                 action='DEMO-17 · 이전 사례에서 정렬 센서 응답 지연 확인')])
    publish(meta, output, lambda name, limit: ('\n'.join(logs[name])+'\n').encode('utf-8-sig'))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument('--demo', action='store_true')
    group.add_argument('--metadata', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    if args.demo:
        demo(args.output)
    else:
        def read_file(name, limit):
            path = args.metadata.parent / (name + '.log')
            if path.is_symlink() or not path.is_file():
                raise ValueError('Expected regular log file')
            with path.open('rb') as f:
                return f.read(limit + 1)
        publish(json.loads(args.metadata.read_text(encoding='utf-8-sig')), args.output, read_file)
