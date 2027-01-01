// Opt-in log uploads from RDR2 Co-op (Erekle fork). The mod asks the player once (Y/N on screen) and scrubs
// addresses and user folders before sending. POST /v1/upload stores the body in D1 (size-capped, text only);
// GET /v1/list and /v1/get?key= read it back with LOG_READ_TOKEN (tools/fetch-logs.py). No IP is kept.
// Only each install's newest log of a kind is kept; the daily cron deletes those older than KEEP_DAYS. (Upstream kept them in R2; D1 needs no card on the free plan.)
import { keyFor, fieldsFrom } from './logic.js'

const json = (body, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

function sameSecret(a, b) {
  if (typeof a !== 'string' || typeof b !== 'string' || a.length !== b.length || !b) return false
  let d = 0
  for (let i = 0; i < a.length; i++) d |= a.charCodeAt(i) ^ b.charCodeAt(i)
  return d === 0
}

export default {
  async fetch(req, env) {
    const url = new URL(req.url)
    if (url.pathname === '/v1/upload' && req.method === 'POST') {
      // An install id from the player's name and connection, for uploads that came without one (the same player keeps it).
      const seed = new TextEncoder().encode(`${req.headers.get('cf-connecting-ip') ?? ''}|${req.headers.get('x-coop-name') ?? ''}`)
      const derived = [...new Uint8Array(await crypto.subtle.digest('SHA-256', seed))].slice(0, 6).map(b => b.toString(16).padStart(2, '0')).join('')
      const f = fieldsFrom(req.headers, derived)
      if (!f) return json({ ok: false, why: 'bad fields' }, 400)
      const max = Number(env.MAX_BYTES || 1048576)
      const len = Number(req.headers.get('content-length') || 0)
      if (len > max) return json({ ok: false, why: 'too big' }, 413)
      const body = await req.arrayBuffer()
      if (body.byteLength > max || body.byteLength === 0) return json({ ok: false, why: 'too big or empty' }, 413)
      const now = Date.now()
      const key = keyFor(f, now)
      // Each upload carries the whole log again, so it replaces the install's earlier one of the same kind (one
      // transaction: a failed insert keeps the old log). A full database drops its oldest logs and tries once more.
      const store = () => env.DB.batch([
        env.DB.prepare('DELETE FROM logs WHERE install = ? AND kind = ?').bind(f.install, f.kind),
        env.DB.prepare('INSERT OR REPLACE INTO logs (key, uploaded, size, name, version, build, why, derived, body, install, kind) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)')
          .bind(key, new Date(now).toISOString(), body.byteLength, String(f.name ?? '').slice(0, 64), f.version, f.build.slice(0, 16),
                f.why.slice(0, 64), f.derived ? 'yes' : '', new TextDecoder().decode(body), f.install, f.kind),
      ])
      try { await store() }
      catch (e) {
        if (!/full|maximum.*size|size.*limit/i.test(String(e?.message))) throw e
        await env.DB.prepare('DELETE FROM logs WHERE key IN (SELECT key FROM logs ORDER BY uploaded LIMIT 50)').run()
        await store()
      }
      return json({ ok: true, id: key })
    }
    if (url.pathname.startsWith('/v1/') && req.method === 'GET') {
      if (!sameSecret((req.headers.get('authorization') || '').replace(/^Bearer /, ''), env.LOG_READ_TOKEN)) return new Response('no', { status: 401 })
      if (url.pathname === '/v1/list') {   // one page, in key order; the caller passes back `cursor` (the last key) until it's null
        const prefix = url.searchParams.get('prefix') || 'logs/', after = url.searchParams.get('cursor') || ''
        const { results } = await env.DB.prepare('SELECT key, size, uploaded, name, version, build, why, derived FROM logs WHERE substr(key, 1, ?) = ? AND key > ? ORDER BY key LIMIT 1001')
          .bind(prefix.length, prefix, after).all()
        const page = results.slice(0, 1000)
        return json({ objects: page.map(r => ({ key: r.key, size: r.size, uploaded: r.uploaded,
                                                meta: { name: r.name, version: r.version, build: r.build, why: r.why, derived: r.derived } })),
                      cursor: results.length > 1000 ? page[page.length - 1].key : null })
      }
      if (url.pathname === '/v1/get') {
        const r = await env.DB.prepare('SELECT body FROM logs WHERE key = ?').bind(url.searchParams.get('key') || '').first()
        return r ? new Response(r.body, { headers: { 'Content-Type': 'text/plain; charset=utf-8' } }) : new Response('not found', { status: 404 })
      }
    }
    return new Response('RDR2 Co-op (Erekle fork) log store.\n')
  },

  async scheduled(event, env) {
    const cutoff = new Date(Date.now() - Number(env.KEEP_DAYS || 30) * 86400000).toISOString()
    await env.DB.prepare('DELETE FROM logs WHERE uploaded < ?').bind(cutoff).run()
    // Still over MAX_TOTAL_BYTES: the oldest go, so the database never reaches the free plan's 500 MB.
    await env.DB.prepare('DELETE FROM logs WHERE key IN (SELECT key FROM (SELECT key, SUM(size) OVER (ORDER BY uploaded DESC, key) AS total FROM logs) WHERE total > ?)')
      .bind(Number(env.MAX_TOTAL_BYTES || 367001600)).run()
  },
}
