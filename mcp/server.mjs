import { execFile } from "node:child_process"
import { constants } from "node:fs"
import { access, readFile, lstat, mkdtemp, realpath, rmdir, unlink, writeFile } from "node:fs/promises"
import { tmpdir } from "node:os"
import { dirname, isAbsolute, join, relative, resolve, sep } from "node:path"
import { fileURLToPath } from "node:url"
import { promisify } from "node:util"
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js"
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js"
import { z } from "zod"

const run = promisify(execFile)
const here = dirname(fileURLToPath(import.meta.url))
const configuredRoot = process.argv[2] ?? process.env.ELECTROFORGE_PROJECT_ROOT
if (!configuredRoot) throw new Error("Pass the directory that contains ElectroForge projects")
const root = await realpath(configuredRoot)
const shippedCli = join(here, "..", "ElectroForge.Cli.exe")
const cli = process.env.ELECTROFORGE_CLI ?? await access(shippedCli, constants.F_OK)
  .then(() => shippedCli, () => join(here, "..", "outputs", "ElectroForge-v0.1", "tools", "ElectroForge.Cli.exe"))
await access(cli, constants.F_OK)

function checkInside(path) {
  const rest = relative(root, path)
  if (isAbsolute(rest) || rest === ".." || rest.startsWith(".." + sep)) throw new Error("Path must stay inside the configured project directory")
}

async function readPath(name, extension) {
  if (isAbsolute(name) || !name.toLowerCase().endsWith(extension)) throw new Error("Expected a relative " + extension + " path")
  const full = resolve(root, name)
  checkInside(full)
  const actual = await realpath(full)
  checkInside(actual)
  return actual
}

async function newFile(name, extension) {
  if (isAbsolute(name) || !name.toLowerCase().endsWith(extension)) throw new Error("Expected a relative " + extension + " output")
  const full = resolve(root, name)
  checkInside(full)
  const parent = await realpath(dirname(full))
  checkInside(parent)
  try {
    await lstat(full)
    throw new Error("Choose a fresh path to preserve the original")
  } catch (error) {
    if (error.code !== "ENOENT") throw error
  }
  return full
}

async function command(args) {
  try {
    const { stdout } = await run(cli, args, { cwd: root, windowsHide: true, encoding: "utf8", timeout: (args[0] === "blender-model" || args[0] === "blender-render") ? 115_000 : 25_000, maxBuffer: 16 * 1024 * 1024 })
    return stdout.trim()
  } catch (error) {
    throw new Error(error.stderr?.trim() || error.message)
  }
}

const projectArg = z.string().min(1).max(512)
const editShape = {
  project: projectArg, output: projectArg,
  target: z.string().min(1).max(40),
}

async function withRequest(data, handler) {
  const scratch = await mkdtemp(join(tmpdir(), "electroforge-mcp-"))
  const batch = join(scratch, "request.json")
  try {
    await writeFile(batch, JSON.stringify(data), { flag: "wx" })
    return await handler(batch)
  } finally {
    await unlink(batch).catch(error => { if (error.code !== "ENOENT") throw error })
    await rmdir(scratch)
  }
}

async function writeProject(output, handler) {
  const target = await newFile(output, ".efproj")
  await writeFile(target, "", { flag: "wx" })
  try { return await handler(target) }
  catch (error) { await unlink(target); throw error }
}

async function edit({ project, output, deviceFile, ...fields }, operation) {
  const input = await readPath(project, ".efproj")
  const definition = deviceFile === undefined ? [] : [await readPath(deviceFile, ".efdevice")]
  return withRequest({ expectedRevision: 0, operation, ...fields }, batch => writeProject(output, async target => {
    await command(["edit", input, batch, target, ...definition])
    return JSON.parse(await command(["read", target]))
  }))
}

const server = new McpServer({ name: "electroforge", version: "0.1.0" })
function tool(id, description, inputSchema, handler) {
  server.registerTool(id, { description, inputSchema }, async args => {
    try {
      const data = await handler(args)
      return { content: [{ type: "text", text: JSON.stringify(data) }], structuredContent: data }
    } catch (error) {
      return { isError: true, content: [{ type: "text", text: error.message }] }
    }
  })
}

const copyShape = { project: projectArg, output: projectArg }
const kind = z.enum(["voltage", "pulse", "sine", "resistor", "capacitor", "inductor", "led", "diode_1n4148",
  "diode_1n4007", "diode_1n5819", "diode_bzx55c5v1", "manual_switch", "photo_switch", "thermal_switch", "battery", "current_source",
  "dc_motor", "conveyor_drive", "hoist_drive", "logic_inverter", "polarized_capacitor", "ntc_thermistor", "platinum_rtd",
  "vcvs", "vccs", "opamp", "bjt_npn", "transformer"])
const net = z.string().min(1).max(31).regex(/^(?:0|[A-Za-z][A-Za-z0-9_]{0,30})$/)
const terminal = z.object({ id: z.string().min(1).max(64), pin: z.number().int().min(0).max(31) })
const position = z.number().finite().min(-10000000).max(10000000)
const measurement = z.discriminatedUnion("kind", [
  z.object({ kind: z.literal("voltage"), positive: net }),
  z.object({ kind: z.literal("difference"), positive: net, negative: net }),
  z.object({ kind: z.literal("current"), target: z.string().min(1).max(40) }),
])
const environment = {
  tempC: z.number().finite().min(-100).max(250).optional(),
  lux: z.number().finite().min(0).max(10_000_000).optional(),
}

async function measure(project, request) {
  const input = await readPath(project, ".efproj")
  return withRequest(request, async batch => JSON.parse(await command(["measure", input, batch])))
}

tool("create_project", "Create a new blank ElectroForge 2D/3D project file (.efproj) inside the project directory", {
  name: z.string().min(1).max(80),
  output: projectArg,
}, async ({ name, output }) => writeProject(output, async target => ({
  file: relative(root, target),
  project: JSON.parse(await command(["create", name, target])),
})))
tool("read_project", "Read a local ElectroForge project using the common engineering model", { project: projectArg },
  async ({ project }) => JSON.parse(await command(["read", await readPath(project, ".efproj")])))
