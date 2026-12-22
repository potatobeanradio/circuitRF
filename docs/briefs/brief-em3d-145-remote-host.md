# Brief 145 — 3D EM solvers on a remote Linux host, over SSH

**Tag:** `R-em3d145-n`
**Design:** `docs/design/em-3d.md` §7.3 (the *Remote host* row) and §7.5. Discussion #124.
**Followed by:** `brief-em3d-146-remote-circuitrf.md`, which runs circuit simulation, planar EM and thermal on the same
hosts. The connection, the saved hosts and the Settings page are built here and shared, so nothing in them is about 3D EM.
**Area:** a new `src/Design/Remote/` (the hosts, the connection, staging, the supervisor);
`src/Design/Em3d/PalaceRunner.cs` (`IPalaceRunner`), `src/Design/Em3d/Wsl/` (what it shares),
`src/Design/Em3d/PalaceRun.cs` (`RunProcess`), `src/Design/Em3d/OpenEmsRun.cs` (`RunPort`),
`src/Design/Em3d/SolverDiscovery.cs`, the three legs under `src/Design/Em3d/Solvers/`, `src/Cli`'s `em` and `solver`
verbs, a new `src/Ui/Views/Dialogs/RemoteSettingsView.axaml`, `SettingsView.Topics.cs`, and `Em3dSolverSettingsView.axaml`
(what it shows while a host is chosen); `src/Cli/Serve` (the `remote` tool and the instructions), `ReferenceLibrary`, and
two new user pages. Findings go in `src/Design/RESOLVED.md` and, for the Settings page, `src/Ui/RESOLVED.md`.

Four milestones, each shippable alone: **M1** the host, the SSH layer, reconnecting, the host's limits and Palace; **M2** the
host's queue and its estimates; **M3** EMerge; **M4** openEMS.

## The gap

A 3D EM problem can be larger than the computer it is drawn on. Palace can run natively or, on Windows, in the Linux
subsystem; EMerge and openEMS run natively only. Nothing sends a solve to a workstation on the network. What works today is
installing circuitRF on the workstation as well and running `circuitrf em` there on a shared or copied workspace.

The use this is built around: start a run at work from a laptop, undock, go home, connect again, and get the results. So a
run belongs to the host once it has started, and the connection is only how it is watched.

## What already exists to build on

- **Every mesher and solver is a separate program started in one loop**, `PalaceRun.RunProcess(ProcessStartInfo, …)`: the
  log, the stages, cancellation and the memory ceiling are all there. `ssh` is one more program for it to start.
- **Where Palace runs is already an interface.** `IPalaceRunner` has a native and a Linux-subsystem implementation. The
  second stages two files, runs Palace in its own process group, brings the CSVs back, publishes the Touchstone, and only
  then brings the saved fields as one `tar` stream checked against a file list.
