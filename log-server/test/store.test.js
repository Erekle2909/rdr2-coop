import test from 'node:test'
import assert from 'node:assert/strict'
import { DatabaseSync } from 'node:sqlite'
import { readFileSync } from 'node:fs'
import worker from '../src/index.js'

// A small D1 stand-in over SQLite; `failInserts` makes that many batches report a full database.
function d1() {
  const db = new DatabaseSync(':memory:')
  db.exec(readFileSync(new URL('../schema.sql', import.meta.url), 'utf8'))
  const prepare = sql => ({ args: [], bind(...a) { this.args = a; return this }, run() { return db.prepare(sql).run(...this.args) } })
  return {
    db, failInserts: 0, prepare,
    async batch(list) {
      db.exec('BEGIN')
      try {
        list[0].run()
        if (this.failInserts-- > 0) throw new Error('D1_ERROR: Exceeded maximum DB size')
        list.slice(1).forEach(s => s.run()); db.exec('COMMIT')
      } catch (e) { db.exec('ROLLBACK'); throw e }
    },
  }
}
const send = (DB, install, body, kind = 'mod') => worker.fetch(new Request('https://x/v1/upload', { method: 'POST', body,
  headers: { 'x-coop-name': 'A', 'x-coop-version': '0.9.0', 'x-coop-install': install, 'x-coop-kind': kind } }), { DB })
const rows = DB => DB.db.prepare('SELECT install, kind, body FROM logs ORDER BY install, kind').all().map(r => `${r.install} ${r.kind} ${r.body}`)

test('a new upload replaces that install\'s log of the same kind only', async () => {
  const DB = d1()
  await send(DB, 'aaaaaaaa', 'one'); await send(DB, 'aaaaaaaa', 'host', 'host'); await send(DB, 'bbbbbbbb', 'other')
  assert.equal((await send(DB, 'aaaaaaaa', 'two')).status, 200)
  assert.deepEqual(rows(DB), ['aaaaaaaa host host', 'aaaaaaaa mod two', 'bbbbbbbb mod other'])
})
test('a full database makes room and takes the upload', async () => {
  const DB = d1()
  await send(DB, 'aaaaaaaa', 'old'); DB.failInserts = 1
  assert.equal((await send(DB, 'bbbbbbbb', 'new')).status, 200)
  assert.deepEqual(rows(DB), ['bbbbbbbb mod new'])
})
test('the daily run drops logs past KEEP_DAYS, then the oldest over the total', async () => {
  const DB = d1(), add = (i, days, size) => DB.db.prepare("INSERT INTO logs (key, uploaded, size, body, install, kind) VALUES (?, ?, ?, '', ?, 'mod')")
    .run(i, new Date(Date.now() - days * 86400000).toISOString(), size, i)
  add('ancient', 31, 1); add('old', 3, 60); add('mid', 2, 50); add('new', 1, 40)
  await worker.scheduled({}, { DB, KEEP_DAYS: '30', MAX_TOTAL_BYTES: '100' })
  assert.deepEqual(DB.db.prepare('SELECT key FROM logs ORDER BY key').all().map(r => r.key), ['mid', 'new'])
})