tool("validate_project", "Validate topology and parameters without running SPICE", { project: projectArg },
  async ({ project }) => ({ valid: true, message: await command(["validate", await readPath(project, ".efproj")]) }))
tool("power_report", "Calculate DC branch voltages, currents and absorbed or supplied power", { project: projectArg },
  async ({ project }) => JSON.parse(await command(["power", await readPath(project, ".efproj")])))
tool("ac_power_report", "Calculate steady-state AC RMS voltage/current, active/reactive/apparent power (P/Q/S), power factor and phase angle from real ngspice transient simulation", { project: projectArg },
  async ({ project }) => JSON.parse(await command(["ac-power", await readPath(project, ".efproj")])))
tool("list_course_cases", "List the 10 built-in Chinese university Circuits course acceptance experiments with theoretical summaries", {},
  async () => ({ cases: JSON.parse(await command(["course-list"])) }))
tool("verify_course_case", "Run real ngspice verification for one course case key or 'all' and return actual vs theoretical error comparison", {
  key: z.string().min(1).max(64),
}, async ({ key }) => {
  const parsed = JSON.parse(await command(["course-verify", key]))
  return Array.isArray(parsed) ? { reports: parsed } : parsed
})
tool("generate_lab_report", "Run real ngspice and generate a structured Chinese lab report (JSON + Markdown) with BOM, simulation settings, measurements, DC/AC power and course error comparison", {
  project: projectArg,
  analysis: z.enum(["op", "tran", "dc", "ac"]).optional(),
  output: projectArg.optional(),
}, async ({ project, analysis, output }) => {
  const input = await readPath(project, ".efproj")
  const data = JSON.parse(await command(["report", input, ...(analysis ? [analysis] : [])]))
  if (output !== undefined) {
    const destination = await newFile(output, ".md")
    await writeFile(destination, data.markdown, { flag: "wx", encoding: "utf8" })
    return { ...data, file: relative(root, destination) }
  }
  return data
})
tool("assemble_electric_car", "Assemble a complete dual-motor differential-drive electric car (battery, internal resistance, switch, dual motors, chassis, wheels, joints, shaft couplings, environment) in a new .efproj", {
  output: projectArg,
  batteryVolts: z.number().finite().min(1).max(100).default(12),
  chassisMassKg: z.number().finite().min(0.1).max(500).default(1.8),
  slopeDegrees: z.number().finite().min(-45).max(45).default(0),
}, async ({ output, batteryVolts, chassisMassKg, slopeDegrees }) => writeProject(output, async target => {
  const data = JSON.parse(await command(["assemble-car", target, String(batteryVolts), String(chassisMassKg), String(slopeDegrees)]))
  return { file: relative(root, target), project: data }
}))
tool("set_mechanical_property", "Modify slope, friction, chassis mass, or wheel blockage in a new copy of a mechanical project", {
  project: projectArg,
  output: projectArg,
  property: z.enum(["slope", "friction", "mass", "block-left", "block-right"]),
  value: z.number().finite(),
}, async ({ project, output, property, value }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    project: JSON.parse(await command(["set-mechanical", input, target, property, String(value)])),
  }))
})
tool("simulate_mechanical", "Run true bidirectional ngspice electrical-mechanical co-simulation and return vehicle speed, distance, yaw, battery sag and motor current/RPM/torque", {
  project: projectArg,
}, async ({ project }) => JSON.parse(await command(["sim-mechanical", await readPath(project, ".efproj")])))
tool("list_block_catalog", "List all 17 Forge3D SI engineering block types (structure, drive/joints, electrical) with grid sizes, masses, and terminals", {},
  async () => ({ blocks: JSON.parse(await command(["blocks-catalog"])) }))
tool("create_blocks_demo", "Create a Forge3D Besiege-style grid-snapped demo car project (10 blocks, 5 wires, front/rear anti-tip casters) in a new .efproj", {
  output: projectArg,
}, async ({ output }) => writeProject(output, async target => ({
  file: relative(root, target),
  summary: JSON.parse(await command(["blocks-demo", target])),
})))
tool("place_block", "Place a Forge3D engineering block on the 20mm grid in a new copy of a project (rejects overlap or floating blocks)", {
  project: projectArg,
  output: projectArg,
  type: z.string().min(1).max(64),
  x: z.number().int().min(-256).max(256),
  y: z.number().int().min(-256).max(256),
  z: z.number().int().min(-256).max(256),
  orient: z.number().int().min(0).max(23).default(0),
}, async ({ project, output, type, x, y, z: gz, orient }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    block: JSON.parse(await command(["blocks-place", input, target, type, String(x), String(y), String(gz), String(orient)])),
  }))
})
tool("wire_blocks", "Connect two electrical terminals between Forge3D blocks in a new copy of a project", {
  project: projectArg,
  output: projectArg,
  fromBlockId: z.string().uuid(),
  fromTerminal: z.string().min(1).max(16),
  toBlockId: z.string().uuid(),
  toTerminal: z.string().min(1).max(16),
}, async ({ project, output, fromBlockId, fromTerminal, toBlockId, toTerminal }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    wire: JSON.parse(await command(["blocks-wire", input, target, fromBlockId, fromTerminal, toBlockId, toTerminal])),
  }))
})
tool("export_mjcf", "Compile a Forge3D block assembly into a MuJoCo MJCF XML scene file and return engineering summary", {
  project: projectArg,
  output: projectArg,
}, async ({ project, output }) => {
  const input = await readPath(project, ".efproj")
  const destination = await newFile(output, ".xml")
  const summary = JSON.parse(await command(["export-mjcf", input, destination]))
  return { file: relative(root, destination), summary }
})
tool("sync_blocks_to_circuit", "Synchronize Forge3D electrical blocks and 3D wires into a 2D schematic .efproj copy, run real ngspice DC analysis, and return branch/wire currents and BOM", {
  project: projectArg,
  output: projectArg,
}, async ({ project, output }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    report: JSON.parse(await command(["blocks-sync", input, target])),
  }))
})
tool("probe_mujoco", "Check whether native mujoco.dll is installed and return its exact version via mj_version()", {},
  async () => JSON.parse(await command(["mujoco-probe"])))
