"""Inject timestamp probes into a disposable copy. Published Lua has zero probe cost."""
import hashlib
from pathlib import Path


def instrument_lua(runtime):
    runtime = Path(runtime).resolve(strict=True)
    qa = Path(__file__).resolve().parents[4] / ".cache" / "qa"
    target = (runtime / "duel_match3.lua").resolve(strict=True)
    if not target.is_relative_to(qa) or target.parent != runtime:
        raise ValueError("requires a disposable runtime under .cache/qa")
    original = target.read_bytes()
    source = original.decode("utf-8").replace("\r\n", "\n")

    def insert(anchor, extra, *, before=False):
        nonlocal source
        if source.count(anchor) != 1:
            raise ValueError(f"Classic profiling anchor changed: {anchor!r}")
        source = source.replace(anchor, extra + "\n" + anchor if before else anchor + "\n" + extra)

    probe = Path(__file__).with_suffix(".lua").read_text(encoding="utf-8")
    insert("local Runtime = {}", "Runtime.TurnProbe = (function()\n" + probe + "\nend)()")
    insert("  local match_settings = Runtime.snapshot_combat(state)", """
  if context and context.node=="escape-test" and context.env and context.env.ESCAPE_LOCAL_TURN_PROFILE=="1"
      and state.mode=="pvp" and not state.pvp_pro and not state.pvp_race and not state.friendly_match
      and not state.arena_mirror and not state.global_boss then
    Runtime.TurnProbe.enable(nk)
    state._qa_turn_count=0
  end""", before=True)
    insert("local function match_loop(context, dispatcher, tick, state, messages)",
           "  local qa_callback_at = state._qa_turn_count and next(messages or {}) and nk.time()")
    insert("    if m.op_code == CFG.OP_ACTION_REQUEST then",
           "      local qa = Runtime.TurnProbe.start(nk,state,m,qa_callback_at,context and context.classic_loop_at_ms)")
    insert("      local stale = Runtime.Resume and Runtime.Resume.stale(state, m.sender.user_id, check_owner_epoch)",
           '      if qa then Runtime.TurnProbe.mark(nk,qa,"guardMs") end')
    insert("      local valid, reason = validate_action_basic(state, m.sender.user_id, action, tick)",
           '      if qa then Runtime.TurnProbe.mark(nk,qa,"validateMs") end')
    insert("\n        if Runtime.Prestart then committed=Runtime.Prestart.commit(state,tick)end",
           '        if qa then Runtime.TurnProbe.mark(nk,qa,"commitMs") end')
    insert("\n        local ok, err, extra_turn, keep_turn, anim_steps = resolve_action(state, action, actor_id, opp_id, true)",
           '        if qa then Runtime.TurnProbe.mark(nk,qa,"resolveMs") end')
    insert("  while true do\n    local cascade = nil",
           "  local qa_cascade_at = Runtime.TurnProbe.active and nk.time()", before=True)
    insert("  -- Safety: if the resulting active board has zero valid swaps, reshuffle it.",
           "  if qa_cascade_at then Runtime.TurnProbe.active.cascadeMs = nk.time()-qa_cascade_at end", before=True)
    go_reply = "local played, err, extra, keep, frames = Runtime.ClassicGo.apply(state, action, actor_id, opponent_id, reply, Ach)"
    if "Runtime.ClassicGo.apply" in source:
        insert(go_reply, """
      if played and Runtime.TurnProbe.active and reply.engine=="go" then
        local p=Runtime.TurnProbe.active
        p.engine=reply.engine
        p.nativeMs=reply.nativeMs
        p.cascadeMs=reply.cascadeMs
        p.workerProfileEnabled=reply.profileEnabled
      end""")
    sync = "  Runtime.send_board_sync(dispatcher, state, state.presences, action, extra_turn, anim_steps, tick, sync_action_actor_uid)"
    insert(sync, "  local qa_sync_at = Runtime.TurnProbe.active and nk.time()", before=True)
    insert(sync, "  if qa_sync_at then local p=Runtime.TurnProbe.active; p.syncMs=p.syncMs+nk.time()-qa_sync_at end")
    finished, = (line for line in source.splitlines() if line.startswith(
        "          finish_turn_and_broadcast(dispatcher, state, action, extra_turn, keep_turn, tick,"))
    insert("\n" + finished,
           '          if qa and action.actionType==1 then Runtime.TurnProbe.finish(nk,qa) end')
    end_action = "        end\n        end\n      end\n      end\n    end\n  end\n\n  if state.started and not state.ended and state.turn_deadline_paused"
    if source.count(end_action) != 1:
        raise ValueError("Classic action scope changed")
    source = source.replace(end_action, end_action.replace("      end\n    end\n  end\n\n",
        "      end\n      Runtime.TurnProbe.active=nil\n    end\n  end\n\n"))
    data = source.encode("utf-8")
    target.write_bytes(data)
    return {"originalSha256":hashlib.sha256(original).hexdigest(), "instrumentedSha256":hashlib.sha256(data).hexdigest()}
