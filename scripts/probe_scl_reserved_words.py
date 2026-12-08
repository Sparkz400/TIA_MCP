"""Native probe of SCL reserved identifiers, and the native check of the source pre-flight that refuses them.

On 8 December 2026 a UDT source that declared the member `Counter` unquoted failed TIA's generate-from-source; the change
went to recovery_required and TIA had to be restarted. This runner builds the evidence for the offline pre-flight
(src/TiaMcp.Openness.V21/SclReservedIdentifiers.cs) on one owned scratch; no user project is opened or changed.

--mode probe (any build): the TagImportFixture helper (scl-probe) generates one small SCL source per (word, position) in
the owned scratch, records whether TIA accepted it and which objects and member names it created, and deletes everything
the probe created. Nothing is saved.
  1. controls: unquoted `Counter` as a UDT member must fail, `"Counter"` and a neutral name must pass; otherwise stop.
  2. matrix: a few words in every position a name or a reference can take (declarations, code, DB start values, calls).
  3. sweep: every candidate of fixtures/scl-reserved-words/candidates.json in each declaration position.
report.json keeps every probe row; summary.json lists, per word, the positions TIA refused.
--shapes titles (or a list of shape names) probes only those shapes after the controls, compiled, into shapes.json: the
title and header shapes check that TIA reads `TITLE = <text>` and header values as text.

--mode refusal (a build with the pre-flight): change_prepare of type_source_upsert and source_upsert with an unquoted
reserved member must be refused with SclReservedIdentifier, issue no changeId and leave the project inventory (external
sources, blocks, types, IsModified) unchanged; the quoted variant must then apply and read back.
"""
import argparse
import json
import subprocess
import uuid
from pathlib import Path

from smoke_mcp import Client, ROOT

HELPER = ROOT / 'scripts/native/TagImportFixture/bin/Debug/net48/TagImportFixture.exe'
CANDIDATES = ROOT / 'fixtures/scl-reserved-words/candidates.json'

