# Server gameplay settings

The operator registry is `Server/nakama/modules/duel_server_settings_catalog.lua`, together with the original arena and world boss fields in `duel_server_settings.lua`. It defines the supported keys, labels, bounds and defaults exposed by the private admin settings RPC. Values live in the protected system-owned `duel_server_settings/balance` object. Saving uses a version check; invalid or read-only changes are rejected.

The current registry exposes **236 fields in 26 groups**, with 228 editable fields and 8 read-only fields. The table combines repeated tier and task groups.

| Admin section | Groups | Fields |
|---|---:|---:|
| Правила турниров | 1 | 4 |
| Турнир руды · малая / большая ставка | 2 | 4 |
| Турнир золота · малая / большая ставка | 2 | 4 |
| Турнир кузнеца · зелёные / синие / фиолетовые слитки | 3 | 18 |
| Видимость ботов | 1 | 14 |
| Мировой босс | 1 | 16 |
| Награды мирового босса | 1 | 7 |
| Автоматические боты | 1 | 7 |
| Поведение AI | 1 | 13 |
| Энергия | 1 | 7 |
| Шахта | 1 | 23 |
| Ускорение изготовления | 1 | 8 |
| Награды и переименование | 1 | 7 |
| Характеристики по уровням | 1 | 7 |
| Серверная оценка силы | 1 | 2 |
| Задания дня · шахта / способности / бой | 3 | 18 |
| Награды за вход | 1 | 15 |
| Расходники | 1 | 19 |
| Правила боя | 1 | 35 |
| Прогрессия и устройство игры — read-only | 1 | 8 |
| **Total** | **26** | **236** |

## Operator workflow

1. Open `/escape-admin/settings/` and sign in with the shared admin authorization used by the aura page.
2. Find a control with the search field. It searches group names, labels, setting keys and explanatory hints. Read the group's application boundary before changing a value.
3. Change the controls and click **«Сохранить»**. Checkboxes and **«По умолчанию»** only edit the form until it is saved. Saving includes all modified fields, including fields hidden by the search filter.
4. Check the success message and refreshed values. The form checks required values, numeric ranges and steps. The server also checks related limits: bot timing/HP intervals, the energy recovery ceiling, and total base critical chance through level 12.
5. Verify the result at the relevant boundary: a new queue, match, purchase, reward calculation or weekly boss event. Registered controls apply without a server restart; existing stored snapshots follow the rules below.
6. To revert a control, choose **«По умолчанию»** and save. **«Загрузить заново»** reloads the server state and asks before discarding unsaved edits. A version conflict means another save won; reload and review the changes before saving again.

The eight read-only fields have explanations and cannot be changed or reset through the form or RPC. Defaults restore the registry's shipped value; they do not restore an arbitrary earlier operator value.

## Optional bots and queued players

All six switches default to `true`. Effective admission requires both the master switch and the relevant mode switch to be enabled.

| Key | Effect |
|---|---|
| `bots.enabled` | Master switch for automatic tournament/Race opponents and synthetic online presence. |
| `bots.arena.ore.enabled` | Automatic opponents in ore tournament queues. |
| `bots.arena.gold.enabled` | Automatic opponents in gold tournament queues. |
| `bots.arena.smith.enabled` | Automatic opponents in Blacksmith tournament queues. |
| `bots.race.enabled` | Optional opponent after waiting for a human in «Спуск». |
| `bots.fake_online.enabled` | Synthetic online count/presence padding. Real online players remain counted. |

`bots.race.wait_seconds` is the separate human-search wait, default 20 seconds. Master-off overrides enabled mode switches; turning the master back on preserves each mode's saved choice. Mine monsters and the weekly world boss remain their respective PvE content.

For a waiting tournament queue, the next fill pass stops adding bots and removes queued bot placeholders when its effective switch is off. Human entries stay in the queue, and eight humans can form a tournament. Entry fees, prizes and other quoted queue rules retain the queue's stored profile. Re-enabling bots resumes filling under that queue's profile. An already formed bracket or started battle continues with its participants and saved rules.

Disabling Race fallback keeps human matchmaking available. A supported client can retain the same paid admission while continuing the human search. An earlier client that requests a disabled bot without that keep-admission contract receives the existing denial and exact fee refund. Already created bot matches continue normally. Turning synthetic online off removes the fictional count padding at the next online response.

## Battle and event snapshots

