"""Local process adapter for the two pinned Python servers. No network control route."""
import contextlib
import datetime
import http.client
import json
import os
from pathlib import Path
import queue
import re
import sys
import threading
import time

service, port, directory, rag_port, workspace, workspace_id, state_db, context = sys.argv[1:]
root = Path(directory)
instance = os.environ.pop("PLATFORM_INSTANCE")
commands = queue.Queue()
lock = threading.Lock()
active = 0
draining = False


@contextlib.contextmanager
def admission():
    global active
    with lock:
        accepted = not draining
        if accepted:
            active += 1
    try:
        yield accepted
    finally:
        if accepted:
            with lock:
                active -= 1


def health():
    conn = http.client.HTTPConnection('127.0.0.1', int(port), timeout=1)
    try:
        conn.request('GET', '/health')
        response = conn.getresponse()
        data = json.loads(response.read(16384))
        if response.status != 200 or data.get('status') != 'ok':
            return None
        if service == 'rag':
            if data.get('service') == 'EquipmentRAG' and data.get('api_version') == 'v1':
                return True
        elif data.get('mode') == 'local-single-user' and type(data.get('worker_alive')) is bool:
            return data['worker_alive']
    finally:
        conn.close()


def listen():
    # EOF means supervision was lost. It never authorizes stopping a real service.
    for line in sys.stdin:
        if re.fullmatch('[0-9a-f]{32} [0-9]{10,} (ready|not_ready)', line.strip()):
            commands.put(line.split())


def supervise(idle, shutdown):
    global draining
    threading.Thread(target=listen, daemon=True).start()
    while True:
        try:
            ready = health()
            with lock:
                free = not active and idle()
            if ready is not None:
                pulse = dict(Instance=instance, ProcessId=os.getpid(), Ready=ready, Idle=free,
                             At=datetime.datetime.now(datetime.timezone.utc).isoformat().replace('+00:00', 'Z'))
                tmp = root / (instance+'.tmp')
                tmp.write_text(json.dumps(pulse), encoding='utf-8')
                tmp.replace(root/'worker.json')
        except Exception:
            ready = None  # Missing or malformed observations expire closed.
        try:
            token, sent, expected = commands.get(timeout=.4)
        except queue.Empty:
            continue
        try:
            current = health()
        except Exception:
            current = None
        # Close admissions atomically with the final in-flight and queue check.
        with lock:
            try:
                draining = (not active and idle() and current is (expected == 'ready')
                            and 0 <= time.time()*1000-int(sent) < 3000)
            except Exception:
                draining = False
        if draining:
            shutdown()
            return
        (root/(token+'.busy')).touch()


def rag():
    sys.path.insert(0, str(Path.cwd()))
    from app.api import ApiApplication, EquipmentRagHttpServer, EquipmentRagRequestHandler, load_config

    class Handler(EquipmentRagRequestHandler):
        def _handle(self):
            if self.path == '/health' and self.command == 'GET':
                return super()._handle()
            with admission() as accepted:
                if not accepted:
                    return self.send_error(503)
                return super()._handle()

    config = os.environ.pop('PLATFORM_RAG_CONFIG')
    if config not in ('config.yaml', 'config.local.yaml'):
        raise ValueError('Unsupported managed configuration')
    app = ApiApplication(load_config('config/'+config))
    with EquipmentRagHttpServer(('127.0.0.1', int(port)), app) as server:
        server.RequestHandlerClass = Handler
        threading.Thread(target=supervise, args=(lambda: True, server.shutdown), daemon=True).start()
        server.serve_forever()


def hermes():
    sys.path.insert(0, str(Path.cwd()/'src'))
    import uvicorn
    from hermes_equipment_poc import web_cli

    def run(app, **options):
        worker = app.state.worker

        def idle():
            with contextlib.closing(worker.db()) as db:
                return not db.execute("SELECT 1 FROM web_jobs WHERE status IN ('queued','running') LIMIT 1").fetchone()

        async def guarded(scope, receive, send):
            if scope['type'] != 'http' or scope['path'] == '/health':
                return await app(scope, receive, send)
            with admission() as accepted:
                if accepted:
                    return await app(scope, receive, send)
                await send(dict(type='http.response.start', status=503, headers=[]))
                await send(dict(type='http.response.body', body=b''))

        server = uvicorn.Server(uvicorn.Config(guarded, access_log=False, **options))
        def monitor():
            while not server.started:
                time.sleep(.1)
            supervise(idle, lambda: setattr(server, 'should_exit', True))
        threading.Thread(target=monitor, daemon=True).start()
        server.run()

    # Keep the original CLI's workspace, engine, provider and lock initialization.
    uvicorn.run = run
    model = os.environ.pop('PLATFORM_CONTEXT_MODEL', '')
    options = ['--context-model='+model] if model else []
    web_cli.main(options + ['--workspace-id', workspace_id, '--workspace-root', workspace,
                  '--context-manager-base-url', context, '--state-db', state_db, '--port', port,
                  '--equipment-rag-base-url', 'http://127.0.0.1:'+rag_port])


if __name__ == '__main__':
    {'rag': rag, 'hermes': hermes}[service]()
    sys.exit(42 if draining else 0)
