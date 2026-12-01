# Local protected credential references

The Windows Host provides local credential commands without Siemens installed.
They store bounded opaque bytes with Windows DPAPI CurrentUser and return public,
context-bound references. There is no MCP secret-input/export tool, live provider,
password policy or claim that a PLC/server accepted the credential.

## Create and inspect

Create `binding.json` containing public exact selectors, not credentials:

```json
{
  "resource": {
    "provider": "example-provider",
    "authority": "example-authority",
    "ownerId": "exact-owner-id",
    "resourceKind": "account",
    "resourceId": "exact-account-id"
  },
  "purpose": "runtime-authentication",
  "subjectId": "exact-subject-id"
}
```

These are illustrative identifiers, not discovered Siemens identities. A future
trusted provider must authenticate the authority and canonicalize aliases using
its domain policy. Case and exact strings matter; names alone do not establish
native authorization. The [public contract](../../contracts/protected-credential.v1.schema.json)
rejects extra fields, unknown shapes and invalid identities. Public selectors are
not a secret classifier: never put a password/token/key in them.

Run from a local console (adjust the installed Host path):

```powershell
$stored = & ./host/TiaMcp.Host.exe --credential-store create --binding ./binding.json | ConvertFrom-Json
$stored.reference | ConvertTo-Json | Set-Content -Encoding utf8 ./reference.json
& ./host/TiaMcp.Host.exe --credential-store inspect --binding ./binding.json --reference ./reference.json
& ./host/TiaMcp.Host.exe --credential-store list
```

The prompt does not echo characters. Backspace edits; Escape or Ctrl-C cancels.
There are no secret argument, environment-variable or file-path options. Input
is at most 65,536 bytes. Public binding JSON is bounded to 16 KiB and reference
JSON to 4 KiB; the complete encoded private record is bounded to 128 KiB. For trusted local automation, explicitly add
`--stdin` and write exact bytes to the process input pipe, then close the pipe.
The command cannot certify the source behind a redirected stream. No newline is
removed and binary bytes are preserved; ordinary shell string pipes
may append a newline and therefore change a password. Redirected input without
`--stdin`, empty or oversized input, duplicate/unknown options and malformed
public JSON refuse. UTF-8 public JSON may include a single BOM. Do not use shell
literals, transcripts or temporary plaintext files to supply secrets.

Status includes the public binding/reference, `active` or `retired`, protection
method, `secretReturned: false` and `decryptionVerified`. Only an active inspect
sets the last flag after a real DPAPI decrypt whose buffer is cleared. Create/list
make no readability claim. `list` can recover published public references after
stdout/reply loss; it does not decrypt. Unknown/damaged records refuse rather than
becoming an empty list or a newly generated credential.

## Generations and retirement

A repeated create produces a new independent reference. It never overwrites the
previous encrypted generation or changes an external password. Preserve the prior
reference while an external change or recovery is unresolved. To disable one
reference locally:

```powershell
& ./host/TiaMcp.Host.exe --credential-store retire --binding ./binding.json --reference ./reference.json
```

Retirement is idempotent, persists across processes and leaves ciphertext intact.
It is not server revocation, external rotation, secure erasure or proof of rollback.
The required lifecycle record is atomically replaced using the existing bounded
journal replacement helper. Missing, unreadable or unknown lifecycle state refuses
use; it never defaults to active. Ciphertext and public identity are immutable.
An interrupted creation may retain an orphan lifecycle or temporary encrypted
file, which authorizes no consumption. Orphans count toward the bounded store
capacity; they are not silently adopted or discarded as recovery evidence.

## Ownership, storage and recovery

