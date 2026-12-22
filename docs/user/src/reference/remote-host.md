---
title: Setting up a remote host
slug: reference/remote-host.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Setting up a remote host
lede: Make a Linux, macOS or Windows computer act as host and solve runs from other computers - each step with its command and how to check it, for the person who looks after the machine or an AI agent doing it for them.
keywords: host, server, workstation, administrator, Linux, macOS, Mac, Windows, ssh, sshd, account, authorized_keys, host.conf, queue, linger, systemd, limits, max_memory_gb, work_folder, remote check, AI agent, MCP
---

A host is a computer running Linux, macOS or Windows that solves runs sent from other people's circuitRF. There is no circuitRF service to keep running. Each run arrives over
SSH under the account of the person who sent it, and takes its turn in a queue.

**`circuitrf remote check` is this page as a command.** It goes through the same steps in the same order and reports each as *ok*, *missing* with the command that
fixes it, or *not checked*. It changes nothing. Run it on the host, or from another computer with `--host you@lab-box`.

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#machine">The computer</a></li>
<li><a href="#tools">Standard tools</a></li>
<li><a href="#ssh-server">The SSH server</a></li>
<li><a href="#account">An account for each person</a></li>
<li><a href="#keys">Their keys</a></li>
<li><a href="#solver">A solver</a></li>
<li><a href="#circuitrf">circuitRF</a></li>
<li><a href="#limits">Limits: host.conf</a></li>
<li><a href="#work-folder">Where runs are kept</a></li>
<li><a href="#logout">After logout</a></li>
<li><a href="#shared-queue">One queue for everybody</a></li>
<li><a href="#accepting">Taking runs, and pausing</a></li>
</ol>
<p>Then: <a href="#test">Test it from the other computer</a> · <a href="#looking-after">Updating, and removing it all</a> · <a href="#agents">For an AI agent</a></p>
</nav>

## The computer {#machine}

64-bit Linux, x64 or arm64, a Mac, or Windows 10 or 11. Memory decides how large a problem it can take. Check:

```
uname -sm          # Linux x86_64, Linux aarch64, Darwin arm64 or Darwin x86_64
nproc; free -g     # on a Mac: sysctl -n hw.physicalcpu hw.memsize
```

**A Mac must be awake when a run is sent to it.** While a run is going, circuitRF keeps it awake. In System Settings ▸ Energy, turn on
*Prevent automatic sleeping when the display is off*.

### On Windows {#windows}

