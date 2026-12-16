import assert from "node:assert/strict"
import { execFile } from "node:child_process"
import { once } from "node:events"
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs"
import { createServer } from "node:http"
import { tmpdir } from "node:os"
import { join, resolve } from "node:path"
import { promisify } from "node:util"

const run = promisify(execFile)
const cliExe = resolve(process.env.ELECTROFORGE_CLI ?? "outputs/agent-skills-check/tools/ElectroForge.Cli.exe")
const solver = resolve(process.env.ELECTROFORGE_NGSPICE ?? "outputs/agent-skills-check/solver/bin/ngspice_con.exe")
const liveMode = process.argv.includes("--live")

async function cli(args) {
  const { stdout } = await run(cliExe, args, {
    env: { ...process.env, ELECTROFORGE_NGSPICE: solver },
    encoding: "utf8",
    timeout: 60000,
    windowsHide: true,
  })
  return JSON.parse(stdout)
}

const tmpDir = mkdtempSync(join(tmpdir(), "ef-llm-e2e-"))
try {
  // Seed a 3D car facing a blocking wall obstacle at X = 0.42 m
  const wallProj = join(tmpDir, "wall-car.efproj")
  const outProj = join(tmpDir, "wall-car-solved.efproj")
  await cli(["blocks-demo", wallProj])
  const projJson = JSON.parse(readFileSync(wallProj, "utf8"))
  projJson.blocks.environment = {
    preset: "custom",
    slopeDegrees: 0,
    groundFriction: 0.8,
    gravityMps2: 9.81,
    obstacles: [{ id: "wall_1", kind: "box", x: 0.42, y: 0.04, lengthX: 0.04, widthY: 0.60, heightZ: 0.25, yawDegrees: 0 }],
    ambientLux: 300,
  }
  writeFileSync(wallProj, JSON.stringify(projJson, null, 2), "utf8")

  if (liveMode) {
    const provider = process.env.ELECTROFORGE_LLM_PROVIDER ?? "openai"
    const endpoint = process.env.ELECTROFORGE_LLM_ENDPOINT ?? ""
    const model = process.env.ELECTROFORGE_LLM_MODEL ?? ""
    const keyEnv = process.env.ELECTROFORGE_LLM_API_KEY_ENV ?? "ELECTROFORGE_LLM_API_KEY"
    if (!endpoint || !model || !process.env[keyEnv]) {
      console.error("BLOCKED: Set ELECTROFORGE_LLM_PROVIDER, ELECTROFORGE_LLM_ENDPOINT, ELECTROFORGE_LLM_MODEL, and " + keyEnv)
      process.exit(2)
    }
    const goal = "先调用 inspect_arena 和 predict_trajectory 识别前方挡墙障碍，再给小车加装前向测距传感器(sensor_distance)和 H 桥(driver_hbridge)并接线实现自主避障，最后调用 verify_and_repair_circuit 和 run_coupled_simulation 验证通过。"
    const res = await cli(["ai-build-blocks", wallProj, outProj, provider, endpoint, model, goal, keyEnv])
    console.log(JSON.stringify({ mode: "live", provider, model, finished: res.finished, steps: res.steps, answer: res.answer }, null, 2))
    assert.equal(res.finished, true)
    process.exit(0)
  }

  // Fault-injection closed-loop verification:
  // Deliberately injects typical real-LLM hallucinations (unknown block type, overlapping cell, bad terminal casing)
  // and verifies transactional rollback, structured error hints, self-recovery, and real MuJoCo + ngspice verification.
  let turn = 0
  let distId = ""
  let hbId = ""
  let batId = ""
  let swId = ""
  let wheelIds = []
  let rollbackVerified = false
  let arenaReadVerified = false

  const server = createServer(async (req, res) => {
    try {
      let body = ""
      for await (const chunk of req) body += chunk
      const parsed = JSON.parse(body)
      const toolMsgs = (parsed.messages ?? []).filter(m => m.role === "tool")
      const lastTool = toolMsgs.at(-1)?.content ?? ""

      if (lastTool.includes('"rolledBack":true')) rollbackVerified = true
      if (lastTool.includes('"wall_1"')) arenaReadVerified = true

      // Extract IDs from read_assembly
      if (turn === 2) {
        const asm = JSON.parse(lastTool)
        batId = asm.blocks.find(b => b.type === "battery_3s")?.id ?? ""
        swId = asm.blocks.find(b => b.type === "switch_toggle")?.id ?? ""
        wheelIds = asm.blocks.filter(b => b.type === "wheel_65").map(b => b.id)
      }
      if (turn === 5) {
        const placed = JSON.parse(lastTool)
        distId = placed.id
      }
      if (turn === 6) {
        const placed = JSON.parse(lastTool)
        hbId = placed.id
      }

      let toolCall = null
      let finalAnswer = null
      switch (turn++) {
        case 0:
          toolCall = { id: "c0", type: "function", function: { name: "inspect_arena", arguments: "{}" } }
          break
        case 1:
          toolCall = { id: "c1", type: "function", function: { name: "read_assembly", arguments: "{}" } }
          break
        case 2:
          toolCall = { id: "c2", type: "function", function: { name: "predict_trajectory", arguments: '{"durationSeconds":2,"throttle":1,"steer":0}' } }
          break
        case 3:
          // Hallucinated invalid block type + overlapping coordinate -> MUST roll back without corrupting draft!
          toolCall = { id: "c3", type: "function", function: { name: "place_block", arguments: '{"type":"quantum_laser_cannon","x":1,"y":1,"z":2}' } }
          break
        case 4:
          // Self-corrected placement of real sensor_distance with stringified coordinates (testing coercion!)
          toolCall = { id: "c4", type: "function", function: { name: "place_block", arguments: '{"type":"sensor_distance","x":"5","y":"1","z":"1"}' } }
          break
        case 5:
          toolCall = { id: "c5", type: "function", function: { name: "place_block", arguments: '{"type":"driver_hbridge","x":1,"y":1,"z":3}' } }
          break
        case 6:
          toolCall = { id: "c6", type: "function", function: { name: "set_block_param", arguments: JSON.stringify({ id: distId, key: "triggerDistanceM", value: "0.22" }) } }
          break
        case 7:
          // Wrong terminal casing ("out" vs "OUT", "in2" vs "IN2") -> must auto-normalize cleanly!
          toolCall = { id: "c7", type: "function", function: { name: "wire_blocks", arguments: JSON.stringify({ fromBlockId: distId, fromTerminal: "out", toBlockId: hbId, toTerminal: "in2" }) } }
          break
        case 8:
          toolCall = { id: "c8", type: "function", function: { name: "verify_and_repair_circuit", arguments: '{"autoRepair":true}' } }
          break
        case 9:
          toolCall = { id: "c9", type: "function", function: { name: "run_coupled_simulation", arguments: '{"durationSeconds":1.2,"throttle":1,"steer":0}' } }
          break
        default:
          finalAnswer = "已通过场地探测、幻觉回滚自纠、加装测距+H桥与真实 MuJoCo/ngspice 闭环验证。"
          break
      }

      res.setHeader("Content-Type", "application/json")
      if (toolCall) {
        res.end(JSON.stringify({ choices: [{ message: { role: "assistant", content: null, tool_calls: [toolCall] } }] }))
      } else {
        res.end(JSON.stringify({ choices: [{ message: { role: "assistant", content: finalAnswer } }] }))
      }
    } catch (err) {
      res.writeHead(500).end(String(err))
    }
  })

  server.listen(0, "127.0.0.1")
  await once(server, "listening")
  try {
    const endpoint = `http://127.0.0.1:${server.address().port}/v1/chat/completions`
    const runRes = await cli(["ai-build-blocks", wallProj, outProj, "openai", endpoint, "fault-injection-model", "识别挡墙并完成测距+H桥避障改造并验证"])
    assert.equal(runRes.finished, true, "Agent loop must complete cleanly")
    assert.equal(arenaReadVerified, true, "Agent must inspect arena obstacle wall_1")
    assert.equal(rollbackVerified, true, "Hallucinated tool call must trigger transactional rollback")
    assert.ok(runRes.steps.some(s => s.startsWith("predict_trajectory ->") && s.includes('"collisionDetected":true')))
    assert.ok(runRes.steps.some(s => s.startsWith("verify_and_repair_circuit ->") && s.includes('"ngspiceSolved":true')))
    assert.ok(runRes.steps.some(s => s.startsWith("run_coupled_simulation ->") && s.includes('"available":true')))

    // Also verify SandboxOptimizer end-to-end via CLI on the same wall obstacle!
    const optOut = join(tmpDir, "wall-car-opt.efproj")
    const optRes = await cli(["blocks-optimize-arena", wallProj, optOut, "面对前方挡墙自动避障过关", "6"])
    assert.equal(optRes.passed, true, "SandboxOptimizer must clear wall obstacle via closed-loop distance+H-bridge: " + optRes.summary)

    console.log("LLM E2E fault-injection + transactional rollback + SandboxOptimizer wall avoidance: PASS")
    console.log("  Agent steps:", runRes.steps.length, "| Optimizer iterations:", optRes.iterations.length, "| Summary:", optRes.summary)
  } finally {
    server.close()
  }
} finally {
  rmSync(tmpDir, { recursive: true, force: true })
}
