"""Native probe for xref_query on a large global DB (docs/TODO.md: "TIA crash on a whole-DB cross-reference query").

On a field project, xref_query on a large global DB with nested UDT members, maxItems 400 and no memberPath returned
EngineeringError (Siemens.Engineering.NonRecoverableException) and the TIA Portal process ended; six seconds earlier the
same DB with memberPath had answered. This probe rebuilds that shape on an owned scratch project only and records which
call, if any, ends TIA. No user project is opened or changed; TIA runs only as an instance this worker starts (tia_start).

Phases (each a separate run, each its own Host and its own headless TIA instance):

  build  tia_start, tia_create_scratch, then UDTs (three levels, arrays), a large global DB XrBig, a small global DB XrBits,
         --users FCs/FBs reading and writing XrBig members, and the memberPath fixture FCs on XrBits; compiled and saved.
         report.json names the project path for the next phase.
  run    tia_start, project_open --project, then --steps, e.g. "whole,whole,member:Inputs.Sensors,sleep:6,whole".
         Each step records duration, the result shape or the error, and whether the TIA process is still alive.
  member tia_start, project_open --project, then the memberPath matrix on XrBits (the array-element confirmation).

Step syntax: whole | whole:<maxItems> | member:<memberPath> | memberMax:<maxItems>:<memberPath> | sleep:<seconds> |
status | db:<blockName> (switch the target block, default XrBig; db:- is the whole PLC, for callgraph and symboltrace only) |
callgraph[:<maxItems>] (call_graph on the target block) | symboltrace:<symbol> (symbol_trace of a native name, maxItems 500) |
apply:<slice|extra|clean|hw|tag> (an in-session change of the fixture, see EDITS).
The xref_query, call_graph and symbol_trace steps save their full result as stepNN.json next to report.json.
"""
import argparse
import json
import time
import uuid
from pathlib import Path

from smoke_mcp import Client, ROOT

TYPES = '''TYPE "XrStatus"
VERSION : 0.1
   STRUCT
      Ok : Bool;
      Fault : Bool;
      Code : Int;
      Bits : Array[0..15] of Bool;
   END_STRUCT;

END_TYPE

TYPE "XrSensor"
VERSION : 0.1
   STRUCT
      Value : Real;
      Raw : Int;
      Status : "XrStatus";
      History : Array[0..7] of Real;
   END_STRUCT;

END_TYPE

TYPE "XrSide"
VERSION : 0.1
   STRUCT
      Sensors : Array[1..32] of "XrSensor";
      Enable : Bool;
      Cmd : Array[0..31] of Bool;
   END_STRUCT;

END_TYPE

TYPE "XrStation"
VERSION : 0.1
   STRUCT
      Axis : Array[1..4] of "XrSensor";
      Mode : Int;
      Done : Bool;
   END_STRUCT;

END_TYPE

TYPE "XrCell"
VERSION : 0.1
   STRUCT
      Speed : Real;
      Run : Bool;
   END_STRUCT;

END_TYPE

TYPE "XrUnit"
VERSION : 0.1
   STRUCT
      Cell : "XrCell";
      Count : Int;
   END_STRUCT;

END_TYPE
'''
TYPE_NAMES = ['XrStatus', 'XrSensor', 'XrSide', 'XrStation', 'XrCell', 'XrUnit']

DBS = '''DATA_BLOCK "XrBig"
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
NON_RETAIN
   STRUCT
      Inputs : "XrSide";
      Outputs : "XrSide";
      Station : Array[1..20] of "XrStation";
      Bit : Array[0..63] of Bool;
      Line : Struct
         Unit : "XrUnit";
         Spare : Array[1..8] of "XrUnit";
      END_STRUCT;
   END_STRUCT;


BEGIN

END_DATA_BLOCK

DATA_BLOCK "XrBits"
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
NON_RETAIN
   STRUCT
      Bit : Array[0..63] of Bool;
      Spot : Array[0..63] of Bool;
      Unit : "XrUnit";
   END_STRUCT;


BEGIN

END_DATA_BLOCK
'''