The 13 `ai.*` controls cover normal/additional-turn thinking time, human-like delay bounds, board visibility, survival thresholds/healing slack, and finishing heuristics for ordinary and Race bots. The 35 `combat.*` controls cover turn/reconnect/admission timing, ability costs and cooldowns, damage/healing, shield/fury rules, gem mana, affix effects and Race mechanics.

New matches capture the applicable values into `bot_ai` and `combat_rules`; actual server calculations use the captured rules. Combat rules are also sent to the client in BoardSync. An admin save does not replace the snapshots of a running battle. Restored matches use their persisted snapshots. Tournament stage-specific visibility and queue terms follow their queue/bracket profile; world boss rules follow the event configuration.

`Settings.cached_values()` shares a one-second per-runtime cache with mapped `CFG` values. A successful save invalidates that runtime's cache. Other runtimes observe the change on their next cache refresh. Failed refreshes propagate to the enclosing guarded operation. Server rule values are never accepted from the game client.

Related base-stat, recovery-cap and purchase terms are read from one `CFG.runtime_snapshot()`. This keeps a calculation on one configuration version when a save coincides with cache expiry. Bot admission likewise reads the master and mode switches from one snapshot.

## Economy coverage

| Area | Registry keys / consumer | Effective boundary |
|---|---|---|
| Natural energy recovery | `game.pve_energy_regen_*`; progress reader and resource payload | Subsequent progress reads. Purchased energy above the recovery cap is preserved. |
| Energy purchases | `game.pve_energy_buy_*`; `duel_match3_economy_rpc.lua` | New purchase, bound to displayed unit cost and grant. |
| Nickname price | `game.nickname_change_gold_cost`; economy RPC and nickname editor | New rename, bound to the displayed cost and durable nickname change counter. The first change remains free. |
| Workshop rush | `game.workshop_craft_rush_*`, `workshop.boost.<id>.seconds`; economy RPC and workshop UI | New acceleration. Existing job end times remain unchanged until a confirmed acceleration. |
| Booster loot | `workshop.boost.drop.<difficulty>`; `duel_workshop_boosts.lua` | New frozen PvE loot plans. Existing frozen plans retain their quantities. |
| Mine rewards | `mine.rewards.multiplier.<difficulty>`, `mine.rewards.boss_ingot_multiplier` | New reward plans. Client previews receive the same multipliers. |
| Mine recipe and ingot probabilities | `mine.recipe.floor.<floor>.chance`, `mine.ingot.floor_cycle.<cycle>.chance`, `mine.relic_recipe_chance_percent` | New rolls. Setting recipe probability to zero suppresses the roll without enabling legacy generic blueprint rewards. |
| Mine respawn and summon | `game.mine_respawn_*`, `game.mine_summon_*` | Subsequent respawn scheduling and confirmed summons. Existing scheduled timestamps are preserved. |
| Mine barriers | `mine.barrier.multiplier.<difficulty>`; barrier module | Future unlocks. Server quotes are delivered as a typed array; an already unlocked floor never charges again. Currency multiplier zero preserves previous-monster and key requirements. |
| Daily quests | `daily.mine.*`, `daily.abilities.*`, `daily.pvp.*` | Unclaimed goals and rewards use the current settings and highest unlocked mine/floor. Claimed reward snapshots remain unchanged. |
| Daily login and completion prizes | `daily.login.<day>.<resource-or-item>`, `daily.login.bonus_percent_per_depth`, `daily.complete.scroll_pve_bounty` | Login rewards use the quest depth, starting at zero on easy floor 1 and increasing across all three mines. Each resource and item uses `floor(base × (100 + percent × depth) / 100)` at claim time. The default is 10 percent. The day-seven boss teleport uses its configured base quantity. Claimed stops retain the grant for the current seven-day cycle. After claiming all three daily quests, the completion bonus grants the configured number of scrolls and `3 + player level` matter. The server uses the level at the time of claim and saves the awarded amounts. |
| Inventory slots | `inventory.slot_price_matter` | Next paid cell; expected price checked before spending. Existing unlocked capacity is preserved. |
| Level mail | `progression.level_up_matter_multiplier` | New server-created level-up mail. Existing mail attachments remain unchanged. |
| Player progression balance | `game.player_*` base-stat curve | Recalculated server character stats and subsequent battle actors. XP thresholds and historical reward entitlement are unchanged. |
| Tournament presentation gate | `progression.tournament_unlock_wins` | Fresh account-scoped guidance response. The new client also uses the supplied threshold in its validity check and locked-button text. |
| PvP prizes | `game.pvp_win_*`, `game.race_draw_xp` | Subsequent server results. |
| Consumables | `consumables.<id>.<field>` and durations; effects/activation modules | Snapshotted at activation. Old armed and timed effects retain shipped rules; newly activated ones retain their own stored modifiers and expiry across later edits. Tournament mead percent is also fixed into the participant's bracket record. |