tool("verify_coupled_physics", "Cross-check real-time MuJoCo electrical-mechanical coupled bus voltage and current against authoritative ngspice_con solve", {
  project: projectArg,
}, async ({ project }) => JSON.parse(await command(["blocks-verify-coupled", await readPath(project, ".efproj")])))
tool("optimize_blocks_for_requirement", "Run requirement-driven iterative optimization verified by real MuJoCo 4.1.0 + real ngspice and write the best draft to a new .efproj", {
  project: projectArg,
  output: projectArg,
  targetSlopeDegrees: z.number().finite().min(0).max(45).default(10),
  minDistanceMeters: z.number().finite().min(0.01).max(10).default(0.08),
}, async ({ project, output, targetSlopeDegrees, minDistanceMeters }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    report: JSON.parse(await command(["blocks-optimize", input, target, String(targetSlopeDegrees), String(minDistanceMeters)])),
  }))
})
tool("set_block_environment", "Configure Forge3D 3D test arena preset (flat, climb_12, bumps_steps, wet_low_friction) or custom slope/friction/gravity in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  preset: z.enum(["flat", "climb_12", "bumps_steps", "wet_low_friction", "custom"]).default("flat"),
  slopeDegrees: z.number().finite().min(-45).max(45).optional(),
  groundFriction: z.number().finite().min(0.1).max(2.0).optional(),
  gravityMps2: z.number().finite().min(0.1).max(50.0).optional(),
}, async ({ project, output, preset, slopeDegrees, groundFriction, gravityMps2 }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => {
    const environment = JSON.parse(await command([
      "blocks-env", input, target, preset,
      slopeDegrees === undefined ? "-" : String(slopeDegrees),
      groundFriction === undefined ? "-" : String(groundFriction),
      gravityMps2 === undefined ? "-" : String(gravityMps2),
    ]))
    return { file: relative(root, target), environment }
  })
})
tool("set_block_param", "Set a numeric engineering parameter (massKg, voltageV, internalResistanceOhm, armatureResistanceOhm, gearRatio, loadTorqueNm, stiffness, damping) on a 3D part instance in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  blockId: z.string().uuid(),
  key: z.string().min(1).max(40),
  value: z.number().finite(),
}, async ({ project, output, blockId, key, value }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    block: JSON.parse(await command(["blocks-set-param", input, target, blockId, key, String(value)])),
  }))
})
tool("set_block_material", "Assign an engineering material (alu_6061, steel_45, rubber_nbr, abs_plastic, brass_h62, lipo_pack) to a 3D part instance in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  blockId: z.string().uuid(),
  materialId: z.enum(["alu_6061", "steel_45", "rubber_nbr", "abs_plastic", "brass_h62", "lipo_pack"]),
}, async ({ project, output, blockId, materialId }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    block: JSON.parse(await command(["blocks-set-material", input, target, blockId, materialId])),
  }))
})
tool("add_block_constraint", "Add an explicit mechanical constraint (fixed, revolute, prismatic, gear, spring_damper, universal) between two 3D parts in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  kind: z.enum(["fixed", "revolute", "prismatic", "gear", "spring_damper", "universal"]),
  parentBlockId: z.string().uuid(),
  childBlockId: z.string().uuid(),
  axisX: z.number().finite().default(0),
  axisY: z.number().finite().default(1),
  axisZ: z.number().finite().default(0),
  damping: z.number().finite().min(0).default(0.015),
  stiffness: z.number().finite().min(0).default(0),
  gearRatio: z.number().finite().default(0),
  hasLimits: z.boolean().default(false),
  lowerLimit: z.number().finite().default(0),
  upperLimit: z.number().finite().default(0),
  enabled: z.boolean().default(true),
}, async ({ project, output, kind, parentBlockId, childBlockId, axisX, axisY, axisZ, damping, stiffness, gearRatio, hasLimits, lowerLimit, upperLimit, enabled }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    constraint: JSON.parse(await command([
      "blocks-add-constraint", input, target, kind, parentBlockId, childBlockId,
      String(axisX), String(axisY), String(axisZ), String(damping), String(stiffness), String(gearRatio),
      String(hasLimits), String(lowerLimit), String(upperLimit), String(enabled),
    ])),
  }))
})
tool("update_block_constraint", "Update an existing mechanical joint/constraint (kind, local axis, reverseAxis, limits, damping, stiffness, enabled) in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  constraintId: z.string().uuid(),
  kind: z.enum(["fixed", "revolute", "prismatic", "gear", "spring_damper", "universal"]).optional(),
  axisX: z.number().finite().optional(),
  axisY: z.number().finite().optional(),
  axisZ: z.number().finite().optional(),
  hasLimits: z.boolean().optional(),
  lowerLimit: z.number().finite().optional(),
  upperLimit: z.number().finite().optional(),
  damping: z.number().finite().min(0).optional(),
  stiffness: z.number().finite().min(0).optional(),
  enabled: z.boolean().optional(),
  reverseAxis: z.boolean().default(false),
}, async ({ project, output, constraintId, kind, axisX, axisY, axisZ, hasLimits, lowerLimit, upperLimit, damping, stiffness, enabled, reverseAxis }) => {
  const input = await readPath(project, ".efproj")
  const opt = v => (v === undefined ? "-" : String(v))
  return writeProject(output, async target => ({
    file: relative(root, target),
    constraint: JSON.parse(await command([
      "blocks-update-constraint", input, target, constraintId,
      opt(kind), opt(axisX), opt(axisY), opt(axisZ),
      opt(hasLimits), opt(lowerLimit), opt(upperLimit),
      opt(damping), opt(stiffness), opt(enabled), String(Boolean(reverseAxis)),
    ])),
  }))
})
tool("set_block_constraint_enabled", "Enable or disable an existing mechanical constraint in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  constraintId: z.string().uuid(),
  enabled: z.boolean(),
}, async ({ project, output, constraintId, enabled }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    constraint: JSON.parse(await command(["blocks-set-constraint-enabled", input, target, constraintId, String(enabled)])),
  }))
})
tool("remove_block_constraint", "Remove an existing mechanical constraint by ID in a new .efproj copy", {
  project: projectArg,
  output: projectArg,
  constraintId: z.string().uuid(),
}, async ({ project, output, constraintId }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    ...JSON.parse(await command(["blocks-remove-constraint", input, target, constraintId])),
  }))
})
tool("presim_inspect_assembly", "Run read-only pre-simulation assembly inspection classifying face-fixed welds, explicit joints, and independent rigid bodies, and locating floating parts, over-constraints, faulty actuators, and CoM stability warnings", {
  project: projectArg,
  powerOn: z.boolean().default(true),
}, async ({ project, powerOn }) => JSON.parse(await command(["blocks-presim-inspect", await readPath(project, ".efproj"), String(powerOn)])))
tool("inspect_block_assembly", "Inspect a Forge3D assembly including part instances, parameters, explicit constraints, auto-detected candidate mates, pre-simulation inspection, and 3D wires", {
  project: projectArg,
}, async ({ project }) => JSON.parse(await command(["blocks-inspect", await readPath(project, ".efproj")])))
tool("export_block_component", "Export selected 3D blocks and their internal wires/constraints into a normalized reusable .efproj component", {
  project: projectArg,
  blockIds: z.array(z.string().uuid()).min(1).max(2048),
  output: projectArg,
  name: z.string().min(1).max(80).optional(),
}, async ({ project, blockIds, output, name }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    summary: JSON.parse(await command(["blocks-export-component", input, blockIds.join(","), target, ...(name ? [name] : [])])),
  }))
})
tool("import_block_component", "Inspect and import a reusable 3D component .efproj into a new copy of a target project at the given grid offset; fails without modifying source if incompatible or overlapping", {
  project: projectArg,
  component: projectArg,
  output: projectArg,
  offsetX: z.number().int().min(-100000).max(100000).default(0),
  offsetY: z.number().int().min(-100000).max(100000).default(0),
  offsetZ: z.number().int().min(-100000).max(100000).default(0),
}, async ({ project, component, output, offsetX, offsetY, offsetZ }) => {
  const input = await readPath(project, ".efproj")
  const compPath = await readPath(component, ".efproj")
  return writeProject(output, async target => {
    const res = JSON.parse(await command(["blocks-import-component", input, compPath, target, String(offsetX), String(offsetY), String(offsetZ)]))
    return { file: relative(root, target), ...res }
  })
})
tool("export_assembly_obj", "Export the 3D assembly visual geometry (custom Blender VisualMesh when attached, standard SI geometry otherwise) to a Wavefront .obj file inside the workspace (works offline without Blender)", {
  project: projectArg,
  output: z.string().min(1).max(200),
}, async ({ project, output }) => {
  const input = await readPath(project, ".efproj")
  const target = await writePath(output, ".obj")
  return JSON.parse(await command(["blocks-export-obj", input, target]))
})
tool("blender_status", "Check local Blender availability and detection source (env/config/auto/none) without starting it", {},
  async () => {
    const s = JSON.parse(await command(["blender-status"]))
    return { available: Boolean(s.available), source: s.source ?? "none" }
  })

