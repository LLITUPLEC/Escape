package registration

import (
	"context"
	"encoding/json"
	"errors"
	"reflect"
	"testing"
	"time"

	"github.com/heroiclabs/nakama-common/runtime"
)

type testPresence struct {
	runtime.Presence
	id string
}

func (p testPresence) GetSessionId() string { return p.id }

type testDispatch struct {
	runtime.MatchDispatcher
	targets [][]runtime.Presence
}

func (d *testDispatch) BroadcastMessage(_ int64, _ []byte, targets []runtime.Presence, _ runtime.Presence, _ bool) error {
	d.targets = append(d.targets, targets)
	return nil
}
func TestPrivateDispatch(t *testing.T) {
	current := testPresence{id: "new"}
	old := testPresence{id: "old"}
	s := roomState{sessions: map[string]runtime.Presence{"new": current, "old": old}}
	const data = `{"effects":[{"kind":"broadcast","sessions":[]},{"kind":"broadcast","sessions":{}},{"kind":"broadcast","sessions":["departed"]},{"kind":"broadcast","sessions":["new"]},{"kind":"broadcast"}]}`
	var r reply
	if err := json.Unmarshal([]byte(data), &r); err != nil {
		t.Fatal(err)
	}
	d := &testDispatch{}
	if err := s.dispatch(d, r.Effects); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(d.targets, [][]runtime.Presence{{current}, nil}) {
		t.Fatalf("wrong recipients: %v", d.targets)
	}
	if err := json.Unmarshal([]byte(`{"effects":[{"kind":"broadcast","sessions":null}]}`), &r); err == nil {
		t.Fatal("null targets must fail closed")
	}
}

type lostReply struct {
	runtime.NakamaModule
	calls []string
}

func (n *lostReply) MatchSignal(_ context.Context, _ string, data string) (string, error) {
	n.calls = append(n.calls, data)
	if len(n.calls) == 1 {
		return "", errors.New("reply unavailable")
	}
	return `{"ok":true,"alive":true,"nextTick":11}`, nil
}
func TestRetransmitSameEvent(t *testing.T) {
	s := roomState{id: "room", bridge: "shard"}
	n := &lostReply{}
	r, ok := s.call(context.Background(), nil, n, nil, event{Tick: 4, Kind: "loop"})
	if !ok || !r.Alive || s.seq != 1 || s.nextTick != 11 || len(n.calls) != 2 || n.calls[0] != n.calls[1] {
		t.Fatalf("unexpected retries: %+v %+v", s, n.calls)
	}
}

type ambiguousSignal struct {
	runtime.NakamaModule
	commands []string
	applied  int
}

func (n *ambiguousSignal) MatchSignal(_ context.Context, _ string, data string) (string, error) {
	n.commands = append(n.commands, data)
	switch len(n.commands) {
	case 1, 2: // Full before enqueue.
		return "", runtime.ErrMatchBusy
	case 3: // Admitted and committed by the shard, but the reply timed out.
		n.applied++
		return "", runtime.ErrMatchBusy
	default:
		if data != n.commands[2] {
			return "", errors.New("command replaced before acknowledgment")
		}
		return `{"ok":true,"alive":true,"nextTick":27,"effects":[{"kind":"broadcast","opCode":19,"data":"once"}]}`, nil
	}
}

func TestBusyRetriesSameCommandAndDispatchesOnce(t *testing.T) {
	for _, kind := range []string{"loop", "signal", "join", "leave", "join_attempt", "terminate"} {
		t.Run(kind, func(t *testing.T) {
			s := roomState{id: "r", bridge: "lifecycle"}
			n, d := &ambiguousSignal{}, &testDispatch{}
			_, ok := s.call(context.Background(), nil, n, d, event{Kind: kind, Tick: 24})
			if !ok || s.seq != 1 || s.nextTick != 27 || n.applied != 1 || len(d.targets) != 1 || len(n.commands) != 4 {
				t.Fatalf("unexpected commit, callback or broadcasts: %v, %+v, %d", s, n, len(d.targets))
			}
			for _, c := range n.commands {
				if c != n.commands[0] {
					t.Fatal("retried event changed")
				}
			}
		})
	}
}

type blockedShard struct {
	runtime.NakamaModule
	started chan string
	release chan struct{}
}

func (n *blockedShard) MatchSignal(ctx context.Context, shard, data string) (string, error) {
	n.started <- shard
	select {
	case <-n.release:
		return data, nil
	case <-ctx.Done():
		return "", runtime.ErrMatchBusy
	}
}

