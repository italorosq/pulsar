# Pulsar — Agent Guide

Pulsar mills PCBs on a GRBL CNC (target machine: TwoTrees TTC450 Pro, GRBL 32-bit / ESP32, CH340, 115200 baud).
Windows desktop app (WPF) that takes KiCad output (Gerber/Excellon) and produces isolation, drill and
contour G-code, previews it in 3D, probes the board, and runs the job.

## Hard decisions (do not revisit without the user)

- **UI:** WPF, `net10.0-windows`. 3D with `HelixToolkit.Wpf` 3.1.2. Theme with `WPF-UI` 4.x. MVVM with `CommunityToolkit.Mvvm`.
- **Machine control:** `coppercli.Core` is vendored at `src/coppercli.Core`, pinned to commit `609e8ee`, targeting `net8.0`.
  It is referenced by the app and **never edited in place** — upstream fixes come through `scripts/sync-upstream.ps1`.
- **New repository, not a fork.** The remote is `origin` (GitHub); push only when the user asks.
- **Scope: single- and double-sided boards** (mirrored bottom + alignment holes). Solder mask, silkscreen and
  copper clearing are out of scope.
- **CAM:** our own, in `src/Pulsar.Cam` (Clipper2), behind task profiles (ADR 0003). Gerber/Excellon parsers are
  our own; layer names from KiCad, EasyEDA and Altium are recognised.
- **Spindle is manual** (800 W, ER11): M3/M4/M5/S never reach the machine; the app only reminds and confirms.
- **Probing:** side probe (offset from the spindle, no tool) for board location and height map; touch plate for
  each tool's Z. Both on the same probe input. Positions are stored in machine coordinates (MPos).
  Alternatively (ADR 0005) the map is probed with the tool itself (clip on the tool, offset 0); its
  reference touch is that tool's Z zero, and a tool change only needs a new Z zero, not a new map.
- **UI language:** pt-BR by default.
- **No Python, FlatCAM or Shapely at runtime.** The app is a self-contained .NET binary.

## Build and test

```powershell
dotnet build Pulsar.sln
dotnet test Pulsar.sln
dotnet run --project src/Pulsar.Cli -- --help
```

SDK is pinned by `global.json` (.NET 10.0.403).

## Rules

- Never end a session with a red build. If work is incomplete, leave the failing test named in `docs/HANDOFF.md`.
- Small commits. The subject says what changed; the body says what is next.
- Update `docs/HANDOFF.md` at the end of every phase and before any long-running task.
- Machine safety is the top priority: no job may start without homing, work zero, a valid height map and a bounds check. The "sender" path may run without a map only after an explicit confirmation (ADR 0004).
  Validate G-code before it reaches the machine.
- G-code numeric formatting is culture-invariant (see `coppercli.Core/Util/GCodeFormat.cs`).
- Generated output (`bin/`, `obj/`, `artifacts/`, `*.nc`, reports) stays out of git.

## Layout

```
src/coppercli.Core/   vendored GRBL/probing/G-code core (MIT, upstream thomergil/coppercli)
src/Pulsar.Core/      geometry, gerber, excellon, import, pulsar project (.pulsar), safety preflight
src/Pulsar.App/       WPF app: views, viewmodels, services, 3D scene
src/Pulsar.Cli/       headless import (pulsar import)
src/Pulsar.Cam/       CAM próprio: isolamento, furação, contorno, ferramentas e perfis
src/Pulsar.Sim/       GRBL 1.1 simulado (TCP local) com placa e apalpador, para testes e "Simular CNC"
tests/coppercli.Tests/    upstream suite for the vendored core (baseline)
tests/Pulsar.Core.Tests/  geometry, gerber, excellon, import and project tests
tests/Pulsar.App.Tests/   view-model and scene tests
tests/Pulsar.Cam.Tests/   CAM, tool library and profiles
tests/Pulsar.Sim.Tests/   probe, map, plate and board-location routines against the simulator
docs/                 ADRs, handoff, upstream notes, TTC450 profile and guides
```
