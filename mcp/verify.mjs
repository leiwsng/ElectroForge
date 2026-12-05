import { execFileSync } from "node:child_process"
import { mkdtempSync, rmSync } from "node:fs"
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
  const transport = new StdioClientTransport({ command: process.execPath, args: [join(here, "server.mjs"), directory],
    env: { ...process.env, ELECTROFORGE_CLI: cli }, stderr: "pipe" })
  await client.connect(transport)
  assert.equal((await client.listTools()).tools.length, 9)
  const call = (name, args) => client.callTool({ name, arguments: args })
  const original = await call("simulate", { project: "base.efproj", analysis: "op" })
  assert.equal(original.structuredContent.signals.find(signal => signal.name === "v(out)").values[0], 2.5)
  assert.equal((await call("set_parameter", { project: "base.efproj", output: "candidate.efproj", target: "R2", value: 2000 })).isError, undefined)
  const candidate = await call("simulate", { project: "candidate.efproj", analysis: "op" })
  assert.ok(Math.abs(candidate.structuredContent.signals.find(signal => signal.name === "v(out)").values[0] - 10 / 3) < 1e-6)
  assert.equal((await call("read_project", { project: "../outside.efproj" })).isError, true)
  assert.equal((await call("export_spice", { project: "candidate.efproj", output: "candidate.cir" })).structuredContent.file, "candidate.cir")
  console.log("MCP tools, actual ngspice, structured edits, export, and workspace boundary: OK")
} finally {
  await client.close()
  rmSync(directory, { recursive: true, force: true })
}