The CLI stores data in `%LOCALAPPDATA%/TiaMcpProtectedCredentials/default`, outside
the normal artifact/bundle root. `--vault-name` accepts `default` or a 32-character
lowercase hexadecimal namespace, useful for an isolated installation or tests.
A missing Windows profile refuses rather than falling back to the working folder.
Windows application/package filesystem redirection can place this logical folder
in a different physical cache. The resolved physical path is part of the binding:
create and consume in the same execution context. Moving between packaged and
unpackaged contexts is not a qualified migration and may expose a different store.
Directories/files are created with protected current-user-only ACLs. Every operation
rechecks ACL ownership/inheritance/rights and rejects unsafe ACLs, network aliases,
reparse paths and multiply linked files. Existing unsafe ACLs are never repaired
implicitly. A shared OS file lock coordinates processes using that store.

DPAPI entropy binds the canonical vault path, Windows user SID, vault ID, credential
ID and canonical public binding hash. References additionally bind ciphertext
hashes, never plaintext hashes. Changing metadata and recomputing public hashes
cannot change the DPAPI binding. Copying a store to another path is not a supported
migration. Keep the complete store (header, lifecycle and encrypted records) and
original usable Windows profile in any private recovery strategy; ciphertext by
itself does not prove recoverability. Missing metadata never initializes a new
identity over existing files. Profile/key loss, changed permissions or ciphertext
integrity failure refuse with sanitized errors, without plaintext fallback.

