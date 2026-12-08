import assert from "node:assert/strict"
import { execFile } from "node:child_process"
import { once } from "node:events"
import { mkdtempSync, rmSync } from "node:fs"
import { createServer } from "node:http"
import { tmpdir } from "node:os"
import { join, resolve } from "node:path"
import { promisify } from "node:util"

const run = promisify(execFile)
const solver = resolve(process.argv[2] ?? "outputs/ElectroForge-v0.1/solver/bin/ngspice_con.exe")
const requests = []
const commands = [
  { tool: "read" },
  { tool: "add_part", target: "R3", kind: "resistor", positive: "isolated", negative: "0", value: 1000 },
  { tool: "connect", target: "R3", positive: "out", negative: "0" },
  { tool: "simulate", analysis: "op" },
  { tool: "set_parameter", target: "R3", value: 2000 },
  { tool: "move_part", target: "R3", x: 296, y: 232 },
  { tool: "validate" },
  { tool: "simulate", analysis: "op" },
  { tool: "done", answer: "修改通过。" },
]
const fanCommands = [
  { tool: "list_modules" },
  { tool: "clear_circuit" },
  ["直流电源 12 V", 104, ["0", "vin"]],
  ["温控开关 30 °C", 248, ["vin", "fan"]],
  ["风扇等效负载 20 Ω", 392, ["fan", "0"]],
  { tool: "set_environment", x: 300, y: 40 },
  { tool: "validate" },
  { tool: "simulate", analysis: "op", tempC: 20 },
  { tool: "measure", kind: "difference", positive: "fan", negative: "0" },
  { tool: "simulate", analysis: "op", tempC: 40 },
  { tool: "measure", kind: "difference", positive: "fan", negative: "0" },
  { tool: "done", answer: "已测量两组温度。" },
]
let fanStep = 0
const server = createServer(async (request, response) => {
  try {
    let body = ""
    for await (const chunk of request) body += chunk
    const parsed = JSON.parse(body)
    const prompt = parsed.messages[1]?.content ?? ""
    let command
    if (parsed.messages[0].role !== "system") command = { ohms: 220 }
    else if (prompt.startsWith("任务：组装并测量温控风扇")) {
      command = fanCommands[fanStep++]
      if (Array.isArray(command)) {
        const [name, x, nets] = command
        assert.match(parsed.messages[0].content, /list_modules.*place_module.*bind_port.*measure/s)
        const modules = JSON.parse(prompt.split("\n").find(line => line.startsWith('[{"id":')))
        const definition = modules.find(module => module.name === name)
        assert.equal(definition.ports.length, nets.length)
        command = { tool: "place_module", kind: definition.id, x, y: 104, nets }
      }
    } else command = commands[requests.length - 1]
    requests.push({ path: request.url, method: request.method, body: parsed })
    response.setHeader("Content-Type", "application/json")
    response.end(JSON.stringify({ choices: [{ message: { content: JSON.stringify(command) } }] }))
  } catch {
    response.writeHead(400).end()
  }
})
server.listen(0, "127.0.0.1")
await once(server, "listening")
try {
  const { stdout } = await run(resolve("work/verify-v01/Verify.exe"), [
    "--mock-model", `http://127.0.0.1:${server.address().port}/v1/chat/completions`,
  ], { env: { ...process.env, ELECTROFORGE_NGSPICE: solver }, encoding: "utf8", timeout: 20000, windowsHide: true })
  assert.equal(requests.length, 1 + commands.length + fanCommands.length)
  const [{ path, method, body }] = requests
  assert.equal(path, "/v1/chat/completions")
  assert.equal(method, "POST")
  assert.equal(body.model, "electroforge-local-test")
  assert.equal(body.max_tokens, 128)
  assert.match(body.messages[0].content, /"darkAmps":0\.056/)
  const finalPrompt = requests[commands.length].body.messages[1].content
  assert.match(finalPrompt, /v\(out\) = 1\.666667 V/)
  assert.match(finalPrompt, /v\(out\) = 2 V/)
  const fanPrompt = requests.at(-1).body.messages[1].content
  assert.match(fanPrompt, /20 °C · 300 lx · op · v\(fan\) − v\(0\) = 2\.4E-07 V/)
  assert.match(fanPrompt, /40 °C · 300 lx · op · v\(fan\) − v\(0\) = 11\.85185 V/)
  console.log(stdout.trim().split(/\r?\n/).filter(line => /^Mock model|^Project agent/.test(line)).join("\n"))
  console.log("Loopback API, generic edits, module assembly, ngspice feedback, and output token cap: OK")
} finally {
  server.close()
}