# One source per position; {w} is the probed word as written, {q} the same word quoted.
POSITIONS = {
    'udt-member': 'TYPE "RwType"\nVERSION : 0.1\n   STRUCT\n      {w} : Int;\n   END_STRUCT;\nEND_TYPE\n',
    'db-member': 'DATA_BLOCK "RwDb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      {w} : Int;\n   END_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n',
    'fb-input': 'FUNCTION_BLOCK "RwFb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_INPUT\n      {w} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'fb-static': 'FUNCTION_BLOCK "RwFb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR\n      {w} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'fc-temp': 'FUNCTION "RwFc" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_TEMP\n      {w} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n',
    'fc-constant': 'FUNCTION "RwFc" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR CONSTANT\n      {w} : Int := 1;\n   END_VAR\nBEGIN\nEND_FUNCTION\n',
    'struct-in-var': 'FUNCTION "RwFc" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_TEMP\n      s : Struct\n         {w} : Int;\n      END_STRUCT;\n   END_VAR\nBEGIN\nEND_FUNCTION\n',
    'type-name': 'TYPE {w}\nVERSION : 0.1\n   STRUCT\n      a : Int;\n   END_STRUCT;\nEND_TYPE\n',
    'block-name': 'FUNCTION {w} : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n',
    'fb-name': 'FUNCTION_BLOCK {w}\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'db-name': 'DATA_BLOCK {w}\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      a : Int;\n   END_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n',
    'ob-name': 'ORGANIZATION_BLOCK {w}\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nBEGIN\nEND_ORGANIZATION_BLOCK\n',
    # References to a name declared quoted: are they accepted unquoted?
    'code-local': 'FUNCTION "RwFc" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_TEMP\n      {q} : Int;\n   END_VAR\nBEGIN\n   #{w} := 1;\nEND_FUNCTION\n',
    'code-bare': 'FUNCTION "RwFc" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_TEMP\n      {q} : Int;\n   END_VAR\nBEGIN\n   {w} := 1;\nEND_FUNCTION\n',
    'code-member':'FUNCTION "RwFc" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_TEMP\n      s : Struct\n         {q} : Int;\n      END_STRUCT;\n   END_VAR\nBEGIN\n   #s.{w} := 1;\nEND_FUNCTION\n',
    'db-start-value': 'DATA_BLOCK "RwDb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      {q} : Int;\n   END_STRUCT;\nBEGIN\n   {w} := 5;\nEND_DATA_BLOCK\n',
    'db-start-value-path': 'DATA_BLOCK "RwDb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      {q} : Struct\n         a : Int;\n      END_STRUCT;\n   END_STRUCT;\nBEGIN\n   {w}.a := 5;\nEND_DATA_BLOCK\n',
    'db-start-value-member': 'DATA_BLOCK "RwDb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      s : Struct\n         {q} : Int;\n      END_STRUCT;\n   END_STRUCT;\nBEGIN\n   s.{w} := 5;\nEND_DATA_BLOCK\n',
    'db-start-value-array': 'DATA_BLOCK "RwDb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n   STRUCT\n      {q} : Array[0..1] of Int;\n   END_STRUCT;\nBEGIN\n   {w}[1] := 5;\nEND_DATA_BLOCK\n',
    'idb-start-value': 'FUNCTION_BLOCK "RwFb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR\n      {q} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n\nDATA_BLOCK "RwIdb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nNON_RETAIN\n"RwFb"\nBEGIN\n   {w} := 5;\nEND_DATA_BLOCK\n',
    'call-parameter':'FUNCTION "RwCallee" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR_INPUT\n      {q} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n\nFUNCTION "RwCaller" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nBEGIN\n   "RwCallee"({w} := 1);\nEND_FUNCTION\n',
}
NAMES = ('type-name', 'block-name', 'fb-name', 'db-name', 'ob-name')
DECLARATIONS = ['udt-member', 'db-member', 'fb-input', 'fb-static', 'fc-temp', 'fc-constant', 'struct-in-var', 'type-name', 'block-name']
MATRIX_WORDS = ['Counter', 'Timer', 'Name', 'Step', 'Max', 'Time', 'T1', 'MW0', 'IF', 'Value']
# Extra shapes the pre-flight's tokenizer must read correctly, probed with a neutral name and with Counter.
SHAPES = {
    'comma-list-neutral': 'FUNCTION "RwFc" : Void\nVERSION : 0.1\n   VAR_TEMP\n      a, b : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n',
    'comma-list-reserved': 'FUNCTION "RwFc" : Void\nVERSION : 0.1\n   VAR_TEMP\n      a, Counter : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n',
    'attribute-before-colon': 'FUNCTION_BLOCK "RwFb"\nVERSION : 0.1\n   VAR\n      Counter {{ ExternalAccessible := \'False\'}} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'attribute-before-colon-quoted': 'FUNCTION_BLOCK "RwFb"\nVERSION : 0.1\n   VAR\n      "Counter" {{ ExternalAccessible := \'False\'}} : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'lowercase-keyword-type': 'TYPE "RwType"\nVERSION : 0.1\n   STRUCT\n      counter : Int;\n   END_STRUCT;\nEND_TYPE\n',
    'array-member': 'TYPE "RwType"\nVERSION : 0.1\n   STRUCT\n      Counter : Array[0..1] of Int;\n   END_STRUCT;\nEND_TYPE\n',
    'jump-label': 'FUNCTION "RwFc" : Void\nVERSION : 0.1\nBEGIN\n   GOTO Counter;\n   Counter: ;\nEND_FUNCTION\n',
    'jump-label-neutral': 'FUNCTION "RwFc" : Void\nVERSION : 0.1\nBEGIN\n   GOTO Skip;\n   Skip: ;\nEND_FUNCTION\n',
    # Titles and header values: does TIA read them as text, so that keywords there neither declare nor fail?
    'title-neutral': 'FUNCTION_BLOCK "RwFb"\nTITLE = Motor block\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'title-keywords': 'FUNCTION_BLOCK "RwFb"\nTITLE = begin of var struct type function data\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'title-apostrophe': 'FUNCTION_BLOCK "RwFb"\nTITLE = Counter\'s block\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'title-code': 'FUNCTION "RwFc" : Void\nTITLE = VAR_TEMP Counter : Int; END_VAR\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n',
    'title-declaration': 'FUNCTION "RwFc" : Void\nTITLE = x END_FUNCTION FUNCTION "RwFc2" : Void\n{{ S7_Optimized_Access := \'TRUE\' }}\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n',
    'header-neutral': 'FUNCTION_BLOCK "RwFb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nAUTHOR : Me\nFAMILY : Fam\nNAME : Nm\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'header-keywords': 'FUNCTION_BLOCK "RwFb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nAUTHOR : Var\nFAMILY : Type\nNAME : Struct\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
    'header-reserved': 'FUNCTION_BLOCK "RwFb"\n{{ S7_Optimized_Access := \'TRUE\' }}\nAUTHOR : Counter\nFAMILY : Timer\nNAME : Begin\nVERSION : 0.1\n   VAR\n      Speed : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n',
}
TITLE_SHAPES = [name for name in SHAPES if name.startswith(('title-', 'header-'))]


def candidates():
    data = json.loads(CANDIDATES.read_text(encoding='utf-8'))
    words, seen = [], set()
    for word in [*data['keywords'], *data['addresses'], *data['dataTypes'], *[w for group in data['extras'].values() for w in group]]:
        if word not in seen:  # case variants are probes of their own
            seen.add(word)
            words.append(word)
    return words


def probe(position, word, compile=False):
    return {'id': f'{position}:{word}', 'source': POSITIONS[position].format(w=word, q=f'"{word}"'), 'compile': compile}


def accepted(row, word):
    """TIA accepted the source. Sweep rows (no compile): generation did not throw and created an object, for a type or
    block name one of that name. Compiled rows (controls, matrix): additionally every created object is consistent and
    the word is there by name."""
    created = row.get('created') or []
    if not row.get('generated') or not created:
        return False
    named = row['id'].split(':', 1)[0] in NAMES and word is not None
    if named and not any(c['name'].lower() == word.strip('"').lower() for c in created):
        return False  # generated under another name (FUNCTION FC : Void creates FC65535): the declared name did not survive
    if 'compile' not in row:
        return True
    names = {c['name'] for c in created} | {m for c in created for m in c.get('members') or []}
    return all(c.get('consistent') for c in created) and (word is None or word.strip('"') in names)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--mode', choices=['probe', 'refusal'], required=True)
    parser.add_argument('--artifacts', type=Path, required=True)
    parser.add_argument('--host', type=Path, default=ROOT / 'src/TiaMcp.Host/bin/Debug/net10.0-windows/TiaMcp.Host.exe')
    parser.add_argument('--worker', type=Path, default=ROOT / 'src/TiaMcp.Openness.V21/bin/Debug/net48/TiaMcp.Openness.V21.exe')
    parser.add_argument('--positions', help='Comma-separated sweep positions (default: every declaration position; none: no sweep)')
    parser.add_argument('--matrix', help='Comma-separated matrix positions (default: every position plus the shapes; none: no matrix)')
    parser.add_argument('--shapes', help='Comma-separated shape names, or titles (the title and header shapes): probe only these after the controls')
    args = parser.parse_args()
    root = args.artifacts.resolve()
    # A worktree's own artifacts folder is often too deep for TIA's 143-character project path limit (ProjectPathTooLong);
    # the main checkout's artifacts folder is accepted too.
    common = Path(subprocess.run(['git', 'rev-parse', '--path-format=absolute', '--git-common-dir'], cwd=ROOT, text=True,
                                 capture_output=True, check=True).stdout.strip())
    if not any(root.is_relative_to(base.resolve()) for base in (ROOT / 'artifacts', common.parent / 'artifacts')):
        raise SystemExit('Artifacts must stay under the repository artifacts directory.')
    root.mkdir(parents=True, exist_ok=False)
    client = Client(args.host.resolve(), 900, ['--worker', str(args.worker.resolve()), '--artifacts', str(root)])
    report = {'completed': False, 'mode': args.mode, 'steps': []}

    def save():
        (root / 'report.json').write_text(json.dumps(report, indent=1, default=str), encoding='utf-8')

    def record(name, data):
        report['steps'].append({'name': name, 'result': data})
        save()
        print(name, flush=True)
        return data

    def helper(mode, auth, timeout=7200):
        done = subprocess.run([str(HELPER), mode, str(auth)], text=True, capture_output=True, timeout=timeout)
        if done.returncode != 0:
            raise RuntimeError(f'{mode} failed: {done.stdout[-4000:]} {done.stderr[-2000:]}')
        return done.stdout

    def native(auth, probes):
        (root / 'scl-probes.json').write_text(json.dumps(probes), encoding='utf-8')
        results = root / 'scl-probe-results.jsonl'
        results.unlink(missing_ok=True)
        helper('scl-probe', auth)
        rows = [json.loads(line) for line in results.read_text(encoding='utf-8').splitlines() if line.strip()]
        assert [r['id'] for r in rows] == [p['id'] for p in probes], 'probe rows out of order or missing'
        return rows

    try:
        client.request('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {}, 'clientInfo': {'name': 'scl-reserved-words', 'version': '1'}})
        client.notify('notifications/initialized')
        record('host_build_identity', client.tool('host_build_identity'))
        started = client.tool('tia_start')
        assert record('owned start', started)['ownsPortalProcess'] is True
        record('owned scratch', client.tool('tia_create_scratch'))
        project = client.tool('tia_session_status')['projects'][0]
        plc = client.tool('project_inventory')['plcs'][0]['path']
        auth = root / 'authorization.json'
        auth.write_text(json.dumps(dict(ownsPortalProcess=True, creationTool='tia_create_scratch', processId=started['processId'],
                                        projectPath=project['path'])), encoding='utf-8')
        if args.mode == 'probe':
            run_probe(args, auth, native, record, report)
        else:
            run_refusal(client, plc, auth, helper, record)
        report['completed'] = True
    finally:
        try:
            record('tia_detach', client.request('tools/call', {'name': 'tia_detach', 'arguments': {}}).get('structuredContent'))
        finally:
            report['hostClose'] = client.close()
            save()
            print(('PASSED ' if report['completed'] else 'FAILED ') + str(root / 'report.json'))
    return 0 if report['completed'] else 1


def run_probe(args, auth, native, record, report):
    controls = [probe('udt-member', 'Counter', True), probe('udt-member', '"Counter"', True), probe('udt-member', 'Value', True)]
    rows = record('controls', native(auth, controls))
    if accepted(rows[0], 'Counter') or not accepted(rows[1], 'Counter') or not accepted(rows[2], 'Value'):
        raise RuntimeError('Controls do not reproduce the field case (unquoted Counter refused, quoted Counter and Value accepted); stopping.')
    if args.shapes:
        names = TITLE_SHAPES if args.shapes == 'titles' else args.shapes.split(',')
        rows = record('shapes', native(auth, [{'id': f'shape:{name}', 'source': SHAPES[name].format(), 'compile': True} for name in names]))
        report['shapes'] = {row['id']: {'accepted': accepted(row, None), 'created': row.get('created'), 'message': row.get('message')} for row in rows}
        (Path(auth).parent / 'shapes.json').write_text(json.dumps(report['shapes'], indent=1), encoding='utf-8')
        return
    matrix_positions = [] if args.matrix == 'none' else args.matrix.split(',') if args.matrix else list(POSITIONS)
    matrix = [probe(position, word, True) for word in MATRIX_WORDS for position in matrix_positions]
    if not args.matrix:
        matrix += [{'id': f'shape:{name}', 'source': source.format(), 'compile': True} for name, source in SHAPES.items()]
    rows = record('matrix', native(auth, matrix))
    report['matrix'] = {row['id']: accepted(row, None if row['id'].startswith('shape:') else row['id'].split(':', 1)[1]) for row in rows}
    if args.positions == 'none':
        return
    positions = args.positions.split(',') if args.positions else DECLARATIONS
    words = candidates()
    sweep = [probe(position, word) for word in words for position in positions]
    rows = record('sweep', native(auth, sweep))
    summary = {}
    for row in rows:
        position, word = row['id'].split(':', 1)
        entry = summary.setdefault(word, {'refused': [], 'accepted': []})
        entry['accepted' if accepted(row, word) else 'refused'].append(position)
    report['summary'] = summary
    (Path(auth).parent / 'summary.json').write_text(json.dumps(summary, indent=1), encoding='utf-8')
    record('sweep summary', {'words': len(summary), 'refusedSomewhere': sum(1 for e in summary.values() if e['refused']),
                             'refusedEverywhere': sum(1 for e in summary.values() if not e['accepted'])})


RESERVED_TYPE = 'TYPE "RwField"\nVERSION : 0.1\n   STRUCT\n      Position : Int;\n      Counter : Int;\n   END_STRUCT;\nEND_TYPE\n'
RESERVED_FB = ('FUNCTION_BLOCK "RwFieldFb"\n{ S7_Optimized_Access := \'TRUE\' }\nVERSION : 0.1\n   VAR\n      Timer : Int;\n   END_VAR\n'
               'BEGIN\n   #Timer := 1;\nEND_FUNCTION_BLOCK\n')
NEUTRAL_FC = 'FUNCTION "RwNeutralFc" : Void\n{ S7_Optimized_Access := \'TRUE\' }\nVERSION : 0.1\n   VAR_TEMP\n      Value : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION\n'


def run_refusal(client, plc, auth, helper, record):
    def inventory(label):
        return record(f'inventory {label}', json.loads(helper('scl-inventory', auth, timeout=600)))

    def refused(kind, payload):
        result = client.request('tools/call', {'name': 'change_prepare', 'arguments': {'kind': kind, 'plcPath': plc, 'payload': payload}})
        content = result.get('structuredContent') or {}
        error = content.get('error') or {}
        assert result.get('isError') and error.get('code') == 'SclReservedIdentifier', result
        assert 'changeId' not in content, content
        return record(f'{kind} refused', error)

    before = inventory('before')
    assert before['isModified'] is False, before
    error = refused('type_source_upsert', {'source': RESERVED_TYPE, 'expectedTypeNames': ['RwField']})
    hit = error['details']['identifiers'][0]
    assert (hit['line'], hit['word'], hit['quoted']) == (5, 'Counter', '"Counter"'), error
    refused('source_upsert', {'language': 'SCL', 'source': RESERVED_FB, 'expectedBlockNames': ['RwFieldFb']})
    # A batch item goes through the same preparation; the batch keeps the code and names the item.
    error = refused('source_upsert', {'items': [{'language': 'SCL', 'source': NEUTRAL_FC, 'expectedBlockNames': ['RwNeutralFc']},
                                                {'language': 'SCL', 'source': RESERVED_FB, 'expectedBlockNames': ['RwFieldFb']}]})
    assert error['details']['index'] == 1, error
    after = inventory('after refusals')
    assert after == before, (before, after)

    # The quoted variants apply; TIA's own generated source of each is kept (it must pass the pre-flight too, and shows how
    # TIA writes such a name).
    applied_ids = []
    for kind, payload, read, key, name in (
            ('type_source_upsert', {'source': RESERVED_TYPE.replace('Counter :', '"Counter" :'), 'expectedTypeNames': ['RwField']}, 'type_read', 'typeName', 'RwField'),
            ('source_upsert', {'language': 'SCL', 'source': RESERVED_FB.replace('Timer :', '"Timer" :'), 'expectedBlockNames': ['RwFieldFb']}, 'block_read', 'blockName', 'RwFieldFb')):
        prepared = client.tool('change_prepare', {'kind': kind, 'plcPath': plc, 'payload': payload})
        applied = client.tool('change_apply', {'changeId': prepared['changeId'], 'previewHash': prepared['previewHash'],
                                               'idempotencyKey': uuid.uuid4().hex, 'checkpointSave': True, 'compile': True, 'save': True})
        record(f'{kind} quoted variant applied', {'state': applied['state'], 'changeId': prepared['changeId']})
        applied_ids.append(prepared['changeId'])
        assert applied['state'] == 'applied', applied
        generated = client.tool(read, {'plcPath': plc, key: name, 'format': 'generatedSource'})
        path = next(a['path'] for a in generated['export']['artifacts'] if Path(str(a['path'])).suffix.lower() in ('.scl', '.udt', '.db'))
        text = Path(path).read_text(encoding='utf-8-sig')
        (Path(auth).parent / f'{name}.generated.scl').write_text(text, encoding='utf-8')
        record(f'{name} generated source', text)
    final = inventory('after quoted applies')
    assert {'RwField'} <= set(final['types']) and 'RwFieldFb' in final['blocks'], final
    # On main a successful apply still leaves its temporary TiaMcp_<changeId> external source (removed on failure and success by
    # the temporary-source cleanup change); anything else new would be unexpected.
    left = sorted(set(final['externalSources']) - set(before['externalSources']))
    assert set(left) <= {f'TiaMcp_{change_id}' for change_id in applied_ids}, left
    record('temporary sources left by the applies', left)


if __name__ == '__main__':
    raise SystemExit(main())
