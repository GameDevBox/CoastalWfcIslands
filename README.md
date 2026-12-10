# Coastal WFC Islands (Unity 6 URP)

A clean, standalone **Unity 6 (`6000.6.8f1`) URP** procedural 3D island generator built with **Wave Function Collapse (WFC)** — inspired by *Bad North*'s `MultiWave` solver — with a bright stylized low-poly coastal diorama look and a live interactive visualizer.

## Quick Start

1. Open `CoastalWfcIslands` in **Unity 6 (`6000.6.8f1` or newer)**.
2. Open `Assets/Scenes/CoastalIslandDemo.unity`.
3. Press **Play**!

## Interactive Controls

| Key / Input | Action |
| :--- | :--- |
| `Space` | Generate a new island (next seed) |
| `R` | Replay current seed from scratch |
| `M` | Toggle **Navigable Frontier (Bad North style)** vs. **Naive Entropy WFC** |
| `I` | Toggle pluggable **Island Rules ON/OFF** |
| `P` / `N` | Pause slow-mo collapse / advance +1 step |
| `E` / `F` | Toggle Entropy heatmap cubes / Navigable Frontier highlight |
| `T` | Toggle camera turntable |
| `H` | Hide/show HUD |
| `RMB Drag` / `Scroll` | Orbit and zoom diorama camera |

## Architecture Overview

- `Assets/Scripts/Wfc/WfcDirection.cs` — 6-direction voxel grid math & 4-bit corner-mask Y-rotation.
- `Assets/Scripts/Wfc/IslandModule.cs` — 20 stylized coastal diorama prototypes auto-expanded into 68 oriented variants with exact 6-way socket compatibility.
- `Assets/Scripts/Wfc/IslandWfcSolver.cs` — AC-4 support-counted constraint propagation, boundary snapshotting + fast contradiction reset, and toggleable **Navigable Frontier** collapse.
- `Assets/Scripts/Wfc/IIslandRule.cs` — Pluggable constraints (`HeightBandRule`, `MaxCountRule`, `SpacingRule`, `IslandQualityRule`).
- `Assets/Scripts/Tiles/CoastalMeshBuilder.cs` — Procedural low-poly meshes for stratified sandstone cliffs, overhanging grass caps, carved stone stairs, sloping sandy beaches, cottages, cypress groves, and watchtower.
- `Assets/Scripts/Visualizer/IslandVisualizer.cs` — Pop-in tile renderer, entropy/frontier/contradiction overlays, and runtime controls.
- `Assets/Scripts/Editor/CoastalSceneBuilder.cs` — Menu items (`Coastal WFC -> Build Demo Scene` and `Run 50-Seed Solver Benchmark`).
