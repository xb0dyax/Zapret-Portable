// BOT_TOKEN and CHAT_ID are Worker secrets. Never accept a destination from a client.
const topics = ["Ошибка", "Предложение", "Отзыв"]
const reply = (status) => new Response(status === 200 ? "delivered" : "unavailable",
  { status, headers: { "Cache-Control": "no-store" } })

export async function receive(request, env, post) {
  try {
    if (new URL(request.url).pathname !== "/feedback" || request.method !== "POST") return reply(404)
    if (!/^application\/json(?:\s*;\s*charset=utf-8)?$/i.test(request.headers.get("content-type"))) return reply(415)
    const size = Number(request.headers.get("content-length"))
    if (!(size > 0 && size <= 16384) || request.headers.has("content-encoding")) return reply(413)
    if (!env.BOT_TOKEN || !/^[1-9]\d{0,19}$/.test(env.CHAT_ID || "")) return reply(503)
    const ip = request.headers.get("cf-connecting-ip")
    if (!ip || !(await env.SENDER.limit({ key: ip })).success) return reply(429)
    let data
    try { data = await request.json() } catch { return reply(400) }
    if (!data || !Number.isInteger(data.kind) || !topics[data.kind] ||
        typeof data.text !== "string" || !data.text.trim() || data.text.length > 2000 ||
        typeof data.contact !== "string" || data.contact.length > 128 || /[\r\n]/.test(data.contact) ||
        typeof data.version !== "string" || !/^\d{1,5}\.\d{1,5}\.\d{1,5}$/.test(data.version) ||
        Object.keys(data).length !== 4) return reply(400)
    if (!(await env.TOTAL.limit({ key: "inbox" })).success) return reply(429)
    const message = [topics[data.kind] + " · Zapret Portable " + data.version,
      "Контакт · " + (data.contact.trim() || "не указан"), "", data.text.trim()].join("\n")
    const result = await post("https://api.telegram.org/bot" + env.BOT_TOKEN + "/sendMessage", {
      // Older Workers reject "error" before dispatch. Treat 3xx as a failed delivery below.
      method: "POST", redirect: "manual", signal: AbortSignal.timeout(9000),
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ chat_id: env.CHAT_ID, text: message, link_preview_options: { is_disabled: true } })
    })
    if (!result.ok) return reply(result.status === 429 ? 429 : 502)
    const receipt = await result.json()
    return reply(receipt.ok === true && String(receipt.result?.chat?.id) === env.CHAT_ID &&
      Number.isInteger(receipt.result?.message_id) ? 200 : 502)
  } catch {
    return reply(503)
  }
}

export default { fetch(request, env) { return receive(request, env, fetch) } }
