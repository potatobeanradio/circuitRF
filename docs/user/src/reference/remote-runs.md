---
title: Remote Simulation
slug: reference/remote-runs.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Remote Simulation
lede: Send a simulation, an optimization or an EM solve to a faster computer you can reach with ssh, keep working or close circuitRF while it runs, and collect the results from wherever you are.
keywords: remote, host, server, workstation, ssh, key, ssh-agent, queue, estimate, reconnect, collect, Palace, EMerge, openEMS, optimizer, yield, planar EM, thermal, version, lab computer, VPN, remote run, offline, sleep, laptop
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#account">Whose login is used</a></li>
<li><a href="#key">A key, so that nothing asks for a password</a></li>
<li><a href="#add">Adding the host</a></li>
<li><a href="#what-runs-where">What runs where</a></li>
<li><a href="#versions">When local and host circuitRF versions differ</a></li>
<li><a href="#queue">When the host is busy</a></li>
<li><a href="#leaving">Leaving a run, and collecting it later</a></li>
<li><a href="#memory">Memory, cores and limits</a></li>
<li><a href="#cli">From a terminal</a></li>
<li><a href="#problems">When it does not connect</a></li>
</ol>
</nav>

## Whose login is used {#account}

**You sign in with your own account on that machine, the one you would use with `ssh`.** circuitRF has no
login of its own. It runs the `ssh` program on your computer, with the keys and settings you already have,
and stores no password.

Ask whoever looks after the workstation for two things: an ordinary account, and the computer's name or
address. They can set it up from [Setting up a remote host](remote-host.html). It needs no administrator rights
from you, and circuitRF never asks for any.

## A key, so that nothing asks for a password {#key}

A run connects many times, so `ssh` must connect without asking for anything. That takes a key. If you already have one
on that computer, go on to the check at the end of this section.

**1. Make a key** on your own computer. The command is the same in a terminal on macOS and Linux and in PowerShell on
Windows:

```
ssh-keygen -t ed25519
```

Press Enter to accept the file it suggests. A passphrase protects the key if somebody copies it.

**2. Put the public half on the host.** You type your password there once.

On macOS and Linux:

```
ssh-copy-id you@lab-box
```

On Windows, in PowerShell:

```
type $env:USERPROFILE\.ssh\id_ed25519.pub | ssh you@lab-box "mkdir -p ~/.ssh && chmod 700 ~/.ssh && cat >> ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys"
```

**3. With a passphrase**, let the system's key agent hold the key, so that it is asked for once:

- **macOS:** `ssh-add --apple-use-keychain ~/.ssh/id_ed25519`
- **Linux:** `ssh-add`. Most desktops run an agent already.
- **Windows:** as administrator once, `Set-Service ssh-agent -StartupType Automatic; Start-Service ssh-agent`, then `ssh-add`.

**Check it.** This must print the host's name and ask for nothing:

```
ssh you@lab-box hostname
```

The first time, `ssh` asks whether you trust the host's key. Answer it there: circuitRF does not answer for you.

## Adding the host {#add}

1. Open **Settings ▸ Remote** and press **Add Host…**.
2. Type what you type after `ssh`: `you@lab-box`, or a name from your ssh configuration. **Show as** is an optional shorter name.
3. The host is tested at once: the connection, its cores and memory, its circuitRF, and which of Palace, EMerge and openEMS it has. **Test** asks again.
4. Under **Run on**, choose the host for each kind of work that should go there: **Circuit simulation**, **Planar EM**, **Thermal** and **3D EM**. The Optimizer and
   Yield follow **Circuit simulation**.

From then on **Simulate** solves there. **Simulate ▸ Run On** changes the same choice: a short run is faster on this computer, since sending it takes seconds. The EM Setup panel and the 3D view show **on lab-box** beside their Simulate button. Click it to
change where runs go. *This computer* under **Run on** brings everything back.

**Settings ▸ Solvers** is about solving on this computer only.

## What runs where {#what-runs-where}