const xyz = z.array(z.number().finite()).length(3)
const rgb = z.array(z.number().finite().min(0).max(1)).length(3)
const solidSchema = z.array(z.object({
  shape: z.enum(["box", "sphere", "cylinder"]), size: xyz, center: xyz, rotation: xyz.optional(), color: rgb.optional()
}).strict()).min(1).max(16)

server.registerTool("blender_render", {
  description: "Run background Blender Cycles to build/modify declarative 3D solids (with optional RGB color hint and tri-view preview_triview.png), render preview.png, and export model.obj/model.blend/parts.json inside the project directory. Local XYZ meters, Euler radians.",
  inputSchema: { parts: solidSchema, triView: z.boolean().default(false) }
}, async ({ parts, triView }) => {
  try {
    const { directory } = await withRequest(parts, async request =>
      JSON.parse(await command(["blender-render", request, root, String(Boolean(triView))])))
    const files = {}
    for (const name of ["model.obj", "model.blend", "parts.json", "preview.png"]) {
      const path = join(directory, name)
      files[name] = relative(root, await readPath(path, name))
    }
    const data = await readFile(await readPath(files["preview.png"], ".png"), "base64")
    return { structuredContent: files, content: [
      { type: "text", text: JSON.stringify(files) }, { type: "image", mimeType: "image/png", data }
    ] }
  } catch (error) {
    return { isError: true, content: [{ type: "text", text: error.message }] }
  }
})

server.registerTool("blender_model", {
  description: "After photo confirmation or assembly inspection, replace one block's visual mesh. Compare PNG with source photo and resubmit corrected parts on the returned project. Local XYZ meters, Euler radians. Physics unchanged.",
  inputSchema: {
    project: projectArg, blockId: z.string().uuid(),
    parts: solidSchema
  }
}, async ({ project, blockId, parts }) => {
  try {
    const source = await readPath(project, ".efproj")
    const { directory } = await withRequest(parts, async request =>
      JSON.parse(await command(["blender-model", source, blockId, request, root])))
    const files = {}
    for (const name of ["model.efproj", "model.obj", "model.blend", "parts.json", "preview.png"]) {
      const path = join(directory, name)
      files[name] = relative(root, await readPath(path, name))
    }
    const data = await readFile(await readPath(files["preview.png"], ".png"), "base64")
    return { structuredContent: files, content: [
      { type: "text", text: JSON.stringify(files) }, { type: "image", mimeType: "image/png", data }
    ] }
  } catch (error) {
    return { isError: true, content: [{ type: "text", text: error.message }] }
  }
})