- **Discovery inside a Linux system** that is not this one: `SolverDiscovery.Subsystem.cs` (circuitRF's own installs, Spack,
  conda, then a login shell's `PATH`), `WslPalace.FindMpiLauncher`, `WslSession.Cores`, `WslSession.ParseFree`.
- **EMerge is self-contained in its run directory**: `problem.json` and the driver script go in, `.npy` arrays, `run.json`
  and `emerge.log` come out, and it makes its own mesh. The memory question is asked and answered on the driver's standard
  input and output (`EmergeRun.AskArgument`).
- **openEMS** takes one directory per port: the model file and its kernel files in, probe text files and field dumps out.

What does not carry over: the subsystem runner reads and writes the Linux files through a Windows share
(`IWsl.WindowsPath`), which SSH has no equivalent of; and openEMS is steered **during** the solve through local files, the
probes read every half second and the `ABORT` file written when they have decayed.

## Decisions made

**D1. The host is a place, not a solver setting.** A host is saved once and any kind of work can be sent to it. Each kind
of work has one choice, *This computer* or a saved host. 3D EM is the one kind this brief adds, and its choice applies to
Palace, EMerge and openEMS alike; brief 146 adds circuit simulation, planar EM and thermal. Hosts and choices are per
user, stored with the application's preferences. They are never written to a `.c3d` or a `.cem`: those travel to people
who do not have that host, and a result does not depend on where it was computed.

**D2. circuitRF runs the `ssh` already on the computer, and holds no credential.** No SSH library and no new dependency.
The host is what the user would type after `ssh`: an alias from their SSH configuration, or `user@host`. Port, key, jump
host and user belong in that configuration. Every call carries `BatchMode=yes`, so anything that would prompt (a password,
a passphrase, an unknown host key) is a refusal in words, never a hang. Host key checking is never relaxed.

**D2a. The login is the user's own account on the host.** circuitRF has no accounts, users or passwords of its own. Whoever
can sign in with `ssh` can run jobs, as that account, with its files, its limits and no administrator rights. Signing in is
by SSH key. A key with a passphrase works through the SSH agent, and a company sign-on works when `ssh` connects with it
without asking. A host that insists on a typed password or a second factor is refused, unless the user's SSH configuration
keeps open a connection they made in a terminal, which SSH on Windows cannot do.

**D3. The host runs 64-bit Linux and already has the solver.** The install assistant does not install over SSH in this
brief. The refusal names the solver, the host, where circuitRF looked, and that solver's installation page.

**D4. The run directory here stays the one that counts.** Inputs are written here, staged under `~/.circuitrf/runs/<key>/` on
the host, and results are brought back here before anything reads them. Everything after the solve (the Touchstone, the
`.npy`, the field plots, SAR) is unchanged. Palace's mesh is still made here by the local Gmsh.

**D5. One supervisor holds the run on the host, and does not need the connection.** A constant shell script, sent with the
run and never spliced with a value, detaches from the login that started it and starts the solver as its own process group.
Everything it says and everything the solver prints goes to files in the run's folder on the host. It takes its orders from
a control file there: pass this line to the solver, write openEMS's `ABORT` file, stop. This computer reads the files from
where it left off and appends the orders, so being connected, connected again, or never disconnected are the same thing.
Stop ends the whole group, TERM and then KILL after 5 s.

**D6. A lost connection does not stop the run.** circuitRF keeps trying to reconnect, says that it is, and carries on where
it left off. This holds through sleep, a change of network, and circuitRF being closed and opened again. So that nothing is
left for good on someone else's workstation, the supervisor itself stops a run nobody has connected to for 3 days, and
deletes a finished run's folder after 7. Both are the host's settings (D8).

**D7. Automatic never picks a host.** A solve goes to another computer only because the user chose it.

**D8. The host decides what it will take.** How much memory, how many jobs, how long: these belong to the machine and not to
whoever connects to it, so they are kept on the host, in one small text file that the supervisor reads. It is plain
`key = value` lines, because a host may have only a solver and no circuitRF to edit it with. Every key has a default, so a
host needs no file at all.

**D9. A job that cannot fit is refused before it is sent; a job that does not fit yet waits.** The default is one job at a
time. Most of these solves use every core, so two side by side finish no sooner and can exhaust the memory between them.

**D10. No service runs on the host.** Each waiting job's supervisor watches the queue's folder and starts when its turn
comes. There is nothing to install, nothing to start at boot, and nothing to fail while nobody is using it.

## M1 — the host, the SSH layer, and Palace

- **R-em3d145-1 The session.** Lift what the subsystem code asks of a Linux system into one interface: run a command and
  read it, start a supervised program, send files, list files with sizes, bring files back as one `tar` stream, cores,
  available memory. `WslSession` and the new `SshSession` both implement it, and discovery, the MPI launcher search and the
  field stream are written once against it. The subsystem keeps its share-copy fallback. `SshSession`, the saved hosts, the
  quoting, the staging and the supervisor live in `src/Design/Remote/` and name no solver; only the 3D runners know Palace,
  EMerge or openEMS.
- **R-em3d145-2 Quoting.** Unlike `wsl.exe --exec`, `ssh` joins its arguments with spaces and hands the result to the remote
  login shell. One function builds the remote command, single-quoting every argument. A host beginning with `-` is
  refused, and `--` goes before the destination.
- **R-em3d145-3 Noise.** A login script that prints text would otherwise corrupt a version string or a `tar` stream. Every
  reply begins after a marker line circuitRF asked for; what comes before it is ignored.
- **R-em3d145-4 Finding `ssh`.** `PATH`, then on Windows the system's own OpenSSH folder. The 32-bit build must look through
  `Sysnative`, as `WslExe` does. None found is a refusal naming the Windows optional feature.
- **R-em3d145-5 Staging.** The folder's key is a hash of this computer's name and the run directory, so two computers, or two
  setups, never share one. It is readable by the user's account only, holds a fingerprint of the inputs, and is removed when
  its results are back here.
- **R-em3d145-6 Palace.** An `SshPalaceRunner` behind `IPalaceRunner`, with the same order as the subsystem's: CSVs and
  `palace.json`, the results published, then the fields, counted in MB. The second-mode and face-mode checks run there too.
- **R-em3d145-7 Memory is checked before anything is sent.** Cores, GPUs and memory are the host's. The estimate a local run
  makes (Palace's from the mesh) is compared with the host's, and Simulate says one of three things before it stages a file:
  - *It fits:* the run starts.
  - *It cannot fit*, even with the host idle: a refusal with both numbers, and what would make it smaller, as here.
  - *It does not fit now:* the sentence says how much is in use and by how many jobs. In M1 the user is offered **Send
    anyway** or **Cancel**; from M2 the job waits its turn.

  Available memory is what the host reports, so other people's programs count. The check is made again on the host in the
  moment before the solver starts, since a job may have waited. An estimate can be wrong, so the supervisor still ends
  the run when the host's available memory or the staging volume's free space falls below the floors a local run is held to.
  A remote solve does not count against the solves running on this computer (`ActiveSolves`).
- **R-em3d145-8 Settings ▸ Remote.** One new topic, after *Solvers*, holds everything about running elsewhere. It has two
  parts, and a user with no host sees only *Add host…* and one line saying what a host is for.
  - **Hosts.** A list of saved hosts with *Add host…*, *Test* and *Remove*. Adding asks for one thing, what would be typed
    after `ssh`, with an optional name to show instead, and runs Test at once. Test fills in a small table for the selected
    host: connected; cores and memory; then one line each for Palace, EMerge and openEMS, with the version or *not found*.
    A line not found links to that solver's installation page. A failed connection is one of R-em3d145-11's sentences.
  - **Run on.** One row per kind of work, each a list of *This computer* and the saved hosts. This brief adds the first row,
    **3D EM (Palace, EMerge, openEMS)**; brief 146 adds three more below it. Every row starts at *This computer*. Removing a
    host that a row uses puts the row back to *This computer*, and the confirmation says so.

  The *Solvers* page is for solving on this computer only, and nothing about a host appears there. Nothing on the Remote page
  moves when a choice changes, and Test never blocks the window.
- **R-em3d145-9 Say where.** In a few words, everywhere: what happens on this computer and what on the host. Each stage of a
  remote run ends in the computer it is on (`Meshing (Gmsh) · this computer`). The solve stage, the run's first note and the result's provenance name the host:
  `solving (Palace on lab-box)`. The 3D EM panel shows the host beside its Simulate button when it is not *This computer*;
  clicking it opens Settings ▸ Remote.
- **R-em3d145-10 CLI.** `circuitrf em … --host <host>` runs there and `--host local` runs here, either one overriding the
  setting. `--host` takes a saved host's name or what would be typed after `ssh`, and brief 146 gives the circuit verbs
  the same flag with the same meaning. `circuitrf solver list --host <host>` reports what Test does. `--dry-run` checks
  the host and stages nothing.
- **R-em3d145-11 Refusals.** Each of these has its own sentence with the action that fixes it: no `ssh` program; host not
  found or not answering; host key unknown or changed; authentication would have prompted; not 64-bit Linux; solver not
  found; solver version not supported; not enough memory; staging folder not writable or full.

### The host's settings

- **R-em3d145-12 `host.conf`.** Read from `/etc/circuitrf/host.conf`, which an administrator writes, then
  `~/.config/circuitrf/host.conf`. A key in the administrator's file cannot be changed by the user's.

  | Key | Default | What it does |
  |---|---|---|
  | `unattended_days` | 3 | Stops a job nobody has connected to for this long. 0: never. Time spent waiting in the queue does not count. |
  | `keep_results_days` | 7 | Deletes a finished job's folder after this long. 0: never. |
  | `max_jobs` | 1 | Jobs solving at once. |
  | `max_small_jobs` | 2 | Small jobs that may run beside those (R-em3d145-21). 0: none. |
  | `max_memory_gb` | all | The most all jobs together may use. |
  | `memory_reserve_gb` | a tenth of the memory, at least 2 | Always left for the person at that computer. |
  | `max_cores` | all | The most all jobs together may use. |
  | `accept` | yes | `no` finishes what is there and takes nothing new, for maintenance. |
  | `work_folder` | `~/.circuitrf/runs` | Where jobs are staged. A path on a larger disk, for field results. |

  The supervisor reads the file whenever it needs a value, so a change applies to jobs already there. An unknown key or a
  value that is not a number is reported by Test and leaves the default.
- **R-em3d145-13 Changing them from here.** Settings ▸ Remote shows the selected host's values under **This host's limits**,
  and edits the user's file there over the same connection. A key the administrator has set is greyed and says so.
  `circuitrf remote config --host <host> [key=value …]` does the same.

### Reconnecting

- **R-em3d145-14 Start, or join.** Starting a step on the host is one call that first looks for that step: the same key and
  the same input fingerprint, running or finished, is joined; anything else is started. A dropped connection, a restarted
  circuitRF and a run that was never interrupted therefore take one path. The fingerprint is what stops an old answer being
  taken for a changed problem.
- **R-em3d145-15 The run's record here.** Each remote run has a record in this computer's per-user state: the host, the key,
  the document and setup **as they were sent**, and how far it has got. With it, circuitRF collects a run after a restart by
  repeating the run's own steps on the stored inputs: the mesh is reused, the solve is joined, and the rest is as ever. It
  does so when the workspace is next opened. If the design has changed since, the result shows as *Stale*, as it does today.
- **R-em3d145-16 What goes on while away.** The step in progress finishes. A step this computer starts next waits for it:
  Palace's second-mode and face-mode checks, a sweep's next solve, openEMS's next port. The run says so when it reconnects:
  *Port 2 of 4 finished at 18:42; starting port 3.* Brief 146 removes this limit for a host that has circuitRF.
- **R-em3d145-17 A host that ends programs at logout.** Some Linux systems do. Test starts a small program through the
  supervisor, disconnects, connects again and looks for it. Where a user service can outlive the login, the supervisor uses
  one. Where nothing can, Test says *Runs on this host stop if the connection is lost*, and so does each run's first note.
- **R-em3d145-18 What the user sees.** The run's row stays and reads *Reconnecting to lab-box… (last heard 14:07)*. Retries
  slow down to one a minute and start at once when the computer wakes. Stop pressed while disconnected is kept and delivered
  on reconnecting, and says that. Quitting circuitRF with a remote run going asks **Leave it running**, **Stop it** or
  **Cancel**. Simulating a setup whose earlier, different run is still going asks before stopping that one.
- **R-em3d145-19 The host's runs.** Settings ▸ Remote lists the selected host's runs started from this computer: the setup,
  when it started, and *running*, *finished* or *failed*, with **Collect**, **Stop** and **Remove**.
  `circuitrf remote runs|collect|stop|remove --host <host>` does the same, and running the same `circuitrf em … --host`
  command again joins the run it started. A run whose folder is gone, after a restart of the host or its 7 days, says which.

## M2 — the queue and its estimates

- **R-em3d145-20 Waiting a turn.** A job takes a numbered ticket in the queue's folder, under a file lock. The lowest ticket
  starts when a place is free and its memory fits. A running job counts for its whole estimate, or for what it uses when
  that is more, because a solve reaches its peak late. Tickets go in order: a large job at the front is never passed over for
  ever by smaller ones behind it. A ticket whose supervisor is gone, after a restart or a crash, is recognised and removed.
- **R-em3d145-21 Small jobs.** A job expected to use less than 2 GB and finish within 5 minutes may run beside a large one,
  up to `max_small_jobs`, when its memory fits. So a ten-second run does not wait overnight behind a field solve. A job with
  no estimate is not small.
- **R-em3d145-22 The queue never waits for anybody to collect.** When a job's solve ends, the next job starts; the finished
  one's results stay on the host, to be collected at any time (`keep_results_days`). A run of several steps, followed as it
  goes, keeps its place for the 10 seconds it takes to send the next one. A step that comes later waits first in the queue.
- **R-em3d145-23 Several people.** Each account on the host has its own queue, and the memory check sees everybody's
  programs. For one queue across accounts, an administrator creates `/var/lib/circuitrf/queue` as R-em3d145-35's page shows,
  and every supervisor uses it when it is there. It holds no design name and no path: another user's job appears as its kind,
  its memory and its expected time, and nothing more.
- **R-em3d145-24 How long.** No solver here can promise a time, so an estimate comes from what is known, in this order: the
  running job's own progress; then earlier jobs of the same kind on **this host**, scaled by size; then openEMS's existing
  estimate from its grid and steps. The host keeps one line for each finished job for this: kind, solver and version, size,
  cores, peak memory and time, with no name in it. With none of these the answer is *unknown*. It is never filled in with a
  guess, and a total that includes an unknown job says *at least*.
- **R-em3d145-25 Asking the host.** One request answers: memory and cores, free and in use; jobs running, with elapsed time,
  progress and time left; jobs waiting, in order, with expected length; and when a job sent now would start. It is shown in
  three places.
  - Before a run that would wait: *lab-box is busy: 1 running, 2 waiting. Yours would start in about 3 h 20 min and take
    about 40 min.* **Send** · **Run here** · **Cancel**.
  - The run's row: *Waiting on lab-box: 2 ahead, about 3 h 20 min*, kept up to date.
  - Settings ▸ Remote, above the host's list of runs.

  `circuitrf remote status --host <host>`, with `--json`, gives the same. `--dry-run --host` adds it to the estimate.
- **R-em3d145-26 Order is the owner's.** A user can take their own waiting job out, or move it behind their others. There are
  no priorities between people.

## M3 — EMerge

- **R-em3d145-27 A runner seam.** `EmergeRun.Solve` gets the same here-or-there interface Palace has. The driver sent is
  this circuitRF's own, with the run, never one kept on the host.
- **R-em3d145-28 The environment crosses explicitly.** `ssh` does not forward it: the thread counts, `MPLBACKEND`,
  `PYVISTA_OFF_SCREEN` and `EMERGE_STD_LOGLEVEL` are set in the remote command, and the host's own `PYTHON*` and
  `VIRTUAL_ENV` are cleared there, as `EmergeRun.StartInfo` does here.
- **R-em3d145-29 The memory question.** The driver's question is answered over the supervisor's control channel, judged on
  the host's memory. Its three answers behave as they do here. EMerge knows its size only once it has meshed, so before then
  the job is queued on earlier runs' memory, or alone when there are none. Asked while disconnected, it waits for the
  answer, and the run's row says that a question is waiting as soon as it reconnects.
- **R-em3d145-30 Discovery and speed.** The host's EMerge is found and probed as a local one is, its sparse solvers and GPU
  solver included, and the probe is cached per host and path. The GPU-to-CPU fallback runs on the host.

## M4 — openEMS

- **R-em3d145-31 The early stop.** A second connection streams the probe files as they grow into the same files in the run
  directory here, so `ProbeTail`, the decay test and the step count are unchanged. Where a local run writes `ABORT`, a
  remote one sends that order. While disconnected nothing tests the decay, so the port may run to its own step limit. On
  reconnecting, the probe files catch up and the test decides at once.
- **R-em3d145-32 The kernel files.** openEMS skips a file it cannot read and still exits 0, so `CheckKernelFiles` is repeated
  on the host after staging, by SHA-256.
- **R-em3d145-33 The ports.** One port at a time, as now. Each port's probes come back as it finishes; the field dumps of all
  of them come last, after the results are published. SAR averaging stays here and waits for the dumps it reads.

## Docs

- **R-em3d145-34** `em-3d.md` §7.3 and §7.5 say what was built and that it covers all three solvers. The user's 3D EM page
  gains a link to a new page, **Running on another computer**. It opens with the login, since that is the first question:
  *You sign in with your own account on that machine, the one you would use with `ssh`. circuitRF has no login of its
  own.* Then: what to ask the administrator for (an account, and the host's name); making a key and putting it on the
  host, with the commands for macOS, Linux and Windows; a key with a passphrase; checking that `ssh you@lab-box` connects
  without asking for anything; add the host, Test, choose it under *Run on*, Simulate. It covers leaving a run and
  collecting it later, from another network too: if `ssh <host>` works there, so does this. The page is general, so brief
  146 adds to it. `cli.md` gains the flag. The Settings page's table gains *Remote*.
- **R-em3d145-35 Setting up a host: a second new page,** for the person who looks after the workstation, whether or not
  they use circuitRF themselves. In order, each step with the command and how to check it: what the machine needs; the SSH
  server; an ordinary account for each person, with no administrator rights, and why not one shared account (everyone
  using it could read and stop everyone's jobs, and see their designs); their keys, and removing someone's access; the
  solver, and circuitRF from brief 146; `host.conf` with every key; keeping jobs alive after logout; one queue for several
  accounts; Test from the other computer; updating, pausing with `accept = no`, and removing it all.
- **R-em3d145-36 `circuitrf remote check [--host <host>]`** is that page as a command. It goes through the same list and
  reports each item as *ok*, *missing* or *not checked*, with the exact command that would fix it. It changes nothing.
  Without `--host` it checks the machine it runs on.
- **R-em3d145-37 For an AI agent.** The page is also served as `circuitrf reference remote-host`, and the MCP server gains one
  tool, `remote`, with `action=check|status|config|runs|collect|stop|remove`, each the CLI's own function. The server's
  instructions gain a short paragraph: to set up a host, read that topic, call `check`, fix what it lists, call it again.
  The page says what an agent does itself and what it must ask for first: anything needing administrator rights, anything
  that touches the SSH server, keys or accounts, and stopping a job it did not start. The *AI agents* and *MCP server* pages
  link to it. circuitRF itself never runs a command with administrator rights; it prints it.

## Gates

A fake `ssh` (a script that runs the remote command in a local shell, in a home folder of its own) drives everything below
on any Linux or macOS machine with no network, as the fake `wsl.exe` does for the subsystem.

1. **Same answer.** A small problem per solver, here and through the fake host: the same `.sNp`, byte for byte, apart from
   the provenance lines. The same solver build is used for both.
2. **Quoting.** Paths and arguments holding spaces, quotes, `$`, backticks, `;` and a newline arrive unchanged.
3. **Noise.** A login script that prints before every command changes nothing.
4. **Never a prompt.** Each refusal of R-em3d145-11 is produced by the fake and returns within the connection timeout.
5. **Cancel.** A run cancelled mid-solve leaves no process of its group and no staging directory.
6. **Connection lost.** The connection is killed at four points: while staging, mid-solve, between two steps, and while the
   fields come back. Each time the run reconnects and its result is the uninterrupted one, byte for byte.
7. **Fields.** A truncated stream leaves no partial folder, and the published results stand.
8. **circuitRF closed.** The process is ended mid-solve and started again: it finds its record and collects the result, for a
   design unchanged and for one edited since. The same run never starts twice, and changed inputs never join an old run.
9. **Left alone.** With the two limits shortened, an unattended run stops itself and a finished folder is deleted, with
   nobody connected.
10. **Memory.** With the fake host's memory set by the test: a job too big for the host is refused and nothing is staged; one
    that fits later waits; and one whose memory is gone by its turn does not start.
11. **The queue.** Five jobs sent at once from two clients run one at a time and in order. With `max_jobs = 2`, the declared
    memory of those running never exceeds the limit. A supervisor killed while waiting does not block the next. A small job
    runs beside a large one, and a job with no estimate does not.
12. **Estimates.** With a host history made by the test, the start time equals the sum it implies. With none, every place
    that shows a time says *unknown*. No file the queue shares holds a name or a path.
13. **`host.conf`.** Each key changes what it says it changes, for a job already there. The administrator's value wins.
14. **An agent's route.** Through the MCP server alone, on a bare fake host: `check` lists what is missing, its commands are
    applied, and the next `check` is clean. No step on the page is missing from `check`, or the reverse.
15. **openEMS stops early.** A model that decays before its step limit stops within a few seconds of the local run's stop.
16. **The subsystem is unchanged.** Its existing gates pass on the lifted interface.
17. **A real host.** Once per solver, on a real Linux machine over a real network, from macOS and from Windows. One run is
    started on one network, the laptop is put to sleep, and the results are collected from another. This one is run by hand
    and recorded in the completion note.

## Open questions

| # | Question | Default here |
|---|---|---|
| O1 | Is one job at a time the right default? | Yes. A host with memory to spare sets `max_jobs`. |
| O2 | In what order? | M1, M2, M3, M4. M2 before the other solvers, so that each of them is queued from its first day. |

## Out of scope

- Batch queues and multi-node clusters: circuitRF's own queue is for one machine.
- Windows or macOS hosts. A Windows workstation is reachable when its Linux subsystem runs an SSH server of its own.
- Installing a solver on the host, and meshing for Palace there.
- Splitting one problem, or the points of a sweep, across several hosts.
- Circuit simulation, planar EM and thermal. circuitRF solves those itself, so they need circuitRF on the host: brief 146.
