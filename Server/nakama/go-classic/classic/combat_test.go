package classic

import "testing"

func TestDescentVampireAtManaCap(t *testing.T) {
	for _, test := range []struct {
		area                bool
		wantMana, wantDrain int
	}{
		{true, 93, 7},  // spell ankhs feed the opponent before skulls drain
		{false, 97, 7}, // a normal match drains first
	} {
		out := Result{}
		turn := combatTurn{rules: Rules{GemMana: []int{5, 3, 1}, RaceAnkhBank: 2, RaceBankCap: 50, RaceDrain: 6, RaceBonusEvery: 5},
			mode:  CombatContext{Race: true, RaceMaxMana: 100, RaceActions: 4, RaceBombTurnBonus: true},
			actor: Stats{PetardBank: 49}, opponent: Stats{Mana: 100}, result: &out, affix: "mana_vampire"}
		turn.applyWave([5]int{1, 0, 0, 1, 2}, test.area)
		if turn.opponent.Mana != test.wantMana || out.ManaDrain != test.wantDrain || turn.actor.Mana != 6 || turn.actor.PetardBank != 50 {
			t.Fatalf("area=%v mana=%d drain=%d actorMana=%d bank=%d", test.area, turn.opponent.Mana, out.ManaDrain, turn.actor.Mana, turn.actor.PetardBank)
		}
	}
}

func TestBossHitKeepsFractionalAdaptationAndUnclippedCredit(t *testing.T) {
	zero := 0.0
	r := referenceRandom(47)
	out := Result{}
	turn := combatTurn{actor: Stats{BaseDamage: 10.6}, opponent: Stats{HP: 2, BaseArmor: 5, Relic: &Relic{Kind: "bastion", Power: 40}},
		mode: CombatContext{GlobalBoss: true}, result: &out}
	turn.damage(5, &r)
	if *out.Damage != (Damage{Dealt: 2, Blocked: 9}) || out.BossDamageRaw != 7 {
		t.Fatalf("got hit=%+v credited=%d", out.Damage, out.BossDamageRaw)
	}
	turn.actor.DamageMult = &zero
	turn.damage(20, &r)
	if *out.Damage != (Damage{}) || out.BossDamageRaw != 7 {
		t.Fatalf("zero damage multiplier gave hit=%+v credit=%d", out.Damage, out.BossDamageRaw)
	}
}

func TestFrenzyUsesFrozenWindowAndLegacyDefaults(t *testing.T) {
	start := int64(10)
	zero := 0.0
	f := Frenzy{StartedAt: &start, EndsAt: 30, Effect: &FrenzyEffect{Seconds: 20, TurnSeconds: 4, Crit: &zero}}
	if f.crit(10) != 0 {
		t.Fatal("explicit zero critical chance was lost")
	}
	f.Effect.TurnSeconds = 1.5
	if f.crit(9) != 0 || f.crit(10) != .85 || f.crit(29) != .85 || f.crit(30) != 0 {
		t.Fatal("wrong legacy fallback or receipt window")
	}
}