tool("photo_match_parts", "Import a device photo, match observed parts against ElectroForge's 24 standard engineering parts, and write a pending human-confirmation draft JSON", {
  photo: projectArg,
  observations: z.array(z.object({
    rawName: z.string().min(1).max(80),
    quantity: z.number().int().min(1).max(32).default(1),
    specText: z.string().max(120).optional(),
    evidenceNote: z.string().max(160).optional(),
  })).min(1).max(32),
  draftOutput: projectArg,
}, async ({ photo, observations, draftOutput }) => {
  const photoPath = resolve(root, photo)
  if (!photoPath.startsWith(root + sep)) throw new Error("photo must stay inside workspace")
  const outPath = await newFile(draftOutput, ".json")
  const obsFile = join(tmpdir(), `ef-obs-${Date.now()}-${Math.random().toString(16).slice(2)}.json`)
  await writeFile(obsFile, JSON.stringify(observations), "utf8")
  try {
    const draft = JSON.parse(await command(["photo-match", photoPath, obsFile, outPath]))
    return { draftFile: relative(root, outPath), draft }
  } finally {
    await unlink(obsFile).catch(() => {})
  }
})
tool("photo_confirm_and_assemble", "Confirm a matched photo draft and build a mechanically constrained, electrically wired .efproj assembly", {
  draft: projectArg,
  output: projectArg,
}, async ({ draft, output }) => {
  const draftPath = await readPath(draft, ".json")
  return writeProject(output, async target => ({
    file: relative(root, target),
    summary: JSON.parse(await command(["photo-confirm-assemble", draftPath, target])),
  }))
})
tool("diagnose_electromechanical", "Import electromechanical measurement CSV, run real MuJoCo + bidirectional electrical fault-hypothesis co-simulations, rank candidates by residual, and optionally export a Markdown diagnosis report", {
  project: projectArg,
  measurementsCsv: projectArg,
  reportOutput: projectArg.optional(),
  photoDraft: projectArg.optional(),
}, async ({ project, measurementsCsv, reportOutput, photoDraft }) => {
  const projPath = await readPath(project, ".efproj")
  const csvPath = await readPath(measurementsCsv, ".csv")
  let repDest
  if (reportOutput !== undefined) {
    repDest = await newFile(reportOutput, ".md")
    await writeFile(repDest, "", { flag: "wx" })
  }
  const draftPath = photoDraft !== undefined ? await readPath(photoDraft, ".json") : null
  try {
    const cliArgs = ["em-diagnose", projPath, csvPath]
    if (repDest) cliArgs.push(repDest)
    else if (draftPath) cliArgs.push("-")
    if (draftPath) cliArgs.push(draftPath)
    const report = JSON.parse(await command(cliArgs))
    return { report, ...(repDest ? { reportFile: relative(root, repDest) } : {}) }
  } catch (error) {
    if (repDest) await unlink(repDest).catch(() => {})
    throw error
  }
})
tool("run_blocks_simulation", "Run coupled MuJoCo 4.1.0 + electrical simulation on a Forge3D project (honoring 3D slope/friction/obstacles), compute CoM support-polygon stability, and optionally export UTF-8 telemetry CSV", {
  project: projectArg,
  durationSeconds: z.number().finite().min(0.05).max(30).default(1.2),
  throttle: z.number().finite().min(-1).max(1).default(1),
  steer: z.number().finite().min(-1).max(1).default(0),
  csvOutput: projectArg.optional(),
}, async ({ project, durationSeconds, throttle, steer, csvOutput }) => {
  const input = await readPath(project, ".efproj")
  const stability = JSON.parse(await command(["blocks-stability", input]))
  let csvDest
  if (csvOutput !== undefined) {
    csvDest = await newFile(csvOutput, ".csv")
    await writeFile(csvDest, "", { flag: "wx" })
  }
  try {
    const args = ["blocks-run", input, String(durationSeconds), String(throttle), String(steer), ...(csvDest ? [csvDest] : [])]
    const simulation = JSON.parse(await command(args))
    if (csvDest) delete simulation.csvPath
    return { simulation, stability, ...(csvDest ? { csvFile: relative(root, csvDest) } : {}) }
  } catch (error) {
    if (csvDest) await unlink(csvDest).catch(() => {})
    throw error
  }
})
tool("sandbox_predict_trajectory", "Run 2-second MuJoCo trajectory prediction with oriented chassis collision envelope and obstacle clearance check", {
  project: projectArg,
  durationSeconds: z.number().finite().gt(0).max(10).default(2),
  throttle: z.number().finite().min(-1).max(1).default(1),
  steer: z.number().finite().min(-1).max(1).default(0),
}, async ({ project, durationSeconds, throttle, steer }) => {
  const input = await readPath(project, ".efproj")
  return JSON.parse(await command(["blocks-predict-trajectory", input, String(durationSeconds), String(throttle), String(steer)]))
})
tool("sandbox_optimize_arena", "Iteratively optimize a 3D machine and its circuit for the current arena obstacles/slope using real MuJoCo 4.1.0 + ngspice 47", {
  ...copyShape,
  goal: z.string().min(1).max(500).default("场地自适应过障与参数优化"),
  maxIterations: z.number().int().min(1).max(10).default(6),
}, async ({ project, output, goal, maxIterations }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    report: JSON.parse(await command(["blocks-optimize-arena", input, target, goal, String(maxIterations)])),
  }))
})
tool("sandbox_bind_channel", "Bind a 3D actuator or MOSFET block to a custom named control channel in a fresh project copy", {
  ...copyShape,
  blockId: z.string().min(1).max(80),
  channel: z.string().min(1).max(48),
  reversed: z.boolean().default(false),
}, async ({ project, output, blockId, channel, reversed }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target),
    binding: JSON.parse(await command(["blocks-bind-channel", input, target, blockId, channel, reversed ? "1" : "0"])),
  }))
})
tool("add_part", "Add an electrical component (2-terminal or multi-terminal opamp/bjt_npn/vcvs/vccs/transformer) to a new copy of the project", {
  ...editShape, target: editShape.target.optional(), id: z.string().min(1).max(64).optional(), kind,
  positive: net.optional(), negative: net.optional(), nets: z.array(net).min(1).max(8).optional(),
  value: z.number().finite(),
  x: position.optional(), y: position.optional(), rotation: z.number().int().min(0).max(3).optional(),
  frequencyHz: z.number().finite().positive().optional(), phaseDegrees: z.number().finite().optional(),
  librarySymbol: z.string().min(1).max(240).optional(),
}, args => edit(args, "add_part"))
tool("batch_edit", "Apply up to 128 schematic edits atomically in one transaction (add parts, place/configure instruments, wire terminals, set simulation parameters, tidy layout) and output a single fresh .efproj copy", {
  ...copyShape,
  deviceFile: projectArg.optional(),
  operations: z.array(z.object({
    operation: z.enum([
      "add_part", "connect", "set_parameter", "remove_part", "clear_circuit",
      "place_ground", "place_instrument", "configure_instrument",
      "move_part", "move_item", "rotate_item", "mirror_item",
      "connect_wire", "remove_wire", "branch_wire", "disconnect_terminal", "remove_item", "set_wire_route",
      "place_module", "bind_port",
      "set_environment", "set_transient", "set_dc_sweep", "set_ac_sweep", "inject_fault",
      "auto_route", "tidy_layout",
    ]),
    target: z.string().min(1).max(64).optional(),
    id: z.string().min(1).max(64).optional(),
    kind: z.string().min(1).max(64).optional(),
    positive: net.optional(),
    negative: net.optional(),
    value: z.number().finite().optional(),
    x: position.optional(),
    y: position.optional(),
    port: net.optional(),
    net: net.optional(),
    nets: z.array(net).min(1).max(32).optional(),
    from: terminal.optional(),
    to: terminal.optional(),
    rotation: z.number().int().min(0).max(3).optional(),
    route: z.array(z.object({ x: position, y: position })).max(64).optional(),
    librarySymbol: z.string().min(1).max(240).optional(),
    waveform: z.enum(["sine", "square", "triangle"]).optional(),
    amplitude: z.number().finite().positive().optional(),
    frequencyHz: z.number().finite().positive().optional(),
    phaseDegrees: z.number().finite().optional(),
    offsetVolts: z.number().finite().optional(),
    dutyPercent: z.number().finite().min(5).max(95).optional(),
    meterMode: z.enum(["dcv", "acv", "dci", "aci", "ohm"]).optional(),
    acMode: z.boolean().optional(),
    timebaseMsPerDiv: z.number().finite().min(0).optional(),
    timeOffsetSeconds: z.number().finite().min(0).optional(),
    rangeA: z.number().finite().min(0).optional(),
    rangeB: z.number().finite().min(0).optional(),
    thresholdVolts: z.number().finite().positive().optional(),
  })).min(1).max(128),
}, async ({ project, output, deviceFile, operations }) => {
  const input = await readPath(project, ".efproj")
  const definition = deviceFile === undefined ? [] : [await readPath(deviceFile, ".efdevice")]
  return withRequest({ operations }, batch => writeProject(output, async target => {
    const out = JSON.parse(await command(["batch-edit", input, batch, target, ...definition]))
    return { file: relative(root, target), ...out }
  }))
})
tool("configure_instrument", "Configure a placed virtual instrument's parameters (function generator waveform/frequency/amplitude/offset/duty, multimeter mode, scope timebase/offset/ranges, wattmeter AC/DC, logic threshold) in a new project copy", {
  ...copyShape,
  target: z.string().min(1).max(64),
  waveform: z.enum(["sine", "square", "triangle"]).optional(),
  amplitude: z.number().finite().positive().optional(),
  frequencyHz: z.number().finite().positive().optional(),
  offsetVolts: z.number().finite().optional(),
  dutyPercent: z.number().finite().min(5).max(95).optional(),
  meterMode: z.enum(["dcv", "acv", "dci", "aci", "ohm"]).optional(),
  acMode: z.boolean().optional(),
  timebaseMsPerDiv: z.number().finite().min(0).optional(),
  timeOffsetSeconds: z.number().finite().min(0).optional(),
  rangeA: z.number().finite().min(0).optional(),
  rangeB: z.number().finite().min(0).optional(),
  thresholdVolts: z.number().finite().positive().optional(),
}, args => edit(args, "configure_instrument"))
tool("set_transient", "Set transient simulation stop time and step (in seconds) in a new project copy", {
  ...copyShape,
  stopSeconds: z.number().finite().positive(),
  stepSeconds: z.number().finite().positive(),
}, ({ project, output, stopSeconds, stepSeconds }) => edit({ project, output, x: stopSeconds, y: stepSeconds }, "set_transient"))
tool("set_ac_sweep", "Configure AC frequency sweep parameters (source designator, spacing dec/lin/oct, points, startHz, stopHz) in a new project copy", {
  ...copyShape,
  source: z.string().min(1).max(40).optional(),
  spacing: z.enum(["dec", "lin", "oct"]).default("dec"),
  points: z.number().int().min(2).max(2000).default(40),
  startHz: z.number().finite().positive(),
  stopHz: z.number().finite().positive(),
}, ({ project, output, source, spacing, points, startHz, stopHz }) =>
  edit({ project, output, target: source, kind: spacing, value: points, x: startHz, y: stopHz }, "set_ac_sweep"))