func TestShardBurstWaitsAndReleases(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	n := &blockedShard{started: make(chan string, 32), release: make(chan struct{})}
	done := make(chan error, 32)
	start := func(ctx context.Context, shard string) {
		go func() {
			_, err := signalLifecycle(ctx, n, shard, "cmd")
			done <- err
		}()
	}
	for i := 0; i < lifecycleSignalLimit; i++ {
		start(ctx, "full")
		select {
		case <-n.started:
		case <-ctx.Done():
			t.Fatal(ctx.Err())
		}
	}
	queued, cancelQueued := context.WithCancel(ctx)
	start(queued, "full")
	start(ctx, "full")
	start(ctx, "available")
	select {
	case id := <-n.started:
		if id != "available" {
			t.Fatalf("saturated shard admitted %s", id)
		}
	case <-ctx.Done():
		t.Fatal(ctx.Err())
	}
	cancelQueued()
	select {
	case err := <-done:
		if !errors.Is(err, context.Canceled) {
			t.Fatal(err)
		}
	case <-ctx.Done():
		t.Fatal(ctx.Err())
	}
	close(n.release)
	for i := 0; i < lifecycleSignalLimit+2; i++ {
		select {
		case err := <-done:
			if err != nil {
				t.Fatal(err)
			}
		case <-ctx.Done():
			t.Fatal(ctx.Err())
		}
	}
	lifecycleQueues.mu.Lock()
	defer lifecycleQueues.mu.Unlock()
	if len(lifecycleQueues.shards) != 0 || len(n.started) != 1 {
		t.Fatal("queue leak or unexpected transport submissions", lifecycleQueues.shards, len(n.started))
	}
}

func TestCancelAcceptedBlockedCallback(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	n := &blockedShard{started: make(chan string, 1), release: make(chan struct{})}
	done := make(chan error, 1)
	go func() { _, err := signalLifecycle(ctx, n, "stopping", "frozen"); done <- err }()
	<-n.started
	cancel()
	select {
	case err := <-done:
		if !errors.Is(err, context.Canceled) {
			t.Fatal(err)
		}
	case <-time.After(time.Second):
		t.Fatal("waited after room stopped")
	}
}

type fixedSignal struct {
	runtime.NakamaModule
	answer string
	err    error
	calls  int
}

func (s *fixedSignal) MatchSignal(context.Context, string, string) (string, error) {
	s.calls++
	return s.answer, s.err
}

type quietLogger struct{ runtime.Logger }

func (quietLogger) Error(_ string, _ ...interface{}) {}

func TestLifecyclePermanentFailureAndInitializationDeadline(t *testing.T) {
	for _, fixed := range []*fixedSignal{
		{err: runtime.ErrMatchNotFound},
		{err: runtime.ErrMatchIdInvalid},
		{answer: `{"ok":false}`},
	} {
		s := &roomState{id: "r", bridge: "missing"}
		if _, ok := s.call(context.Background(), quietLogger{}, fixed, nil, event{Kind: "init"}); ok || fixed.calls != 1 {
			t.Fatalf("retried or accepted a definitive failure: %+v", fixed)
		}
	}
	fixed := &fixedSignal{err: runtime.ErrMatchBusy}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Millisecond)
	defer cancel()
	s := &roomState{id: "r", bridge: "busy"}
	if _, ok := s.call(ctx, quietLogger{}, fixed, nil, event{Kind: "init"}); ok || !errors.Is(ctx.Err(), context.DeadlineExceeded) || fixed.calls < 1 {
		t.Fatal("unregistered init did not stop waiting at its deadline")
	}
	lifecycleQueues.mu.Lock()
	defer lifecycleQueues.mu.Unlock()
	if len(lifecycleQueues.shards) != 0 {
		t.Fatal("stale queue after terminal failure")
	}
}
func TestClassicModesOnly(t *testing.T) {
	if !validParams(map[string]interface{}{"mode": "pvp"}) {
		t.Fatal("rejected ordinary Classic")
	}
	for _, key := range []string{"arena_mirror", "pvp_pro", "pvp_race", "friendly_match", "pve_run", "global_boss", "bot_id"} {
		if validParams(map[string]interface{}{"mode": "pvp", key: true}) {
			t.Fatal("accepted", key)
		}
	}
}

func TestRealtimeAdmission(t *testing.T) {
	invited := []interface{}{map[string]interface{}{"user_id": "a"}, map[string]interface{}{"user_id": "b"}}
	for _, setup := range []map[string]interface{}{
		{"mode": "pvp", "invited": invited, "pvp_pro": true}, {"mode": "pvp", "invited": invited, "pvp_race": true},
		{"mode": "pvp", "invited": invited, "friendly_match": true}, {"mode": "pvp", "invited": invited, "arena_mirror": map[string]interface{}{}},
		{"mode": "pve", "owner_user_id": "a", "bot_user_id": "bot", "arena_mirror": map[string]interface{}{}},
		{"mode": "pve", "owner_user_id": "a", "bot_user_id": "bot", "global_boss": map[string]interface{}{"practice": true}},
	} {
		if validRealtimeParams(setup) {
			t.Fatal("room accepted with no capacity admission")
		}
		setup["capacity_token"] = "fixture"
		if !validRealtimeParams(setup) {
			t.Fatal("rejected realtime room", setup)
		}
		setup["mine_turn_result_id"] = "rpc-session"
		if validRealtimeParams(setup) {
			t.Fatal("accepted the RPC mine")
		}
	}
}
