package classic

import "errors"

type BotInput struct {
	YMin         int    `json:"yMin"`
	Aura         string `json:"aura"`
	Survival     bool   `json:"survival"`
	KillPlan     string `json:"killPlan"`
	OpenMana     int    `json:"openMana"`
	Goal         int    `json:"goal"`
	EnterHP      int    `json:"enterHP"`
	ExitHP       int    `json:"exitHP"`
	HealSlack    int    `json:"healSlack"`
	FinishMana   int    `json:"finishMana"`
	BankMin      int    `json:"bankMin"`
	BankPressure int    `json:"bankPressure"`
	NearGoal     int    `json:"nearGoal"`
}

type BotDecision struct {
	Action   *Action `json:"action,omitempty"`
	Survival bool    `json:"survival"`
	KillPlan string  `json:"killPlan"`
}

type candidate struct {
	action                      Action
	score                       *botMoveScore
	skullLine, fiveSkulls, five bool
}

func better(a, b *botMoveScore) bool {
	if b == nil {
		return true
	}
	if a.Extra != b.Extra {
		return a.Extra
	}
	if a.Damage != b.Damage {
		return a.Damage > b.Damage
	}
	if a.Red != b.Red {
		return a.Red > b.Red
	}
	if a.Yellow != b.Yellow {
		return a.Yellow > b.Yellow
	}
	return a.Green > b.Green
}

func survivalBetter(a, b *botMoveScore, need, slack int) bool {
	if b == nil {
		return true
	}
	if (a.ManaAfter >= need) != (b.ManaAfter >= need) {
		return a.ManaAfter >= need
	}
	if a.Ankh > 0 && b.Ankh == 0 {
		return a.ManaAfter >= b.ManaAfter-slack
	}
	if b.Ankh > 0 && a.Ankh == 0 {
		return b.ManaAfter < a.ManaAfter-slack
	}
	if a.ManaAfter != b.ManaAfter {
		return a.ManaAfter > b.ManaAfter
	}
	if a.Ankh != b.Ankh {
		return a.Ankh > b.Ankh
	}
	if a.Extra != b.Extra {
		return a.Extra
	}
	return a.Damage > b.Damage
}

func raceBetter(a, b *botMoveScore) bool {
	if b == nil {
		return true
	}
	if a.Extra != b.Extra {
		return a.Extra
	}
	if a.ManaAfter != b.ManaAfter {
		return a.ManaAfter > b.ManaAfter
	}
	if a.ManaValue != b.ManaValue {
		return a.ManaValue > b.ManaValue
	}
	return a.Ankh > b.Ankh
}

func spell(kind, x, y int) Action {
	return Action{Kind: kind, FromX: -1, FromY: -1, ToX: -1, ToY: -1, CX: x, CY: y}
}

