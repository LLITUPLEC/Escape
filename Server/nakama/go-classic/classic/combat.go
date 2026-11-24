package classic

import "math"

// CombatContext contains room-owned values at the start of the action. In
// particular Now is sampled by the room, so a replay uses the same buff window.
type CombatContext struct {
	Race              bool  `json:"race"`
	PVE               bool  `json:"pve"`
	Pro               bool  `json:"pro"`
	GlobalBoss        bool  `json:"globalBoss"`
	ActorIsBot        bool  `json:"actorIsBot"`
	RaceActions       int   `json:"raceActions"`
	RaceMaxMana       int   `json:"raceMaxMana"`
	RaceBombTurnBonus bool  `json:"raceBombTurnBonus"`
	Now               int64 `json:"now"`
	ChargeAbility     bool  `json:"chargeAbility"`
}

type Relic struct {
	Kind  string `json:"kind"`
	Power int    `json:"power"`
}

type Frenzy struct {
	StartedAt *int64        `json:"started_at"`
	EndsAt    int64         `json:"ends_at"`
	Effect    *FrenzyEffect `json:"effect,omitempty"`
}

type FrenzyEffect struct {
	Crit        *float64 `json:"crit"`
	Seconds     float64  `json:"seconds"`
	TurnSeconds float64  `json:"turn_seconds"`
}

func (f *Frenzy) crit(now int64) float64 {
	if f == nil || f.StartedAt == nil || now < *f.StartedAt || now >= f.EndsAt {
		return 0
	}
	e := f.Effect
	if e == nil || e.Crit == nil || *e.Crit < 0 || *e.Crit > 1 ||
		e.Seconds < 1 || e.Seconds > 604800 || math.Trunc(e.Seconds) != e.Seconds ||
		e.TurnSeconds < 1 || e.TurnSeconds > 300 || math.Trunc(e.TurnSeconds) != e.TurnSeconds {
		return 0.85 // legacy scrolls predate explicit effect snapshots
	}
	return *e.Crit
}

// Optional multipliers distinguish an unequipped effect (1) from an explicit 0.
func multiplier(value *float64) float64 {
	if value == nil {
		return 1
	}
	return *value
}

func (s Stats) armor(r Rules) int {
	base := max(0, s.BaseArmor) + s.shieldStacks()*r.ShieldArmor
	return max(0, int(math.Floor(float64(base)*multiplier(s.ArmorMult)+0.5)))
}

func (s Stats) blockRelic(remaining int) int {
	if s.Relic == nil || s.Relic.Kind != "bastion" || remaining <= 0 {
		return 0
	}
	return (remaining*s.Relic.Power + 50) / 100
}

type combatTurn struct {
	actor, opponent Stats
	mode            CombatContext
	rules           Rules
	affix           string
	result          *Result
	manaBefore      int
	flatDamage      int
	ankhs           int
	rageSkulls      int
	forecast        *botForecast
}

func (t *combatTurn) cost(kind int) int {
	if kind < 2 || kind > 6 {
		return 0
	}
	r := t.rules
	cost := [...]int{r.CrossCost, r.SquareCost, r.PetardCost, r.ShieldCost, r.FuryCost}[kind-2]
	if t.affix == "frozen" {
		cost += r.FrozenCost
	}
	return cost
}

func (t *combatTurn) chargeAbility(kind int) string {
	if t.mode.Race && kind >= 5 {
		return "ability_disabled"
	}
	a, r, index := &t.actor, t.rules, kind-2
	cost := t.cost(kind)
	if a.Mana < cost {
		return "not_enough_mana"
	}
	cd := [...]*int{&a.CrossCD, &a.SquareCD, &a.PetardCD, &a.ShieldCD, &a.FuryCD}[index]
	if *cd > 0 {
		return [...]string{"cross_on_cooldown", "square_on_cooldown", "petard_on_cooldown", "shield_on_cooldown", "fury_on_cooldown"}[index]
	}
	a.Mana -= cost
	duration := [...]int{r.CrossCooldown, r.SquareCooldown, r.PetardCooldown, r.ShieldCooldown, r.FuryCooldown}[index]
	*cd = duration
	t.result.AbilityCooldown = &duration
	return ""
}

func (t *combatTurn) maxMana() int {
	if t.mode.Race {
		return t.mode.RaceMaxMana
	}
	return 100
}

func (t *combatTurn) raceBonus() int {
	if !t.mode.Race {
		return 0
	}
	actions := max(0, t.mode.RaceActions)
	if t.forecast == nil {
		actions++
	}
	return actions / t.rules.RaceBonusEvery
}

func (t *combatTurn) gemMana(base int) int {
	if base <= 0 {
		return 0
	}
	switch t.affix {
	case "bare_current":
		if !t.mode.Race {
			return 0
		}
		base = max(1, base/2)
	case "overload":
		base = 1
	}
	return base + t.raceBonus()
}

func (t *combatTurn) drainMana(amount int) {
	before := max(0, t.opponent.Mana)
	t.opponent.Mana = max(0, before-max(0, amount))
	t.result.ManaDrain += before - t.opponent.Mana
}

