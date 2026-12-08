"""Native check of the Classic station view on an owned WinCC RT Advanced fixture (HmiSeeder station-fixture).

Retrieves a fresh copy of the fixture into a worker-owned TIA, creates tag table Station_B as a renamed copy of the
exported Station_A (hmi_classic_import, operation classic_tag_table_create), captures again, composes a two-panel
station view bound to the new structured tag "StationB_DB.HMI" and applies it to the empty screen Station
(hmi_classic_screen_edit). Each apply compiles; both must end with 0 errors. Never runs HMI runtime, scripts or online
operations, and never opens a project other than the retrieved copy.
"""
import argparse
import json
from pathlib import Path
import time
import xml.etree.ElementTree as ET

from block_test_process import OwnedTiaProcessWatcher
from qualify_hmi_classic_screen import documents, payload, read_artifact
from qualify_hmi_gate_route import apply_arguments, digest, ended, hmi_target, normalized
from qualify_hmi import inspect_all
from qualify_reliability import ReliabilityClient, decoded, require

PROTOTYPES = dict(panel='ProtoPanel', header='ProtoHeader', headline='ProtoHeadline', label='ProtoLabel',
                  field='ProtoValue', separator='ProtoLine', indicator='ProtoIndicator')


def station_spec(prototypes_path):
    """Two panels: measured values in three columns with column headers, and state indicators with a note."""
    prototypes = {role: dict(sourceScreenPath=prototypes_path, sourceItem=item) for role, item in PROTOTYPES.items()}
    voltage = [dict(member='Values.Voltage_L%d' % phase, format='999.9', unit='V') for phase in (1, 2, 3)]
    return dict(tagRoot='StationB_DB.HMI', culture='de-DE', namePrefix='StationB', prototypes=prototypes, panels=[
        dict(left=10, top=10, width=500, title='Messwerte', columns=3, rows=[
            dict(headers=['L1', 'L2', 'L3']),
            dict(label='Spannung', fields=voltage),
            dict(label='Leistung', fields=[dict(member='Values.Power', format='s9999.9', unit='kW')]),
            dict(label='Energie', fields=[dict(member='Values.Energy', format='9999999', unit='kWh')])]),
        dict(left=520, top=10, width=420, title='Zustand', rows=[
            dict(cells=[dict(indicator=dict(text='Betrieb', member='Status.Running', on=dict(backColor='0, 160, 0', foreColor='255, 255, 255'))),
                        dict(indicator=dict(text='Störung', member='Status.Fault', on=dict(backColor='255, 0, 0', foreColor='255, 255, 255')))]),
            dict(note='Werte der Station B')])])


def renamed_table(xml):
    """Station_A's export as Station_B: the table name, and the structured tag with its PLC member, renamed."""
    require(xml.count('<Name>Station_A</Name>') == 1 and xml.count('<Name>StationA_DB.HMI</Name>') == 2,
            'Station_A export names its table once and its tag and controller tag once each')
    return xml.replace('<Name>Station_A</Name>', '<Name>Station_B</Name>').replace('<Name>StationA_DB.HMI</Name>', '<Name>StationB_DB.HMI</Name>')


def compile_errors(value):
    """Every errorCount in a change view (compile results nest by target)."""
    found = []
    def walk(node):
        if isinstance(node, dict):
            for key, child in node.items():
                if key == 'errorCount' and isinstance(child, int):
                    found.append(child)
                walk(child)
        elif isinstance(node, list):
            for child in node:
                walk(child)
    walk(value)
    return found


