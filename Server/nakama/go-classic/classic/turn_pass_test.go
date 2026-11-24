package classic

import (
	"reflect"
	"testing"
)

func TestTimeoutAndMirroredPass(t *testing.T) {
	in := TurnPass{Timeout: true, Tournament: true, NextIsPVEBot: true,
		Actor:    PassStats{Shields: [3]int{2, 1, 0}, Cooldowns: [5]int{0, 4, 1, 0, 2}},
		Opponent: PassStats{Shields: [3]int{0, 1, 3}, Cooldowns: [5]int{0, 1, 2, 3, 4}}}
	first := resolvePass(in)
	if first.Next != "switch" || first.Misses == nil || *first.Misses != 1 || !first.ClearStreak ||
		!reflect.DeepEqual(first.Switch, &TurnSwitch{Shields: [3]int{1, 0, 0}, Cooldowns: []int{0, 0, 1, 2, 3}}) ||
		!reflect.DeepEqual(first.Mirror, &TurnSwitch{Shields: [3]int{0, 0, 2}, Cooldowns: []int{0, 3, 0, 0, 1}}) {
		t.Fatalf("first timeout produced %+v", first)
	}
	in.PriorMisses = *first.Misses
	for _, tournament := range []bool{true, false} {
		in.Tournament, in.PVP = tournament, !tournament
		second := resolvePass(in)
		if second.Next != "forfeit" || second.Misses == nil || *second.Misses != 2 || second.Switch != nil || second.Mirror != nil {
			t.Fatalf("second timeout updated combat state: %+v", second)
		}
	}
	in.Timeout, in.ActorIsPVEBot = false, true
	if none := resolvePass(in); none.Next != "switch" || none.Mirror != nil || none.Misses != nil || none.ClearStreak {
		t.Fatalf("empty bot action counted as a human timeout: %+v", none)
	}
}

func TestDescentPassUsesItsOwnManaGoal(t *testing.T) {
	in := TurnPass{PVP: true, Timeout: true, PriorMisses: 1,
		Race: &RacePass{Goal: RaceGoal{Goal: 450, ActorLast: true, HasLast: true}, ActorMana: 431, OpponentMana: 420}}
	if pass := resolvePass(in); pass.Next != "race" || pass.RaceDecision != "opponent" || pass.Misses != nil || pass.Switch != nil {
		t.Fatalf("last-turn pass ignored captured goal: %+v", pass)
	}
	in.Race.Goal.Goal = 410
	if pass := resolvePass(in); pass.RaceDecision != "actor" {
		t.Fatalf("expected higher mana to win, got %+v", pass)
	}
	in.Race.Goal.ActorLast = false
	if pass := resolvePass(in); pass.Next != "switch" || pass.Misses != nil || pass.Mirror != nil {
		t.Fatalf("ordinary descent pass counted as a competitive miss: %+v", pass)
	}
}
