// Package registration is used by both the Linux plugin and the local
// statically linked Windows QA host. No client RPC can submit a board.
package registration

import (
	"context"
	"database/sql"
	"encoding/json"
	"math/rand/v2"

	"escape.local/nakama-classic/classic"
	"escape.local/nakama-classic/internal/perfclock"
	"github.com/heroiclabs/nakama-common/runtime"
)

const Name = "escape_classic_rules_go"

type worker struct{ profile bool }
type serverRandom struct{}

func (serverRandom) Float64() float64 { return rand.Float64() }
func (serverRandom) IntN(n int) int   { return rand.IntN(n) }

func InitModule(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, init runtime.Initializer) error {
	env, _ := ctx.Value(runtime.RUNTIME_CTX_ENV).(map[string]string)
	node, _ := ctx.Value(runtime.RUNTIME_CTX_NODE).(string)
	fixture := node == "escape-test"
	allRooms := env["ESCAPE_DUEL_GO"] == "1" || (fixture && env["ESCAPE_LOCAL_DUEL_GO"] == "1")
	classicFixture := fixture && env["ESCAPE_LOCAL_CLASSIC_GO"] == "1"
	if node == "" || (!allRooms && !classicFixture) {
		return nil
	}
	profile := fixture && env["ESCAPE_LOCAL_TURN_PROFILE"] == "1"
	if err := init.RegisterMatch(Name, func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule) (runtime.Match, error) {
		return worker{profile: profile}, nil
	}); err != nil {
		return err
	}
	name := RoomName
	if allRooms {
		name = DuelRoomName
	}
	return init.RegisterMatch(name, func(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule) (runtime.Match, error) {
		return room{profile: profile, allModes: allRooms}, nil
	})
}

func (w worker) MatchInit(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, map[string]interface{}) (interface{}, int, string) {
	return w, 1, Name
}
func (w worker) MatchJoinAttempt(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state interface{}, _ runtime.Presence, _ map[string]string) (interface{}, bool, string) {
	return state, false, "server_only"
}
func (w worker) MatchJoin(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state interface{}, _ []runtime.Presence) interface{} {
	return state
}
func (w worker) MatchLeave(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state interface{}, _ []runtime.Presence) interface{} {
	return state
}
func (w worker) MatchLoop(_ context.Context, _ runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state interface{}, _ []runtime.MatchData) interface{} {
	return state
}
func (w worker) MatchTerminate(context.Context, runtime.Logger, *sql.DB, runtime.NakamaModule, runtime.MatchDispatcher, int64, interface{}, int) interface{} {
	return nil
}
func (w worker) MatchSignal(_ context.Context, log runtime.Logger, _ *sql.DB, _ runtime.NakamaModule, _ runtime.MatchDispatcher, _ int64, state interface{}, data string) (interface{}, string) {
	var in classic.Input
	if err := json.Unmarshal([]byte(data), &in); err != nil {
		return state, `{"error":"invalid_classic_input"}`
	}
	var start perfclock.Stamp
	if w.profile {
		start = perfclock.Now()
	}
	result, err := classic.Resolve(in, serverRandom{}, w.profile)
	if err != nil {
		return state, `{"error":"invalid_classic_snapshot"}`
	}
	result.Engine = "go"
	result.ProfileEnabled = w.profile
	if w.profile {
		result.NativeMS = perfclock.SinceMillis(start)
	}
	encoded, err := json.Marshal(result)
	if err != nil {
		log.Error("Classic rules result encoding failed: %v", err)
		return state, `{"error":"classic_result_encoding"}`
	}
	return state, string(encoded)
}
