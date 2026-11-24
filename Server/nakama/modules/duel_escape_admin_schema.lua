-- Run after Nakama's own Postgres migrations, once per runtime startup.
return [==[
DO $migration$
BEGIN
  PERFORM pg_advisory_xact_lock(190738551, 1);
  IF to_regclass('escape_admin_game_entry') IS NULL THEN

  CREATE TABLE escape_admin_daily (
    day date PRIMARY KEY,
    game_entries bigint NOT NULL DEFAULT 0
  );
  CREATE TABLE escape_admin_game_entry (
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    entry_id uuid NOT NULL,
    socket_id uuid NOT NULL UNIQUE,
    entered_at timestamptz NOT NULL DEFAULT now(),
    email text,
    nickname text NOT NULL,
    PRIMARY KEY (user_id, entry_id)
  );
  CREATE INDEX escape_admin_game_entry_day
    ON escape_admin_game_entry (entered_at DESC, entry_id) WHERE email IS NOT NULL;

  -- Keep the other participants' shared bracket playable. The erased slot
  -- becomes an anonymous bot with a fresh, non-linkable identifier.
  CREATE FUNCTION escape_admin_scrub_bracket(bracket jsonb, player text) RETURNS jsonb
  LANGUAGE plpgsql AS $bracket$
  DECLARE
    alias text := 'zz-bot-deleted-' || gen_random_uuid()::text;
    round_name text;
    pair_index integer;
    pair jsonb;
    side text;
    field_name text;
  BEGIN
    IF bracket->'parts'->player IS NULL THEN RETURN bracket; END IF;
    bracket := replace(bracket::text, to_jsonb(player)::text, to_jsonb(alias)::text)::jsonb;
    bracket := jsonb_set(bracket, ARRAY['parts', alias],
      '{"display":"Удалённый игрок","bot":true,"avatar_id":""}'::jsonb);

    FOREACH field_name IN ARRAY ARRAY['side_bets','eliminated','bet_score','bet_wins','bet_losses',
                                       'bet_counted','craft_receipts'] LOOP
      bracket := bracket #- ARRAY[field_name, alias];
    END LOOP;
    IF bracket->'reward_receipt'->>'user_id' = alias THEN
      bracket := bracket - 'reward_receipt';
    END IF;

    FOREACH round_name IN ARRAY ARRAY['qf','sf','final'] LOOP
      IF jsonb_typeof(bracket->round_name) IS DISTINCT FROM 'array' THEN CONTINUE; END IF;
      FOR pair_index IN 0 .. jsonb_array_length(bracket->round_name) - 1 LOOP
        pair := bracket->round_name->pair_index;
        FOREACH side IN ARRAY ARRAY['a','b'] LOOP
          IF pair->>('uid_' || side) = alias THEN
            pair := pair || jsonb_build_object('display_' || side, 'Удалённый игрок',
                                              'avatar_' || side, '', 'bot_' || side, true);
            IF pair->>'status' IN ('fighting','spawning') THEN
              pair := (pair - 'spawn_token' - 'spawn_started_at') ||
                '{"status":"pending","match_id":"","hp_a":0,"hp_b":0,"hp_max_a":0,"hp_max_b":0,"hp_known_a":false,"hp_known_b":false}'::jsonb;
            END IF;
          END IF;
        END LOOP;
        bracket := jsonb_set(bracket, ARRAY[round_name, pair_index::text], pair);
      END LOOP;
    END LOOP;
    RETURN bracket;
  END;
  $bracket$;
  END IF;

  IF to_regclass('escape_admin_email_registration_day') IS NULL THEN
    -- Backfill once while account writes are paused, then switch off the old
    -- trigger. Installed databases keep their previous anonymous aggregates.
    LOCK TABLE users IN SHARE ROW EXCLUSIVE MODE;
    DROP TRIGGER IF EXISTS escape_admin_count_account ON users;
    DROP FUNCTION IF EXISTS escape_admin_count_account();

    CREATE TABLE escape_admin_email_registration_day (
      day date PRIMARY KEY,
      registrations bigint NOT NULL
    );

    -- Existing accounts have only a profile creation timestamp. Record the
    -- actual registration time for both signup paths from this upgrade onward.
    INSERT INTO escape_admin_email_registration_day (day, registrations)
    SELECT (create_time AT TIME ZONE 'Europe/Moscow')::date, count(*)
      FROM users WHERE id <> '00000000-0000-0000-0000-000000000000'
        AND NULLIF(email, '') IS NOT NULL
      GROUP BY 1;

    CREATE FUNCTION escape_admin_count_email_registration() RETURNS trigger
    LANGUAGE plpgsql AS $registration$
    DECLARE
      registered_at timestamptz := NEW.create_time;
    BEGIN
      IF TG_OP = 'UPDATE' THEN
        IF NULLIF(OLD.email, '') IS NOT NULL THEN RETURN NEW; END IF;
        registered_at := now();
      END IF;

      INSERT INTO escape_admin_email_registration_day (day, registrations)
      VALUES ((registered_at AT TIME ZONE 'Europe/Moscow')::date, 1)
      ON CONFLICT (day) DO UPDATE
        SET registrations = escape_admin_email_registration_day.registrations + 1;
      RETURN NEW;
    END;
    $registration$;

    CREATE TRIGGER escape_admin_count_email_registration AFTER INSERT OR UPDATE OF email ON users
      FOR EACH ROW WHEN (NEW.id <> '00000000-0000-0000-0000-000000000000' AND NULLIF(NEW.email, '') IS NOT NULL)
      EXECUTE FUNCTION escape_admin_count_email_registration();
  END IF;

  -- Version 2 also upgrades an installed admin schema. Lua serializes empty
  -- sequence tables as {}, so an unrelated empty queue must not block erasure.
  CREATE OR REPLACE FUNCTION escape_admin_clean_shared_account_data() RETURNS trigger
  LANGUAGE plpgsql AS $clean$
  DECLARE
    player text := OLD.id::text;
    system_uid uuid := '00000000-0000-0000-0000-000000000000';
    state_key text;
    state jsonb;
    queue_name text;
    queue jsonb;
    entries jsonb;
  BEGIN
    DELETE FROM storage
     WHERE user_id = system_uid AND collection = 'duel_friends_race'
       AND (key IN ('in:' || player, 'out:' || player)
            OR value->>'from_user_id' = player OR value->>'to_user_id' = player);
    DELETE FROM notification WHERE sender_id = OLD.id
       OR (subject LIKE 'friends_race_%' AND
           player IN (content->>'from_user_id', content->>'to_user_id', content->>'by_user_id'));

    -- Take row locks before transforming data and change the Nakama CAS
    -- versions so a concurrent arena write cannot put the player back.
    SELECT value INTO state FROM storage
     WHERE user_id = system_uid AND collection = 'arena_queue' AND key = 'state' FOR UPDATE;
    IF state->'users' ? player THEN
      state := state #- ARRAY['users', player];
      FOR queue_name, queue IN SELECT * FROM jsonb_each(COALESCE(state->'queues', '{}'::jsonb)) LOOP
        SELECT COALESCE(jsonb_agg(entry ORDER BY ordinal), '[]'::jsonb) INTO entries
          FROM jsonb_array_elements(CASE WHEN jsonb_typeof(queue->'entries') = 'array'
            THEN queue->'entries' ELSE '[]'::jsonb END) WITH ORDINALITY AS t(entry, ordinal)
         WHERE entry->>'uid' IS DISTINCT FROM player;
        state := jsonb_set(state, ARRAY['queues', queue_name, 'entries'], entries);
      END LOOP;
      UPDATE storage SET value = state, version = md5(state::text), update_time = now()
       WHERE user_id = system_uid AND collection = 'arena_queue' AND key = 'state';
    END IF;

    FOR state_key, state IN
      SELECT key, value FROM storage
       WHERE user_id = system_uid AND collection = 'arena_tournament' AND value->'parts' ? player
       ORDER BY key FOR UPDATE
    LOOP
      state := escape_admin_scrub_bracket(state, player);
      UPDATE storage SET value = state, version = md5(state::text), update_time = now()
       WHERE user_id = system_uid AND collection = 'arena_tournament' AND key = state_key;
    END LOOP;
    RETURN OLD;
  END;
  $clean$;
  COMMENT ON FUNCTION escape_admin_clean_shared_account_data() IS 'escape_admin_schema_v2';

  IF NOT EXISTS (SELECT 1 FROM pg_trigger WHERE tgname = 'escape_admin_clean_shared_account_data'
                 AND tgrelid = 'users'::regclass AND NOT tgisinternal) THEN
    CREATE TRIGGER escape_admin_clean_shared_account_data AFTER DELETE ON users
      FOR EACH ROW EXECUTE FUNCTION escape_admin_clean_shared_account_data();
  END IF;
END;
$migration$;
]==]
