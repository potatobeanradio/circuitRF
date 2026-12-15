---
title: Running on another computer
slug: reference/remote-runs.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Running on another computer
lede: Send a 3D EM solve to a Linux workstation you can reach with ssh, keep working or close circuitRF while it runs, and collect the results from wherever you are.
keywords: remote, host, server, workstation, ssh, key, ssh-agent, queue, estimate, reconnect, collect, Palace, EMerge, openEMS, lab computer, VPN, remote run, offline, sleep, laptop
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#account">Whose login is used</a></li>
<li><a href="#key">A key, so that nothing asks for a password</a></li>
<li><a href="#add">Adding the host</a></li>
<li><a href="#what-runs-where">What runs where</a></li>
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
address. They can set it up from [Setting up a host](remote-host.html). It needs no administrator rights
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
3. The host is tested at once: the connection, its cores and memory, and which of Palace, EMerge and openEMS it has. **Test** asks again.
4. Under **Run on**, set **3D EM** to the host.

From then on **Simulate** solves there. The EM Setup panel and the 3D view show **on lab-box** beside their Simulate button. Click it to
change where runs go. *This computer* under **Run on** brings everything back.

**Settings ▸ Solvers** is about solving on this computer only.

## What runs where {#what-runs-where}

| | Computer |
|---|---|
| Building the model, meshing for Palace with Gmsh, reading and checking the results | This one |
| Palace, EMerge (which makes its own mesh) and openEMS | The host |
| The results, the run folder and the logs | This one, in the same places as for a run here |

A run says where it is: each stage ends in *this computer* or the host's name. The result's Touchstone file names the host too.

Planar EM, thermal and circuit simulation run on this computer.

The results come back first. The saved fields, which can be many gigabytes, are copied after the results are written. If that copy
fails, the results stand and the run says that there is no field to plot.

## When the host is busy {#queue}

A host solves one run at a time unless its limits say otherwise. The others wait their turn. Before a run that would wait is sent, circuitRF
says how many are ahead and when yours would start, and offers **Send**, **Run Here** and **Cancel**.

- The times come from earlier runs on that host, so a host that has solved nothing like yours says that the time is unknown.
- A small run, under 2 GB and under five minutes, may go beside a large one.
- When a run ends, the next one starts. Nobody has to collect anything first.

Settings ▸ Remote lists your runs there, with **Collect**, **Move Back** and **Stop**.

## Leaving a run, and collecting it later {#leaving}

**A run does not need the connection.** Close the laptop, lose the network or quit circuitRF, and the host goes on. Quitting asks whether to leave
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

The memory check is made against **the host's** memory. A run too large for it is refused with both figures before anything is sent. EMerge is the
exception: it makes its mesh on the host, and is checked there before it solves.

The **Cores** and **Memory limit** settings are for this computer only. A host has its own limits, shown under **This host's limits** in Settings ▸ Remote. You can
change the ones its administrator has not set. They apply to every run there under your account, from any computer. [Setting up a host](remote-host.html#limits) lists them.

## From a terminal {#cli}

```
circuitrf em board.cem --host lab-box            solve there, whatever Settings says
circuitrf em board.cem --host local              solve here
circuitrf em board.cem --host lab-box --dry-run  its size, against that host's memory and queue; sends nothing
circuitrf solver list --host lab-box             which solvers it has
circuitrf remote status                          cores, memory and the queue
circuitrf remote runs                            your runs there
circuitrf remote collect all                     bring back everything that is done, waiting for the rest
```

`--host` takes a saved host's name or whatever you would type after `ssh`. [The command line](cli.html) has the rest.

## When it does not connect {#problems}

Try `ssh you@lab-box hostname` in a terminal first. circuitRF runs the same program, so what goes wrong there goes wrong here.

| It says | What to do |
|---|---|
| The host asked for a password | Put your [key](#key) there. With a passphrase, add the key to the agent |
| The host's key is not known yet | Run `ssh you@lab-box` once and answer its question |
| The host's key has changed | Ask whoever looks after it whether the computer was reinstalled before you accept the new key |
| It was not found, or does not answer | Check the name, and whether you need the VPN |
| There is no `ssh` program | On Windows: Settings ▸ System ▸ Optional features ▸ **OpenSSH Client** |
| It ends runs when the connection ends | The host's administrator runs one command: [After logout](remote-host.html#logout) |
