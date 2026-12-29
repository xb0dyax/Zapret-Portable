import { receive } from "./worker.mjs"
import assert from "node:assert/strict"

const allow = { limit: async () => ({ success: true }) }
const env = { BOT_TOKEN: "mock", CHAT_ID: "123", SENDER: allow, TOTAL: allow }
const form = { kind: 1, contact: "", text: "Отзыв", version: "1.0.3" }
let calls = 0
const send = async (delta = {}, settings = env, receipt = true, redirect = false) => {
  const body = JSON.stringify({ ...form, ...delta })
  return receive(new Request("https://example.invalid/feedback", {
    method: "POST", body, headers: { "cf-connecting-ip": "192.0.2.1",
      "content-type": "application/json; charset=utf-8", "content-length": String(Buffer.byteLength(body)) }
  }), settings, async (url, opts) => {
    calls++
    const payload = JSON.parse(opts.body)
    assert.equal(url, "https://api.telegram.org/botmock/sendMessage")
    assert.equal(opts.redirect, "manual")
    assert.equal(payload.chat_id, "123")
    assert.match(payload.text, /Предложение.*1\.0\.3/)
    assert.ok(!opts.body.includes("192.0.2.1") && !opts.body.includes("mock"))
    if (redirect) return Response.redirect("https://example.invalid/unexpected", 307)
    return Response.json({ ok: receipt, result: { chat: { id: 123 }, message_id: 23 } })
  })
}
for (const delta of [{ text: " " }, { kind: 4 }, { contact: "\n" }, { text: "a".repeat(2001) },
    { chat_id: "321" }, { version: "dev" }]) assert.equal((await send(delta)).status, 400)
assert.equal((await send({}, { ...env, BOT_TOKEN: "" })).status, 503)
for (const key of ["SENDER", "TOTAL"])
  assert.equal((await send({}, { ...env, [key]: { limit: async () => ({ success: false }) } })).status, 429)
assert.equal(calls, 0)
assert.equal((await send({}, env, false)).status, 502)
assert.equal((await send({}, env, true, true)).status, 502)
assert.equal(await (await send()).text(), "delivered")
assert.equal(calls, 3)
console.log("OK offline delivery, validation, destination, throttling, rejected redirect and failed acknowledgment")
