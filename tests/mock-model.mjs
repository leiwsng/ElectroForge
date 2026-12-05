import assert from "node:assert/strict"
import { execFile } from "node:child_process"
import { once } from "node:events"
import { createServer } from "node:http"
import { resolve } from "node:path"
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
const server = createServer(async (request, response) => {
  try {
    let body = ""
    for await (const chunk of request) body += chunk
    const parsed = JSON.parse(body)
    const command = parsed.messages[0].role === "system" ? commands[requests.length - 1] : { ohms: 220 }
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
  assert.equal(requests.length, 1 + commands.length)
  const [{ path, method, body }] = requests
  assert.equal(path, "/v1/chat/completions")
  assert.equal(method, "POST")
  assert.equal(body.model, "electroforge-local-test")
  assert.equal(body.max_tokens, 128)
  assert.match(body.messages[0].content, /"darkAmps":0\.056/)
  const finalPrompt = requests.at(-1).body.messages[1].content
  assert.match(finalPrompt, /v\(out\) = 1\.666667 V/)
  assert.match(finalPrompt, /v\(out\) = 2 V/)
  console.log(stdout.trim().split(/\r?\n/).filter(line => /^Mock model|^Project agent/.test(line)).join("\n"))
  console.log("Loopback API, generic project edits, ngspice feedback, and output token cap: OK")
} finally {
  server.close()
}