func (t *combatTurn) applyWave(counts [5]int, area bool) {
	if t.forecast != nil {
		s := &t.forecast.score
		s.Red += counts[0]
		s.Yellow += counts[1]
		s.Green += counts[2]
		s.Ankh += counts[4]
	}
	for i, count := range counts[:3] {
		if gain := count * t.gemMana(t.rules.GemMana[i]); gain > 0 {
			t.actor.Mana = min(t.maxMana(), t.actor.Mana+gain)
		}
	}
	skulls, ankhs := counts[3], counts[4]
	if t.affix == "monster_rage" && t.mode.ActorIsBot && !(t.mode.Race && area) {
		t.rageSkulls += skulls
	}
	if t.mode.Race {
		drain := t.rules.RaceDrain
		if t.affix == "bare_current" {
			drain *= 2
		}
		if t.mode.RaceBombTurnBonus {
			drain += t.raceBonus()
		}
		// Normal matches drain before vampire ankhs; area spells accumulate
		// skulls and drain after the last ankh. This matters at the mana cap.
		if !area && skulls > 0 {
			t.drainMana(drain * skulls)
		}
		if ankhs > 0 {
			t.actor.PetardBank = min(t.rules.RaceBankCap, max(0, t.actor.PetardBank)+ankhs*t.rules.RaceAnkhBank)
		}
		if t.affix == "mana_vampire" && ankhs > 0 {
			t.opponent.Mana = min(t.maxMana(), t.opponent.Mana+2*ankhs)
		}
		if area && skulls > 0 {
			t.drainMana(drain * skulls)
		}
		return
	}
	if area {
		t.flatDamage += t.rules.AbilityDamage
	}
	if t.affix == "energy_block" && skulls > 0 {
		t.actor.BaseDamage = max(0, t.actor.BaseDamage) + float64(5*skulls)
	} else {
		t.flatDamage += t.rules.SkullDamage * skulls
	}
	t.ankhs += ankhs
	if t.affix == "mana_vampire" && ankhs > 0 {
		t.opponent.Mana = min(t.maxMana(), t.opponent.Mana+2*ankhs)
	}
}

func (s Stats) scaledDamage(raw float64) int {
	return max(0, int(math.Floor(raw*multiplier(s.DamageMult)+0.5)))
}

// Estimates for the bot's petard/finisher strategy ignore crits and relic
// mitigation, as distinct from a simulated hit used to compare swaps.
func estimateHit(base int, attacker Stats, fury int, target Stats, rules Rules) int {
	raw := float64(max(0, base)+max(0, fury)) + max(0, attacker.BaseDamage)
	return max(0, attacker.scaledDamage(raw)-target.armor(rules))
}

func (t *combatTurn) damage(base int, random Random) {
	actor, opponent := t.actor, &t.opponent
	raw := float64(max(0, base)) + max(0, actor.BaseDamage)
	chance := actor.BaseCrit + actor.CritAdd + actor.Frenzy.crit(t.mode.Now)
	if actor.Fury {
		raw += float64(max(0, actor.FuryBonus))
		chance += t.rules.FuryCrit
	}
	crit := chance > 0 && random.Float64() < min(1.0, chance)
	if crit {
		raw *= 2
	}
	if t.affix == "bare_current" {
		raw *= 2
	}
	hit := actor.scaledDamage(raw)
	blocked := min(hit, opponent.armor(t.rules))
	blocked += opponent.blockRelic(hit - blocked)
	reduced := hit - blocked
	if t.mode.GlobalBoss && !t.mode.ActorIsBot {
		t.result.BossDamageRaw += reduced
	}
	before := opponent.HP
	opponent.HP = max(0, before-reduced)
	t.result.Crit = crit
	t.result.Damage = &Damage{Dealt: before - opponent.HP, Blocked: blocked, Crit: crit}
}

func (t *combatTurn) finish(random Random) {
	a := &t.actor
	if a.Relic != nil && a.Relic.Kind == "capacitor" && a.Mana > t.manaBefore {
		a.Mana = min(t.maxMana(), a.Mana+a.Relic.Power)
	}
	if t.ankhs > 0 && !(t.mode.GlobalBoss && t.mode.ActorIsBot) {
		flat := float64(t.ankhs*t.rules.AnkhHeal + a.shieldStacks()*t.rules.ShieldHealing + a.HealingAdd)
		if t.mode.PVE || t.mode.Pro {
			flat += max(0, a.BaseHeal)
		}
		healing := max(0, int(math.Floor(flat*multiplier(a.HealingMult))))
		if a.Relic != nil && a.Relic.Kind == "echo" {
			healing = (healing*(100+a.Relic.Power) + 50) / 100
		}
		a.HP = min(a.MaxHP, a.HP+healing)
	}
	if t.flatDamage > 0 {
		t.damage(t.flatDamage, random)
	}
	if t.rageSkulls > 0 {
		a.BaseDamage = max(0, a.BaseDamage) + float64(3*t.rageSkulls)
	}
}
