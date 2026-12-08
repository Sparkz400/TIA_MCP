"""Qualify that admitted writes get the Host's long bridge deadline natively (8 December 2026).

An admitted mutation reaches the worker as mutation_dispatch, which gets the deadline of the operation its lease admitted:
tia_create_scratch and change_apply get --long-timeout-seconds, not --timeout-seconds. Under a short Host --timeout-seconds
(default 30) and --long-timeout-seconds 900, tia_create_scratch and a 100-tag change_apply must answer in time; the run is
conclusive for a call only if it took longer than --timeout-seconds (reported as outlastedTimeout). change_prepare is not
admitted and keeps --timeout-seconds: an interrupted preparation is read back, never replayed.

Owned scratch only: tia_start (asserted to own its Portal process), tia_create_scratch and a fresh --artifacts directory.
It never discovers, attaches to or changes a TIA it did not start, nor a user project."""
import argparse
import json
from pathlib import Path
import time
import uuid

import plc_tag_tables
from smoke_mcp import Client, ROOT, all_toolsets


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--artifacts', type=Path, required=True)
    parser.add_argument('--host', type=Path, default=ROOT / 'src/TiaMcp.Host/bin/Debug/net10.0-windows/TiaMcp.Host.exe')
    parser.add_argument('--worker', type=Path, default=ROOT / 'src/TiaMcp.Openness.V21/bin/Debug/net48/TiaMcp.Openness.V21.exe')
    parser.add_argument('--timeout-seconds', type=int, default=30, help='Host --timeout-seconds; the admitted writes should outlast it')
    parser.add_argument('--long-timeout-seconds', type=int, default=900, help='Host --long-timeout-seconds')
    parser.add_argument('--tags', type=int, default=100, help='Tags the change_apply creates in one batch change (1 to 100)')
    args = parser.parse_args()
    assert 1 <= args.tags <= 100, 'A batch change takes 1 to 100 items'
    assert args.long_timeout_seconds > args.timeout_seconds, 'The long deadline must exceed the ordinary one'
    names = [f'LongDeadline_{i:03d}' for i in range(args.tags)]
    root = args.artifacts.resolve()
    root.mkdir(parents=True, exist_ok=False)
    command = all_toolsets([str(args.host.resolve()), '--timeout-seconds', str(args.timeout_seconds),
                            '--long-timeout-seconds', str(args.long_timeout_seconds),
                            '--worker', str(args.worker.resolve()), '--artifacts', str(root)])
    client = Client(args.host.resolve(), args.long_timeout_seconds + 60, command=command)
    report = {'completed': False, 'hostTimeoutSeconds': args.timeout_seconds, 'hostLongTimeoutSeconds': args.long_timeout_seconds,
              'steps': []}

    def record(name, data):
        report['steps'].append({'name': name, 'result': data})
        (root / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
        print(name, flush=True)
        return data

    def call(name, arguments=None):
        """(isError, value, seconds) of one tools/call; value is the error object on failure."""
        started = time.monotonic()
        result = client.request('tools/call', {'name': name, 'arguments': arguments or {}})
        value = result['structuredContent'] if 'structuredContent' in result else json.loads(result['content'][0]['text'])
        return bool(result.get('isError')), (value.get('error', value) if result.get('isError') else value), round(time.monotonic() - started, 1)

    def admissions():
        rows = {}
        for folder in sorted((root / 'engineering-admissions').glob('[0-9a-f]*')):
            latest = json.loads(sorted(folder.glob('*.json'))[-1].read_text(encoding='utf-8'))
            rows[latest['id']] = latest
        return rows

    def admitted(name, arguments, label):
        """An admitted write must answer within the long deadline, not end TimeoutOutcomeUnknown at --timeout-seconds."""
        failed, value, seconds = call(name, arguments)
        record(label, {'seconds': seconds, 'isError': failed, 'code': value.get('code') if failed else None,
                       'outlastedTimeout': seconds > args.timeout_seconds})
        assert not failed, value
        return value

    def until_worker_idle(name):
        """Polls a worker call until an interrupted request has finished. Any answer other than PreviousOperationRunning means
        the worker took the call."""
        refusals, started = 0, time.monotonic()
        while True:
            failed, value, _ = call('project_inventory')
            if not failed or value.get('code') != 'PreviousOperationRunning':
                return record(name, {'refusals': refusals, 'seconds': round(time.monotonic() - started, 1)})
            refusals += 1
            assert time.monotonic() - started < 900, 'The interrupted request did not finish within 15 minutes'
            time.sleep(5)

    def prepare(payload, label):
        """change_prepare only reads the project and writes the change's own journal, so an interrupted preparation is not
        replayed but read back: once the worker is idle, the one new change folder names it and change_status returns it."""
        changes = root / 'changes'
        before = {p.name for p in changes.glob('change-*')} if changes.is_dir() else set()
        failed, value, seconds = call('change_prepare', {'kind': 'tag_create', 'plcPath': plc, 'payload': payload})
        if not failed:
            record(label, {'seconds': seconds, 'interrupted': False, 'changeId': value['changeId']})
            return value
        assert value['code'] == 'TimeoutOutcomeUnknown', value
        until_worker_idle(label + ': worker idle again')
        new = sorted({p.name for p in changes.glob('change-*')} - before)
        assert len(new) == 1, new
        failed, status, _ = call('change_status', {'changeId': new[0][len('change-'):]})
        assert not failed and status['state'] == 'prepared', status
        record(label, {'seconds': seconds, 'interrupted': True, 'code': value['code'], 'changeId': status['changeId'], 'readBackWith': 'change_status'})
        return status

    try:
        client.request('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {}, 'clientInfo': {'name': 'long-deadline', 'version': '1'}})
        client.notify('notifications/initialized')
        assert record('owned start', client.tool('tia_start'))['ownsPortalProcess'] is True
        admitted('tia_create_scratch', {}, 'tia_create_scratch within the long deadline')
        plc = client.tool('project_inventory')['plcs'][0]['path']
        # Its name follows the TIA UI language ("Default tag table", "Standard-Variablentabelle"): the table holding the system constants.
        table = plc_tag_tables.default_table(client.tool, plc)['name']
        items = [{'tagTableName': table, 'name': name, 'dataTypeName': 'Bool', 'logicalAddress': f'%M{80 + i // 8}.{i % 8}'}
                 for i, name in enumerate(names)]
        prepared = prepare(items[0] if args.tags == 1 else {'items': items}, f'prepare tag_create of {args.tags} tags')
        admitted('change_apply', {'changeId': prepared['changeId'], 'previewHash': prepared['previewHash'], 'idempotencyKey': uuid.uuid4().hex,
                                  'checkpointSave': True, 'compile': True, 'save': True}, f'change_apply of {args.tags} tags within the long deadline')
        failed, status, _ = call('change_status', {'changeId': prepared['changeId']})
        record('change outcome', {'state': status.get('state'), 'stages': status.get('stages')})
        assert not failed and status['state'] == 'applied' and status['stages'].count('mutation_applied') == 1, status
        table_xml = client.tool('tag_table_read', {'plcPath': plc, 'tagTableName': table})['xml']
        created = {name: table_xml.count(f'<Name>{name}</Name>') for name in names}
        record('tags created exactly once', {'tags': len(created), 'exactlyOnce': sum(1 for c in created.values() if c == 1)})
        assert all(c == 1 for c in created.values()), created
        late = [json.loads(line)['bridgeLateResponse'] for line in client.errors if 'bridgeLateResponse' in line]
        final = {a['id']: {'operation': a['scope']['operation'], 'state': a['state']} for a in admissions().values()}
        record('admissions returned in time, no late dispatch reply', {'admissions': final, 'lateResponses': late})
        assert all(a['state'] == 'returned' for a in final.values()), final
        assert {a['operation'] for a in final.values()} >= {'scratch_create', 'change_apply'}, final
        assert not any(r['operation'] == 'mutation_dispatch' for r in late), late
        report['completed'] = True
    finally:
        record('owned worker shutdown', client.close())
        (root / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    return 0 if report['completed'] else 1


if __name__ == '__main__':
    raise SystemExit(main())
