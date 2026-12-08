# Interrupted admitted mutations settled by the worker's late reply: native check (8 December 2026)

Evidence: `local.bridge.late-settlement.20261208`
([summary](../../evidence/local.bridge.late-settlement.20261208.json)). Follows the
[7 November cancellation record](cancellation-20261107.md).

## Before

A field Classic screen apply ran longer than the Host's `--timeout-seconds`. The bridge
returned `TimeoutOutcomeUnknown` while the worker went on to apply, verify and save the
change. The admission was recorded `outcomeUnknown` at the timeout and the worker's reply,
which arrived later on the same pipe, was only logged. The next `change_apply` was refused
with `ResourceBusy` until `engineering_admission_reconcile` released the admission as
`verifiedApplied`, about five minutes of manual work.

## Change

The bridge hands the still-pending read of an interrupted call to the dispatcher. The
admission stays `dispatchIntent` while the worker runs the request and is settled from
the worker's own reply exactly as an in-time reply would settle it: `returned` with
`returned.json`, or a structured failure under the same rule. A pipe lost before the reply
makes it `outcomeUnknown`; a Host that ends first leaves it `dispatchIntent`. Both are
reconciled as before. Nothing is sent again or replayed.

## Run

`scripts/qualify_cancellation.py --interrupt timeout --timeout-seconds 30 --tags 100` on
Debug builds of `b23a8162`, in one owned scratch (TIA Portal V21, CPU 1511-1 PN), 21 of 21
steps. A 100-tag `tag_create` batch makes the apply deliberately long (about 75 s) against
a Host timeout of 30 s.

| Step | Result |
| --- | --- |
| `tia_create_scratch` | `TimeoutOutcomeUnknown` after 30.8 s; admission `dispatchIntent`, `awaitingWorkerReply` |
| Its admission, files only | `returned` with `returned.json` once the scratch existed, no further worker call |
| 100-tag `change_prepare` | Interrupted at 30 s (read-only); read back with `change_status` |
| 100-tag `change_apply` | `TimeoutOutcomeUnknown` after 30.7 s; `details.mutationAdmission` `dispatchIntent`, `awaitingWorkerReply: true` |
| While the worker ran it | `engineering_operation_status` of the admission: `awaitingWorkerReply: true`; `engineering_admission_reconcile` and a repeated `change_apply`: `PreviousOperationRunning`; `project_save`: `ResourceBusy` listing the admission in `awaitingWorkerReplyAdmissionIds`; `change_status progressOnly`: `applying`, `batch-items-preflight` |
| Its admission, files only | `returned` with `returned.json` 44.9 s later |
| `change_status` | `applied`, one `mutation_applied`, `changed_project_saved` |
| Host log | Late `mutation_dispatch` response, held `mutation_end` delivered, `admissionLateSettlement` outcome `returned` |
| Same idempotency key | The recorded result (`applied`); nothing applied again |
| `engineering_admission_reconcile` | `InvalidOperationState`: already settled |
| Tag table | All 100 tags exist once |
| A further `tag_create` in the same TIA | Applied without detach or reconciliation; every admission ends `returned` |

## Not covered

- One owned scratch CPU and one interruption point per call; every late reply here was a
  success. A late structured failure, a pipe lost before the reply, a Host that ends first
  and the cancellation route of the same settlement are covered by managed tests only
  (`tests/TiaMcp.Engineering.Tests/MutationAdmissionChecks.cs`).
- Not rerun on a Classic screen apply; the dispatcher path is the same for every admitted
  mutation.
- Admitted mutations travel to the worker as `mutation_dispatch`, which is not one of the
  bridge's long operations: `tia_create_scratch` timed out at 30 s here, so `change_apply`
  and the other admitted kinds get `--timeout-seconds`, not `--long-timeout-seconds`.
