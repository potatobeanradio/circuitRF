# WSP — worker-evaluated devices: reuse the instance across sweep points, send only nonzero entries

**Status (2026-12-08): R-wsp-1 built; R-wsp-2 deferred.** A worker that says `"statelessInstances": true` in its describe reply (`centry_worker` does) has a released instance kept for the next create with the same type and parameters (16 per process, the least recently released destroyed first), and runs as several processes (`DeviceWorkerPool`, up to the core count), so a run's parallel benches no longer queue on one channel. The registry resolves one name at a time, so those benches start one pool, not one worker each. A model report over a family of sizes ran about ten times faster, with the same numbers; a DC sweep's instance set-ups fell by more than an order of magnitude. Gate: `WorkerInstanceReuseTests`.

Read:
- `src/Core/Devices/External/DeviceWorkerProvider.cs` (`Create`) and `DeviceWorkerInstance.cs` (`EvaluateBatch`, `Decode`);
- `src/Core/Devices/External/ExternalDeviceModel.cs` (`PrefersBatchEvaluate`, `EvaluateBatch`);
- `src/Engine/ParametricSweepEngine.cs`, which elaborates the circuit again at every sweep point;
- `src/Engine/HarmonicBalance/HbNewton.cs`, the batched evaluation path (one round trip per Newton iteration);
- `tools/senior-worker/centry_worker.c` (`cmd_create`, `cmd_eval`) and `worker_proto.h`.

## Why

A model-library part whose core a device worker evaluates (`ExtDevice`, model-library format § worker) runs harmonic
balance correctly, but costs far more per sweep point than a built-in model of the same transistor. It was measured on
a compiled transistor core with 30 terminals, at 29 GHz with 5 harmonics, in a Release build:

| Run | Total | Worker evaluations | Other notable cost |
|---|---|---|---|
| Power sweep, 105 levels (`parametric_sweep` over Pin) | 2.16 s | 158 ms (7 %) | an instance `create` at every point: 10.7 ms × 105 ≈ 1.1 s |
| Loadpull, 17 loads × 13 levels | 1.79 s | 501 ms (28 %) | `Decode` 166 ms; the HB linear solve 384 ms |

Round trips are already batched: HB sends the whole time grid (32 points) once per Newton iteration, and a batched point
costs about 14 µs, against about 22 µs for a single round trip. Two costs remain.

1. **A new instance at every sweep point.** A parametric sweep elaborates the circuit again at each point, so each
   point creates a new worker instance. The library's instance setup is about 10.7 ms; one evaluation is about
   14 µs. When only a source's power changes, the device's parameters are identical from point to point.
2. **Dense matrices on the wire.** Each point returns I and Q (n each) and G and C (n × n each): 1,860 doubles for
   n = 30. On that core only 47 of the 900 G entries and 28 of the 900 C entries are ever nonzero, so about 96 % of
   the bytes sent and decoded are zeros.

## What to build

**R-wsp-1: reuse a worker instance across sweep points.** Within one run, an `ExternalDeviceModel` whose provider,
device type, parameters, temperature and connected-terminal count are all unchanged takes over the instance the
previous point created, instead of creating a new one. Dispose the instances that no later point used when the run
ends. Gate: a 105-point power sweep returns results identical to today's, bit for bit, with exactly one `create`
(count it through a wrapping provider, as the measurement harness did). Expected effect: about half of a native power
sweep's time.

**R-wsp-2: send only nonzero entries.** On `create` the worker reports each matrix's sparsity pattern, and `eval`
returns values only, in that order. Fall back to dense for a worker that does not report a pattern, so the protocol
stays compatible. Gate: `verify-centry.py` and the senior-worker checks pass, and results are identical. Expected
effect: 10–25 % of a loadpull with a 30-terminal core.

Neither step changes results, so each gate is bit identity against the current path.