func chooseBot(in Input, random Random) (Result, error) {
	p := in.Bot
	if in.Combat == nil || p.YMin < 0 || p.YMin >= height {
		return Result{}, errors.New("incomplete bot snapshot")
	}
	a, opp := in.Actor, in.Opponent
	d := &BotDecision{Survival: p.Survival, KillPlan: p.KillPlan}
	if a.HP >= p.ExitHP {
		d.Survival = false
	} else if a.HP < p.EnterHP && a.HP < opp.HP {
		d.Survival = true
	}
	c := combatTurn{actor: a, rules: in.Rules, affix: in.Affix, mode: *in.Combat}
	var available [7]bool
	cds := [...]int{0, 0, a.CrossCD, a.SquareCD, a.PetardCD, a.ShieldCD, a.FuryCD}
	for i := 2; i <= 6; i++ {
		available[i] = a.Mana >= c.cost(i) && cds[i] <= 0 && !(in.Combat.Race && i >= 5)
	}
	finish := func(action *Action) (Result, error) {
		d.Action = action
		return Result{OK: true, CombatVersion: 1, Bot: d}, nil
	}
	cast := func(kind int) (Result, error) {
		action := spell(kind, -1, -1)
		return finish(&action)
	}
	b := board(in.Board)
	settled := b.matches().cells == 0
	var swaps []candidate
	// Iterate right then down in row-major order. Equal scores retain the first move.
	for i := top; i < len(b); i++ {
		for _, j := range [...]int{i + 1, i + width} {
			if j >= len(b) || (j == i+1 && j/width != i/width) {
				continue
			}
			if settled && b[i] == b[j] {
				continue
			}
			b[i], b[j] = b[j], b[i]
			if !settled || b.lineAt(i) || b.lineAt(j) {
				m := b.matches()
				if m.cells == 0 {
					b[i], b[j] = b[j], b[i]
					continue
				}
				ac := Action{Kind: 1, FromX: i % width, FromY: (i - top) / width, ToX: j % width, ToY: (j - top) / width, CX: -1, CY: -1}
				sc := botScore(in, ac, p.YMin, random)
				if sc != nil {
					swaps = append(swaps, candidate{ac, sc, m.skullLine, m.fiveSkulls, m.fives > 0})
				}
			}
			b[i], b[j] = b[j], b[i]
		}
	}
	var damage, bomb, extra, survival, race candidate
	strongerHit := func(a, b candidate) bool {
		return b.score == nil || a.score.Damage > b.score.Damage || a.score.Damage == b.score.Damage && better(a.score, b.score)
	}
	for _, s := range swaps {
		if strongerHit(s, damage) {
			damage = s
		}
		if s.score.Damage > 0 && s.skullLine && strongerHit(s, bomb) {
			bomb = s
		}
		if s.score.Extra && better(s.score, extra.score) {
			extra = s
		}
		if survivalBetter(s.score, survival.score, c.cost(5), p.HealSlack) {
			survival = s
		}
		if raceBetter(s.score, race.score) {
			race = s
		}
	}
	// Race first searches for a free turn. Only if that fails does it score
	// spell centres a second time, drawing fresh hypothetical pieces as in Lua.
	areas := func(best candidate, prefer func(*botMoveScore, *botMoveScore) bool, firstExtra bool) candidate {
		for _, kind := range [...]int{2, 3} {
			if !available[kind] {
				continue
			}
			for y := 0; y < height-2; y++ {
				for x := 0; x < width; x++ {
					ac := spell(kind, x, y)
					sc := botScore(in, ac, p.YMin, random)
					if sc == nil {
						continue
					}
					pick := candidate{action: ac, score: sc}
					if firstExtra {
						if sc.Extra {
							return pick
						}
					} else if prefer(sc, best.score) {
						best = pick
					}
				}
			}
		}
		return best
	}
	pick := func(s candidate) (Result, error) {
		if s.score == nil {
			return finish(nil)
		}
		return finish(&s.action)
	}
	if in.Combat.Race {
		if extra.score != nil {
			return pick(extra)
		}
		if bonus := areas(candidate{}, nil, true); bonus.score != nil {
			return pick(bonus)
		}
		if available[4] && (a.PetardBank >= p.BankMin || a.PetardBank > p.BankPressure && p.Goal-opp.Mana < p.NearGoal) {
			return cast(4)
		}
		return pick(areas(race, func(a, b *botMoveScore) bool { return a.Extra || raceBetter(a, b) }, false))
	}

	var skullCount int
	for _, tile := range b[top:] {
		if tile == 4 {
			skullCount++
		}
	}
	furyBonus := 0
	if a.Fury {
		furyBonus = max(0, a.FuryBonus)
	}
	petard := estimateHit(in.Rules.PetardDamage, a, furyBonus, opp, in.Rules)
	damageHits, bombHits := 0, 0
	if damage.score != nil {
		damageHits = damage.score.Damage
	}
	if bomb.score != nil {
		bombHits = bomb.score.Damage
	}
	finisher := available[4] && (petard >= opp.HP || damageHits > 0 && petard+damageHits >= opp.HP || bomb.score != nil && petard+bombHits >= opp.HP)
	spendPetard := available[4] && (opp.shieldStacks() < 2 || finisher)
	planSwap := func() {
		d.KillPlan = "damage_swap"
		if bomb.score != nil {
			d.KillPlan = "bomb_swap"
		}
	}
	switch d.KillPlan {
	case "petard":
		if available[4] {
			planSwap()
			return cast(4)
		}
		d.KillPlan = ""
	case "bomb_swap", "damage_swap":
		useBomb := d.KillPlan == "bomb_swap"
		d.KillPlan = ""
		if useBomb && bomb.score != nil {
			return pick(bomb)
		}
		if damage.score != nil {
			return pick(damage)
		}
	}
	if available[4] && petard >= opp.HP {
		d.KillPlan = ""
		return cast(4)
	}
	if available[4] && damage.score != nil && petard+damageHits >= opp.HP {
		d.KillPlan = "damage_swap"
		return cast(4)
	}
	if damage.score != nil && damageHits >= opp.HP {
		d.KillPlan = ""
		return pick(damage)
	}
	if !a.Fury && available[6] && available[4] && a.Mana >= p.FinishMana && a.Mana >= c.cost(6)+c.cost(4) && bomb.score != nil &&
		estimateHit(in.Rules.PetardDamage, a, skullCount, opp, in.Rules)+bombHits+skullCount >= opp.HP {
		d.KillPlan = "petard"
		return cast(6)
	}
	if d.Survival || a.HP < p.EnterHP {
		if available[5] {
			return cast(5)
		}
		return pick(areas(survival, func(a, b *botMoveScore) bool { return survivalBetter(a, b, c.cost(5), p.HealSlack) }, false))
	}
	frozen := in.Affix == "frozen"
	if a.Fury && p.OpenMana >= 80 {
		if spendPetard {
			return cast(4)
		}
		if !frozen {
			if ab := areas(candidate{}, better, false); ab.score != nil {
				return pick(ab)
			}
		}
	}
	if a.Fury && extra.score != nil {
		return pick(extra)
	}
	if !a.Fury && available[6] {
		threshold, low := 50, 31
		if frozen {
			threshold, low = 70, 40
		}
		if extra.five && a.Mana >= threshold {
			return cast(6)
		}
		if a.Mana >= low && a.Mana <= 49 {
			for _, s := range swaps {
				if s.fiveSkulls {
					return cast(6)
				}
			}
		}
		if spendPetard && a.Mana >= 80 {
			left := a.Mana - c.cost(6) - c.cost(4)
			if frozen && left >= 0 || !frozen && (available[2] && left >= c.cost(2) || available[3] && left >= c.cost(3)) {
				return cast(6)
			}
		}
	}
	if finisher {
		if petard < opp.HP {
			planSwap()
		} else {
			d.KillPlan = ""
		}
		return cast(4)
	}
	if available[4] && a.Mana > 50 && opp.shieldStacks() < 2 {
		d.KillPlan = ""
		return cast(4)
	}
	if extra.score != nil {
		return pick(extra)
	}
	best := areas(damage, better, false)
	if spendPetard {
		action := spell(4, -1, -1)
		if score := botScore(in, action, p.YMin, random); score != nil && better(score, best.score) {
			best = candidate{action: action, score: score}
		}
	}
	for _, s := range swaps {
		if better(s.score, best.score) {
			best = s
		}
	}
	return pick(best)
}
