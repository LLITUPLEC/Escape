package registration

import (
	"bytes"
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"sync"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"
)

const RoomName = "escape_classic_room_go"
const DuelRoomName = "escape_duel_room_go"

type room struct{ profile, allModes bool }

// Each validated Lua lifecycle match processes its signals serially. Nakama
// buffers 10; leave spare capacity for a late reply whose caller timed out.
const lifecycleSignalLimit = 6

type shardQueue struct {
	slots chan struct{}
	users int // callers waiting for a slot or holding one
}

type signalQueues struct {
	mu     sync.Mutex
	shards map[string]*shardQueue
}

var lifecycleQueues = signalQueues{shards: make(map[string]*shardQueue)}

func (q *signalQueues) acquire(ctx context.Context, shard string) (func(), error) {
	q.mu.Lock()
	group := q.shards[shard]
	if group == nil {
		group = &shardQueue{slots: make(chan struct{}, lifecycleSignalLimit)}
		q.shards[shard] = group
	}
	group.users++
	q.mu.Unlock()
	drop := func() {
		q.mu.Lock()
		group.users--
		if group.users == 0 {
			delete(q.shards, shard)
		}
		q.mu.Unlock()
	}
	select {
	case group.slots <- struct{}{}:
		return func() { <-group.slots; drop() }, nil
	case <-ctx.Done():
		drop()
		return nil, ctx.Err()
	}
}

func signalLifecycle(ctx context.Context, nk runtime.NakamaModule, shard, data string) (string, error) {
	release, err := lifecycleQueues.acquire(ctx, shard)
	if err != nil {
		return "", err
	}
	defer release()
	delay := 5 * time.Millisecond
	retriedOther := false
	for ctx.Err() == nil {
		reply, err := nk.MatchSignal(ctx, shard, data)
		if err == nil || errors.Is(err, runtime.ErrMatchNotFound) || errors.Is(err, runtime.ErrMatchIdInvalid) {
			return reply, err
		}
		if !errors.Is(err, runtime.ErrMatchBusy) {
			if retriedOther {
				return "", err
			}
			retriedOther = true
		}
		// Busy may mean the shard committed the callback but missed Nakama's
		// 10s response deadline. Keep the exact envelope until acknowledged;
		// subsequent callbacks cannot replace its per-room replay receipt.
		timer := time.NewTimer(delay)
		select {
		case <-ctx.Done():
			timer.Stop()
			return "", ctx.Err()
		case <-timer.C:
		}
		delay = min(delay*2, 100*time.Millisecond)
	}
	return "", ctx.Err()
}

type roomState struct {
	id, bridge    string
	seq, nextTick int64
	sessions      map[string]runtime.Presence
}
type presence struct {
	Node     string `json:"node"`
	User     string `json:"user_id"`
	Session  string `json:"session_id"`
	Username string `json:"username"`
}

func describe(p runtime.Presence) presence {
	return presence{p.GetNodeId(), p.GetUserId(), p.GetSessionId(), p.GetUsername()}
}

type message struct {
	Sender   presence `json:"sender"`
	Op       int64    `json:"op_code"`
	Data     string   `json:"data"`
	Received int64    `json:"receive_time_ms"`
	Reliable bool     `json:"reliable"`
}
type event struct {
	Kind      string                 `json:"kind"`
	Room      string                 `json:"room"`
	Seq       int64                  `json:"seq"`
	Tick      int64                  `json:"tick"`
	LoopAt    int64                  `json:"loopAtMs,omitempty"`
	Params    map[string]interface{} `json:"params,omitempty"`
	Presence  *presence              `json:"presence,omitempty"`
	Metadata  map[string]string      `json:"metadata,omitempty"`
	Presences []presence             `json:"presences,omitempty"`
	Messages  []message              `json:"messages,omitempty"`
	Data      string                 `json:"data,omitempty"`
	Grace     int                    `json:"grace,omitempty"`
}

// Nakama Lua encodes an empty table as {}. Normalize it to an empty list;
// keep nil for an omitted list (broadcast to all).
type list[T any] []T

func (l *list[T]) UnmarshalJSON(b []byte) error {
	if bytes.Equal(b, []byte("{}")) {
		*l = make([]T, 0)
		return nil
	}
	if bytes.Equal(b, []byte("null")) {
		return errors.New("explicit null dispatch list")
	}
	var values []T
	if err := json.Unmarshal(b, &values); err != nil {
		return err
	}
	*l = values
	return nil
}