# The memberPath confirmation fixture (docs/TODO.md "memberPath false negative on array elements").
MEMBER_FIXTURE = '''FUNCTION "XrConst" : Void
VERSION : 0.1
BEGIN
   "XrBits".Bit[45] := TRUE;
   "XrBits".Bit[46] := FALSE;
   "XrBits".Spot[45] := TRUE;
   "XrBits".Spot[46] := FALSE;
   "XrBits".Unit.Cell.Speed := 1.5;
END_FUNCTION

FUNCTION "XrVar" : Void
VERSION : 0.1
   VAR_TEMP
      i : Int;
   END_VAR

BEGIN
   FOR #i := 0 TO 63 DO
      "XrBits".Bit[#i] := FALSE;
   END_FOR;
END_FUNCTION

FUNCTION "XrTake" : Void
VERSION : 0.1
   VAR_IN_OUT
      Arr : Array[0..63] of Bool;
   END_VAR

BEGIN
   #Arr[0] := NOT #Arr[0];
END_FUNCTION

FUNCTION "XrWhole" : Void
VERSION : 0.1
BEGIN
   "XrTake"(Arr := "XrBits".Bit);
END_FUNCTION
'''
MEMBER_FIXTURE_NAMES = ['XrConst', 'XrVar', 'XrTake', 'XrWhole']

BITS_DB = '''DATA_BLOCK "XrBits"
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
NON_RETAIN
   STRUCT
      Bit : Array[0..63] of Bool;
      Spot : Array[0..63] of Bool;
      Unit : "XrUnit";%s
   END_STRUCT;


BEGIN

END_DATA_BLOCK
'''
TMP_FC = '''FUNCTION "XrTmp" : Void
VERSION : 0.1
BEGIN
   %s
   "XrBits".Bit[7] := NOT "XrBits".Bit[8];
END_FUNCTION
'''
# In-session edits of the run phase, after the field sequence of 3 December (members added and removed, a temporary block,
# bit slices): step apply:<name>.
EDITS = {
    # A PLC tag, and an FC that uses it and a DB member: whether V21 names a tag reference bare (XrTag) or quoted ("XrTag")
    # decides whether the analysis walk asks for its object (CrossReferenceMemberFilter.IsMemberText). One list, applied in order.
    'tag': [('tag_table_create', {'tagTableName': 'XrTags'}),
            ('tag_create', {'tagTableName': 'XrTags', 'name': 'XrTag', 'dataTypeName': 'Bool', 'logicalAddress': '%M300.0'}),
            ('source_upsert', {'language': 'SCL', 'expectedBlockNames': ['XrTagUse'], 'source': '''FUNCTION "XrTagUse" : Void
VERSION : 0.1
BEGIN
   "XrTag" := NOT "XrTag";
   "XrBits".Bit[1] := "XrTag";
END_FUNCTION
'''})],
    'slice': ('source_upsert', {'language': 'SCL', 'expectedBlockNames': ['XrSlice'], 'source': '''FUNCTION "XrSlice" : Void
VERSION : 0.1
BEGIN
   "XrBits".Unit.Count.%X3 := TRUE;
   "XrBits".Unit.Count.%B1 := 16#0F;
   "XrBig".Station[1].Mode.%X0 := NOT "XrBig".Station[2].Mode.%X1;
END_FUNCTION
'''}),
    'extra': ('source_upsert', {'language': 'SCL', 'expectedBlockNames': ['XrBits', 'XrTmp'],
                                'source': BITS_DB % '\n      Extra : Array[0..9] of "XrSensor";' + '\n'
                                + TMP_FC % '"XrBits".Extra[3].Status.Ok := "XrBits".Extra[4].Status.Bits[2];'}),
    # Member kinds a field DB held near its top and the fixture lacked: hardware identifiers and IEC timer instances.
    'hw': ('source_upsert', {'language': 'SCL', 'expectedBlockNames': ['XrHw', 'XrHwUse'], 'source': '''DATA_BLOCK "XrHw"
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
NON_RETAIN
   STRUCT
      Head : Struct
         A : Bool;
         N : Int;
      END_STRUCT;
      Hw : Struct
         IoSystem : HW_IOSYSTEM;
         Flag : Bool;
         Submodule : HW_SUBMODULE;
      END_STRUCT;
      T1 : TON_TIME;
      Pt1 : Time;
      T2 : TON_TIME;
      Pt2 : Time;
      Items : Array[1..4] of "XrUnit";
   END_STRUCT;


BEGIN

END_DATA_BLOCK

FUNCTION "XrHwUse" : Void
VERSION : 0.1
   VAR_TEMP
      r : Int;
      state : Array[0..1023] of Bool;
      sub : HW_SUBMODULE;
   END_VAR

BEGIN
   #r := DeviceStates(LADDR := "XrHw".Hw.IoSystem, MODE := 2, STATE := #state);
   #sub := "XrHw".Hw.Submodule;
   "XrHw".Hw.Flag := #sub = 0;
   "XrHw".T1(IN := "XrHw".Head.A, PT := "XrHw".Pt1);
   "XrHw".T2(IN := "XrHw".T1.Q, PT := "XrHw".Pt2);
   "XrHw".Head.A := NOT "XrHw".T2.Q;
   "XrHw".Items[2].Cell.Speed := "XrHw".Items[3].Cell.Speed;
   "XrHw".Head.N := #r;
END_FUNCTION
'''}),
    'clean': ('source_upsert', {'language': 'SCL', 'expectedBlockNames': ['XrBits', 'XrTmp'],
                                'source': BITS_DB % '' + '\n' + TMP_FC % '"XrBits".Spot[7] := TRUE;'}),
}


