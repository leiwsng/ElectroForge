# ElectroForge

> **[English](README_EN.md) · [简体中文](README.md)**

**ElectroForge** is an open-source, offline-first, AI-native **2D SPICE Circuit Workbench & 3D Electromechanical Co-Simulation Sandbox** for Windows.

It combines a real **ngspice 47** circuit workbench (now powered by in-process **`libngspice` / `ngspice.dll`** for `< 1 ms` solves) with a real **MuJoCo 4.1.0** 3D rigid-body sandbox (`2 ms` fixed step), sharing a single project model, closed-loop control layer (**PWM, PID, sandboxed Script/FSM, Stepper & Servo**), CLI, and **MCP server** for AI agents.

---

## 30-Second Quick Start (No CLI / No Build Tools)

For students, teachers, and makers on Windows x64:

1. Download `ElectroForge-v*-win-x64-portable.zip` from [**GitHub Releases**](https://github.com/leiwsng/ElectroForge/releases) (bundles `libngspice 47`, `MuJoCo 4.1.0`, KiCad 9 symbols, and sample projects).
2. Extract anywhere and double-click **`ElectroForge.exe`**.
3. Pick a **2D Circuit** or **3D Sandbox** template (including the closed-loop PID rover) and press **F5** to run (**F1** for offline guide).

---

## 1-Minute MCP Setup for AI Agents (Claude Desktop / Cursor / Gemini CLI / Codex)

After extracting the portable ZIP (run `npm ci` once inside `tools/mcp`, requires Node.js ≥ 20), paste this into your MCP client config (`claude_desktop_config.json`, `.cursor/mcp.json`, or `~/.gemini/settings.json`):

```json
{
  "mcpServers": {
    "electroforge": {
      "command": "node",
      "args": [
        "C:/ElectroForge/tools/mcp/server.mjs",
        "C:/ElectroForge/examples"
      ]
    }
  }
}
```

> The second argument sandboxes AI file access to your project folder. `server.mjs` automatically locates the bundled `ElectroForge.Cli.exe` and `libngspice`.

---

## Live Application Demos (Captured Directly from ElectroForge.exe)

> Recorded directly from the live `ElectroForge.exe` WinForms + HelixToolkit 3D + Scope windows via `ElectroForge.exe --record-demos` ([`scripts/generate-demo-gifs.ps1`](scripts/generate-demo-gifs.ps1)).

### 1. 2D Overcurrent Fuse Trip → 3D 12° Slope Stall & Gravity Rollback
![2D I2t overcurrent fuse trip causing 3D 12-degree slope stall and rollback](docs/assets/demo-slope-fuse-trip.gif)

### 2. AI Closed-Loop Design: Baseline Wall Crash → Autonomous Sensor + H-Bridge Fix → Verified Pass
![AI closed-loop trial failure to autonomous obstacle avoidance pass](docs/assets/demo-ai-closed-loop-fix.gif)

### 3. In-Process `libngspice` 60 FPS Live Scope + 3D PID Closed-Loop Distance Control
![In-process libngspice 60 FPS live parameter drag and 3D PID distance holding](docs/assets/demo-pid-libngspice-60fps.gif)

---

## Architecture & Transparent Coupling Boundaries

ElectroForge intentionally documents its exact solver boundary so hardware and simulation engineers know what runs where:

1. **3D 500 Hz (`2 ms`) Real-Time Loop (`ElectroForge.Core`)**:
   - Executes the built-in high-speed electrical & control contract (multi-domain KCL/KVL buses, battery internal resistance, DC motor back-EMF, MOSFET/H-bridge/I²t fuse protection, 3D raycast/bumper/limit/photo sensors, acyclic logic gates, **PWM**, **PID**, **Script/FSM**, **Servo**, and **Stepper**) directly inside every `2 ms` MuJoCo substep.
   - Linear DC / stall operating points align with real `ngspice 47` checkpoints to **`< 10⁻¹⁵`** relative error.
2. **2D Full SPICE Workbench (`libngspice 47` in-process DLL)**:
   - Runs full SPICE decks in-process via P/Invoke to official `ngspice.dll` (KLU direct linear solver; automatic fallback to `ngspice_con.exe`), eliminating ~60 ms child-process overhead and enabling **60 FPS** interactive parameter dragging and live oscilloscopes/Bode plots.
   - Arbitrary analog/nonlinear components (Op-Amps, NPN BJTs, Transformers, Schottky/Zener diodes, AC Bode sweeps, Monte Carlo tolerance analysis) are solved in the 2D SPICE engine and are **not** stepped per-2 ms inside the 3D rigid-body loop.

| Layer | Supported 3D Real-Time Coupled Components (500 Hz) | Full 2D `libngspice 47` Engine |
| --- | --- | --- |
| Power & Switching | `battery_3s`, `battery_2s`, `bench_source` (with $R_{int}$), `switch_toggle`, independent multi-assembly domains | Arbitrary DC/AC/Pulse/Function-Generator sources & nets |
| Power Stages & Protection | `power_mosfet` (PWM duty + $R_{DS(on)}$), `driver_hbridge` (4-state + analog/PWM), `driver_tb6612`, `fuse_breaker` ($I^2t$ trip) | Full SPICE netlists, thermal/photo switches |
| Actuators | `wheel_65`, `wheel_90`, `dc_motor_tt`, `linear_actuator`, `hinge_servo` (`SIG` closed-loop), `stepper_motor` (NEMA-17 `STEP/DIR/EN`) | Shared `DcBrushedActuatorModel` (fan / conveyor / hoist) |
| 3D Sensors | `sensor_distance` (raycast), `sensor_bumper`, `sensor_limit`, `sensor_photo`, `sensor_imu` | NTC / Pt100 temperature & lux sweeps |
| Control Layer | `ctrl_pwm`, `ctrl_pid` (anti-windup), `ctrl_script` (safe expression / multi-state FSM), `logic_gate`, `logic_comparator`, `logic_sr_latch`, `logic_delay` | Logic inverter + 8-channel logic analyzer |
| Nonlinear Analog | Shunt `bench_resistor` + static 3D→2D netlist sync only | Full Op-Amp, NPN BJT, Transformer, Diodes/LEDs, AC Bode, Monte Carlo |

---

## Measured Benchmarks (CPU-Only · Windows x64)

Measured via `ElectroForge.Cli.exe benchmark-cosim 500` (see [full benchmark report](docs/PERFORMANCE_BENCHMARKS.zh-CN.md)):

| Scenario | Blocks | Mean Latency | P95 | Throughput | Speedup / RT |
| --- | ---: | ---: | ---: | ---: | ---: |
| Dual-drive rover coupled step (`2 ms`) | 10 | `0.0090 ms` | `0.0124 ms` | `111,237 steps/s` | `222.5× RT` (`99.6%` 60 FPS headroom) |
| Closed-loop raycast + H-bridge + fuse + wall | 13 | `0.0583 ms` | `0.0742 ms` | `17,160 steps/s` | `34.3× RT` (`97.2%` 60 FPS headroom) |
| Dual independent assemblies (2 electrical domains) | 20 | `0.0165 ms` | `0.0285 ms` | `60,435 steps/s` | `120.9× RT` (`99.2%` 60 FPS headroom) |
| Heavy 120-block 4WD assembly | 120 | `0.0222 ms` | `0.0283 ms` | `45,000 steps/s` | `90.0× RT` (`98.9%` 60 FPS headroom) |
| **`libngspice 47` in-process DLL (DC / 1 ms Tran)** | — | **`0.326 / 0.810 ms`** | — | **`3,068 / 1,234 Hz`** | **`189× / 64.5×`** vs `ngspice_con.exe` (`61.6 / 52.3 ms`) |

---

## Modern .NET 8/10 Multi-Targeting & Source Build (Developers)

`ElectroForge.Core` has **zero `.NET Framework`-only dependencies** (`System.Web.Extensions` and `Microsoft.VisualBasic` completely removed) and ships SDK-style multi-target projects ([`ElectroForge.sln`](ElectroForge.sln) targeting `net8.0` / `net8.0-windows` alongside `net481`, verified by `.github/workflows/dotnet8-ci.yml`).

<details>
<summary>Expand developer build, test & MCP regression commands</summary>

```powershell
# 1. Fetch & SHA-256 verify ngspice 47 (CLI + in-process ngspice.dll) and MuJoCo 4.1.0
./scripts/setup-deps.ps1

# 2. Build Desktop, Core, CLI & run full libngspice + MuJoCo + Control Layer regression suite
./build.ps1 -NgspiceRoot ./third_party/ngspice/Spice64

# Or build with modern .NET 8 SDK:
dotnet build ElectroForge.sln -c Release

# 3. Optional: run MCP server & LLM rollback E2E tests
npm.cmd --prefix mcp ci
npm.cmd --prefix mcp test
node ./scripts/agent/run-llm-e2e.mjs
```

</details>

---

## Documentation & License

- [中文文档 (README.md)](README.md) · [Architecture](docs/ARCHITECTURE.md) · [Plugin API](docs/PLUGIN_API.md) · [Benchmarks](docs/PERFORMANCE_BENCHMARKS.zh-CN.md) · [.NET 8/10 Migration Status](docs/DOTNET_MIGRATION_ASSESSMENT.zh-CN.md) · [Roadmap](ROADMAP.md)
- Licensed under the [MIT License](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for ngspice, MuJoCo, KiCad 9 symbols, and Helix Toolkit notices.
