# Admitted writes get the long bridge deadline: native check (8 December 2026)

Evidence: `local.bridge.long-deadline.20261208`
([summary](../../evidence/local.bridge.long-deadline.20261208.json)). Follows the
[late-reply settlement record](late-reply-settlement-20261208.md#not-covered), whose runs
found the gap.

## Before

An admitted mutation reaches the worker as `mutation_dispatch`, which was not one of the
bridge's long operations. So `change_apply`, `change_restore`, `tia_create_scratch` and the
other admitted writes got `--timeout-seconds`, not `--long-timeout-seconds`, although the
Host options said otherwise: `tia_create_scratch` timed out at Host timeouts of 30 s and 180 s.

## Change

The bridge remembers the operation that the worker's current mutation lease admitted (the
last `mutation_begin` it answered, until `mutation_end` or a lost connection) and gives that
lease's `mutation_dispatch` the deadline of that operation. The admitted writes listed under
[Host options](../guides/deployment.md#host-options) get the larger of
`--long-timeout-seconds` and `--timeout-seconds`. `library_open`, the watch qualification
fixtures and component window steps keep `--timeout-seconds`, and so does `mutation_begin`.
`--queue-timeout-seconds` is unchanged. Managed test: "Bridge admitted dispatch gets the
deadline of the operation its lease admitted" (`tests/TiaMcp.Tests/Program.cs`).

## Run

`scripts/qualify_long_deadline.py` on Debug builds of `cf83bb7e` in an owned scratch (TIA
Portal V21, CPU 1511-1 PN), Host `--timeout-seconds 30 --long-timeout-seconds 900`, 9 of 9
steps. A 100-tag `tag_create` batch with checkpoint save, compile and save makes the apply
longer than the ordinary timeout.

| Step | Result |
| --- | --- |
| `tia_create_scratch` | Answered after 107.5 s, no timeout; on 8 December it timed out at 30 s |
| 100-tag `change_prepare` (not admitted) | `TimeoutOutcomeUnknown` at 30.0 s, as before; read back with `change_status` |
| 100-tag `change_apply` | Answered after 58.6 s, no timeout; `applied`, one `mutation_applied`, `changed_project_saved` |
| Tag table | All 100 tags exist once |
| Admissions | `scratch_create` and `change_apply` both `returned` in time; no late `mutation_dispatch` response in the Host log |

## Not covered

- One owned scratch CPU, one run. `change_restore`, `project_copy`, `project_upgrade`,
  `project_retrieve`, `simulation_download`, `simulation_provision_scratch_credential` and
  `plc_station_upload` take the same dispatch path and are covered by the managed test's
  rule only.
- A call that outlasts `--long-timeout-seconds` still ends `TimeoutOutcomeUnknown` and is
  settled by the worker's late reply, as in the
  [late-reply settlement record](late-reply-settlement-20261208.md).
- `change_prepare` is not admitted and keeps `--timeout-seconds`.