This does not defend against the Windows account owner, an administrator or code
running with equivalent access. Such actors can access current-user DPAPI or replay
backups; ACLs are not a remote-provider authentication mechanism or an anti-rollback
hardware counter. No automatic migration, cross-user recovery or plaintext export
is implemented. Preserve unresolved external obligations in the
[engineering journal](engineering-operation-journal.md#external-resources-wa-09-portable-portion);
a readable local credential or restored project cannot satisfy endpoint/trust proof.

## Operation ownership and single dispatch

An immutable engineering plan may carry `credentials`: bounded named slots with
`dispatch` or `recovery` purpose, exact public reference and independently expected
binding. All slots use one vault, and each external account/resource must be
covered by an exact resource or whole-owner reservation. Old plans omit the field,
which preserves their original bytes and hashes.

The trusted Host admission path verifies all current and recovery references and
persists private operation pins before journal acquisition. Each pin identifies the
canonical artifact root, operation ID and immutable plan hash. Pins stay in the
required lifecycle file under version 2; missing pins cannot default to unreserved.
Interrupted pin publication does not authorize dispatch. Retrying acquisition is
idempotent; stopping its prepared/acquired journal releases that obligation.

Local `inspect` and `list` expose these public `operationReferences`. Retirement
reads every referenced journal through its full transition/evidence validator.
Prepared, acquired, checkpoint, dispatch, unknown and recovery states refuse with
`CredentialInUse`; unavailable/corrupt journals refuse with
`CredentialReservationUnresolved`. Retain those artifact roots. Only stopped,
succeeded or independently reconciled operations release the reference, and pin
history and ciphertext survive retirement. A terminal credential-bearing operation
cannot reopen for recovery: prepare a fresh plan with usable references.

`AcquireOperation`, `BeginOperationCheckpoint` and `DispatchOperation` hold the
vault OS lock before the journal lock. Revalidation callbacks receive a frozen
record and never recursively read the journal. Dispatch rechecks all pins and
readability plus the existing exact native target/session/content requirements,
rejects malformed Unicode in session/owner/native identity and probe names before
JSON can replace it, persists the existing one-use `dispatchIntent`, then invokes one synchronous trusted
consumer with only the named dispatch slots. Borrowed buffers are cleared on return
or exception. A consumer failure is sanitized and records `outcomeUnknown` when
possible; persisted intent alone still holds ownership if that write fails. A lost
reply cannot replay the consumer. Returned success is only dispatch intent;
independent readback, preservation and other required gates remain mandatory.

The raw `Use` seam refuses any operation-pinned reference, even after its operation
finishes. Core journal calls carrying references require a trusted credential
verification callback. These callbacks are an adapter trust boundary, like native
reacquisition, not authorization supplied by an MCP caller. Providers must still
hold their native exclusive-access lease across validation and actual invocation.

### Fresh recovery consumption

`RecoverOperation` uses the existing recovery intent once. A trusted adapter supplies
an explicitly reviewed recovery observation and reacquires it under its exclusive
native lease. The exact object, canonical project path, hardware/native owner,
adapter/profile and TIA version must still match the original plan. The recovery
review may have a new session epoch and changed source/content hashes; the fresh
reacquisition must match that review and observe every required probe. The fresh
observation is retained as `recoveryTarget` before any consumer receives bytes.
This is a trusted adapter contract, not an authentication claim from public strings.

Only `recovery` slots reach the recovery consumer. All references must still have
valid active lifecycle pins in the same vault, but dispatch-only ciphertext is not
decrypted: losing the newly used generation must not disable a separately readable
prior generation. Missing recovery bytes or pin metadata refuse before reacquisition.
Borrowed recovery buffers are cleared on return/error, and exception text is sanitized.

External-only recovery can have zero local restore destinations and does not require
an unselected local archive to be readable. Its external baseline and credential pins
still must validate; selecting a local restore requires that exact checkpoint. Its retained target
still records first use and prevents replay after a lost reply or unknown outcome.
Combined recovery reserves explicit new local destinations in the same journal.
No later evidence revision may add a destination or replace/remove the recovery
context. A returned consumer leaves `recoveryIntent`; a failed consumer records
`outcomeUnknown` when possible. Neither releases any original resource or credential.
Independent reconciliation must account for every original resource and each admitted
local destination; project restoration alone never clears an external effect.

Historical credential-bearing recovery records with an already admitted local
destination remain readable without inventing a recovery context. They cannot be
consumed again. Fresh credential recovery admission always requires the reviewed and
reacquired context. Old records without credential requirements retain their previous
serialization and recovery behavior.

Native providers, authenticated external target association, profile/context migration
and recovery against a different or inaccessible original owner remain unqualified.
The current same-owner context must not be weakened to infer a mapping to another
project/object or changed binary/profile. No new public mutation tool or native
provider is enabled by the portable tests.

## Integration and verification boundary

`CredentialVault.Use` is an internal synchronous trusted-consumer seam. It validates
an independently expected binding, refuses pinned/retired/unavailable state and clears
borrowed bytes even when a consumer fails. Consumer failures are sanitized. It is
not a public MCP method. The native consumers are the
[change apply credential route](#change-apply-credential-route) and the UMAC routes of `project_open`,
`project_retrieve` and `project_copy` below; the runtime
Web API and OPC UA logins use the seam inside the Host.
Existing generated scratch CPU credentials keep their separate native format and
restrictions. Do not pass these references as scratch simulation metadata.

## Project open UMAC route

`project_open` opens a UMAC-protected project with a stored password. The credential is bound to
the exact full project path, the UMAC user name and the user type (`project` or `global`):

```json
{
  "resource": {
    "provider": "siemensTiaPortalV21",
    "authority": "C:\\Projects\\Line\\Line.ap21",
    "ownerId": "C:\\Projects\\Line\\Line.ap21",
    "resourceKind": "projectUmac",
    "resourceId": "Engineer"
  },
  "purpose": "projectUmac",
  "subjectId": "projectUser"
}
```

`subjectId` is `projectUser` for a project user and `globalUser` for a global (UMC) user. The path is
the full path as Windows resolves it on the TIA host, so a project moved or copied elsewhere needs a new
credential. Call `project_open` with `path`, `umacUserName`, `umacUserType` and `umacCredential`
(the reference); `vaultName` is optional. In JSON every backslash of the path is doubled.

To learn the exact binding, call `project_open` with `umacUserName` and `umacUserType` but without
`umacCredential`: the Host refuses with `UmacCredentialRequired` before anything is read or opened, and the
refusal carries `expectedBinding`, its hash and the [credential guidance](#credential-guidance). Without
any UMAC argument the worker still passes TIA a callback; it answers nothing, and when TIA asks for a login
the open fails with `UmacCredentialRequired` and a binding template whose user name is a placeholder, instead
of TIA's localized "the project is protected" message.

The Host derives the binding from those arguments and checks the reference against it before anything
is read; a mismatch refuses with `CredentialContextMismatch` and `details.expectedBinding`. It then
decrypts the secret under the vault lock and seals it again with DPAPI CurrentUser under its own entropy:
the `TiaMcp.ProjectOpenUmac.v1` domain, a fresh random nonce, the path, user name, user type, credential
ID and binding hash, each prefixed with its length. The plaintext buffer is pinned and cleared at once.
The tool argument holds only the public reference; the worker receives the user, credential ID, nonce and
envelope over the verified pipe, opens the password into a read-only `SecureString` for this exact path and
user, and passes it to `ProjectComposition.Open(FileInfo, UmacDelegate)` (or the overload with
`ProjectOpenMode.Secondary` for `readOnly`). The `SecureString` is disposed when the open returns.
The nonce only keeps envelopes of different calls apart; unlike a change apply lease, the worker does not record it,
so single use rests on the Host sending each envelope once over the verified pipe.

TIA's login callback is answered once. If TIA asks again, the password was not accepted and is not
resent, so a wrong password cannot repeat and lock the account: the open fails with `UmacLoginRejected`,
or with `UmacLoginFailed` when TIA refuses the first answer. An unprotected project never asks, and the
result says so (`umac.loginRequested: false`). The other refusals are those of the change apply route
(`CredentialUnavailable`, `CredentialRetired`, `CredentialFormatInvalid`, `CredentialStoreBusy`).

TIA V21 words a wrong password as a deactivated account. In the native run the account was not locked by
one wrong attempt: the right password opened the project straight after it.

**Status.** The Host route, the envelope and the worker half are covered by managed tests with real DPAPI.
Checked once natively on 20 November with a project administrator on an owned protected scratch: read-write
and read-only opens, a wrong password and an unprotected project ([record](../verification/feedback-20261120.md)).
Global (UMC) users are not checked, and the feature stays unverified until curated evidence exists. The V19
adapter refuses it.

## Retrieve and copy UMAC route

`project_retrieve` and `project_copy` open the project they produce, so a UMAC-protected one needs the login
too. The V21 public API takes it (`ProjectComposition.Retrieve(FileInfo, DirectoryInfo, UmacDelegate)` and the
overload with `ProjectOpenMode`), and both tools take the same `umacUserName`, `umacUserType`, `umacCredential`
and `vaultName` as `project_open`. The binding has the shape above, but names the exact source that exists
before the call, not the project the call creates:

| Tool | `authority` and `ownerId` of the binding |
| --- | --- |
| `project_retrieve` | the full path of the `.zap21` archive (`archivePath`) |
| `project_copy` | the full path of the open project being copied: the same credential `project_open` used for it |

This departs from "the exact project path" on purpose. The retrieved project's path is only known after the
retrieve: its folder is a new unique directory, and the project name comes from inside the archive. A reference
check against a path that does not exist yet could only run inside TIA's callback, after the archive is extracted
and an admission record is written. Bound to the source, the Host checks the reference before admission and
refuses a mismatch with nothing extracted. The cost: the retrieved project lives at a new path, so opening it
later with `project_open` needs a second credential bound to that path. A successful result names it under
`umac.reopen` (path and `expectedBinding`).

Both tools are admitted mutations, so the password travels like a change apply's: the worker names one
public slot (`umacPassword`, the reference and the binding it resolved from the exact source) in its
`mutation_begin` reply; the Host checks that the slot is the caller's reference, user and type, that a
retrieve's binding names the `archivePath` argument itself, and that the reference matches the binding, then
seals the password with DPAPI CurrentUser under the `TiaMcp.AdmittedUmac.v1` domain, the lease token, the
operation, the source path, user, type, credential ID and binding hash. Only that lease's `mutation_dispatch`
carries the envelope; the `mutation_begin` arguments, whose hash the admission records, hold only the public
reference. A worker that names no slot for a given reference is refused (`CredentialRouteInvalid`), so the
login is never dispatched unsealed. The worker answers TIA's callback once, as for `project_open`.

Refusals before admission write no admission record: a reference for another binding
(`CredentialContextMismatch`), an unreadable or retired one, and a user without a reference, which returns the
exact binding (`UmacCredentialRequired`). `project_copy` of a project this session opened with a UMAC login,
sent without one, is refused the same way, naming the binding of the credential `project_open` used.

When TIA asks for a login during the dispatch and none was given, the call fails with `UmacCredentialRequired`
and a binding template; `extractedProjectPath` reports a project folder TIA left in the destination, if any (without
a callback, TIA was seen extracting the archive before it refused the open; with one this is not yet observed). The
callback leaves that request unanswered and the refusal is raised when TIA returns, because a worker exception
thrown from a TIA callback left the Portal disposed on the simulation download route; only a second request for the
same unanswered login throws. A stored login TIA does not accept fails with `UmacLoginFailed` or `UmacLoginRejected`. These three
outcomes are recorded as returned, not `outcomeUnknown`: the retrieve only read its archive and wrote its new
owned destination, the copy only archived its saved source, so the retry with the credential is not held as
`ResourceBusy`. `project_open_copy` takes no login: it refuses a project opened with one before closing it
(`UmacOpenCopyUnsupported`); use `project_copy` with the login, then `project_open` of the copy.
`engineering_admission_reconcile` of a held UMAC retrieve retrieves the archive without a login and therefore
holds it.

**Status.** Offline only: the Host route, the envelope, the worker half and the admission outcome are covered by
managed tests with real DPAPI. Not run natively: whether TIA calls the callback before or after extracting,
how it reports a callback that answers nothing, retrieve as primary and copy as secondary with a login, and
global users.

## Credential guidance

A user once typed a UMAC password into the chat because the refusal said only that the project was protected.
Every refusal that names a binding to store now carries `credentialGuidance`: `UmacCredentialRequired`, `SafetyLoginRequired`,
`CredentialContextMismatch`, `CredentialUnavailable` and `CredentialRetired` of the UMAC routes and of the change
apply route. It holds:

- `neverInChat`: the password is never typed or pasted into the chat, a tool argument or a file; only the user
  enters it, at the hidden prompt of the local command;
- `steps`: save `expectedBinding` as `binding.json`, run the command in a local console, call the tool again with
  the printed `reference` object as `umacCredential` (or, for a binding template, first ask the user for the UMAC
  user name and type only and call the tool with `umacUserName` and `umacUserType` to get the exact binding);
- `command`: `TiaMcp.Host.exe --credential-store create --binding binding.json`, with this Host's own executable
  path and `--vault-name` for a non-default vault;
- `binds`: which exact path the credential is bound to, and the link to this page.

`expectedBindingSha256` is the hash the printed reference must carry.

## Change apply credential route

Block protection changes (`block_protect`, `block_unprotect` and
`block_write_protection_set`), the CPU protection level (`hardware_cpu_parameters`
with `protectionLevel`, see [engineering workflows](../guides/engineering-workflows.md))
and the safety program login of an F-block change
([editing the safety program](../guides/engineering-workflows.md#editing-the-safety-program))
take a vault secret through this route. The only other paths that hand a vault secret to a worker are
the [project open UMAC route](#project-open-umac-route) and the [retrieve and copy UMAC route](#retrieve-and-copy-umac-route).

**Create one credential per block and protection.** The worker derives the expected
binding from the exact target; copy `plcPath` and the block `path` from `project_inventory`:

```json
{
  "resource": {
    "provider": "siemensTiaPortalV21",
    "authority": "/projects/P/devices/PLC_1/items/PLC_1/plc/PLC_1",
    "ownerId": "/projects/P/devices/PLC_1/items/PLC_1/plc/PLC_1/blocks/FB_Motor",
    "resourceKind": "blockProtection",
    "resourceId": "knowHow"
  },
  "purpose": "blockProtection",
  "subjectId": "blockPassword"
}
```

`resourceId` is `knowHow` for know-how protection and `write` for write protection.
Enter the password itself, without quotes: 1 to 4,096 bytes of UTF-8, stored exactly.
Protect and unprotect of one block use the same credential. A write-protection
password change needs a second credential with the same binding (`newCredential`).
A renamed or moved block, or a project copied under another name, needs a new
credential, because the binding names the paths.

**The CPU protection level takes the full-access password**, bound to the CPU. The
authority is the `plcPath`; the owner is the CPU item, which is the `plcPath` without
its `/plc/<name>` suffix:

```json
{
  "resource": {
    "provider": "siemensTiaPortalV21",
    "authority": "/projects/P/devices/PLC_1/items/PLC_1/plc/PLC_1",
    "ownerId": "/projects/P/devices/PLC_1/items/PLC_1",
    "resourceKind": "cpuProtection",
    "resourceId": "fullAccess"
  },
  "purpose": "cpuProtection",
  "subjectId": "fullAccessPassword"
}
```

Every change of the level sets this password again from the reference. V21 cannot
read a CPU password back, so device compilation is the evidence that one is set.
V21 exposes the CPU's `PlcAccessLevelProvider` only after an access-level mode is
written, and refuses to set the level while UMAC runtime access is enabled on the
device ("This operation cannot be performed because runtime access is enabled"); the
change then fails after its checkpoint and needs `change_restore`. Every owned scratch
CPU has runtime access enabled (its generated runtime user), so the CPU level is not
natively qualified: its typed refusals passed natively, setting the level did not
([record](../verification/cpu-protection-20261030.md)).

**The safety program password** is used only to log on to the safety offline
program of one F-CPU for one F-block change (`LoginToSafetyOfflineProgram`); no route
sets, changes or revokes it. It is bound like the CPU protection level, with its own
purpose and resource:

```json
{
  "resource": {
    "provider": "siemensTiaPortalV21",
    "authority": "/projects/P/devices/PLC_1/items/PLC_1/plc/PLC_1",
    "ownerId": "/projects/P/devices/PLC_1/items/PLC_1",
    "resourceKind": "safetyProgram",
    "resourceId": "offlineProgram"
  },
  "purpose": "safetyProgram",
  "subjectId": "safetyProgramPassword"
}
```

The change payload names it as `safetyCredential` (slot `safetyCredential`). A
change that needs it and names none refuses at prepare with `SafetyLoginRequired`,
whose details carry `expectedBinding` and the credential guidance. The worker logs on
once, after admission and before the checkpoint, and logs off before it reads the
safety state and the outcome fingerprint. A wrong stored password ends as
`SafetyLoginFailed` with nothing saved and is never retried. Not natively qualified.

**Prepare** names the slots. The preview lists each slot with its `vaultName`,
reference and expected binding; no secret is read.

**Apply.** The worker returns the same public slots when it opens the shared mutation
lease. Before admission, the Host checks each slot: the purpose is one it routes
(`blockProtection`, `cpuProtection`, `safetyProgram`) and the binding names a TIA V21 resource of that
purpose, the reference's `bindingSha256` matches the binding, the record exists, is
active and not pinned to an engineering operation, the store is free, and the secret
is UTF-8. Under the vault lock it decrypts the secret and immediately seals it again
with DPAPI CurrentUser. The entropy binds the lease token, change ID, preview hash,
slot, credential ID and binding hash, each prefixed with its length. The plaintext
buffer is pinned, so the garbage collector cannot copy it, and cleared at once. Only the
`mutation_dispatch` of that lease carries the sealed envelopes, over the Host-created
current-user pipe whose peer process is verified. The worker opens each envelope into a
read-only `SecureString` before the checkpoint and once more for the native call, and
clears the envelopes when the dispatch returns. A new lease cannot open an old envelope.
A begin reply that names slots without a lease token is refused; the Host cannot end
a lease without its token, and `tia_detach` releases it.

| Refusal | When | State |
| --- | --- | --- |
| `CredentialContextMismatch` | The reference is bound to another target, purpose or protection; `details.expectedBinding` names the binding. Also when an envelope does not open for this apply. | Before admission (worker case: before the checkpoint) |
| `CredentialUnavailable` | Record missing, unreadable or not decryptable | Before admission |
| `CredentialRetired` | Reference retired | Before admission |
| `CredentialAdmissionRequired` | Reference pinned by an engineering operation | Before admission |
| `CredentialStoreBusy` | Another holder keeps the vault lock past the bounded wait | Before admission |
| `CredentialFormatInvalid` | Secret is not 1 to 4,096 bytes of strict UTF-8 | Before admission |
| `CredentialRouteInvalid` | Malformed or duplicate slots, slots in more than one vault, a purpose the Host does not route, a binding whose provider or resource kind does not match its purpose, or slots on an operation other than `change_apply` | Before admission |
| `CredentialRequired` | The worker received no envelope for a slot | Before the checkpoint |
| `CredentialPolicyViolation` | TIA's password policy refuses the password (V21: 8 to 120 characters with a digit, a special character, upper and lower case) | In the native call, after the checkpoint; the change is `recovery_required` and the block unchanged |

A refusal before admission leaves no admission record, and the change stays `prepared`.
TIA checks its password policy only in the native call, so create credentials that meet it.
A correctly bound credential holding the wrong password also fails only there, as
`EngineeringError` ("The password used was rejected"), with the block unchanged.
Block protection is natively qualified on an owned scratch CPU (`local.block_protection.20261030`,
rerun on the hardened route as `local.block_protection.rerun.20261030`,
[record](../verification/block-protection-20261030.md)).

**What is retained.** Preview, change journal, admission record and responses hold only
the reference and its public binding. The checkpoint archive is TIA's own archive of
the project before the change. After `block_protect` it holds the unprotected block.
After `block_unprotect` it holds the block still protected with the same password.
TIA keeps its own protection data in the project; no Host secret or envelope is in
it. `change_restore` needs no credential. The restored project keeps its name and
paths, so unprotecting the restored block again takes the same credential reference.
An interrupted apply is reconciled without the secret, and the single-use lease means
a lost reply cannot replay the native call.

**Limits.** Like the vault, the route does not defend against the Windows account owner
or an administrator. Retiring a credential after the lease opened does not recall the
envelope already sealed for that one apply.

A binding names the target and the protection, not the change kind: a credential that
protects a block also unprotects it, as its password does in TIA itself. A protect-only
grant would need a second, kind-specific binding that the worker offers next to the
general one, and naming the kind in the existing binding would change every binding
hash and invalidate existing credentials, so it is not built (decision of 30 October).
The seal binds the exact prepared change, whose preview hash covers its kind and
payload, so one sealed envelope never serves another change.

The Host uses Microsoft's
[System.Security.Cryptography.ProtectedData 11.0.0](https://www.nuget.org/packages/System.Security.Cryptography.ProtectedData/11.0.0).
The [DPAPI sample](https://github.com/dotnet/docs/blob/main/standard/security/snippets/how-to-use-data-protection/net/csharp/sample.cs)
and [ACL-at-creation API](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemaclextensions.create?view=net-10.0)
underpin the platform usage. Package metadata, license and notices are retained in
`third-party/` and included in portable bundle verification.

Managed tests exercise actual local DPAPI/ACL and separate processes; the CLI harness
uses disposable random synthetic secrets over redirected stdin. Fake key sequences
cover console input editing/cancellation; physical-console acceptance, a different
Windows user, lost/roamed profiles, real key/password recovery and Siemens/native
provider acceptance remain unexecuted. See the current [execution queue](../history/offline-execution-20261016.md).