tool("set_dc_sweep", "Configure DC sweep parameters (voltage source designator, start/stop/step in volts) in a new project copy", {
  ...copyShape,
  source: z.string().min(1).max(40),
  startVolts: z.number().finite(),
  stopVolts: z.number().finite(),
  stepVolts: z.number().finite().positive(),
}, ({ project, output, source, startVolts, stopVolts, stepVolts }) =>
  edit({ project, output, target: source, x: startVolts, y: stopVolts, value: stepVolts }, "set_dc_sweep"))
tool("set_environment", "Set ambient temperature (deg C) and illuminance (lux) in a new project copy", {
  ...copyShape,
  tempC: z.number().finite().min(-100).max(250),
  lux: z.number().finite().min(0).max(10_000_000),
}, ({ project, output, tempC, lux }) => edit({ project, output, x: lux, y: tempC }, "set_environment"))
tool("search_kicad_symbols", "Search the bundled official KiCad 9.0.0 symbol libraries by model number or keyword (e.g. 1N4148, R, C, LED) and return symbol IDs and mapped ElectroForge simulation kinds", {
  query: z.string().max(80),
  limit: z.number().int().min(1).max(50).default(15),
}, async ({ query, limit }) => ({
  symbols: JSON.parse(await command(["search-kicad", query, String(limit)])),
}))
server.registerTool("render_schematic_png", {
  description: "Render a publication-grade GB/T 4728 2D schematic PNG headlessly and return both the layout audit JSON and an inline image/png for multimodal visual inspection",
  inputSchema: {
    project: projectArg,
    pngOutput: projectArg,
    width: z.number().int().min(400).max(3600).default(1600),
    height: z.number().int().min(300).max(2400).default(1000),
  },
}, async ({ project, pngOutput, width, height }) => {
  try {
    const input = await readPath(project, ".efproj")
    const outPng = await newFile(pngOutput, ".png")
    const report = JSON.parse(await command(["render-schematic", input, outPng, String(width), String(height)]))
    const pngBase64 = (await readFile(outPng)).toString("base64")
    const data = { file: relative(root, outPng), width: report.width, height: report.height, audit: report.audit }
    return {
      content: [
        { type: "text", text: JSON.stringify(data) },
        { type: "image", data: pngBase64, mimeType: "image/png" },
      ],
      structuredContent: data,
    }
  } catch (error) {
    return { isError: true, content: [{ type: "text", text: error.message }] }
  }
})
tool("connect_ports", "Set the two network names for a component in a new copy", {
  ...editShape, positive: z.string().max(31), negative: z.string().max(31),
}, args => edit(args, "connect"))
tool("set_parameter", "Set a component's SI value in a new project copy", {
  ...editShape, value: z.number().finite(),
}, args => edit(args, "set_parameter"))
tool("inject_fault", "Create a separate circuit with a bounded resistor fault", {
  ...editShape, kind: z.enum(["open", "short", "high", "low"]),
}, args => edit(args, "inject_fault"))
tool("resolve_nets", "Resolve every top-level component, module, and GND terminal to its electrical net", { project: projectArg },
  async ({ project }) => ({ terminals: JSON.parse(await command(["resolve-nets", await readPath(project, ".efproj")])) }))
