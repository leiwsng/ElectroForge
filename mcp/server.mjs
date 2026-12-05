import { execFile } from "node:child_process"
import { constants } from "node:fs"
import { access, lstat, mkdtemp, realpath, rmdir, unlink, writeFile } from "node:fs/promises"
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
    const { stdout } = await run(cli, args, { cwd: root, windowsHide: true, encoding: "utf8", timeout: 25_000, maxBuffer: 16 * 1024 * 1024 })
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

async function edit({ project, output, ...fields }, operation) {
  const input = await readPath(project, ".efproj")
  const target = await newFile(output, ".efproj")
  const scratch = await mkdtemp(join(tmpdir(), "electroforge-mcp-"))
  const batch = join(scratch, "edit.json")
  try {
    await writeFile(batch, JSON.stringify({ expectedRevision: 0, operation, ...fields }), { flag: "wx" })
    await writeFile(target, "", { flag: "wx" })
    try { await command(["edit", input, batch, target]) }
    catch (error) { await unlink(target); throw error }
    return JSON.parse(await command(["read", target]))
  } finally {
    await unlink(batch).catch(error => { if (error.code !== "ENOENT") throw error })
    await rmdir(scratch)
  }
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

tool("read_project", "Read a local ElectroForge project using the common engineering model", { project: projectArg },
  async ({ project }) => JSON.parse(await command(["read", await readPath(project, ".efproj")])))
tool("validate_project", "Validate topology and parameters without running SPICE", { project: projectArg },
  async ({ project }) => ({ valid: true, message: await command(["validate", await readPath(project, ".efproj")]) }))
tool("add_part", "Add an electrical component to a new copy of the project", {
  ...editShape, kind: z.enum(["voltage", "pulse", "resistor", "capacitor", "inductor", "led", "photo_switch", "thermal_switch"]),
  positive: z.string().max(31), negative: z.string().max(31), value: z.number().finite(),
}, args => edit(args, "add_part"))
tool("connect_ports", "Set the two network names for a component in a new copy", {
  ...editShape, positive: z.string().max(31), negative: z.string().max(31),
}, args => edit(args, "connect"))
tool("set_parameter", "Set a component's SI value in a new project copy", {
  ...editShape, value: z.number().finite(),
}, args => edit(args, "set_parameter"))
tool("inject_fault", "Create a separate circuit with a bounded resistor fault", {
  ...editShape, kind: z.enum(["open", "short", "high", "low"]),
}, args => edit(args, "inject_fault"))
tool("simulate", "Run real ngspice and return calculated simulation vectors with units", {
  project: projectArg, analysis: z.enum(["op", "tran", "dc"]),
}, async ({ project, analysis }) => JSON.parse(await command(["simulate", await readPath(project, ".efproj"), analysis])))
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