def user_block(k):
    """One user of XrBig: constant indices spread over the DB, a variable index, a whole-UDT access."""
    a, b, c, d = k % 32 + 1, (k * 7) % 32 + 1, k % 32, k % 16
    s, s2, x, e = k % 20 + 1, (k * 3) % 20 + 1, k % 4 + 1, k % 64
    body = f'''   "XrBig".Inputs.Sensors[{a}].Value := "XrBig".Outputs.Sensors[{b}].Value + 1.0;
   "XrBig".Station[{s}].Axis[{x}].Status.Ok := "XrBig".Inputs.Cmd[{c}];
   "XrBig".Station[{s}].Axis[{x}].Status.Bits[{d}] := NOT "XrBig".Station[{s2}].Done;
   "XrBig".Bit[{e}] := "XrBig".Inputs.Sensors[{a}].Status.Fault;
   FOR #i := 0 TO 7 DO
      "XrBig".Inputs.Sensors[{a}].History[#i] := "XrBig".Outputs.Sensors[{b}].History[#i];
   END_FOR;
   "XrBig".Station[{s}].Mode := "XrBig".Station[{s}].Mode + 1;
   "XrBig".Line.Spare[{k % 8 + 1}].Cell.Speed := "XrBig".Line.Unit.Cell.Speed;
'''
    if k % 5 == 4:
        name = f'XrFb{k:03d}'
        return name, f'''FUNCTION_BLOCK "{name}"
VERSION : 0.1
   VAR
      Copy : "XrSensor";
   END_VAR
   VAR_TEMP
      i : Int;
   END_VAR

BEGIN
{body}   #Copy := "XrBig".Station[{s}].Axis[{x}];
END_FUNCTION_BLOCK
'''
    name = f'XrFc{k:03d}'
    return name, f'''FUNCTION "{name}" : Void
VERSION : 0.1
   VAR_TEMP
      i : Int;
   END_VAR

BEGIN
{body}END_FUNCTION
'''


def sanitize(value):
    """Session results list every TIA process on the machine with the project it has open; keep only this worker's."""
    if isinstance(value, dict):
        return {k: sanitize(v) for k, v in value.items() if k != 'portals'}
    if isinstance(value, list):
        return [sanitize(v) for v in value]
    return value


