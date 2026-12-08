"""Qualify interrupted change_apply calls natively (#217 and the late-reply settlement of 8 December 2026).

A change_apply that the MCP client cancels (--interrupt cancel) or whose bridge call times out under a deliberately short
Host --timeout-seconds (--interrupt timeout) while TIA works finishes once and is never replayed. Its mutation admission
stays dispatchIntent while the worker runs it, and the worker's own late reply settles it as returned, so the same idempotency
key returns the recorded result and the next change in the same TIA applies without engineering_admission_reconcile.

Owned scratch only: tia_start (asserted to own its Portal process), tia_create_scratch and a fresh --artifacts directory.
It never discovers, attaches to or changes a TIA it did not start, nor a user project."""
import argparse
import json
from pathlib import Path
import time
import uuid

import plc_tag_tables
from smoke_mcp import Client, ROOT, all_toolsets

SETTLED = ('returned',)
HELD = ('dispatchIntent', 'outcomeUnknown')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--artifacts', type=Path, required=True)
    parser.add_argument('--host', type=Path, default=ROOT / 'src/TiaMcp.Host/bin/Debug/net10.0-windows/TiaMcp.Host.exe')
    parser.add_argument('--worker', type=Path, default=ROOT / 'src/TiaMcp.Openness.V21/bin/Debug/net48/TiaMcp.Openness.V21.exe')
    parser.add_argument('--interrupt', choices=('cancel', 'timeout'), default='cancel')
    parser.add_argument('--timeout-seconds', type=int, default=30,
                        help='Host --timeout-seconds and --long-timeout-seconds of --interrupt timeout; the interrupted change_apply must outlast it')
    parser.add_argument('--tags', type=int, default=None,
                        help='Tags the interrupted change_apply creates in one batch change (default 1 for cancel, 100 for timeout): '
                             'a deliberately long apply whose dispatch outlasts a short --timeout-seconds')
    args = parser.parse_args()
    tags = args.tags or (100 if args.interrupt == 'timeout' else 1)
    assert 1 <= tags <= 100, 'A batch change takes 1 to 100 items'
    names = ['InterruptedOnce'] if tags == 1 else [f'Interrupted_{i:03d}' for i in range(tags)]
    root = args.artifacts.resolve()
    root.mkdir(parents=True, exist_ok=False)
    host_timeout = args.timeout_seconds if args.interrupt == 'timeout' else 180
    # The client waits long; only the Host's own bridge deadline is short. Admitted mutations (scratch_create, change_apply)
    # get --long-timeout-seconds, so the timeout mode shortens that one too.
    long_timeout = host_timeout if args.interrupt == 'timeout' else 900
    command = all_toolsets([str(args.host.resolve()), '--timeout-seconds', str(host_timeout), '--long-timeout-seconds', str(long_timeout),
                            '--worker', str(args.worker.resolve()), '--artifacts', str(root)])
    client = Client(args.host.resolve(), 900, command=command)
    report = {'completed': False, 'interrupt': args.interrupt, 'hostTimeoutSeconds': host_timeout, 'hostLongTimeoutSeconds': long_timeout,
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

    def late_settlements():
        return [json.loads(line)['admissionLateSettlement'] for line in client.errors if 'admissionLateSettlement' in line]

    def until_worker_idle(name):
        """Polls a worker call on the owned session until the interrupted request has finished; returns how often it was
        refused. Any answer other than PreviousOperationRunning means the worker took the call."""
        refusals, started = 0, time.monotonic()
        while True:
            failed, value, _ = call('project_inventory')
            if not failed or value.get('code') != 'PreviousOperationRunning':
                return record(name, {'refusals': refusals, 'seconds': round(time.monotonic() - started, 1)})
            refusals += 1
            assert time.monotonic() - started < 900, 'The interrupted request did not finish within 15 minutes'
            time.sleep(5)

    def admitted(name, arguments, label):
        """An admitted mutation that may outlast the short Host timeout: an interruption must leave the admission awaiting the
        worker's reply, which then settles it as returned without any further worker call."""
        failed, value, seconds = call(name, arguments)
        if not failed:
            return record(label, {'seconds': seconds, 'interrupted': False}) and value
        assert value['code'] == 'TimeoutOutcomeUnknown', value
        admission = value['details']['mutationAdmission']
        assert admission['state'] == 'dispatchIntent' and admission['awaitingWorkerReply'] is True, admission
        record(label, {'seconds': seconds, 'interrupted': True, 'code': value['code'], 'mutationAdmission': admission})
        settled = until_settled(admission['admissionId'], label + ': admission settled by the late reply')
        until_worker_idle(label + ': worker idle again')
        return settled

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

    def until_settled(admission_id, label, limit=900):
        """Reads only files: the settlement must not need a further worker call."""
        started = time.monotonic()
        while (state := admissions()[admission_id]['state']) == 'dispatchIntent':
            assert time.monotonic() - started < limit, 'The late reply did not settle the admission'
            time.sleep(2)
        returned = root / 'mutation-responses' / admission_id / 'returned.json'
        return record(label, {'admissionId': admission_id, 'state': state, 'returnedJson': returned.is_file(),
                              'seconds': round(time.monotonic() - started, 1)})

    def owned_start():
        """tia_start is a long operation too, so the timeout mode may interrupt it. It is never started again: once the worker
        answers, tia_session_status must report the Portal process this session started."""
        failed, value, seconds = call('tia_start')
        if failed:
            assert value['code'] == 'TimeoutOutcomeUnknown', value
            interrupted_after, started = seconds, time.monotonic()
            while True:
                failed, value, _ = call('tia_session_status')
                if not failed or value.get('code') != 'PreviousOperationRunning':
                    break
                assert time.monotonic() - started < 900, 'The interrupted tia_start did not finish within 15 minutes'
                time.sleep(5)
            assert not failed, value
            value = dict(value, interruptedAfterSeconds=interrupted_after)
        assert record('owned start', value)['ownsPortalProcess'] is True

    try:
        client.request('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {}, 'clientInfo': {'name': 'cancellation', 'version': '1'}})
        client.notify('notifications/initialized')
        owned_start()
        admitted('tia_create_scratch', {}, 'owned scratch')
        plc = client.tool('project_inventory')['plcs'][0]['path']
        # Its name follows the TIA UI language ("Default tag table", "Standard-Variablentabelle"): the table holding the system constants.
        table = plc_tag_tables.default_table(client.tool, plc)['name']
        items = [{'tagTableName': table, 'name': name, 'dataTypeName': 'Bool', 'logicalAddress': f'%M{80 + i // 8}.{i % 8}'}
                 for i, name in enumerate(names)]
        prepared = prepare(items[0] if tags == 1 else {'items': items}, f'prepare tag_create of {tags} tags')
        apply = {'changeId': prepared['changeId'], 'previewHash': prepared['previewHash'], 'idempotencyKey': uuid.uuid4().hex,
                 'checkpointSave': True, 'compile': True, 'save': True}
        change_id = prepared['changeId']

        if args.interrupt == 'cancel':
            client.sequence += 1
            request_id = client.sequence
            client.process.stdin.write(json.dumps({'jsonrpc': '2.0', 'id': request_id, 'method': 'tools/call',
                                                   'params': {'name': 'change_apply', 'arguments': apply}}) + '\n')
            client.process.stdin.flush()
            # Cancel as soon as the worker's journal shows native work, so the cancellation lands mid-apply.
            journal, seen, deadline = root / 'changes' / ('change-' + change_id) / 'journal.json', None, time.monotonic() + 120
            while seen not in ('checkpointing', 'applying'):
                assert time.monotonic() < deadline, 'The apply never started'
                try:
                    seen = json.loads(journal.read_text(encoding='utf-8')).get('state')
                except (OSError, ValueError):
                    pass
                time.sleep(0.01)
            client.notify('notifications/cancelled', {'requestId': request_id, 'reason': 'qualification: user stop'})
            record('cancel change_apply while native work runs', {'requestId': request_id, 'journalState': seen})
            deadline = time.monotonic() + 30
            while not (held := [a['id'] for a in admissions().values() if a['scope']['operation'] == 'change_apply' and a['state'] in HELD]):
                assert time.monotonic() < deadline, 'No change_apply admission was recorded'
                time.sleep(0.2)
            admission_id = held[0]
        else:
            failed, value, seconds = call('change_apply', apply)
            assert failed, f'change_apply finished within --timeout-seconds {host_timeout} ({seconds} s); nothing was in flight: lower it'
            assert value['code'] == 'TimeoutOutcomeUnknown', value
            admission = value['details']['mutationAdmission']
            record('change_apply outlasts the Host timeout', {'seconds': seconds, 'code': value['code'], 'mutationAdmission': admission})
            assert admission['state'] == 'dispatchIntent' and admission['awaitingWorkerReply'] is True, admission
            admission_id = admission['admissionId']

        # While the worker runs it: the admission is held, reads that need no worker answer, everything else waits. The
        # refusals are asserted only when the admission was still unsettled after the last of these calls, so a short apply
        # whose reply arrives in between cannot fail the run (it is recorded instead).
        in_flight = {}
        failed, value, _ = call('engineering_operation_status', {'operationId': admission_id})
        in_flight['engineering_operation_status'] = {'isError': failed, 'state': value.get('state'), 'awaitingWorkerReply': value.get('awaitingWorkerReply'),
                                                     'code': value.get('code')}
        failed, value, _ = call('engineering_admission_reconcile', {'admissionId': admission_id})
        in_flight['engineering_admission_reconcile'] = {'isError': failed, 'code': value.get('code')}
        failed, value, _ = call('project_save', {})
        in_flight['project_save'] = {'isError': failed, 'code': value.get('code'),
                                     'awaitingWorkerReplyAdmissionIds': (value.get('details') or {}).get('awaitingWorkerReplyAdmissionIds')}
        failed, value, _ = call('change_apply', apply)
        in_flight['change_apply same key'] = {'isError': failed, 'code': value.get('code')}
        failed, value, _ = call('change_status', {'changeId': change_id, 'progressOnly': True})
        in_flight['change_status progressOnly'] = {'isError': failed, 'state': value.get('state'), 'currentPhase': value.get('currentPhase')}
        record('while the worker runs the interrupted apply', in_flight)
        assert in_flight['change_status progressOnly']['isError'] is False, in_flight
        still_running = admissions()[admission_id]['state'] == 'dispatchIntent'
        record('the apply was still running after those calls', still_running)
        if still_running:
            assert in_flight['engineering_admission_reconcile']['code'] == 'PreviousOperationRunning', in_flight
            assert in_flight['change_apply same key']['code'] == 'PreviousOperationRunning', in_flight
            assert in_flight['engineering_operation_status']['awaitingWorkerReply'] is True, in_flight
            assert in_flight['project_save']['code'] == 'ResourceBusy' and admission_id in in_flight['project_save']['awaitingWorkerReplyAdmissionIds'], in_flight

        # The reply alone settles the admission: only files are read until it is returned.
        settled = until_settled(admission_id, 'admission settled by the late reply')
        assert settled['state'] == 'returned' and settled['returnedJson'] is True, settled
        failed, status, _ = call('change_status', {'changeId': change_id})
        assert not failed, status
        stages = status['stages']
        record('outcome after the late completion', {'state': status['state'], 'stages': stages})
        assert status['state'] == 'applied' and stages.count('mutation_applied') == 1 and 'changed_project_saved' in stages, status['state']
        late = [json.loads(line)['bridgeLateResponse'] for line in client.errors if 'bridgeLateResponse' in line]
        cleanup = [json.loads(line)['bridgeDeferredCleanup'] for line in client.errors if 'bridgeDeferredCleanup' in line]
        settlement = [s for s in late_settlements() if s['admissionId'] == admission_id]
        record('Host recorded the late response, its settlement and the lease release', {'late': late, 'cleanup': cleanup, 'settlement': settlement})
        assert any(r['operation'] == 'mutation_dispatch' and r['succeeded'] is True for r in late), late
        assert ('mutation_end', None) in [(r['operation'], r['errorCode']) for r in cleanup], cleanup
        assert [(s['operation'], s['reply'], s['outcome']) for s in settlement] == [('change_apply', 'result', 'returned')], settlement

        # The same key returns the recorded result; nothing is applied again and nothing needs reconciling.
        failed, repeat, _ = call('change_apply', apply)
        record('same key returns the recorded result', {'isError': failed, 'state': repeat.get('state'), 'code': repeat.get('code')})
        assert not failed and repeat['state'] == 'applied', repeat
        failed, value, _ = call('engineering_admission_reconcile', {'admissionId': admission_id})
        record('reconcile refused: already settled', {'isError': failed, 'code': value.get('code')})
        assert failed and value['code'] == 'InvalidOperationState', value
        table_xml = client.tool('tag_table_read', {'plcPath': plc, 'tagTableName': table})['xml']
        created = {name: table_xml.count(f'<Name>{name}</Name>') for name in names}
        record('tags created exactly once', {'tags': len(created), 'exactlyOnce': sum(1 for c in created.values() if c == 1)})
        assert all(c == 1 for c in created.values()), created

        # The next change in the same TIA, without detach or reconciliation.
        nxt = prepare({'tagTableName': table, 'name': 'AfterInterruption', 'dataTypeName': 'Bool', 'logicalAddress': '%M120.0'},
                      'prepare the next tag_create')
        admitted('change_apply', {'changeId': nxt['changeId'], 'previewHash': nxt['previewHash'], 'idempotencyKey': uuid.uuid4().hex,
                                  'checkpointSave': True, 'compile': True, 'save': True}, 'next change applies in the same TIA')
        failed, status, _ = call('change_status', {'changeId': nxt['changeId']})
        record('next change outcome', {'state': status.get('state')})
        assert not failed and status['state'] == 'applied', status
        table_xml = client.tool('tag_table_read', {'plcPath': plc, 'tagTableName': table})['xml']
        counts = {name: table_xml.count(f'<Name>{name}</Name>') for name in (*names, 'AfterInterruption')}
        record('every tag exists once', {'tags': len(counts), 'exactlyOnce': sum(1 for c in counts.values() if c == 1)})
        assert all(c == 1 for c in counts.values()), counts
        final = {a['id']: {'operation': a['scope']['operation'], 'state': a['state']} for a in admissions().values()}
        record('no admission left held', final)
        assert all(a['state'] in SETTLED for a in final.values()), final
        report['completed'] = True
    finally:
        record('owned worker shutdown', client.close())
        (root / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    return 0 if report['completed'] else 1


if __name__ == '__main__':
    raise SystemExit(main())