| Kind of work | What the host needs | What this computer does |
|---|---|---|
| Circuit simulation, Optimizer, Yield | circuitRF, and [VACASK](vacask.html#remote) or ngspice for an analysis that names it | Writes the netlist, as for a run here |
| Planar EM | circuitRF | |
| Thermal | circuitRF | Makes the mesh when the host has no [Gmsh](em-setup.html#install-3d-solvers) |
| 3D EM with EMerge or openEMS | The solver | Builds the model |
| 3D EM with Palace | Palace | Builds the model. Makes the mesh too when the host has no Gmsh |

**circuitRF does not have to be open on the host**, only installed: each run starts it without a window, and it closes when the run ends. A Windows host needs
circuitRF for every kind of run, and does not run Palace.

When the host has circuitRF as well as the solver, and Gmsh for Palace, everything is computed on the host (including the mesh) and your local machine needs no
solver or Gmsh installed.

**A solver the host does not have is reported at once**, before anything is meshed or sent. When the `.c3d` has other setups that need one it lacks, they are named
too, so a list of solves does not stop at the third while you are away.

**Tuning** always runs here.

### The mesh {#mesh}

The host makes the mesh, and it stays there while the host solves on it. Without Gmsh there, the mesh of a Palace or a thermal run is made on this computer, which
then needs Gmsh, and is sent. A thermal run needs Gmsh on the host when it takes its currents from a circuit, or when the host's circuitRF is too old to take
a mesh; the run says so before anything is sent.

To look at the mesh before the solve is done, use the buttons on the run's row in Messages, or
on its row in Settings ▸ Remote:

- **Job Status** asks the host how the run is doing, and whether its mesh is ready.
- **Retrieve Mesh** copies the mesh here. It is greyed out until the host has made one. The button then reads **Plot Mesh**, and shows it in the 3D view.

| Solver | Mesh |
|---|---|
| Palace, EMerge, thermal | Retrieved from the host |
| openEMS | Its grid is worked out on this computer, so **Plot Mesh** is there from the start |
| Planar EM | Made on this computer when you press **Plot Mesh**, and shown in the layout |

A run on this computer has **Plot Mesh** too, from the moment its mesh is made. In a terminal: `circuitrf remote mesh <run>`.

**The files.** What a run reads is sent, not the workspace: the netlist and the files it names, or the layout, its technology and the setup. Unsaved changes go as they are in
the window. The folder on the host is readable by your account only, and is deleted when the results are here. Results land where a run here puts them. A
file the host returns that is no result of the run, such as one that would replace a schematic, is not copied here, and the run names it.

- A **compiled model** needs its source, or a build for the host's system beside it. Otherwise the run is refused and the model is named.
- Files of a **process kit** are sent only after you agree, once for each kit and host. Check that the kit's licence allows it.

A run says where it is: each stage ends in *this computer* or the host's name. The result's Touchstone file names the host too.

The results come back first. The saved fields, which can be many gigabytes, are copied after the results are written. If that copy
fails, the results stand and the run says that there is no field to plot.

### The Optimizer and Yield {#panels}

The whole run is on the host, and the panel follows it as it would a run here: the cost, the best values, the goals and the trials. **Stop**, **Pause** and **Resume** work there. The status
line names the host and the cores it uses. Curves of the best point come at most every two seconds.

Nothing on the host changes your design. **Push**, presets and corners are yours to use when the results are back. If a value has changed since the run was
sent, **Push** names it and asks first.

## When local and host circuitRF versions differ {#versions}

The run goes ahead, and one note says which version made it. Before it is sent, circuitRF compares what **your design** uses with what the host's version knows:

| The host's version does not know | What happens |
|---|---|
| Something your design leaves at its default | Nothing. The result is the same without it. |
| A setting your design uses | You are asked: **Run Anyway** without it, **Run Here** or **Cancel**. |
| An analysis or a component your design uses | The run is refused, and names it. |

Two versions can differ in a result's last digits. For the same version on both, use **Install** *version* **on** *host* in Settings ▸ Remote: it needs no administrator. On a Mac host, install it there.

## When the host is busy {#queue}

A host solves one run at a time unless its limits say otherwise. The others wait their turn. Before a run that would wait is sent, circuitRF
says how many are ahead and when yours would start, and offers **Send**, **Run Here** and **Cancel**.

- The times come from earlier runs on that host, so a host that has solved nothing like yours says that the time is unknown.
- A small run, under 2 GB and under five minutes, may go beside a large one.
- When a run ends, the next one starts. Nobody has to collect anything first.

Settings ▸ Remote lists your runs there, with **Collect**, **Move Back** and **Stop**.

## Leaving a run, and collecting it later {#leaving}

**A run does not need a network connection after it starts.** Close your laptop, lose the network connection or quit circuitRF, and the host continues solving. Quitting asks whether to leave
the run going or stop it.

**The results come back when circuitRF can reach the host again:**

- while circuitRF is open, by itself, as soon as the connection is back;
- after a restart, when you open the workspace the run belongs to;
- at any time, from **Settings ▸ Remote ▸ Collect**, or `circuitrf remote collect`.

**The network does not matter.** Start a run at work and collect it at home: if `ssh you@lab-box` works there, through a VPN for instance, so does this.

You can go on editing. The results are those of the design as it was when you pressed Simulate, and they say so if it has changed since.

**Two times to know**, both set by the host:

- A finished run is kept for **7 days**, then deleted (`keep_results_days`).
- A run nobody has connected to for **3 days** is stopped (`unattended_days`). Time in the queue does not count.

An openEMS run ends a port once its signals have died away, and that is decided on your computer. With no connection, a port can go on to its step limit,
or until openEMS's own energy criterion ends it, and then the next port starts.

## Memory, cores and limits {#memory}

The memory check is made against **the host's** memory. A run too large for it is refused with both figures before it takes a place there. Where the size is known
only from the mesh, as with EMerge, the host makes the mesh, checks it and refuses the run before it solves. Nothing starts past a host's limit, whatever you answer.

The **Cores** and **Memory limit** settings are for this computer only. A host has its own limits, shown under **Host Configuration** in Settings ▸ Remote. You can
change the ones its administrator has not set. They apply to every run there under your account, from any computer. [Setting up a remote host](remote-host.html#limits) lists them.

## From a terminal {#cli}

```
circuitrf simulate amp.csch --host lab-box       what Simulate runs, there
circuitrf opt amp.csch --host lab-box            an optimization there; yield too
circuitrf em board.cem --host lab-box            solve there, whatever Settings says
circuitrf em board.cem --host local              solve here
circuitrf em board.cem --host lab-box --dry-run  its size, against that host's memory and queue; sends nothing
circuitrf solver list --host lab-box             which solvers it has
circuitrf remote status                          cores, memory and the queue
circuitrf remote runs                            your runs there
circuitrf remote collect all                     bring back everything that is done, waiting for the rest
```

`--host` takes a saved host's name or whatever you would type after `ssh`. [The command line](cli.html) has the rest.

A setting the host's version does not know is a refusal here, unless `--host-ignore-unknown` is given, and so are a process kit's files without `--send-kit <kit>`.

## When it does not connect {#problems}

A run is never moved to this computer by itself. The message says why the host did not take it, and offers **Run Here**.

Try `ssh you@lab-box hostname` in a terminal first. circuitRF runs the same program, so what goes wrong there goes wrong here.

| It says | What to do |
|---|---|
| The host asked for a password | Put your [key](#key) there. With a passphrase, add the key to the agent |
| The host's key is not known yet | Run `ssh you@lab-box` once and answer its question |
| The host's key has changed | Ask whoever looks after it whether the computer was reinstalled before you accept the new key |
| It was not found, or does not answer | Check the name, and whether you need the VPN |
| There is no `ssh` program | On Windows: Settings ▸ System ▸ Optional features ▸ **OpenSSH Client** |
| It ends runs when the connection ends | The host's administrator runs one command: [After logout](remote-host.html#logout) |
