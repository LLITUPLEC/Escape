// Run with Node and the path to an extracted @electric-sql/pglite dist/index.js.
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";

const { PGlite } = await import(pathToFileURL(resolve(process.argv[2])).href);
const migrationSource = await readFile(new URL("../modules/duel_escape_admin_schema.lua", import.meta.url), "utf8");
const adminSource = await readFile(new URL("../modules/duel_escape_admin.lua", import.meta.url), "utf8");
const migration = migrationSource.match(/\[==\[([\s\S]+)\]==\]/)[1];
const entrySql = adminSource.match(/pcall\(nk\.sql_query, \[\[([\s\S]+)\]\], \{ ctx\.user_id/)[1];
const metricsSql = adminSource.match(/local result = nk\.sql_query\(\[\[([\s\S]+?)\]\], \{ date, SYSTEM_USER \}\)/)[1];
const db = new PGlite();
const system = "00000000-0000-0000-0000-000000000000";
const player = "11111111-1111-4111-8111-111111111111";
const other = "22222222-2222-4222-8222-222222222222";
const guest = "33333333-3333-4333-8333-333333333333";
const legacyGuest = "44444444-4444-4444-8444-444444444444";
const firstEntry = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
const secondEntry = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
const guestEntry = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
const firstSocket = "aaaaaaaa-0000-4aaa-8aaa-aaaaaaaaaaaa";
const secondSocket = "bbbbbbbb-0000-4bbb-8bbb-bbbbbbbbbbbb";
const guestSocket = "cccccccc-0000-4ccc-8ccc-cccccccccccc";

const query = async (sql, parameters) => (await db.query(sql, parameters)).rows;
async function store(owner, collection, key, value) {
  await query("INSERT INTO storage (user_id, collection, key, value, version) VALUES ($1, $2, $3, $4, 'fixture')",
    [owner, collection, key, JSON.stringify(value)]);
}
async function record(user, entry, socket) {
  return (await query(entrySql, [user, entry, socket, system]))[0].accepted;
}
const totalEntries = async () => (await query("SELECT sum(game_entries)::int AS total FROM escape_admin_daily"))[0].total;
async function metrics(day) {
  const [row] = await query(metricsSql, [day, system]);
  return [row.new_accounts_total, row.new_accounts_day, row.game_entries_day].map(Number);
}
try {
  await db.exec(`
    CREATE TABLE users (
      id uuid PRIMARY KEY, username text NOT NULL, email text, display_name text,
      create_time timestamptz DEFAULT now(), disable_time timestamptz DEFAULT 'epoch'
    );
    CREATE TABLE storage (
      user_id uuid REFERENCES users(id) ON DELETE CASCADE, collection text, key text, value jsonb, version text,
      update_time timestamptz DEFAULT now(), PRIMARY KEY (collection, key, user_id)
    );
    CREATE TABLE notification (
      user_id uuid REFERENCES users(id) ON DELETE CASCADE, sender_id uuid, subject text, content jsonb
    );
  `);
  await query(`INSERT INTO users (id, username, email, create_time) VALUES
    ($1, '', 'system@example.test', '2026-11-15T21:00:00Z'),
    ($2, 'Искра', 'player@example.test', '2026-11-15T20:59:59Z'),
    ($3, 'Старый гость', '', '2026-11-15T21:00:00Z')`, [system, player, legacyGuest]);
  const registrationStart = migration.indexOf("  IF to_regclass('escape_admin_email_registration_day')");
  const registrationEnd = migration.indexOf("  -- Version 2", registrationStart);
  assert(registrationStart >= 0 && registrationEnd > registrationStart);
  await db.exec(migration.slice(0, registrationStart) + migration.slice(registrationEnd));
  await db.exec(`
    ALTER TABLE escape_admin_daily ADD COLUMN new_accounts bigint NOT NULL DEFAULT 0;
    INSERT INTO escape_admin_daily (day, new_accounts) VALUES ('2026-11-16', 28);
    CREATE FUNCTION escape_admin_count_account() RETURNS trigger LANGUAGE plpgsql AS $$
      BEGIN RAISE EXCEPTION 'legacy account trigger should have been removed'; END;
    $$;
    CREATE TRIGGER escape_admin_count_account AFTER INSERT ON users
      FOR EACH ROW EXECUTE FUNCTION escape_admin_count_account();
  `);
  // Recreate the previously installed trigger body, then exercise the startup
  // upgrade rather than testing only a pristine installation.
  const cleanFunction = migration.match(/CREATE OR REPLACE FUNCTION escape_admin_clean_shared_account_data\(\)[\s\S]+?\$clean\$;/)[0];
  await db.exec(cleanFunction.replace(/CASE WHEN jsonb_typeof\(queue->'entries'\) = 'array'\s+THEN queue->'entries' ELSE '\[\]'::jsonb END/,
    "COALESCE(queue->'entries', '[]'::jsonb)"));
  await db.exec("COMMENT ON FUNCTION escape_admin_clean_shared_account_data() IS 'escape_admin_schema_v1'");
  await db.exec(migration);
  assert.equal((await query("SELECT obj_description('escape_admin_clean_shared_account_data()'::regprocedure) AS version"))[0].version,
    "escape_admin_schema_v2");
  await db.exec(migration);
  assert.deepEqual(await metrics("2026-11-15"), [1, 1, 0]);
  assert.deepEqual(await metrics("2026-11-16"), [1, 0, 0]);
  await query("INSERT INTO users (id, username, email, create_time) VALUES ($1, 'Напарник', 'other@example.test', '2026-11-15T21:00:00Z'), ($2, 'Гость', null, '2001-01-01T10:00:00Z')",
    [other, guest]);
  assert.deepEqual(await metrics("2026-11-15"), [2, 1, 0]);
  assert.deepEqual(await metrics("2026-11-16"), [2, 1, 0]);
  console.log("PASS Moscow day boundary, guest and system exclusions, legacy aggregate isolation, and migration replay");

  assert.equal(await record(player, firstEntry, firstSocket), true);
  assert.equal(await record(player, firstEntry, secondSocket), true);
  assert.equal(await record(player, secondEntry, firstSocket), false);
  await query("UPDATE users SET username = 'Новый ник' WHERE id = $1", [player]);
  assert.equal(await record(player, secondEntry, secondSocket), true);
  assert.equal(await record(guest, guestEntry, guestSocket), true);
  assert.equal(await totalEntries(), 3);
  assert.deepEqual((await query("SELECT nickname FROM escape_admin_game_entry WHERE user_id = $1 ORDER BY entry_id", [player])).map(row => row.nickname),
    ["Искра", "Новый ник"]);
  assert.equal((await query("SELECT email FROM escape_admin_game_entry WHERE user_id = $1", [guest]))[0].email, null);
  const linkedDay = await db.transaction(async tx => {
    const { rows: [{ day }] } = await tx.query("SELECT (now() AT TIME ZONE 'Europe/Moscow')::date::text AS day");
    const { rows: [before] } = await tx.query(metricsSql, [day, system]);
    await tx.query("UPDATE users SET email = 'guest@example.test' WHERE id = $1", [guest]);
    await tx.query("UPDATE users SET email = 'guest-renamed@example.test' WHERE id = $1", [guest]);
    const { rows: [after] } = await tx.query(metricsSql, [day, system]);
    assert.equal(Number(after.new_accounts_day), Number(before.new_accounts_day) + 1);
    assert.equal(Number(after.new_accounts_total), 3);
    return day;
  });
  assert.equal((await metrics("2001-01-01"))[1], 0);
  assert.equal(await record(guest, guestEntry, guestSocket), true);
  assert.equal((await query("SELECT email FROM escape_admin_game_entry WHERE user_id = $1", [guest]))[0].email, "guest-renamed@example.test");
  assert.equal(await totalEntries(), 3);
  await query("UPDATE users SET disable_time = now() WHERE id = $1", [other]);
  assert.equal(await record(other, secondEntry, "dddddddd-0000-4ddd-8ddd-dddddddddddd"), false);
  assert.equal((await metrics(linkedDay))[0], 3);
  for (const { day, total } of await query(`SELECT (entered_at AT TIME ZONE 'Europe/Moscow')::date::text AS day,
    count(*)::int AS total FROM escape_admin_game_entry GROUP BY 1`)) {
    assert.equal((await metrics(day))[2], total);
  }
  console.log("PASS link-day registration, email edit deduplication, reconnects, snapshots, and banned account exclusion from game entries");

  const invite = { from_user_id: player, to_user_id: other };
  await store(system, "duel_friends_race", "id:invite", invite);
  await store(system, "duel_friends_race", `out:${player}`, invite);
  await store(system, "duel_friends_race", `in:${other}`, invite);
  await store(system, "duel_friends_race", "id:unrelated", { from_user_id: guest, to_user_id: other });
  await store(player, "duel_mail", "inbox", { unclaimed: {} });
  await store(other, "duel_mail", "inbox", { unclaimed: {} });
  await store(system, "arena_queue", "state", {
    users: { [player]: { tid: "test" }, [other]: { tid: "test" } },
    queues: { tier: { entries: [{ uid: player, display: "Новый ник" }, { uid: other, display: "Напарник" }] },
      empty_array: { entries: [] }, empty_lua_table: { entries: {} } },
  });
  await store(system, "arena_tournament", "test", {
    parts: { [player]: { display: "Новый ник", bot: false }, [other]: { display: "Напарник", bot: false } },
    qf: [{ uid_a: player, uid_b: other, display_a: "Новый ник", display_b: "Напарник", status: "fighting",
      spawn_token: "active", match_id: "match" }], sf: [], final: [],
    side_bets: { [player]: { qf: { 1: other } }, [other]: { qf: { 1: player } } },
    craft_receipts: { [player]: { user_id: player } }, reward_receipt: { user_id: player },
  });
  await query("INSERT INTO notification VALUES ($1, $2, 'friend', '{}'), ($1, $3, 'friends_race_invite', $4), ($1, $3, 'unrelated', '{}')",
    [other, player, system, JSON.stringify({ from_user_id: player })]);
  await query("DELETE FROM users WHERE id = $1", [player]);

  assert.deepEqual(await query("SELECT key FROM storage WHERE collection = 'duel_friends_race'"), [{ key: "id:unrelated" }]);
  assert.deepEqual(await query("SELECT subject FROM notification"), [{ subject: "unrelated" }]);
  assert.deepEqual(await query("SELECT user_id FROM storage WHERE collection = 'duel_mail'"), [{ user_id: other }]);
  assert.equal((await query("SELECT count(*)::int AS total FROM escape_admin_game_entry WHERE user_id = $1", [player]))[0].total, 0);
  assert.equal(await totalEntries(), 3);
  assert.equal((await metrics(linkedDay))[0], 2);
  assert.equal((await metrics("2026-11-15"))[1], linkedDay === "2026-11-15" ? 2 : 1);
  assert.equal((await query("SELECT sum(new_accounts)::int AS total FROM escape_admin_daily"))[0].total, 28);

  const [queue] = await query("SELECT value, version FROM storage WHERE collection = 'arena_queue'");
  const [arena] = await query("SELECT value, version FROM storage WHERE collection = 'arena_tournament'");
  assert.notEqual(queue.version, "fixture");
  assert.notEqual(arena.version, "fixture");
  assert.equal(queue.value.users[player], undefined);
  assert.deepEqual(queue.value.queues.tier.entries, [{ uid: other, display: "Напарник" }]);
  assert.deepEqual(queue.value.queues.empty_array.entries, []);
  assert.deepEqual(queue.value.queues.empty_lua_table.entries, []);
  assert(!JSON.stringify(arena.value).includes(player));
  assert(!JSON.stringify(arena.value).includes("Новый ник"));
  const pair = arena.value.qf[0];
  assert(pair.uid_a.startsWith("zz-bot-deleted-") && pair.uid_b === other && pair.bot_a);
  assert.equal(pair.status, "pending");
  assert.equal(pair.spawn_token, undefined);
  assert.equal(arena.value.reward_receipt, undefined);
  assert.equal(arena.value.side_bets[other].qf[1], pair.uid_a);
  console.log("PASS installed schema upgrade, []/Lua{} queues, owner cascade, shared-data cleanup, anonymized bracket, and preserved aggregates");
} finally {
  await db.close();
}
