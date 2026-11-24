"""Capacity-one, ordinary game actions via the disposable Nginx listener."""
import json
import time
from uuid import uuid4

from pvp_load_probe import board_event
from run import valid_swap
from session_gateway_probe import Probe, main


class AdmissionProbe(Probe):
    def run(self):
        status, account, _ = self.console.request("POST", "/v2/console/authenticate", {
            "username":self.console_config["username"], "password":self.console_config["password"]})
        self.assert_status(status,200,"Disposable Console cleanup login")
        self.console_session = "Bearer " + account["token"]
        self.stage = "Authenticated players and a full Classic room"
        players = [self.guest("admission-" + uuid4().hex) for _ in range(4)]
        first, second, miner, tournament = players
        epochs = {p.uid:self.epoch(p) for p in players}
        def rpc(p, name, **values):
            return self.rpc(p,name,{"session_epoch":epochs[p.uid], **values})
        def wait(p, mode, request):
            return rpc(p,"duel_match_capacity_wait",mode=mode,request_id=request)
        def promoted(p, mode, request, keep_socket=None):
            cutoff = time.monotonic()+75
            while time.monotonic()<cutoff:
                if keep_socket is not None:
                    pong=keep_socket.command("rpc",{"id":"duel_connection_heartbeat","payload":"{}"})
                    self.check(json.loads(pong["rpc"]["payload"]).get("ok"),"Pending player refreshes the same open socket")
                ticket=wait(p,mode,request)
                if ticket.get("ready"): return True
                time.sleep(max(1,min(15,ticket.get("retry_after_seconds",8))))
            return False
        actors = {}
        for p in (first, second):
            actors[p.uid] = self.connect(p, epochs[p.uid])
            rid = str(uuid4())
            self.check(wait(p,"classic",rid).get("ready"), "One room budget admits each member of the same Classic pair")
            reply = actors[p.uid].command("matchmaker_add", {
                "min_count":2,"max_count":2,"count_multiple":1,
                "query":"+properties.mode:match3 +properties.rules:classic",
                "string_properties":{"mode":"match3","rules":"classic","capacity_request_id":rid}})
            self.check("matchmaker_ticket" in reply, "The admitted player receives a Classic ticket")
        mids = [s.await_message(lambda m:"matchmaker_matched" in m, timeout=30)["matchmaker_matched"]["match_id"]
                for s in actors.values()]
        mid = mids[0]
        self.check(mid and mid==mids[1], "Two reservations converge on the same authoritative room")
        for p in (first,second):
            self.join_match(actors[p.uid],mid,epochs[p.uid])
        first_board = actors[first.uid].event(mid,10)
        actors[second.uid].event(mid,10)
        self.stage = "Queued mine and tournament cost no resources"
        # Give only this disposable opponent the normal tournament unlock and entry fee.
        storage = "/v2/console/storage/duel_match3_progress/profile/"+tournament.uid
        code,row,_ = self.console.request("GET",storage,authorization=self.console_session)
        assert code in (200,404)
        profile = json.loads(row["value"]) if code==200 else {}
        profile.update(gold=5000,mine={"unlocked":{"easy":1,"medium":0,"hard":0},
                                     "floor_states":{"easy:1":{"wins":10}}})
        code,_,_ = self.console.request("PUT",storage,{"value":json.dumps(profile),"permission_read":0,
            "permission_write":0,"version":row["version"] if code==200 else "*"},self.console_session)
        self.assert_status(code,200,"Prepare isolated tournament entrant")
        def wallet(p):
            return rpc(p,"duel_player_resources_get")
        energy = wallet(miner)["energy"]
        gold = wallet(tournament)["gold"]
        self.check(gold==5000 and self.rpc(tournament,"duel_player_guidance_get",{}).get("tournaments_unlocked"),
                   "Tournament entrant has both eligibility and sufficient funds")
        catalog = rpc(miner,"duel_match3_pve_catalog_get", difficulty="easy")
        floor = next(f for f in catalog["mine_floors"] if f["unlocked"])
        mine_id, arena_id = str(uuid4()), str(uuid4())
        create = {"difficulty":"easy","floor":floor["floor"],"bot_id":floor["bot_id"],"request_id":uuid4().hex,
                  "capacity_request_id":mine_id,"relic_catalog_version":2}
        self.check(wait(miner,"mine",mine_id).get("queued") and wait(tournament,"arena",arena_id).get("queued"),
                   "Full node queues both an eligible miner and a funded tournament entrant")
        self.check(rpc(miner,"duel_match3_pve_create",**create).get("err")=="capacity_queued",
                   "The mine entry point also reports the full queue")
        self.check(rpc(tournament,"duel_arena_queue_join",arena_kind="gold",bet_tier="600",
                       capacity_request_id=arena_id).get("err")=="capacity_queued",
                   "The paid tournament entry point also reports the full queue")
        self.check(wallet(miner)["energy"]==energy and wallet(tournament)["gold"]==gold,
                   "Neither a mine energy debit nor a tournament fee was written while waiting")
        self.check(rpc(tournament,"duel_match_capacity_cancel",mode="arena",request_id=arena_id).get("ok")
                   and wallet(tournament)["gold"]==gold,"Cancellation keeps the whole tournament fee")
        self.stage = "Existing board advances under admission pressure"
        for sock in actors.values(): sock.match_data(mid,17)
        active = first_board["activeUserId"]
        turn = board_event(actors[active],mid,lambda b:b["activeUserId"]==active and not b.get("turnPaused")
                           and b.get("turnEndsAtUnixMs",0)>0)
        move = valid_swap(turn["board"],race=True)
        actors[active].match_data(mid,13,move)
        result = board_event(actors[active],mid,lambda b:b.get("actionActorUserId")==active and b.get("actionType")==1)
        self.check(all(result[k]==move[k] for k in ("fromX","fromY","toX","toY")),
                   "The previously started match confirms the move while another player is queued")
        actors[first.uid].match_data(mid,12)
        self.check(actors[second.uid].event(mid,11)["winnerUserId"]==second.uid,
                   "The admitted match reaches its normal terminal result")
        self.stage = "Next waiter enters and pays once"
        self.check(promoted(miner,"mine",mine_id) and wallet(miner)["energy"]==energy,
                   "A released room promotes the waiter with full pre-entry energy")
        result = rpc(miner,"duel_match3_pve_create",**create)
        self.check(result.get("match_id") and result["energy"]<energy, "Only a successful mine entry debits energy")
        after = wallet(miner)["energy"]
        replay = rpc(miner,"duel_match3_pve_create",**create)
        self.check(wallet(miner)["energy"]==after and (not replay.get("match_id") or replay["match_id"]==result["match_id"]),
                   "Retrying the same accepted entry does not create or debit a second battle")
        self.stage = "A single pending Classic ticket does not monopolize the last room"
        mine_mid=result["match_id"]
        mine_socket=self.connect(miner,epochs[miner.uid])
        self.join_match(mine_socket,mine_mid,epochs[miner.uid])
        mine_socket.event(mine_mid,10)
        mine_socket.match_data(mine_mid,17)
        mine_socket.match_data(mine_mid,12)
        mine_socket.event(mine_mid,11)
        waiting_id=str(uuid4())
        actors[first.uid].close()
        search_socket=self.connect(first,epochs[first.uid])
        self.check(promoted(first,"classic",waiting_id),"The next Classic search obtains a ticket budget")
        receipt=search_socket.command("matchmaker_add",{
            "min_count":2,"max_count":2,"count_multiple":1,
            "query":"+properties.mode:match3 +properties.rules:classic",
            "string_properties":{"mode":"match3","rules":"classic","capacity_request_id":waiting_id}})
        self.check(bool(receipt.get("matchmaker_ticket",{}).get("ticket")), "One search waits in native matchmaking")
        next_request=str(uuid4())
        self.check(promoted(tournament,"mine",next_request,search_socket),"A new miner can occupy the last room while Classic seeks a partner")
        pong=search_socket.command("rpc",{"id":"duel_connection_heartbeat","payload":"{}"})
        self.check(json.loads(pong["rpc"]["payload"]).get("session_epoch")==epochs[first.uid],
                   "The pending Classic player retains the same live socket")


if __name__=="__main__":
    raise SystemExit(main(AdmissionProbe))