type effect struct {
	Kind     string       `json:"kind"`
	Op       int64        `json:"opCode"`
	Data     string       `json:"data"`
	Sessions list[string] `json:"sessions"`
	Reliable *bool        `json:"reliable"`
	Label    string       `json:"label"`
}
type reply struct {
	OK      bool         `json:"ok"`
	Alive   bool         `json:"alive"`
	Allow   bool         `json:"allow"`
	Reason  string       `json:"reason"`
	Next    int64        `json:"nextTick"`
	Rate    int          `json:"tickRate"`
	Label   string       `json:"label"`
	Data    string       `json:"data"`
	Effects list[effect] `json:"effects"`
}

func (s *roomState) targets(sids []string) []runtime.Presence {
	if sids == nil {
		return nil
	}
	out := make([]runtime.Presence, 0, len(sids))
	for _, id := range sids {
		if p, ok := s.sessions[id]; ok {
			out = append(out, p)
		}
	}
	return out
}

func (s *roomState) dispatch(d runtime.MatchDispatcher, effects []effect) error {
	for _, e := range effects {
		targets := s.targets(e.Sessions)
		switch e.Kind {
		case "broadcast":
			if targets != nil && len(targets) == 0 {
				continue
			}
			reliable := e.Reliable == nil || *e.Reliable
			if err := d.BroadcastMessage(e.Op, []byte(e.Data), targets, nil, reliable); err != nil {
				return err
			}
		case "kick":
			if len(targets) > 0 {
				if err := d.MatchKick(targets); err != nil {
					return err
				}
			}
		case "label":
			if err := d.MatchLabelUpdate(e.Label); err != nil {
				return err
			}
		default:
			return fmt.Errorf("unsupported Classic dispatch effect %q", e.Kind)
		}
	}
	return nil
}

// The lifecycle shard remembers its last answer per room. A lost signal reply
// can thus be retried without committing a second move or settlement.
func (s *roomState) call(ctx context.Context, log runtime.Logger, nk runtime.NakamaModule, d runtime.MatchDispatcher, e event) (reply, bool) {
	s.seq++
	e.Room = s.id
	e.Seq = s.seq
	b, err := json.Marshal(e)
	var answer reply
	if err == nil {
		var response string
		response, err = signalLifecycle(ctx, nk, s.bridge, string(b))
		if err == nil {
			err = json.Unmarshal([]byte(response), &answer)
		}
		if err == nil && !answer.OK {
			err = errors.New("lifecycle rejected Classic callback")
		}
	}
	if err == nil && len(answer.Effects) > 0 {
		if d == nil {
			err = errors.New("unexpected effects during match initialization")
		} else {
			err = s.dispatch(d, answer.Effects)
		}
	}
	if err != nil {
		log.Error("Classic room %s callback %s/%d failed: %v", s.id, e.Kind, e.Seq, err)
		return reply{}, false
	}
	s.nextTick = max(e.Tick+1, answer.Next)
	return answer, true
}

func validParams(params map[string]interface{}) bool {
	if params["mode"] != "pvp" {
		return false
	}
	for _, key := range []string{"pvp_pro", "pvp_race", "friendly_match", "arena_pvp_style", "arena_human_like_bot"} {
		if value := params[key]; value != nil && value != false {
			return false
		}
	}
	for _, key := range []string{"arena_mirror", "global_boss", "pve_run", "owner_user_id", "mine_turn_result_id", "bot_user_id", "bot_id"} {
		if params[key] != nil {
			return false
		}
	}
	return true
}

// Paid admission is granted by the local matchmaker or the mode's server RPC.
// The RPC-based mine and background services never enter the public duel handler.
func validRealtimeParams(params map[string]interface{}) bool {
	token, _ := params["capacity_token"].(string)
	if token == "" || params["mine_turn_result_id"] != nil {
		return false
	}
	switch params["mode"] {
	case "pvp":
		invited, _ := params["invited"].([]interface{})
		return len(invited) == 2 && params["owner_user_id"] == nil && params["global_boss"] == nil && params["pve_run"] == nil
	case "pve":
		owner, _ := params["owner_user_id"].(string)
		opponent, _ := params["bot_user_id"].(string)
		return owner != "" && opponent != "" && owner != opponent && params["invited"] == nil
	}
	return false
}