tool("place_ground", "Place an independent one-terminal GND symbol in a new project copy", {
  ...copyShape, x: position, y: position,
}, args => edit(args, "place_ground"))
const instrumentKind = z.enum(["scope", "voltmeter", "ammeter", "funcgen", "multimeter", "bode", "wattmeter", "logic"])
const routePoint = z.object({ x: position, y: position })
tool("place_instrument", "Place a virtual instrument (scope, voltmeter, ammeter, funcgen, multimeter, bode, wattmeter, or logic analyzer) on the schematic in a new project copy", {
  ...copyShape, kind: instrumentKind, x: position, y: position,
}, args => edit(args, "place_instrument"))
tool("move_schematic_item", "Move any schematic item (part, instrument, module, ground, or junction) by ID or designator in a new project copy", {
  ...copyShape, target: z.string().min(1).max(64), x: position, y: position,
}, args => edit(args, "move_item"))
tool("rotate_schematic_item", "Rotate a schematic part or instrument (0=0deg, 1=90deg, 2=180deg, 3=270deg) in a new project copy", {
  ...copyShape, target: z.string().min(1).max(64), rotation: z.number().int().min(0).max(3).optional(),
}, args => edit(args, "rotate_item"))
tool("mirror_schematic_item", "Mirror a schematic part horizontally in a new project copy", {
  ...copyShape, target: z.string().min(1).max(64),
}, args => edit(args, "mirror_item"))
tool("set_wire_route", "Set explicit orthogonal waypoints for a schematic wire in a new project copy", {
  ...copyShape, target: z.string().uuid(), route: z.array(routePoint).max(64),
}, args => edit(args, "set_wire_route"))
tool("audit_schematic_layout", "Audit schematic layout quality (score 0-100, item overlaps, wire-body collisions, wire crossings, instrument docking)", {
  project: projectArg,
}, async ({ project }) => ({
  report: JSON.parse(await command(["audit-layout", await readPath(project, ".efproj")])),
}))
tool("auto_route_schematic", "Auto-route all schematic wires orthogonally around component and instrument bodies in a new project copy", copyShape,
  async ({ project, output }) => {
    const input = await readPath(project, ".efproj")
    return writeProject(output, async target => ({
      file: relative(root, target),
      report: JSON.parse(await command(["auto-route", input, target])),
    }))
  })
tool("tidy_schematic_layout", "Automatically arrange components left-to-right, dock virtual instruments in perimeter bays, and auto-route wires cleanly in a new project copy", copyShape,
  async ({ project, output }) => {
    const input = await readPath(project, ".efproj")
    return writeProject(output, async target => ({
      file: relative(root, target),
      report: JSON.parse(await command(["tidy-layout", input, target])),
    }))
  })
