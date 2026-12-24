---
title: Kits and Libraries
slug: reference/kits-and-libraries.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Kits and libraries
lede: PDKs, process kits and vendor part libraries - what each one is, how they differ, and the one way to add any of them to a workspace.
keywords: PDK, process design kit, process kit, vendor library, part library, kit, library, import, Manage Libraries, Add Vendor Library, Import PDK, technology, foundry, devices, palette
---

Three kinds of folder bring ready-made parts into a design. You use them all the same way: add the
folder to a workspace, and its parts appear in the **Library palette**, ready to place and simulate.
You do not need to know which kind a folder is before you add it, because circuitRF works that out
from what the folder holds.

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#kinds">The three kinds</a></li>
<li><a href="#adding">Adding one</a></li>
<li><a href="#technology">When the technology changes</a></li>
<li><a href="#more">Where to read more</a></li>
</ol>
</nav>

## The three kinds {#kinds}

| | **PDK** | **Process kit** | **Vendor part library** |
|---|---|---|---|
| Made by | A foundry or a device maker | You, in circuitRF, from the foundry's documents and measurements | A maker of discrete components |
| Gives you | Symbols, device models (often compiled), often a technology and PCells | Fitted transistor models published as devices, optionally the foundry's compiled models as native parts beside them, and a technology | SPICE or S-parameter parts, searchable by value and size |
| Carries a technology | Sometimes | Always | Never |
| Shown in Manage Libraries as | PDK | Process kit | Vendor library |

**A process kit is a PDK you build yourself.** A designer uses it exactly as they use a PDK. The
differences are who built it and what it was built from. A foundry's PDK is read as the foundry
delivered it. A process kit is a circuitRF folder holding one technology file, the models fitted for
that process, and each device published as a part. It may also carry the foundry's compiled model of a
device as a [native part](process-kits.html#native), beside the fitted one.

A **vendor part library** has no process behind it. It holds board parts such as capacitors and
inductors, so adding one never changes a workspace's technology.

Every kind is **referenced where it is, never copied**. The workspace records where the folder is, so
when a kit is updated, every design that references it sees the update.

## Adding one {#adding}

All of these do the same thing with whatever folder you choose:

- **File ▸ Manage Libraries… ▸ Add…** (<kbd>Ctrl/⌘ P</kbd>)
- **File ▸ Import ▸ PDK…**, which also takes a `.zip` archive or a gdsfactory Python package
- **File ▸ Add Vendor Library…**

**File ▸ Import ▸ PDK…** treats the two kinds of `.zip` differently:

| The `.zip` holds | Where it is unpacked |
|---|---|
| A PDK | The workspace's `kits` folder |
| A process kit | A folder you choose. Every workspace on the kit uses it from there, so choose one you will keep |

A process kit you add is also listed in **Settings ▸ Technologies**, so **File ▸ New Workspace** offers it
from then on. To list one without adding it to a workspace, use **Add Process Kit…** there.

Headless, `circuitrf import pdk <folder> --into <workspace>` takes a PDK or a process kit, or a `.zip` of
either, which it unpacks into the workspace's `kits` folder. It leaves Settings alone.
`circuitrf import library` takes a vendor library.

## When the technology changes {#technology}

A PDK or a process kit can carry a technology: the layers, stackup and design rules your layouts are
drawn and checked with. Changing a workspace's technology changes how its existing layouts are drawn and
checked, so circuitRF asks first when there is something to decide:

| The workspace's technology | Adding a process kit |
|---|---|
| None yet | The kit's technology becomes the workspace's |
| Already the kit's | Nothing changes |
| A different one | You choose: **Use Kit Technology** or **Keep Current** |

If you keep the current technology, the kit's devices still place and simulate. Only your layouts stay
on the technology they already used. Choosing the kit's technology shows which layouts it affects
before anything changes.

Headless, nothing can ask, so `import pdk` refuses a process kit whose technology differs from the
workspace's until you add `--technology` (use the kit's) or `--keep-technology`.

For a PDK, the technology is offered once the import report closes. You can build it from the kit's
process data, or leave it.

## Where to read more {#more}

- [PDK Integration](pdk-integration.html): importing a PDK, its report, compiled models, and
  [vendor part libraries](pdk-integration.html#vendor).
- [Process Kits](process-kits.html): what a process kit holds and how to build one.
- [PDK Authoring](pdk-authoring.html): producing a PDK of your own.
- [Using a gdsfactory kit](gdsfactory-kits.html): an open kit's layout cells, from its Python package.