def shape(value, limit=8):
    """A compact view of an xref_query result: counts and a few sources, enough to compare runs."""
    if not isinstance(value, dict):
        return value
    refs = value.get('references') or []
    out = {'completeness': value.get('completeness'), 'rows': len(refs)}
    for key in ('memberPath', 'matchCounts'):
        if key in value:
            out[key] = value[key]
    out['sources'] = [{'name': r['source'].get('name'), 'memberChain': r['source'].get('memberChain'),
                       'references': [{'name': x.get('name'),
                                       'locations': [{k: l.get(k) for k in ('memberMatch', 'access', 'referencedAsName', 'referenceLocation')}
                                                     for l in (x.get('locations') or [])[:4]]}
                                      for x in (r.get('references') or [])[:4]]}
                      for r in refs[:limit]]
    return out


def analysis_shape(value):
    """Counts of a call_graph or symbol_trace result, enough to compare a worker before and after a change."""
    if not isinstance(value, dict):
        return value
    out = {'completeness': value.get('completeness')}
    for key in ('nodes', 'edges', 'unresolvedCalls', 'instanceRelationships', 'matches', 'readers', 'writers', 'callers',
                'references', 'unknownOrIndirect'):
        if isinstance(value.get(key), list):
            out[key] = len(value[key])
    for key in ('queryResolution', 'warnings'):
        if key in value:
            out[key] = value[key]
    identities = [e for k in ('edges', 'references') for row in (value.get(k) or [])
                  for e in ((row.get('evidence') or row).get(side) for side in ('source', 'target')) if isinstance(e, dict)]
    identities += [m for m in (value.get('matches') or []) if isinstance(m, dict)]
    out['identities'] = {'withObject': sum(1 for e in identities if e.get('hasEngineeringObject')),
                         'withoutObject': sum(1 for e in identities if not e.get('hasEngineeringObject')),
                         'withBlockPath': sum(1 for e in identities if e.get('blockPath'))}
    return out


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('phase', choices=['build', 'run', 'member'])
    parser.add_argument('--artifacts', type=Path, required=True, help='New directory for this run; keep it short (TIA limits project paths to 143 characters).')
    parser.add_argument('--project', type=Path, help='Project file (.ap21) of the build phase, for run and member.')
    parser.add_argument('--steps', default='whole,whole,member:Inputs.Sensors,whole')
    parser.add_argument('--users', type=int, default=300)
    parser.add_argument('--host', type=Path, default=ROOT / 'src/TiaMcp.Host/bin/Debug/net10.0-windows/TiaMcp.Host.exe')
    parser.add_argument('--worker', type=Path, default=ROOT / 'src/TiaMcp.Openness.V21/bin/Debug/net48/TiaMcp.Openness.V21.exe')
    parser.add_argument('--host-option', action='append', default=[], help='Extra Host option, e.g. --enable-xref-reference-filter (repeatable).')
    args = parser.parse_args()
    root = args.artifacts.resolve()
    root.mkdir(parents=True, exist_ok=False)
    client = Client(args.host.resolve(), 900, ['--worker', str(args.worker.resolve()), '--artifacts', str(root), *args.host_option])
    report = {'phase': args.phase, 'completed': False, 'binaries': {'host': str(args.host.resolve()), 'worker': str(args.worker.resolve())},
              'steps': [], 'toolCalls': client.tool_calls}

    def save_report():
        (root / 'report.json').write_text(json.dumps(report, indent=2, default=str), encoding='utf-8')

    def record(name, data=None, **extra):
        data, extra = sanitize(data), sanitize(extra)
        report['steps'].append({'name': name, 'result': data, **extra})
        save_report()
        print(name, json.dumps(extra, default=str)[:300], flush=True)
        return data

    def call(name, arguments=None):
        """A tool call that keeps refusals as data: (ok, value, seconds)."""
        started = time.monotonic()
        try:
            result = client.request('tools/call', {'name': name, 'arguments': arguments or {}})
        except (TimeoutError, RuntimeError) as error:  # HostExited is a RuntimeError: the step that ended the Host is the finding.
            return False, {'transportError': type(error).__name__, 'message': str(error)[:4000]}, round(time.monotonic() - started, 2)
        seconds = round(time.monotonic() - started, 2)
        value = result.get('structuredContent')
        if value is None:
            text = '\n'.join(item['text'] for item in result.get('content', []) if item.get('type') == 'text')
            try:
                value = json.loads(text)
            except json.JSONDecodeError:
                value = text
        return not result.get('isError'), value, seconds

    def status():
        ok, value, _ = call('tia_session_status')
        if not ok:
            return {'error': value}
        if not isinstance(value, dict):
            return {'error': value}
        own = [p for p in value.get('portals') or [] if p.get('ownedByThisWorker') or p.get('thisWorker')]
        return {'attached': value.get('attached'), 'processId': value.get('processId'), 'ownPortals': own}

    def apply(kind, plc, payload):
        ok, prepared, seconds = call('change_prepare', {'kind': kind, 'plcPath': plc, 'payload': payload, 'includeDetails': False})
        if not ok:
            raise RuntimeError(f'change_prepare {kind}: {json.dumps(prepared)[:3000]}')
        ok, applied, apply_seconds = call('change_apply', {'changeId': prepared['changeId'], 'previewHash': prepared['previewHash'],
                                                           'idempotencyKey': uuid.uuid4().hex, 'checkpointSave': True, 'compile': True, 'save': True})
        if not ok or applied.get('state') != 'applied':
            raise RuntimeError(f'change_apply {kind}: {json.dumps(applied)[:3000]}')
        return {'state': applied['state'], 'prepareSeconds': seconds, 'applySeconds': apply_seconds}

    try:
        client.request('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {},
                                      'clientInfo': {'name': 'xref-whole-db-probe', 'version': '1'}})
        client.notify('notifications/initialized')
        record('host_build_identity', client.tool('host_build_identity'))
        record('tia_start', client.tool('tia_start'))
        if args.phase == 'build':
            scratch = record('tia_create_scratch', client.tool('tia_create_scratch'))
            report['scratch'] = {k: scratch.get(k) for k in ('artifactDirectory', 'project', 'projectPath')}
            plc = client.tool('project_inventory', {'includeHardware': False, 'maxItems': 5})['plcs'][0]['path']
            record('type_source_upsert', apply('type_source_upsert', plc, {'source': TYPES, 'expectedTypeNames': TYPE_NAMES}))
            record('source_upsert DBs', apply('source_upsert', plc, {'language': 'SCL', 'source': DBS, 'expectedBlockNames': ['XrBig', 'XrBits']}))
            record('source_upsert member fixture', apply('source_upsert', plc, {'language': 'SCL', 'source': MEMBER_FIXTURE, 'expectedBlockNames': MEMBER_FIXTURE_NAMES}))
            users = [user_block(k) for k in range(args.users)]
            for start in range(0, len(users), 100):
                chunk = users[start:start + 100]
                record(f'source_upsert users {start}..{start + len(chunk) - 1}',
                       apply('source_upsert', plc, {'language': 'SCL', 'source': '\n'.join(s for _, s in chunk), 'expectedBlockNames': [n for n, _ in chunk]}))
            info = client.tool('tia_session_status')
            report['projects'] = info.get('projects')
        else:
            if args.project is None:
                raise SystemExit('--project is required for run and member.')
            ok, opened, seconds = call('project_open', {'path': str(args.project.resolve())})
            record('project_open', opened if not ok else {'project': opened.get('project')}, ok=ok, seconds=seconds)
            if not ok:
                raise RuntimeError('project_open failed')
            plc = client.tool('project_inventory', {'includeHardware': False, 'maxItems': 5})['plcs'][0]['path']
            record('status before', status())
            if args.phase == 'member':
                ok, value, seconds = call('xref_query', {'plcPath': plc, 'blockName': 'XrBits', 'maxItems': 2000})
                record('whole XrBits', value, ok=ok, seconds=seconds)
                for member in ['Bit[45]', 'Bit[44..49]', 'Bit', 'Bit[50..53]', 'Spot[44..49]', 'Spot[50..53]', 'Bitt', 'Unit.Cell.Speed', 'Unit.Cell', 'Unit']:
                    ok, value, seconds = call('xref_query', {'plcPath': plc, 'blockName': 'XrBits', 'memberPath': member, 'maxItems': 400})
                    record(f'member {member}', value, ok=ok, seconds=seconds)
            else:
                block = 'XrBig'
                for step in args.steps.split(','):
                    kind, _, rest = step.partition(':')
                    if kind == 'sleep':
                        time.sleep(float(rest))
                        record(step)
                        continue
                    if kind == 'db':
                        block = None if rest == '-' else rest
                        record(step)
                        continue
                    if kind == 'status':
                        record(step, status())
                        continue
                    if kind == 'apply':
                        changes = EDITS[rest] if isinstance(EDITS[rest], list) else [EDITS[rest]]
                        try:
                            results = [apply(change_kind, plc, payload) for change_kind, payload in changes]
                            record(step, results[0] if len(results) == 1 else results)
                        except RuntimeError as error:
                            record(step, str(error)[:3000], ok=False)
                        continue
                    if kind in ('callgraph', 'symboltrace'):
                        # The analysis walk (AddAnalysisSources) asks TIA for the engineering object of the queried block's own
                        # source and of its block and type references only, never of a member source.
                        arguments = {'plcPath': plc, 'maxItems': int(rest or 500) if kind == 'callgraph' else 500, 'includeXmlEvidence': False}
                        if block is not None:
                            arguments['blockName'] = block
                        if kind == 'symboltrace':
                            arguments['symbol'] = rest
                        ok, value, seconds = call('call_graph' if kind == 'callgraph' else 'symbol_trace', arguments)
                        alive = status()
                        record(step, analysis_shape(value) if ok else value, ok=ok, seconds=seconds, arguments=arguments, after=alive)
                        full = root / f'step{len(report["steps"]):02d}.json'
                        full.write_text(json.dumps(sanitize(value), indent=1, default=str), encoding='utf-8')
                        if not ok and not alive.get('ownPortals'):
                            record('stopped: TIA no longer listed for this worker')
                            break
                        continue
                    if block is None:
                        raise SystemExit(f'{step} needs a block: db:- is for callgraph and symboltrace only')
                    arguments = {'plcPath': plc, 'blockName': block, 'maxItems': 400}
                    if kind == 'whole' and rest:
                        arguments['maxItems'] = int(rest)
                    elif kind == 'member':
                        arguments['memberPath'] = rest
                    elif kind == 'memberMax':
                        limit, _, member = rest.partition(':')
                        arguments['maxItems'] = int(limit)
                        arguments['memberPath'] = member
                    elif kind != 'whole':
                        raise SystemExit(f'Unknown step {step}')
                    ok, value, seconds = call('xref_query', arguments)
                    alive = status()
                    record(step, shape(value) if ok else value, ok=ok, seconds=seconds, arguments=arguments, after=alive)
                    full = root / f'step{len(report["steps"]):02d}.json'
                    full.write_text(json.dumps(sanitize(value), indent=1, default=str), encoding='utf-8')
                    if not ok and not alive.get('ownPortals'):
                        record('stopped: TIA no longer listed for this worker')
                        break
        report['completed'] = True
    finally:
        try:
            record('tia_detach', client.request('tools/call', {'name': 'tia_detach', 'arguments': {'terminateOwnedIfRunning': True}}).get('structuredContent'))
        except Exception as error:  # The Host or worker may be gone after a TIA crash; the report says so.
            record('tia_detach failed', str(error)[:2000])
        report['hostClose'] = client.close()
        save_report()
        print(('PASSED ' if report['completed'] else 'FAILED ') + str(root / 'report.json'))


if __name__ == '__main__':
    main()