tool("connect_wire", "Wire two schematic terminals by stable item ID and zero-based pin index", {
  ...copyShape, from: terminal, to: terminal,
}, args => edit(args, "connect_wire"))
tool("remove_wire", "Remove a schematic wire by ID and recalculate affected nets", {
  ...copyShape, target: z.string().uuid(),
}, args => edit(args, "remove_wire"))
tool("branch_wire", "Split a wire at an explicit junction and optionally connect a terminal to that junction", {
  ...copyShape, target: z.string().uuid(), x: position, y: position, from: terminal.optional(),
}, args => edit(args, "branch_wire"))
tool("disconnect_terminal", "Remove attached wires and named binding from a terminal", {
  ...copyShape, from: terminal,
}, args => edit(args, "disconnect_terminal"))
tool("remove_schematic_item", "Remove a part, module, or GND by ID and remove any attached wires", {
  ...copyShape, target: z.string().uuid(),
}, args => edit(args, "remove_item"))
tool("list_modules", "List built-ins, the project's module definitions, and an optional explicitly selected device file", {
  project: projectArg, deviceFile: projectArg.optional(),
}, async ({ project, deviceFile }) => ({ modules: JSON.parse(await command(["list-modules",
  await readPath(project, ".efproj"), ...(deviceFile === undefined ? [] : [await readPath(deviceFile, ".efdevice")])])) }))
tool("place_module", "Place a registered module by definition ID and optionally bind its ordered ports to named nets", {
  ...copyShape, definitionId: z.string().uuid(), deviceFile: projectArg.optional(),
  x: position, y: position, nets: z.array(net).min(1).max(32).optional(),
}, ({ definitionId, ...args }) => edit({ ...args, kind: definitionId }, "place_module"))
tool("bind_module_port", "Bind a named module port to a net in a fresh project copy", {
  ...editShape, port: net, net,
}, args => edit(args, "bind_port"))
tool("assemble_thermal_fan", "Assemble the built-in fan in a new project copy and verify its supply in two temperature conditions", copyShape,
  async ({ project, output }) => {
    const input = await readPath(project, ".efproj")
    return writeProject(output, async target => ({
      file: relative(root, target), measurements: JSON.parse(await command(["assemble-fan", input, target])),
    }))
  })
tool("assemble_motor_fan", "Assemble a thermal switch, supply and electromechanical DC motor fan in a new project and verify startup speed, current and torque", copyShape,
  async ({ project, output }) => {
    const input = await readPath(project, ".efproj")
    return writeProject(output, async target => ({
      file: relative(root, target), measurements: JSON.parse(await command(["assemble-motor-fan", input, target])),
    }))
  })
tool("assemble_linear_drive", "Assemble and simulate a geared conveyor or hoist in a fresh project", {
  ...copyShape, kind: z.enum(["conveyor_drive", "hoist_drive"]),
}, async ({ project, output, kind }) => {
  const input = await readPath(project, ".efproj")
  return writeProject(output, async target => ({
    file: relative(root, target), measurements: JSON.parse(await command(["assemble-drive", input, target, kind])),
  }))
})
tool("read_multimeter", "Run a DC operating point and return a voltage difference, node voltage, or branch current in SI units", {
  project: projectArg, ...environment, probe: measurement,
}, ({ project, probe, ...conditions }) => measure(project, {
  ...conditions, analysis: "op", channels: [{ ...probe, label: "meter" }],
}))
tool("read_oscilloscope", "Run transient analysis and read two voltage channels at a shared time cursor", {
  project: projectArg, ...environment,
  channelA: z.object({ positive: net, reference: net.optional() }),
  channelB: z.object({ positive: net, reference: net.optional() }),
  timeSeconds: z.number().finite().nonnegative().optional(), includeWaveforms: z.boolean().default(false),
}, ({ project, channelA, channelB, ...rest }) => measure(project, {
  ...rest, analysis: "tran", channels: [["A", channelA], ["B", channelB]].map(([label, { positive, reference }]) =>
    ({ label, kind: reference === undefined ? "voltage" : "difference", positive, negative: reference })),
}))
tool("simulate", "Run real ngspice and return calculated simulation vectors with units", {
  project: projectArg, analysis: z.enum(["op", "tran", "dc", "ac"]),
}, async ({ project, analysis }) => JSON.parse(await command(["simulate", await readPath(project, ".efproj"), analysis])))
const operatingSweep = {
  project: projectArg, start: z.number().finite(), stop: z.number().finite(), step: z.number().finite(),
}
tool("sweep_parameter", "Compare DC operating points while varying the value of a top-level component", {
  ...operatingSweep, part: z.string().min(1).max(36),
}, async ({ project, part, start, stop, step }) => JSON.parse(await command([
  "sweep-parameter", await readPath(project, ".efproj"), "op", part, String(start), String(stop), String(step),
])))
tool("sweep_temperature", "Compare DC operating points at different temperatures in Celsius", operatingSweep,
  async ({ project, start, stop, step }) => JSON.parse(await command([
    "sweep-temperature", await readPath(project, ".efproj"), "op", String(start), String(stop), String(step),
  ])))
tool("diagnose", "Compare actual ngspice candidates with a local measurement CSV", {
  project: projectArg, measurements: projectArg, part: z.string().max(31).optional(),
}, async ({ project, measurements, part }) => JSON.parse(await command([
  "diagnose", await readPath(project, ".efproj"), await readPath(measurements, ".csv"), ...(part ? [part] : []),
])))
tool("export_spice", "Export a validated circuit to a new SPICE netlist in the project directory", {
  project: projectArg, output: projectArg,
}, async ({ project, output }) => {
  const destination = await newFile(output, ".cir")
  await writeFile(destination, "", { flag: "wx" })
  try { await command(["export-spice", await readPath(project, ".efproj"), destination]) }
  catch (error) { await unlink(destination); throw error }
  return { file: relative(root, destination) }
})

await server.connect(new StdioServerTransport())
