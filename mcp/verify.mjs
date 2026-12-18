import { execFileSync } from "node:child_process"
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs"
import { tmpdir } from "node:os"
import { dirname, join } from "node:path"
import { fileURLToPath } from "node:url"
import assert from "node:assert/strict"
import { Client } from "@modelcontextprotocol/sdk/client/index.js"
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js"

const directory = mkdtempSync(join(tmpdir(), "electroforge-mcp-test-"))
const here = dirname(fileURLToPath(import.meta.url))
const cli = process.env.ELECTROFORGE_CLI ?? join(here, "..", "outputs", "ElectroForge-v0.1", "tools", "ElectroForge.Cli.exe")
const client = new Client({ name: "electroforge-check", version: "0.1.0" })
try {
  execFileSync(cli, ["sample", "divider", join(directory, "base.efproj")])
  execFileSync(cli, ["sample", "rc", join(directory, "rc.efproj")])
  execFileSync(cli, ["sample", "three-phase", join(directory, "three-phase.efproj")])
  execFileSync(cli, ["pack", join(directory, "base.efproj"), "vin,out,0", join(directory, "divider.efdevice")])
  const transport = new StdioClientTransport({ command: process.execPath, args: [join(here, "server.mjs"), directory],
    env: { ...process.env, ELECTROFORGE_CLI: cli }, stderr: "pipe" })
  await client.connect(transport)
  const tools = new Set((await client.listTools()).tools.map(item => item.name))
  for (const name of ["blender_status", "blender_render", "blender_model", "export_block_component", "import_block_component", "connect_wire", "list_modules", "assemble_thermal_fan", "read_multimeter", "read_oscilloscope", "ac_power_report", "list_course_cases", "verify_course_case", "generate_lab_report", "assemble_electric_car", "set_mechanical_property", "simulate_mechanical", "list_block_catalog", "create_blocks_demo", "place_block", "wire_blocks", "export_mjcf", "probe_mujoco"])
    assert.ok(tools.has(name), name)
  const call = (name, args) => client.callTool({ name, arguments: args })
  const original = await call("simulate", { project: "base.efproj", analysis: "op" })
  const power = (await call("power_report", { project: "base.efproj" })).structuredContent
  assert.equal(power.complete, true)
  assert.ok(Math.abs(power.suppliedWatts - 0.0125) < 1e-8)
  const acPower = (await call("ac_power_report", { project: "three-phase.efproj" })).structuredContent
  assert.equal(acPower.complete, true)
  assert.ok(Math.abs(acPower.frequencyHz - 50) < 0.1)
  assert.ok(Math.abs(acPower.absorbedActiveWatts - 2.16) < 0.02)
  assert.ok(Math.abs(acPower.suppliedActiveWatts - 2.16) < 0.02)
  const courseList = (await call("list_course_cases", {})).structuredContent.cases
  assert.equal(courseList.length, 10)
  const pfReport = (await call("verify_course_case", { key: "power-factor" })).structuredContent
  assert.equal(pfReport.passed, true)
  const labReport = (await call("generate_lab_report", { project: "three-phase.efproj", analysis: "tran", output: "three-phase-report.md" })).structuredContent
  assert.equal(labReport.file, "three-phase-report.md")
  assert.ok(labReport.markdown.includes("交流稳态功率"))
  const car = (await call("assemble_electric_car", { output: "car.efproj", batteryVolts: 12, chassisMassKg: 1.8, slopeDegrees: 0 })).structuredContent
  assert.equal(car.file, "car.efproj")
  const flatCar = (await call("simulate_mechanical", { project: "car.efproj" })).structuredContent
  assert.ok(flatCar.finalSpeedMps > 0.8)
  await call("set_mechanical_property", { project: "car.efproj", output: "car-slope.efproj", property: "slope", value: 15 })
  const slopeCar = (await call("simulate_mechanical", { project: "car-slope.efproj" })).structuredContent
  assert.ok(slopeCar.motors[0].finalCurrentAmps > flatCar.motors[0].finalCurrentAmps * 2)
  assert.ok(slopeCar.finalSpeedMps < flatCar.finalSpeedMps)
  assert.equal(original.structuredContent.signals.find(signal => signal.name === "v(out)").values[0], 2.5)
  const ac = (await call("simulate", { project: "rc.efproj", analysis: "ac" })).structuredContent
  assert.ok(ac.frequencyHz.length > 100)
  assert.equal(ac.signals.find(signal => signal.name === "v(out)").imaginary.length, ac.frequencyHz.length)
  const parameterSweep = (await call("sweep_parameter", { project: "base.efproj", part: "R2", start: 0, stop: 2000, step: 1000 })).structuredContent
  assert.ok(parameterSweep.points[0].error)
  assert.ok(Math.abs(parameterSweep.points[2].simulation.signals.find(signal => signal.name === "v(out)").values[0] - 10 / 3) < 1e-6)
  const tempSweep = (await call("sweep_temperature", { project: "base.efproj", start: 40, stop: 20, step: -20 })).structuredContent
  assert.deepEqual(tempSweep.points.map(point => point.value), [40, 20])
  assert.equal((await call("set_parameter", { project: "base.efproj", output: "candidate.efproj", target: "R2", value: 2000 })).isError, undefined)
  const candidate = await call("simulate", { project: "candidate.efproj", analysis: "op" })
  assert.ok(Math.abs(candidate.structuredContent.signals.find(signal => signal.name === "v(out)").values[0] - 10 / 3) < 1e-6)
  assert.equal((await call("read_project", { project: "../outside.efproj" })).isError, true)
  assert.equal((await call("export_spice", { project: "candidate.efproj", output: "candidate.cir" })).structuredContent.file, "candidate.cir")
  const voltmeter = await call("read_multimeter", { project: "base.efproj", probe: { kind: "difference", positive: "out", negative: "vin" } })
  assert.equal(voltmeter.structuredContent.channels[0].value, -2.5)
  const ammeter = await call("read_multimeter", { project: "base.efproj", probe: { kind: "current", target: "R1" } })
  assert.equal(ammeter.structuredContent.channels[0].value, 0.0025)
  const scope = await call("read_oscilloscope", { project: "rc.efproj", channelA: { positive: "vin" },
    channelB: { positive: "out" }, timeSeconds: 0.001, includeWaveforms: true })
  assert.equal(scope.structuredContent.channels[0].value, 5)
  assert.ok(Math.abs(scope.structuredContent.channels[1].value - 3.1606) < 0.00001)
  assert.equal(scope.structuredContent.channels[1].values.length, scope.structuredContent.timeSeconds.length)
  assert.equal((await call("read_oscilloscope", { project: "rc.efproj", channelA: { positive: "vin" },
    channelB: { positive: "out" }, timeSeconds: 1 })).isError, true)

  const added = (await call("add_part", { project: "base.efproj", output: "floating.efproj", kind: "battery", value: 9 })).structuredContent
  const battery = added.parts.at(-1)
  assert.notEqual(battery.positiveNet, battery.negativeNet)
  assert.notEqual(battery.positiveNet, "0")
  assert.notEqual(battery.negativeNet, "0")
  for (const [kind, value] of [["polarized_capacitor", 0.0001], ["ntc_thermistor", 10000], ["platinum_rtd", 100]]) {
    const result = await call("add_part", { project: "base.efproj", output: kind + ".efproj", kind, value })
    assert.equal(result.structuredContent.parts.at(-1).kind, kind)
  }
  const withGround = (await call("place_ground", { project: "floating.efproj", output: "ground.efproj", x: 100, y: 200 })).structuredContent
  const ground = withGround.grounds[0]
  const connected = (await call("connect_wire", { project: "ground.efproj", output: "wired.efproj",
    from: { id: ground.id, pin: 0 }, to: { id: battery.id, pin: 1 } })).structuredContent
  const resolved = (await call("resolve_nets", { project: "wired.efproj" })).structuredContent.terminals
  assert.equal(resolved.find(item => item.terminal.id === battery.id && item.terminal.pin === 1).net, "0")
  const branched = (await call("branch_wire", { project: "wired.efproj", output: "branched.efproj",
    target: connected.wires[0].id, x: 130, y: 200 })).structuredContent
  assert.equal(branched.junctions.length, 1)
  assert.equal(branched.wires.length, 2)
  const branchedNets = (await call("resolve_nets", { project: "branched.efproj" })).structuredContent.terminals
  assert.equal(branchedNets.find(item => item.terminal.id === branched.junctions[0].id).net, "0")
  await call("remove_wire", { project: "wired.efproj", output: "cut.efproj", target: connected.wires[0].id })
  const cut = (await call("resolve_nets", { project: "cut.efproj" })).structuredContent.terminals
  assert.equal(cut.find(item => item.terminal.id === battery.id && item.terminal.pin === 1).net, battery.negativeNet)

  const modules = (await call("list_modules", { project: "base.efproj" })).structuredContent.modules
  const selectedModule = (await call("list_modules", { project: "rc.efproj", deviceFile: "divider.efdevice" }))
    .structuredContent.modules.find(item => item.ports.length === 3)
  assert.ok(selectedModule)
  const userDevice = await call("place_module", { project: "rc.efproj", output: "user-module.efproj",
    definitionId: selectedModule.id, deviceFile: "divider.efdevice", x: 480, y: 140, nets: ["vin", "v2", "0"] })
  assert.equal(userDevice.structuredContent.devices[0].definition.id, selectedModule.id)
  const registered = modules.find(item => item.name === "直流电源 12 V")
  const moduleCopy = await call("place_module", { project: "base.efproj", output: "module.efproj",
    definitionId: registered.id, x: 100, y: 100 })
  const attached = await call("bind_module_port", { project: "module.efproj", output: "bound.efproj",
    target: moduleCopy.structuredContent.devices[0].name, port: "gnd", net: "0" })
  assert.equal(attached.structuredContent.devices[0].nets[0], "0")
  const fan = (await call("assemble_thermal_fan", { project: "base.efproj", output: "fan.efproj" })).structuredContent
  assert.ok(Math.abs(fan.measurements[0].signal.values[0]) < 0.000001)
  assert.ok(Math.abs(fan.measurements[1].signal.values[0] - 11.8518519) < 0.000001)
  const motor = (await call("assemble_motor_fan", { project: "base.efproj", output: "motor.efproj" })).structuredContent
  assert.ok(Math.abs(motor.measurements[0].signal.values[0]) < 0.001)
  assert.ok(Math.abs(motor.measurements[1].signal.values[0] - 2728.37) < 0.02)
  const motorTrace = (await call("simulate", { project: "motor.efproj", analysis: "tran" })).structuredContent
  assert.ok(motorTrace.signals.find(item => item.name === "torque(x_u3_1)").values.at(-1) > 0)
  for (const [kind, travel] of [["conveyor_drive", 1.37026], ["hoist_drive", 0.56759]]) {
    const response = await call("assemble_linear_drive", { project: "base.efproj", output: kind + ".efproj", kind })
    assert.ok(!response.isError, response.content.map(item => item.text).join("\n"))
    const drive = response.structuredContent
    assert.equal(drive.measurements[0].signal.unit, "m")
    assert.ok(Math.abs(drive.measurements[0].signal.values[0] - travel) < 0.001)
  }
  // Forge3D blocks + MJCF + MuJoCo probe MCP verification
  const catalog = (await call("list_block_catalog", {})).structuredContent.blocks
  assert.ok(catalog.length >= 24)
  const demoBlocks = (await call("create_blocks_demo", { output: "forge-demo.efproj" })).structuredContent
  assert.equal(demoBlocks.summary.blockCount, 10)
  assert.equal(demoBlocks.summary.wireCount, 5)
  const inspected = (await call("inspect_block_assembly", { project: "forge-demo.efproj" })).structuredContent
  assert.equal(inspected.instances.length, 10)
  assert.ok(inspected.constraints.length >= 2)
  const batBlock = inspected.instances.find(b => b.type === "battery_3s")
  const tunedBat = (await call("set_block_param", { project: "forge-demo.efproj", output: "forge-lowv.efproj", blockId: batBlock.id, key: "voltageV", value: 6.0 })).structuredContent
  const voltEntry = Array.isArray(tunedBat.block.params)
    ? tunedBat.block.params.find(p => p.Key === "voltageV")
    : { Value: tunedBat.block.params?.voltageV }
  assert.equal(voltEntry?.Value, 6.0)
  const beamBlock = inspected.instances.find(b => b.type === "beam_2020")
  const steelBeam = (await call("set_block_material", { project: "forge-demo.efproj", output: "forge-steel.efproj", blockId: beamBlock.id, materialId: "steel_45" })).structuredContent
  assert.equal(steelBeam.block.materialId, "steel_45")
  const explicitCst = (await call("add_block_constraint", { project: "forge-demo.efproj", output: "forge-cst.efproj", kind: "fixed", parentBlockId: beamBlock.id, childBlockId: batBlock.id })).structuredContent
  assert.equal(explicitCst.constraint.kind, "fixed")
  const placedBlock = (await call("place_block", { project: "forge-demo.efproj", output: "forge-plus.efproj", type: "ballast_500g", x: 4, y: 0, z: 2, orient: 0 })).structuredContent
  assert.equal(placedBlock.block.type, "ballast_500g")
  const swBlock = inspected.instances.find(b => b.type === "switch_toggle")
  const exportedComp = (await call("export_block_component", {
    project: "forge-demo.efproj",
    blockIds: [beamBlock.id, batBlock.id, swBlock.id],
    output: "power-module.efproj",
    name: "PowerModule",
  })).structuredContent
  assert.equal(exportedComp.summary.compatible, true)
  assert.equal(exportedComp.summary.blockCount, 3)
  assert.equal(exportedComp.summary.wireCount, 1)
  assert.equal((await call("import_block_component", {
    project: "forge-demo.efproj", component: "power-module.efproj", output: "forge-overlap.efproj", offsetX: 0, offsetY: 0, offsetZ: 1,
  })).isError, true)
  const importedComp = (await call("import_block_component", {
    project: "forge-demo.efproj", component: "power-module.efproj", output: "forge-with-module.efproj", offsetX: 10, offsetY: 0, offsetZ: 0,
  })).structuredContent
  assert.equal(importedComp.importedIds.length, 3)
  const withModule = (await call("inspect_block_assembly", { project: "forge-with-module.efproj" })).structuredContent
  assert.equal(withModule.instances.length, 13)
  assert.equal(withModule.wires.length, 6)
  const floatingErr = await call("place_block", { project: "forge-demo.efproj", output: "forge-bad.efproj", type: "cube_alu", x: 20, y: 20, z: 20 })
  assert.equal(floatingErr.isError, true)
  const mjcfOut = (await call("export_mjcf", { project: "forge-plus.efproj", output: "forge-plus.xml" })).structuredContent
  assert.equal(mjcfOut.file, "forge-plus.xml")
  assert.equal(mjcfOut.summary.blockCount, 11)
  const synced = (await call("sync_blocks_to_circuit", { project: "forge-demo.efproj", output: "forge-synced.efproj" })).structuredContent
  assert.equal(synced.report.solved, true)
  assert.ok(synced.report.partCount >= 5)
  assert.ok(synced.report.suppliedWatts > 0.1)
  assert.ok(synced.report.bom.length >= 4)
  const blenderState = (await call("blender_status", {})).structuredContent
  assert.equal(typeof blenderState.available, "boolean")
  assert.equal(typeof blenderState.source, "string")
  assert.ok((await call("blender_render", { parts: [{ shape: "box", size: [-1, 1, 1], center: [0, 0, 0] }] })).isError)
  if (blenderState.available) {
    const standalone = await call("blender_render", { parts: [{ shape: "cylinder", size: [0.03, 0.03, 0.05], center: [0, 0, 0] }] })
    assert.equal(standalone.content[1]?.mimeType, "image/png", standalone.content[0].text)
    for (const key of ["model.obj", "model.blend", "parts.json", "preview.png"])
      assert.ok(typeof standalone.structuredContent[key] === "string" && standalone.structuredContent[key].length > 0, key)
  }
  const mjProbe = (await call("probe_mujoco", {})).structuredContent
  assert.equal(typeof mjProbe.available, "boolean")
  const coupled = (await call("verify_coupled_physics", { project: "forge-demo.efproj" })).structuredContent
  assert.equal(coupled.ngspiceSolved, true)
  if (mjProbe.available) {
    assert.ok(coupled.realtimeCurrentAmps > 1.0)
    const optMcp = (await call("optimize_blocks_for_requirement", { project: "forge-plus.efproj", output: "forge-opt.efproj", targetSlopeDegrees: 8, minDistanceMeters: 0.05 })).structuredContent
    assert.equal(optMcp.file, "forge-opt.efproj")
    assert.ok(optMcp.report.candidates.length >= 1)
    const arenaMcp = (await call("set_block_environment", { project: "forge-demo.efproj", output: "forge-bumps.efproj", preset: "bumps_steps" })).structuredContent
    assert.equal(arenaMcp.environment.preset, "bumps_steps")
    assert.equal(arenaMcp.environment.obstacles.length, 3)
    const simMcp = (await call("run_blocks_simulation", { project: "forge-bumps.efproj", durationSeconds: 2.8, throttle: 1.0, steer: 0.0, csvOutput: "forge-bumps.csv" })).structuredContent
    assert.equal(simMcp.csvFile, "forge-bumps.csv")
    assert.equal(simMcp.stability.isComInsideSupport, true)
    assert.equal(simMcp.simulation.hasNaNOrDivergence, false)
    assert.ok(simMcp.simulation.finalX > 0.32)

    // 11-step closed-loop MCP test: photo_match_parts -> photo_confirm_and_assemble -> fault CSV -> diagnose_electromechanical
    const pngBytes = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==", "base64")
    writeFileSync(join(directory, "device.png"), pngBytes)
    const matched = (await call("photo_match_parts", {
      photo: "device.png",
      draftOutput: "photo-draft.json",
      observations: [
        { rawName: "2020铝型材底盘", quantity: 4 },
        { rawName: "3S锂电池", quantity: 1, specText: "11.1V" },
        { rawName: "TT直流减速电机", quantity: 2 },
        { rawName: "608滚珠轴承", quantity: 2 },
        { rawName: "65mm独立车轮", quantity: 2 },
      ],
    })).structuredContent
    assert.equal(matched.draftFile, "photo-draft.json")
    assert.equal(matched.draft.items.length, 5)
    const assembled = (await call("photo_confirm_and_assemble", { draft: "photo-draft.json", output: "photo-car.efproj" })).structuredContent
    assert.equal(assembled.file, "photo-car.efproj")
    const carInfo = (await call("inspect_block_assembly", { project: "photo-car.efproj" })).structuredContent
    const carBat = carInfo.instances.find(b => b.type.startsWith("battery_"))
    const solid = { shape: "box", size: [0.04, 0.02, 0.02], center: [0, 0, 0] }
    const model = { project: "photo-car.efproj", blockId: carBat.id, parts: [solid] }
    assert.ok((await call("blender_model", { ...model, project: "../outside.efproj" })).isError)
    assert.ok((await call("blender_model", { ...model, parts: [{ ...solid, size: [-1, 1, 1] }] })).isError)
    if (blenderState.available) {
      const render = await call("blender_model", model)
      assert.equal(render.content[1]?.mimeType, "image/png", render.content[0].text)
      const copy = render.structuredContent["model.efproj"]
      const amended = await call("blender_model", { ...model, project: copy, parts: [{ ...solid, shape: "cylinder" }] })
      assert.notEqual(amended.structuredContent["model.efproj"], copy)
      const meshOf = file => JSON.parse(readFileSync(join(directory, file), "utf8")).blocks.instances.find(b => b.id === carBat.id).visualMesh
      assert.equal(meshOf(model.project), undefined)
      assert.equal(meshOf(copy).indices.length, 36)
      assert.equal(meshOf(amended.structuredContent["model.efproj"]).parts[0].shape, "cylinder")

      // Re-import Blender-modeled project into 3D workspace for subsequent assembly & coupled simulation
      const reassembled = await call("place_block", {
        project: amended.structuredContent["model.efproj"],
        output: "photo-car-blender-assembled.efproj",
        type: "ballast_500g", x: 1, y: 1, z: 3, orient: 0,
      })
      assert.equal(reassembled.isError, undefined, reassembled.content[0]?.text)
      assert.equal(meshOf("photo-car-blender-assembled.efproj").parts[0].shape, "cylinder")
      const resynced = (await call("sync_blocks_to_circuit", {
        project: "photo-car-blender-assembled.efproj",
        output: "photo-car-blender-synced.efproj",
      })).structuredContent
      assert.equal(resynced.report.solved, true)
      const resim = (await call("run_blocks_simulation", {
        project: "photo-car-blender-assembled.efproj",
        durationSeconds: 0.6, throttle: 1.0, steer: 0.0,
      })).structuredContent
      assert.equal(resim.simulation.hasNaNOrDivergence, false)
    }
    await call("set_block_param", { project: "photo-car.efproj", output: "photo-car-lowv.efproj", blockId: carBat.id, key: "voltageV", value: 6.66 })
    await call("run_blocks_simulation", { project: "photo-car-lowv.efproj", durationSeconds: 1.2, throttle: 1.0, steer: 0.0, csvOutput: "faulty-lowv.csv" })
    const emDiag = (await call("diagnose_electromechanical", {
      project: "photo-car.efproj",
      measurementsCsv: "faulty-lowv.csv",
      reportOutput: "em-diagnosis.md",
      photoDraft: "photo-draft.json",
    })).structuredContent
    assert.equal(emDiag.reportFile, "em-diagnosis.md")
    assert.equal(emDiag.report.topFaultId, "battery_undervoltage")
    assert.ok(emDiag.report.candidates[0].score < 0.25)
  }
  // Test AI schematic instrument placement, layout audit, tidy layout, and auto-routing
  await call("place_instrument", { project: "base.efproj", output: "ai-inst-1.efproj", kind: "scope", x: 180, y: 180 })
  await call("place_instrument", { project: "ai-inst-1.efproj", output: "ai-inst-2.efproj", kind: "voltmeter", x: 180, y: 180 })
  const withVm = (await call("read_project", { project: "ai-inst-2.efproj" })).structuredContent
  const scopeId = withVm.oscilloscopes[0].id
  const vmId = withVm.oscilloscopes[1].id
  const r2Id = withVm.parts[2].id
  await call("connect_wire", { project: "ai-inst-2.efproj", output: "ai-inst-3.efproj", from: { id: vmId, pin: 0 }, to: { id: r2Id, pin: 0 } })
  await call("connect_wire", { project: "ai-inst-3.efproj", output: "ai-inst-4.efproj", from: { id: vmId, pin: 1 }, to: { id: r2Id, pin: 1 } })
  await call("connect_wire", { project: "ai-inst-4.efproj", output: "ai-inst-5.efproj", from: { id: scopeId, pin: 0 }, to: { id: r2Id, pin: 0 } })
  const messyAudit = (await call("audit_schematic_layout", { project: "ai-inst-5.efproj" })).structuredContent.report
  assert.ok(messyAudit.itemOverlaps > 0, "Stacked instruments should report overlaps")
  const tidied = (await call("tidy_schematic_layout", { project: "ai-inst-5.efproj", output: "ai-inst-tidy.efproj" })).structuredContent
  assert.equal(tidied.report.itemOverlaps, 0)
  assert.equal(tidied.report.wireBodyCollisions, 0)
  assert.equal(tidied.report.instrumentDockingIssues, 0)
  assert.ok(tidied.report.score >= 90, `Expected tidy score >= 90, got ${tidied.report.score}`)
  const tidyOp = (await call("simulate", { project: "ai-inst-tidy.efproj", analysis: "op" })).structuredContent
  const tidyVout = tidyOp.signals.find(s => s.name === "v(out)").values[0]
  assert.ok(Math.abs(tidyVout - 2.499875) < 1e-4, `Expected loaded divider ~2.499875 V after tidy, got ${tidyVout}`)
  await call("rotate_schematic_item", { project: "ai-inst-tidy.efproj", output: "ai-inst-rot.efproj", target: "R2", rotation: 1 })
  const routed = (await call("auto_route_schematic", { project: "ai-inst-rot.efproj", output: "ai-inst-routed.efproj" })).structuredContent
  assert.equal(routed.report.wireBodyCollisions, 0)

  // Test all 5 AI usability upgrades end-to-end: create_project, search_kicad_symbols, batch_edit (with configure_instrument + set_transient + set_ac_sweep + tidy_layout), render_schematic_png, multi-terminal opamp
  const kicadHits = (await call("search_kicad_symbols", { query: "1N4148", limit: 10 })).structuredContent.symbols
  assert.ok(kicadHits.some(s => s.id === "Diode:1N4148" && s.hasSimulationModel), "search_kicad_symbols should find Diode:1N4148")
  const created = (await call("create_project", { name: "AI 一键RC滤波器", output: "ai-blank.efproj" })).structuredContent
  assert.equal(created.file, "ai-blank.efproj")
  const batched = (await call("batch_edit", {
    project: "ai-blank.efproj",
    output: "ai-rc-complete.efproj",
    operations: [
      { operation: "add_part", id: "r1", target: "R1", kind: "resistor", positive: "in", negative: "out", value: 1000, librarySymbol: "Device:R" },
      { operation: "add_part", id: "c1", target: "C1", kind: "capacitor", positive: "out", negative: "0", value: 1e-6, librarySymbol: "Device:C" },
      { operation: "place_instrument", id: "fg1", kind: "funcgen", x: 100, y: 180 },
      { operation: "configure_instrument", target: "fg1", waveform: "sine", amplitude: 5, frequencyHz: 1000, offsetVolts: 0 },
      { operation: "place_instrument", id: "sc1", kind: "scope", x: 100, y: 180 },
      { operation: "configure_instrument", target: "sc1", timebaseMsPerDiv: 0.5, timeOffsetSeconds: 0.001, rangeA: 2 },
      { operation: "connect_wire", from: { id: "fg1", pin: 0 }, to: { id: "r1", pin: 0 } },
      { operation: "connect_wire", from: { id: "fg1", pin: 1 }, to: { id: "c1", pin: 1 } },
      { operation: "connect_wire", from: { id: "sc1", pin: 0 }, to: { id: "c1", pin: 0 } },
      { operation: "connect_wire", from: { id: "sc1", pin: 1 }, to: { id: "c1", pin: 1 } },
      { operation: "set_transient", x: 0.004, y: 0.00005 },
      { operation: "set_ac_sweep", kind: "dec", value: 25, x: 10, y: 10000 },
      { operation: "set_environment", x: 300, y: 27 },
      { operation: "tidy_layout" },
    ],
  })).structuredContent
  assert.equal(batched.audit.itemOverlaps, 0)
  assert.equal(batched.audit.wireBodyCollisions, 0)
  assert.ok(batched.audit.score >= 90, `Expected batch tidy score >= 90, got ${batched.audit.score}`)
  assert.equal(batched.project.oscilloscopes.find(i => i.kind === "funcgen").frequencyHz, 1000)
  assert.equal(batched.project.oscilloscopes.find(i => i.kind === "scope").timeOffsetSeconds, 0.001)
  const batchTran = (await call("simulate", { project: "ai-rc-complete.efproj", analysis: "tran" })).structuredContent
  assert.ok(batchTran.timeSeconds.length > 50)
  const batchAc = (await call("simulate", { project: "ai-rc-complete.efproj", analysis: "ac" })).structuredContent
  assert.ok(batchAc.frequencyHz.length > 20)
  const badBatch = await call("batch_edit", {
    project: "ai-rc-complete.efproj",
    output: "ai-rc-rollback.efproj",
    operations: [
      { operation: "set_parameter", target: "R1", value: 2000 },
      { operation: "configure_instrument", target: "nonexistent", frequencyHz: 500 },
    ],
  })
  assert.equal(badBatch.isError, true, "Invalid batch_edit must fail atomically")
  const rendered = await call("render_schematic_png", { project: "ai-rc-complete.efproj", pngOutput: "ai-rc-complete.png", width: 1200, height: 760 })
  assert.equal(rendered.isError, undefined, rendered.content[0]?.text)
  assert.equal(rendered.content[1]?.mimeType, "image/png")
  const pngBytes = Buffer.from(rendered.content[1].data, "base64")
  assert.ok(pngBytes.length > 4000 && pngBytes[0] === 0x89 && pngBytes[1] === 0x50 && pngBytes[2] === 0x4E && pngBytes[3] === 0x47, "Rendered schematic must be a valid PNG")
  const withOpamp = (await call("add_part", { project: "ai-blank.efproj", output: "ai-opamp.efproj", kind: "opamp", nets: ["in_p", "in_n", "out"], value: 1e5 })).structuredContent
  assert.equal(withOpamp.parts[0].kind, "opamp")
  assert.equal(withOpamp.parts[0].positiveNet, "in_p")
  assert.equal(withOpamp.parts[0].negativeNet, "in_n")
  assert.equal(withOpamp.parts[0].controlPositiveNet, "out")

  assert.equal((await call("read_project", { project: "base.efproj" })).structuredContent.parts.length, 3)
  console.log("MCP stdio, ngspice instrument readouts, terminal wiring, registered modules, fan assembly, and workspace boundary: OK")
} finally {
  await client.close()
  rmSync(directory, { recursive: true, force: true })
}