func (r room) MatchInit(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, params map[string]interface{}) (interface{}, int, string) {
	id, _ := ctx.Value(runtime.RUNTIME_CTX_MATCH_ID).(string)
	node, _ := ctx.Value(runtime.RUNTIME_CTX_NODE).(string)
	bridge, _ := params["classic_go_bridge"].(string)
	valid := validParams(params)
	if r.allModes {
		valid = validRealtimeParams(params)
	}
	_, roomNode, roomHasNode := strings.Cut(id, ".")
	_, bridgeNode, bridgeHasNode := strings.Cut(bridge, ".")
	if !valid || node == "" || id == bridge || !roomHasNode || !bridgeHasNode || roomNode != node || bridgeNode != node {
		return nil, 1, ""
	}
	// Trust only the registered closed service. A game room must never be its
	// own signal target, or be used as another match's lifecycle service.
	match, err := nk.MatchGet(ctx, bridge)
	if err != nil || match == nil || !match.Authoritative || match.HandlerName != "duel_classic_lifecycle" ||
		match.Label.GetValue() != "service=escape_classic_lifecycle" {
		return nil, 1, ""
	}
	s := &roomState{id: id, bridge: bridge, sessions: map[string]runtime.Presence{}}
	// During initialization Nakama has not registered this room yet, so
	// stopping the public match cannot cancel a permanently hung init callback.
	// Allow multiple 10s signal windows before handing admission back to its caller.
	initCtx, cancel := context.WithTimeout(ctx, 30*time.Second)
	defer cancel()
	answer, ok := s.call(initCtx, log, nk, nil, event{Kind: "init", Params: params})
	if !ok || !answer.Alive || answer.Rate < 1 || answer.Rate > 60 || (r.allModes && answer.Rate != 6) {
		return nil, 1, ""
	}
	return s, answer.Rate, answer.Label
}
func (room) MatchJoinAttempt(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, d runtime.MatchDispatcher, tick int64, state interface{}, p runtime.Presence, metadata map[string]string) (interface{}, bool, string) {
	s := state.(*roomState)
	who := describe(p)
	r, ok := s.call(ctx, log, nk, d, event{Kind: "join_attempt", Tick: tick, Presence: &who, Metadata: metadata})
	if !ok || !r.Alive {
		return nil, false, "room_unavailable"
	}
	return s, r.Allow, r.Reason
}
func (room) MatchJoin(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, d runtime.MatchDispatcher, tick int64, state interface{}, presences []runtime.Presence) interface{} {
	s := state.(*roomState)
	e := event{Kind: "join", Tick: tick}
	for _, p := range presences {
		s.sessions[p.GetSessionId()] = p
		e.Presences = append(e.Presences, describe(p))
	}
	r, ok := s.call(ctx, log, nk, d, e)
	if !ok || !r.Alive {
		return nil
	}
	return s
}
func (room) MatchLeave(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, d runtime.MatchDispatcher, tick int64, state interface{}, presences []runtime.Presence) interface{} {
	s := state.(*roomState)
	e := event{Kind: "leave", Tick: tick}
	for _, p := range presences {
		delete(s.sessions, p.GetSessionId())
		e.Presences = append(e.Presences, describe(p))
	}
	r, ok := s.call(ctx, log, nk, d, e)
	if !ok || !r.Alive {
		return nil
	}
	return s
}
func (room room) MatchLoop(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, d runtime.MatchDispatcher, tick int64, state interface{}, messages []runtime.MatchData) interface{} {
	s := state.(*roomState)
	if len(messages) == 0 && tick < s.nextTick {
		return s
	}
	e := event{Kind: "loop", Tick: tick}
	if room.profile && len(messages) > 0 {
		e.LoopAt = time.Now().UnixMilli()
	}
	for _, m := range messages {
		e.Messages = append(e.Messages, message{describe(m), m.GetOpCode(), string(m.GetData()), m.GetReceiveTime(), m.GetReliable()})
	}
	r, ok := s.call(ctx, log, nk, d, e)
	if !ok || !r.Alive {
		return nil
	}
	return s
}
func (room) MatchTerminate(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, d runtime.MatchDispatcher, tick int64, state interface{}, grace int) interface{} {
	s := state.(*roomState)
	r, ok := s.call(ctx, log, nk, d, event{Kind: "terminate", Tick: tick, Grace: grace})
	if !ok || !r.Alive {
		return nil
	}
	return s
}
func (room) MatchSignal(ctx context.Context, log runtime.Logger, _ *sql.DB, nk runtime.NakamaModule, d runtime.MatchDispatcher, tick int64, state interface{}, data string) (interface{}, string) {
	s := state.(*roomState)
	r, ok := s.call(ctx, log, nk, d, event{Kind: "signal", Tick: tick, Data: data})
	if !ok {
		return nil, `{"ok":false,"err":"room_unavailable"}`
	}
	if !r.Alive {
		return nil, r.Data
	}
	return s, r.Data
}