A Windows host runs circuits, planar EM, thermal, and 3D EM with EMerge, openEMS or [Palace](#windows-palace). It needs two things:

1. **circuitRF**, installed as usual. It does there what the tools below do on Linux, so nothing else is needed for circuits and planar EM.
2. **The SSH server**, once, in an administrator's PowerShell:

```
Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0
Set-Service sshd -StartupType Automatic
Start-Service sshd
```

Each person's public key goes in `%USERPROFILE%\.ssh\authorized_keys`, one key a line. For an account that may act as administrator, Windows reads
`%ProgramData%\ssh\administrators_authorized_keys` instead.

Install the solvers there with `circuitrf solver install`, or in that computer's Settings ▸ Solvers. The limits are in `%USERPROFILE%\.config\circuitrf\host.conf`,
and an administrator's in `%ProgramData%\circuitrf\host.conf`. Folder names in it are written with a drive: `work_folder = D:/runs`.

A 3D EM run is sent whole, from a saved 3D view or EM setup.

### Palace on a Windows host {#windows-palace}

Palace is a Linux program, so on Windows it runs in the Linux subsystem (WSL 2). Besides the two things above, the host needs:

- **Palace in the subsystem of the account that is signed in to.** Windows gives each account its own Linux distributions, so each person who
  sends Palace runs needs it in theirs. Sign in to Windows as that account and follow {{anchor: palace-windows.html|Installing Palace on Windows}}.
- **Gmsh**, installed on Windows itself: `circuitrf solver install gmsh --yes`. The mesh is made there.
- **A current WSL.** Older ones do not start from an SSH login. `wsl --update`, run at that computer, brings it up to date.
- **circuitRF there as new as this page.** An older one is refused for Palace, because it could not stop a run.

The subsystem gets about half of the computer's memory unless `.wslconfig` says otherwise, and a run larger than that is refused.
[Palace on Windows](em-setup.html#palace-windows) explains how to give it more.

Check, from the other computer:

```
ssh alex@winbox "wsl.exe -- uname -a"          # Linux winbox …
circuitrf solver list --host alex@winbox       # Palace: found
```

## Standard tools {#tools}

`flock`, `setsid`, `free`, `ps`, `awk`, `tar` and `df`. Almost every distribution has them already.

```
sudo apt-get install util-linux procps tar       # Debian, Ubuntu
sudo dnf install util-linux procps-ng tar        # Fedora, RHEL and relatives
```

Check: `command -v flock setsid free ps awk tar df` prints seven paths.

On Windows and on a Mac there is nothing to install. On a Mac, circuitRF brings what macOS lacks with each run.

## The SSH server {#ssh-server}

```
sudo apt-get install openssh-server && sudo systemctl enable --now ssh      # Debian, Ubuntu
sudo dnf install openssh-server && sudo systemctl enable --now sshd         # Fedora, RHEL and relatives
```

On a Mac: System Settings ▸ General ▸ Sharing ▸ **Remote Login**.

Check, from another computer: `ssh you@lab-box hostname`. If it does not answer, look at the firewall (port 22).

People who will connect from outside need the same way in as for any other work on that machine, such as a VPN. circuitRF adds none.

## An account for each person {#account}

```
sudo adduser alex
```

On a Mac: System Settings ▸ Users & Groups ▸ **Add User**, as a *Standard* user, who is then allowed under Remote Login.

An ordinary account, with **no administrator rights**. Runs never need any.

**Not one shared account.** Everyone using it could read and stop everyone else's runs and see their designs. With an account each, a run's
folder is readable by its owner only, and the queue shows other people only that a run is there, not whose it is or what it is of.

Check: `id alex` lists neither `sudo` nor `wheel`.

## Their keys {#keys}

circuitRF never types a password, so each person signs in with a key. They make it and put it there themselves:
[A key, so that nothing asks for a password](remote-runs.html#key). If the server takes no passwords at all, they send you the one line of their
`.pub` file and you add it to `~/.ssh/authorized_keys` in their account. The file must belong to them, with mode 600, in a folder `.ssh` with mode 700.

Check, from their computer: `ssh -o BatchMode=yes alex@lab-box true` ends without a word.

**Removing someone's access:** delete their line from `authorized_keys`, or lock the account with `sudo usermod -L -e 1 alex`. Runs already going are not
stopped by that. `sudo pkill -u alex` does it.

## A solver {#solver}

For 3D EM: at least one of **Palace**, **EMerge** and **openEMS**, on the host. The people who send runs need none of them on their own computers.
A host without the solver a run asks for refuses the run before anything is meshed or sent. Each person's circuitRF looks, in this order, in the place its environment variable
names (`CIRCUITRF_PALACE`, `CIRCUITRF_EMERGE`, `CIRCUITRF_OPENEMS`, set in the login profile), in copies circuitRF installed in that account, in Spack trees,
in conda environments, and on the `PATH` of a login shell. EMerge is taken only from the first two.

**With circuitRF on the host**, from its Linux package, in the account that will use the solver:

```
circuitrf solver install emerge --yes       # ready-built packages
circuitrf solver install palace --yes       # built from source: allow an hour or more
circuitrf solver install openems --yes
```

**By hand:** [Installing the 3D solvers by hand](em-setup.html#install-3d-solvers).

**One copy for everybody:** install it in a folder all accounts can read, and name the program in `/etc/profile.d/circuitrf.sh`:

```
export CIRCUITRF_PALACE=/opt/palace/bin/palace
```

**Gmsh** makes the mesh of a Palace or a thermal run on the host, where it need not be copied. Without Gmsh here, that mesh is made on the sender's computer,
which then needs it, and is sent. A Palace run on a Windows host always needs Gmsh there. A thermal run that takes its currents from a circuit always needs Gmsh on the host.

Check: `circuitrf solver list --host you@lab-box`, from the other computer.

## circuitRF {#circuitrf}

Circuit simulation, the Optimizer, Yield, planar EM and thermal are solved by circuitRF itself, so they need it on the host. A 3D EM run does not, but
with circuitRF there, everything is computed on the host, through to the results, with nobody connected.

Install the [package for that system](mcp-server.html#install). It needs no desktop and never opens a window there. Or let the sender do it: in **Settings ▸ Remote**,
**Install** *version* **on** *host* downloads the release to their computer, checks it, and puts it in `~/.circuitrf/app` in their account on a Linux host.
It needs no administrator and leaves the host's own installation alone. The two newest are kept.

**The version may differ** from the sender's. [What happens then](remote-runs.html#versions).

Also, where they are used:

- **a C compiler**, for designs with Verilog-A models that come as source;
- **process kits**, in a folder named by `kits_folder` in the [limits](#limits). Senders are asked before a kit's files are copied here, so one that is already
  here saves the question.

- **[VACASK](vacask.html#remote)**, for analyses that name it: `circuitrf solver install vacask --yes`, on a Linux x64 host.

Check: `circuitrf --version` in a terminal on the host. `circuitrf remote check` goes further and solves a one-resistor circuit.

## Limits: host.conf {#limits}

Every limit has a default, so this file is optional. The administrator's is `/etc/circuitrf/host.conf`, and a key set there cannot be changed by anyone else.
Each account may set the others in `~/.config/circuitrf/host.conf`, or in circuitRF under **Settings ▸ Remote ▸ Host Configuration**.

```
# /etc/circuitrf/host.conf
max_memory_gb = 200
memory_reserve_gb = 16
keep_results_days = 14
```

| Key | Default | What it does |
|---|---|---|
| `unattended_days` | 3 | Stops a run nobody has connected to for this many days. 0: never. Time in the queue does not count. |
| `keep_results_days` | 7 | Deletes a finished run's folder after this many days. 0: never. |
| `max_jobs` | 1 | Runs solving at once. |
| `max_small_jobs` | 2 | Small runs that may go beside those: under 2 GB and under five minutes. 0: none. |
| `max_memory_gb` | all | The most memory all runs together may use. |
| `memory_reserve_gb` | a tenth of the memory, at least 2 | Memory always left for the person at that computer. |
| `max_cores` | all | The most cores all runs together may use. |
| `accept` | yes | `no` finishes what is there and takes nothing new. |
| `work_folder` | `~/.circuitrf/runs` | Where runs are kept. |
| `circuitrf` | the one found there | The path of the circuitRF to use on this host. |
| `kits_folder` | none | A folder of process kits, each in a folder of its own name. A run uses the kit there instead of a copy sent to the host. |

A change applies at once, to runs already there too. Leave `max_jobs` at 1 unless there is memory for two: each solver uses every core it is given, so two at once are
each slower.

Check: `circuitrf remote config --host you@lab-box` prints each value and which file it comes from. A misspelled key or a value that is not a number is reported, and the default is kept.

## Where runs are kept {#work-folder}

In each account's `~/.circuitrf/runs`, removed when the results are collected. Saved fields can take many gigabytes. If the home folders are small, name a folder on a larger
disk that every account can write to:

```
sudo install -d -m 1777 /data/circuitrf
echo 'work_folder = /data/circuitrf' | sudo tee -a /etc/circuitrf/host.conf
```

Runs of different people do not mix there: each run's folder belongs to its sender and is closed to everyone else.

Check: `circuitrf remote check` says which folder is used and how much is free.

## After logout {#logout}

A run must go on when its sender disconnects. Some systems end everything an account started when it logs out. One command for each account turns that off for it:

```
sudo loginctl enable-linger alex
```

macOS does not do this, so there is nothing to turn off.

Check, from the other computer: **Test** in Settings ▸ Remote, or `circuitrf remote check --host alex@lab-box`. Both start a small program, disconnect, and look whether it is still there.

## One queue for everybody {#shared-queue}

Without this, each account has a queue of its own, and two people's runs start at the same time. One folder that everyone can write to makes it one queue:

```
sudo install -d -m 1777 /var/lib/circuitrf/queue
sudo install -m 666 /dev/null /var/lib/circuitrf/queue/.lock
```

What is in it is numbers: memory, cores, times and the solver's name. No person, no design and no path.

Check: `circuitrf remote check` names the folder.

## Taking runs, and pausing {#accepting}

Before maintenance, let the host finish what it has and take nothing new:

```
echo 'accept = no' | sudo tee -a /etc/circuitrf/host.conf
```

Senders are told, and runs waiting in the queue still get their turn. Remove the line to open it again. `circuitrf remote status` shows what is still there.

## Test it from the other computer {#test}

```
circuitrf remote check --host you@lab-box
```

When every step is *ok*, or *not required*, add the host in **Settings ▸ Remote** and send a small run. [Remote Simulation](remote-runs.html) is the page for the people who will use it.

## Updating, and removing it all {#looking-after}

**Updating a solver:** pause the host, wait until `circuitrf remote status` shows nothing running, install the new version, and open it again.

**After a restart**, runs that were going are lost and say so. Their senders start them again.

**Removing everything:** `~/.circuitrf` and `~/.config/circuitrf` in each account, `/etc/circuitrf`, `/var/lib/circuitrf`, and the solvers.
`circuitrf solver remove <name> --yes` removes one that circuitRF installed.

## For an AI agent {#agents}

This page is `circuitrf reference remote-host`, and the MCP server's `remote` tool has the same actions as the command. The route is: `action=check`, apply what it lists,
`action=check` again, until nothing required is missing.

**The other way round** is an agent that works with a design that lies on the host. It needs no runs to be sent: register `ssh you@lab-box circuitrf serve --root <folder>`
as its MCP server, and every tool works on that computer.

**Do yourself:** anything inside the account you were given. That is installing a solver there, writing `~/.config/circuitrf/host.conf`, and looking at the queue.

**Ask the person first, each time**, showing the exact command:

- anything that needs administrator rights. `check` marks those steps, and circuitRF prints such a command but never runs it;
- anything that touches the SSH server, anybody's keys, or accounts;
- `remote stop` or `remote remove` for a run you did not start.

Do not ask for a password, and do not put one in a command. If `ssh` would ask for one, the step to fix is [the key](#keys).