def run(args):
    report_path = args.base / 'report.json'
    fixture_report = json.loads(Path(args.fixture_report).read_text(encoding='utf-8-sig'))
    require(fixture_report.get('fixture') == 'classic-station-view' and fixture_report.get('completed') is True, 'Not a completed HmiSeeder station-fixture report')
    archive = fixture_report['steps']['archive']
    require(digest(Path(archive['path']).read_bytes()) == archive['sha256'], 'The fixture archive differs from its recorded SHA-256')
    args.base.mkdir(parents=True, exist_ok=False)
    store = args.base / 'h'
    report = dict(completed=False, nativeExecuted=True, runtimeVerified=False, visualVerified=False, fixture=archive,
                  hostSha256=digest(args.host.read_bytes()), workerSha256=digest(args.worker.read_bytes()),
                  runnerSha256=digest(Path(__file__).read_bytes()), steps=[], checks=[], lifetimes=[])

    def persist():
        temporary = args.base / 'report.tmp'
        temporary.write_text(json.dumps(report, indent=2), encoding='utf-8')
        temporary.replace(report_path)

    def call(client, label, name, arguments=None, allow_error=False):
        print('START ' + label, flush=True)
        start = time.monotonic()
        raw = client.raw_tool(name, arguments)
        value = decoded(raw)
        reference = args.base / ('%02d-%s.json' % (len(report['steps']), label))
        reference.write_text(json.dumps(raw, indent=2), encoding='utf-8')
        report['steps'].append(dict(label=label, tool=name, seconds=round(time.monotonic() - start, 3),
                                    isError=bool(raw.get('isError')), path=str(reference), sha256=digest(reference.read_bytes())))
        persist()
        require(allow_error or not raw.get('isError'), label + ': ' + json.dumps(value)[:1800])
        print('DONE %s %.3fs' % (label, report['steps'][-1]['seconds']), flush=True)
        return value

    def check(label, condition, detail=''):
        require(condition, label + (': ' + detail if detail else ''))
        report['checks'].append(label)
        persist()

    client, watcher = None, None
    try:
        # hmi_inspect and the HMI capture/compose tools are outside the default base and core toolsets.
        client = ReliabilityClient(args.host, args.worker, store, timeout=900, extra=['--toolsets', 'all'])
        client.initialize()
        started = call(client, 'start', 'tia_start')
        watcher = OwnedTiaProcessWatcher(started['processId'])
        project = call(client, 'retrieve', 'project_retrieve', dict(archivePath=archive['path'], expectedSha256=archive['sha256']))['project']['path']
        hmis = [d for d in client.tool('hmi_inspect', {'request': {'section': 'devices'}})['items'] if d.get('family') == 'classic']
        require(len(hmis) == 1, 'The fixture holds exactly one Classic HMI: %s' % [d.get('name') for d in hmis])
        device = hmis[0]
        tables = {r['identity']['objectPath']: r for r in inspect_all(client, {'section': 'tags', 'target': hmi_target(device)})['items']}
        anchor = [r for path, r in tables.items() if path.endswith('/tagTables/Station_A')]
        require(len(anchor) == 1, 'Station_A is the fixture table: %s' % sorted(tables))

        before = call(client, 'capture-before', 'hmi_classic_screen_capture', dict(request=dict(projectPath=project, target=hmi_target(device))))
        manifest = json.loads(read_artifact(before['capture']))
        exports = [read_artifact(a) for a in manifest['tagArtifacts']]
        station_a = [x for x in exports if '<Name>Station_A</Name>' in x]
        require(len(station_a) == 1, 'The capture holds the Station_A export')
        table_b = renamed_table(station_a[0])
        (args.base / 'station_b-input.xml').write_text(table_b, encoding='utf-8')

        identity = anchor[0]['identity']
        fingerprint = call(client, 'fingerprint-create', 'hmi_content_fingerprint', dict(request=dict(target=identity, kind='hmi_classic_import', operation='classic_tag_table_create')))
        check('the fingerprint authorizes classic_tag_table_create', fingerprint.get('usableAsExpectedContentHash') is True, json.dumps(fingerprint)[:600])
        create = dict(schemaVersion=1, operation='classic_tag_table_create', target=identity, expectedContentHash=fingerprint['contentHash'], xml=table_b)
        prepared = call(client, 'prepare-create', 'change_prepare', dict(kind='hmi_classic_import', payload=create))
        check('prepare names the created table beside Station_A', '/tagTables/Station_B' in json.dumps(prepared), json.dumps(prepared)[:600])
        applied = call(client, 'apply-create', 'change_apply', apply_arguments(prepared))
        check('Station_B created, compiled, saved', applied.get('state') == 'applied', json.dumps(applied)[:1800])
        created_status = call(client, 'status-create', 'change_status', dict(changeId=prepared['changeId'], includeDetails=True))
        errors = compile_errors(created_status.get('compile'))
        report['createCompileErrorCounts'] = errors
        check('creating the table compiles with 0 errors', bool(errors) and all(e == 0 for e in errors), str(errors))
        again = call(client, 'fingerprint-duplicate', 'hmi_content_fingerprint', dict(request=dict(target=identity, kind='hmi_classic_import', operation='classic_tag_table_create')))
        duplicate = call(client, 'prepare-duplicate', 'change_prepare', dict(kind='hmi_classic_import', payload=dict(create, expectedContentHash=again['contentHash'])), allow_error=True)
        check('a second create of Station_B refuses as a name conflict', 'HmiNameConflict' in json.dumps(duplicate), json.dumps(duplicate)[:600])

        after = call(client, 'capture-after-create', 'hmi_classic_screen_capture', dict(request=dict(projectPath=project, target=hmi_target(device))))
        manifest = json.loads(read_artifact(after['capture']))
        exports = [read_artifact(a) for a in manifest['tagArtifacts']]
        station_b = [x for x in exports if '<Name>Station_B</Name>' in x]
        check('the capture holds Station_B equal to the supplied document', len(station_b) == 1 and normalized(station_b[0]) == normalized(table_b))
        screens = documents(after)
        prototypes = [p for p in screens if p.endswith('/Prototypes')]
        station = [p for p in screens if p.endswith('/Station')]
        require(len(prototypes) == 1 and len(station) == 1, 'The fixture has the screens Prototypes and Station: %s' % sorted(screens))
        composed = call(client, 'compose', 'hmi_classic_screen_compose', dict(request=dict(capture=after['capture'], screenPath=station[0], station=station_spec(prototypes[0]))))
        summary = composed.get('station') or {}
        report['composed'] = dict(itemCount=summary.get('itemCount'), findings=summary.get('findings'), references=summary.get('memberReferences'),
                                  layoutWarningCount=composed.get('layoutWarningCount'), preflightWarnings=len((composed.get('preflight') or {}).get('warnings') or []))
        check('every station reference is a quoted StationB_DB.HMI member', bool(summary.get('memberReferences')) and all(
            r.startswith('"StationB_DB.HMI".') for r in summary['memberReferences']), json.dumps(summary)[:600])
        candidate = read_artifact(composed['xmlArtifact'])
        check('saved composition keeps rich text unformatted', '<Text><body><p>Messwerte</p></body></Text>' in candidate)
        prepared = call(client, 'prepare-screen', 'change_prepare', dict(kind='hmi_classic_screen_edit', payload=payload(after, {station[0]: dict(xmlArtifact=composed['xmlArtifact'])})))
        applied = call(client, 'apply-screen', 'change_apply', apply_arguments(prepared))
        check('station view applied, compiled, saved', applied.get('state') == 'applied', json.dumps(applied)[:1800])
        screen_status = call(client, 'status-screen', 'change_status', dict(changeId=prepared['changeId'], includeDetails=True))
        errors = compile_errors(screen_status.get('compile'))
        report['screenCompileErrorCounts'] = errors
        check('the station view compiles with 0 errors', bool(errors) and all(e == 0 for e in errors), str(errors))
        final = call(client, 'capture-final', 'hmi_classic_screen_capture', dict(request=dict(projectPath=project, target=hmi_target(device))))
        exported = documents(final)[station[0]]
        check('the native re-export of Station equals the composition', normalized(exported) == normalized(candidate))
        items = [e for layer in ET.fromstring(exported.encode('utf-8')).iter('Hmi.Screen.ScreenLayer') for e in layer.findall('ObjectList/*')]
        report['exportedItems'] = len(items)
        check('the exported station view holds every composed item', len(items) == summary.get('itemCount'), '%s vs %s' % (len(items), summary.get('itemCount')))
        call(client, 'detach', 'tia_detach')
    except Exception as error:
        report['failure'] = repr(error)
    finally:
        if client:
            report['lifetimes'].append(ended(client, watcher))
        persist()
    require(digest(Path(archive['path']).read_bytes()) == archive['sha256'], 'Original fixture archive changed')
    report['completed'] = 'failure' not in report
    persist()
    print(json.dumps(dict(completed=report['completed'], checks=len(report['checks']), failure=report.get('failure'))), flush=True)
    return 0 if report['completed'] else 1


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('host', 'worker', 'fixture-report', 'base'):
        parser.add_argument('--' + name, type=Path, required=True)
    parser.add_argument('--run-native', action='store_true', required=True)
    options = parser.parse_args()
    options.host = options.host.resolve(strict=True)
    options.worker = options.worker.resolve(strict=True)
    options.base = options.base.resolve()
    raise SystemExit(run(options))
