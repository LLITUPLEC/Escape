package classic

import "testing"

func TestRaceGoalLastTurn(t *testing.T) {
	first := RaceGoal{Goal: 200, ActorFirst: true}
	second := RaceGoal{Goal: 200}
	last := RaceGoal{Goal: 200, HasLast: true, ActorLast: true}
	for _, tc := range []struct {
		goal              RaceGoal
		actor, opponent   int
		keep, extra, pass bool
		want              string
	}{
		{first, 199, 20, false, false, false, "continue"},
		{first, 200, 20, true, false, false, "last"},
		{second, 200, 199, false, true, false, "actor"},
		{last, 240, 200, false, true, false, "continue"},
		{last, 201, 200, false, false, false, "actor"},
		{last, 200, 201, false, false, false, "opponent"},
		{last, 200, 200, false, false, true, "draw"},
		{last, 199, 100, false, false, true, "opponent"},
	} {
		got := DecideRace(tc.goal, tc.actor, tc.opponent, tc.keep, tc.extra, tc.pass)
		if got != tc.want {
			t.Errorf("%+v: %s", tc, got)
		}
	}
}

func TestMinePreparationReplay(t *testing.T) {
	m := MinePreparation{Ability: "sticky_wrath", Round: 3, Mana: 15, Damage: 51, Cost: 10}
	apply := func() MinePrepared {
		t.Helper()
		r, err := Resolve(Input{ModeStep: &ModeStep{Mine: &m}}, nil, false)
		if err != nil || !r.OK || r.ModeStep.Mine == nil {
			t.Fatalf("missing mine result: %v", err)
		}
		return *r.ModeStep.Mine
	}
	p := apply()
	if !p.Triggered || p.Mana != 5 || p.Damage != 57 {
		t.Fatal(p)
	}
	m.CheckedRound, m.Mana, m.Damage = p.CheckedRound, p.Mana, p.Damage
	if p = apply(); p.Triggered || p.Mana != 5 || p.Damage != 57 {
		t.Fatal("replayed preparation", p)
	}
	m.Round++
	if p = apply(); p.Triggered || p.CheckedRound != m.Round {
		t.Fatal("insufficient mana", p)
	}
	m = MinePreparation{Ability: "quiet_corrosion", Round: 1, Armor: 57, InitialArmor: 57}
	for i := 1; i <= 10; i++ {
		p = apply()
		if !p.Triggered || p.Casts != i || (i == 1 && p.Armor != 51) {
			t.Fatal(i, p)
		}
		m.Round++
		m.Armor, m.Casts = p.Armor, p.Casts
	}
	if p = apply(); p.Armor != 0 || p.Triggered || p.Casts != 10 {
		t.Fatal("exhausted corrosion", p)
	}
}

func TestBossPreparationAndTurnLimit(t *testing.T) {
	b := BossPreparation{Turn: BossTurnState{ActorIsBoss: true, MaxTurns: 30},
		Damage: 51, Crit: .1, HeroHP: 100, HeroInitialHP: 101, NextScreamTurn: 1,
		BastionPercent: 25, AdaptationDamagePercent: 1, AdaptationCritPercent: 1, ScreamHPPercent: 20, ScreamCooldown: 2}
	p := prepareBoss(b)
	if p.Kind != "adapt" || p.OwnTurn != 1 || p.Damage != 51.51 || p.Crit != .11 || !p.Finish.Prepared || p.Finish.SwitchTurn {
		t.Fatal(p)
	}
	b.Turn.BossPrepared = true
	b.OwnTurn = p.OwnTurn
	p = prepareBoss(b)
	if p.Kind != "scream" || p.HeroHP != 84 || p.ScreamDamage != 16 || p.NextScreamTurn != 3 || !p.Finish.Prepared {
		t.Fatal(p)
	}
	b.HeroHP = 5
	if p = prepareBoss(b); p.HeroHP != 0 || p.Finish.Reason != "hero_defeated" {
		t.Fatal(p)
	}
	b.NextScreamTurn = 3
	if p = prepareBoss(b); p.Kind != "play" || p.Finish != nil {
		t.Fatal(p)
	}
	b.Turn = BossTurnState{PlayerTurns: 29, MaxTurns: 30, ActorShields: [3]int{3, 0, 1}, OpponentCooldowns: []int{1, 2, 0, 3, 4}}
	b.Pass = true
	if p = prepareBoss(b); p.Kind != "pass" || p.Finish.Reason != "turn_limit" || !p.Finish.SwitchTurn ||
		p.Finish.ActorShields != [3]int{2, 0, 0} || p.Finish.OpponentCooldowns[4] != 3 {
		t.Fatal(p)
	}
}