On all mine difficulties, floor 4 subtracts one hour from `game.mine_respawn_boss_seconds` with a minimum of 10 seconds. Floor 12 adds one hour. The default base of four hours gives three, four and five hours on floors 4, 8 and 12 before aura modifiers. The final timestamp is written into the frozen victory plan.

The floor 12 boss drops a tesseract with a default chance of 1%, 2%, or 3% on easy, medium, and hard respectively. Runtime reads older catalog values of 5%, 6%, and 7% on the corresponding difficulties as the new defaults. Other explicit catalog rates still take effect.

## Purchase and activation contracts

The new client sends the exact terms it displayed. Energy uses `expected_unit_cost` / `expected_unit_grant`; workshop rush uses `expected_rush_gold` / `expected_rush_seconds`; inventory uses `expected_price`; summon and barriers use typed `expected_summon_terms` / `expected_barrier_terms`; consumables use an opaque `expected_terms` string.

A mismatch returns refreshed terms before any item or currency is consumed. The player must review and click again. Earlier clients without terms remain usable at their original shipped prices/rules. Changed terms require a client update and cannot silently charge an older displayed amount. Existing successful acceleration, consumable and paid-cell receipts are checked before a new quote, so retrying an acknowledged or ambiguous committed operation does not charge again.

Nickname changes bind `expected_gold_cost` and `expected_nickname_changes`. The protected `nickname_last_change` marker records the committed source counter, target name and price. Recovery distinguishes its own acknowledged or ambiguous success from a conflicting attempt, preventing another debit or an incorrect name rollback. The optional field needs no backfill; the real progress normalizer and write encoder retain it across unrelated gameplay writes.

## Content and structural exclusions

The settings registry is for operator balance rules. Item identities, equipment characteristics, per-item crafting materials/durations and sale prices belong to the authoritative item catalog. Monster profiles and their individual base rewards/entry resource lists belong to the bot catalogs. Shop offers and their item bundles belong to `duel_shop_catalog/v1`. Achievement chains, cosmetic unlock rewards and aura schedules have their own versioned catalog/schedule formats. These data sets must retain their existing validators and receipt compatibility; they must not be replaced by unrelated numeric CFG fallbacks that their live catalogs override.

The following values are structural or migration-sensitive: XP thresholds; twelve-level/twelve-floor topology; board dimensions, opcodes and coordinate conventions; server tick rate; inventory base/maximum capacity and slot identity; the absolute energy storage limit; catalog and journal schema versions; mode eligibility and mutually exclusive consumable families; resource/item allowlists; account/session, CAS, idempotency, permission, rate-limit and retention rules. Changes to these require a separate protocol/data migration or lifecycle review. Relevant structural values appear as read-only fields with an explanation.

The global boss's weekly event identifier and calendar boundary are also structural. Boss combat parameters, reward amounts and ability rules use the event's stored configuration snapshot; an already created event retains its rules. Arena queues/brackets likewise retain their own quoted entry/prize/rule snapshots.

Adapted boss damage is capped at the schema's existing maximum of 1,000,000. The admin hint and boss ability description show this limit. This bounds growth for large configured percentages and keeps combat values within the client's integer protocol. Frozen bounty multipliers through 10 are honoured when creating boss reward mail.

## Regression evidence

Reusable tests include `gameplay_economy_settings_test.lua`, `consumable_settings_test.lua`, the daily/inventory/workshop security suites, and the actual-core mine catalog and guidance fixtures. They exercise changed terms between preview and click, free/zero settings, frozen loot/effects, storage failures, replay after later settings changes and recipe probability zero.

Editor-only offline contracts are `Project.Editor.ExpeditionEconomySettingsQa.RunBatch` and `Project.Editor.ConsumableSettingsContractQa.Run`. Their output belongs in ignored `.cache/qa/`. They use production JSON models and UI calculations with offline transport substitutes, without account writes or gameplay requests.