// Phase 3 Milestone 3.4: verify OpenAI, Gemini, and Claude native tool-calling adapters via loopback mock
const cliExe = resolve(process.env.ELECTROFORGE_CLI ?? "outputs/agent-skills-check/tools/ElectroForge.Cli.exe")
const tmpDir = mkdtempSync(join(tmpdir(), "ef-forge3d-ai-"))
const seedProj = join(tmpDir, "seed.efproj")
await run(cliExe, ["sample", "divider", seedProj], { env: { ...process.env, ELECTROFORGE_NGSPICE: solver }, windowsHide: true })

for (const provider of ["openai", "gemini", "claude"]) {
  let step = 0
  let batId = ""
  let wheelId = ""
  const aiServer = createServer(async (req, res) => {
    try {
      let raw = ""
      for await (const chunk of req) raw += chunk
      const parsed = JSON.parse(raw)
      if (provider === "openai") assert.ok(Array.isArray(parsed.tools) && parsed.tools.length >= 6)
      if (provider === "gemini") assert.ok(Array.isArray(parsed.tools?.[0]?.functionDeclarations))
      if (provider === "claude") {
        assert.equal(req.headers["anthropic-version"], "2023-06-01")
        assert.ok(Array.isArray(parsed.tools) && parsed.tools.length >= 6)
      }
      // Extract IDs from previous tool results (which may be JSON-escaped inside string content)
      const textDump = JSON.stringify(parsed)
      const idMatches = [...textDump.matchAll(/id\\*"\s*:\s*\\*"([0-9a-f-]{36})/gi)].map(m => m[1])
      if (step === 4 && idMatches.length >= 3) {
        batId = idMatches[1]
        wheelId = idMatches[2]
      }

      const plan = [
        { name: "clear_blocks", args: {} },
        { name: "place_block", args: { type: "beam_2020", x: 0, y: 0, z: 1, orient: 0 } },
        { name: "place_block", args: { type: "battery_3s", x: 1, y: 0, z: 2, orient: 0 } },
        { name: "place_block", args: { type: "wheel_65", x: 2, y: -1, z: 0, orient: 0 } },
        { name: "wire_blocks", args: { fromBlockId: batId, fromTerminal: "+", toBlockId: wheelId, toTerminal: "M+" } },
        { name: "compile_and_check", args: {} },
      ]
      res.setHeader("Content-Type", "application/json")
      if (step < plan.length) {
        const tc = plan[step++]
        if (provider === "openai") {
          res.end(JSON.stringify({
            choices: [{ message: { content: "", tool_calls: [{ id: `c_${step}`, type: "function", function: { name: tc.name, arguments: JSON.stringify(tc.args) } }] } }],
          }))
        } else if (provider === "gemini") {
          res.end(JSON.stringify({
            candidates: [{ content: { role: "model", parts: [{ functionCall: { name: tc.name, args: tc.args } }] } }],
          }))
        } else {
          res.end(JSON.stringify({
            content: [{ type: "tool_use", id: `tu_${step}`, name: tc.name, input: tc.args }],
          }))
        }
      } else {
        const doneText = `已通过 ${provider} 原生工具调用构建完成。`
        if (provider === "openai") res.end(JSON.stringify({ choices: [{ message: { content: doneText } }] }))
        else if (provider === "gemini") res.end(JSON.stringify({ candidates: [{ content: { role: "model", parts: [{ text: doneText }] } }] }))
        else res.end(JSON.stringify({ content: [{ type: "text", text: doneText }] }))
      }
    } catch (err) {
      res.writeHead(400).end(String(err))
    }
  })
  aiServer.listen(0, "127.0.0.1")
  await once(aiServer, "listening")
  try {
    const outProj = join(tmpDir, `ai-${provider}.efproj`)
    const { stdout: aiOut } = await run(cliExe, [
      "ai-build-blocks", seedProj, outProj, provider,
      `http://127.0.0.1:${aiServer.address().port}/mock`, `mock-${provider}-model`,
      "搭建一台带电池和驱动轮的测试机架并接线",
    ], { env: { ...process.env, ELECTROFORGE_NGSPICE: solver }, encoding: "utf8", timeout: 20000, windowsHide: true })
    const runResult = JSON.parse(aiOut)
    assert.equal(runResult.finished, true)
    assert.equal(runResult.provider, provider)
    assert.equal(runResult.summary.blockCount, 3)
    assert.equal(runResult.summary.wireCount, 1)
    assert.equal(runResult.summary.actuatorCount, 1)
  } finally {
    aiServer.close()
  }
}
rmSync(tmpDir, { recursive: true, force: true })
console.log("Forge3D native tool-calling adapters (openai, gemini, claude): OK")
