# KeePassXC process-I/O regressions

Portable .NET 8 source-linked service tests using actual OS pipes and owned child processes. The fixture is a synthetic CLI-shaped executable; its database/key-file placeholders are **not KDBX files**. No real KeePassXC, native Windows UI, credential picker or website login acceptance is claimed.

```sh
dotnet build tests/keepass-process/KeePassProcessTests.csproj -c Release -warnaserror
dotnet run --project tests/keepass-process/KeePassProcessTests.csproj -c Release --no-build -- oracle-controls
dotnet run --project tests/keepass-process/KeePassProcessTests.csproj -c Release --no-build -- cleanup-controls
dotnet run --project tests/keepass-process/KeePassProcessTests.csproj -c Release --no-build -- all
```

Run under an owned short `TMPDIR` on Linux. Product-process groups: `healthy` (11 cases), `blocked` (2), `pressure` (2), `all` (15). The full suite intentionally takes about one minute: both public service paths must independently honor the unchanged default thirty-second deadline. Each case has a 38-second outer supervisor deadline and owned process cleanup; timeout assertions require 29–36 seconds, not merely an eventual failure.

The `blocked` fixture never consumes stdin and starts an owned descendant. An unusually large synthetic password creates pipe pressure; it is generated in case-process memory, never placed in arguments, environment, files or reports. This demonstrates a bounded failure-path defect, not normal-password behavior or attribution to a reported user incident. Other controls use independently generated in-memory synthetic passwords. Only public mode/readiness/process-identity metadata and read-only synthetic placeholder files leave memory. Fixture PATH is set only for spawned test-case children, not the parent environment.

Assertions cover exact case-sensitive entry identity, edge/interior credential spaces, empty usernames, exact multiline refusal, key-file/no-password arguments, exact fixed nonzero-exit errors with secret-bearing stderr, blocked stdin, concurrent stdout/stderr draining and cleanup. The service-operation catch never encloses assertions. Wrong-master/missing cases require their exact intended list/read error and redaction, plus a public branch marker written only after fixture argument/input validation on the deliberate exit-7 path. Tests never invoke database discovery against the home directory.

## Harness controls (separate from the 15 cases)

- `oracle-controls`: four deliberately invalid oracle results (unexpected success and unrelated `InvalidOperationException`, each for list/read). The real fixture refusal executes first, then a public test-only injection replaces the captured outcome. Each child **must exit 1** with a fixed failure marker; the supervisor reports control success only when that refusal of the defective oracle is observed with no cleanup error. These are not product passes.
- `cleanup-controls`: four actual residual-process scenarios, each leaving two private fixture descendants on separately redirected pipes. The original case still **fails** because residuals were running after service return. The controls verify fallback cleanup, seven wrong-identity mutations with zero kills and the target still live, disappearance of the first target, and continued cleanup of the second target despite a first-target identity refusal. The deliberately refused target is finally cleaned using its unchanged valid record. `RESULT controls=4 failures=0` means the control expectations were met, not that residual containment passed.
- Production-mutation sensitivity must be replayed in a disposable copy: remove **only** the two nonzero-exit refusal guards from the source-linked service. The corrected `healthy` group must exit 1 with three failing cases (wrong-master/list, wrong-master/read, missing/read); unchanged multiline and other healthy controls still pass. Never mutate the working production service to perform this check.

## Cleanup identity and limits

The supervisor retains the `Process.Start` case object, captures its creation metadata while the child is held at a readiness handshake, and releases it only after publishing immutable cached identity. Every fixture spawn publishes PID, native creation ticks, executable, role, owned root/token and case PID/creation identity, then waits for supervisor validation and live `Process` retention before proceeding. Metadata is published by a same-directory rename. Before fallback termination, the public record must exactly match the retained per-spawn record, and live PID/native creation/executable/root/case binding is revalidated. Each target is attempted independently; a cleanup refusal is retained as a failure and does not erase the primary case failure or prevent remaining-target cleanup. Verified disappearance is benign; an identity mismatch is not.

Linux uses exact `/proc/<pid>/stat` creation ticks; wall-clock `Process.StartTime` can differ between observers and is retained as public provenance, not substituted for native ticks. On non-Linux platforms the record uses `StartTime` ticks; that path is unexecuted here. Retained .NET `Process` objects plus pre-kill checks **do not provide an atomic PID-reuse guarantee on every platform**. No broad name-based cleanup or unrelated process termination is used. Linux zombies are terminated, not running. Root-exits-first inherited-pipe product containment, native Windows process-tree/cancellation semantics and real KeePassXC/KDBX remain unverified. Injected residual cleanup is harness behavior, not product containment acceptance.

Historical RED/review evidence remains separate and immutable. Corrected source requires a new independent review; portable Linux execution and WPF cross-compilation do not establish native/real-CLI acceptance.
