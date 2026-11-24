// Package classic resolves authoritative Match-3 combat from a room snapshot.
package classic

import (
	"errors"
	"escape.local/nakama-classic/internal/perfclock"
	"math"
)

type Action struct {
	Kind  int `json:"actionType"`
	FromX int `json:"fromX"`
	FromY int `json:"fromY"`
	ToX   int `json:"toX"`
	ToY   int `json:"toY"`
	CX    int `json:"cx"`
	CY    int `json:"cy"`
}

type Stats struct {
	HP          int      `json:"hp"`
	Mana        int      `json:"mana"`
	MaxHP       int      `json:"max_hp"`
	BaseDamage  float64  `json:"base_damage,omitempty"`
	BaseCrit    float64  `json:"base_crit,omitempty"`
	BaseArmor   int      `json:"base_armor,omitempty"`
	S1          int      `json:"shield_t1"`
	S2          int      `json:"shield_t2"`
	S3          int      `json:"shield_t3"`
	Fury        bool     `json:"fury_active"`
	FuryBonus   int      `json:"fury_bomb_bonus"`
	BaseHeal    float64  `json:"base_heal,omitempty"`
	PetardBank  int      `json:"race_petard_bank,omitempty"`
	Relic       *Relic   `json:"relic,omitempty"`
	DamageMult  *float64 `json:"consumable_damage_mult,omitempty"`
	ArmorMult   *float64 `json:"consumable_armor_mult,omitempty"`
	HealingMult *float64 `json:"consumable_healing_mult,omitempty"`
	HealingAdd  int      `json:"consumable_healing_add,omitempty"`
	CritAdd     float64  `json:"consumable_crit_add,omitempty"`
	Frenzy      *Frenzy  `json:"consumable_frenzy,omitempty"`
	CrossCD     int      `json:"cross_cd,omitempty"`
	SquareCD    int      `json:"square_cd,omitempty"`
	PetardCD    int      `json:"petard_cd,omitempty"`
	ShieldCD    int      `json:"shield_cd,omitempty"`
	FuryCD      int      `json:"fury_cd,omitempty"`
}

type Rules struct {
	GemMana        []int   `json:"GEM_MANA"`
	AbilityDamage  int     `json:"ABILITY_BASE_DAMAGE"`
	SkullDamage    int     `json:"SKULL_DAMAGE"`
	PetardDamage   int     `json:"PETARD_DAMAGE"`
	AnkhHeal       int     `json:"ANKH_HEAL"`
	FuryCrit       float64 `json:"FURY_CRIT_CHANCE"`
	ShieldMax      int     `json:"SHIELD_MAX_STACKS"`
	ShieldDuration int     `json:"SHIELD_DURATION_TURNS"`
	ShieldArmor    int     `json:"SHIELD_ARMOR_PER_STACK"`
	ShieldHealing  int     `json:"SHIELD_HEAL_PER_STACK"`
	RaceDrain      int     `json:"RACE_SKULL_MANA_DRAIN"`
	RaceAnkhBank   int     `json:"RACE_ANKH_PETARD_BANK"`
	RaceBankCap    int     `json:"RACE_PETARD_BANK_CAP"`
	RaceBonusEvery int     `json:"RACE_MANA_BONUS_EVERY_ACTIONS"`
	FrozenCost     int     `json:"FROZEN_ABILITY_COST_BONUS"`
	CrossCost      int     `json:"CROSS_ABILITY_COST"`
	SquareCost     int     `json:"SQUARE_ABILITY_COST"`
	PetardCost     int     `json:"PETARD_ABILITY_COST"`
	ShieldCost     int     `json:"SHIELD_ABILITY_COST"`
	FuryCost       int     `json:"FURY_ABILITY_COST"`
	CrossCooldown  int     `json:"CROSS_ABILITY_COOLDOWN"`
	SquareCooldown int     `json:"SQUARE_ABILITY_COOLDOWN"`
	PetardCooldown int     `json:"PETARD_ABILITY_COOLDOWN"`
	ShieldCooldown int     `json:"SHIELD_ABILITY_COOLDOWN"`
	FuryCooldown   int     `json:"FURY_ABILITY_COOLDOWN"`
}

type Input struct {
	Bot       *BotInput      `json:"bot,omitempty"`
	Combat    *CombatContext `json:"combat,omitempty"`
	ModeStep  *ModeStep      `json:"modeStep,omitempty"`
	BossTurn  *BossTurnState `json:"bossTurn,omitempty"`
	Turn      *TurnInput     `json:"turn,omitempty"`
	BoardOnly bool           `json:"boardOnly,omitempty"`
	Board     []int          `json:"board"`
	Queues    [][]int        `json:"queues"`
	Action    Action         `json:"action"`
	Actor     Stats          `json:"actor"`
	Opponent  Stats          `json:"opponent"`
	Affix     string         `json:"affix"`
	Rules     Rules          `json:"rules"`
}

// Each wave counts intersecting cells once, but distinct lines separately.
type Wave struct {
	Counts [5]int `json:"counts"`
	Fives  int    `json:"fives"`
	Sixes  int    `json:"sixes"`
}

type Frame struct {
	Phase int   `json:"phase"`
	Board []int `json:"board"`
}

type Damage struct {
	Dealt   int  `json:"dealt"`
	Blocked int  `json:"blocked"`
	Crit    bool `json:"crit"`
}

type OpponentUpdate struct {
	HP   int `json:"hp"`
	Mana int `json:"mana"`
}

type Result struct {
	Bot             *BotDecision    `json:"bot,omitempty"`
	CombatVersion   int             `json:"combatVersion,omitempty"`
	AbilityCooldown *int            `json:"abilityCooldown,omitempty"`
	ManaDrain       int             `json:"manaDrain"`
	BossDamageRaw   int             `json:"bossDamageRaw"`
	ModeStep        *ModeStepResult `json:"modeStep,omitempty"`
	BossFinish      *BossFinish     `json:"bossFinish,omitempty"`
	Turn            *TurnResult     `json:"turn,omitempty"`
	Waves           []Wave          `json:"waves,omitempty"`
	Engine          string          `json:"engine,omitempty"`
	NativeMS        float64         `json:"nativeMs"`
	ProfileEnabled  bool            `json:"profileEnabled"`
	OK              bool            `json:"ok"`
	Reason          string          `json:"reason,omitempty"`
	Extra           bool            `json:"extra"`
	Keep            bool            `json:"keep"`
	Frames          []Frame         `json:"frames"`
	Board           []int           `json:"board,omitempty"`
	Queues          [][]int         `json:"queues,omitempty"`
	Actor           Stats           `json:"actor"`
	Opponent        OpponentUpdate  `json:"opponent"`
	Crit            bool            `json:"crit"`
	Lines5          int             `json:"lines5"`
	Lines6          int             `json:"lines6"`
	StreakEligible  bool            `json:"streakEligible"`
	Shuffled        bool            `json:"shuffled"`
	Damage          *Damage         `json:"damage,omitempty"`
	CascadeMS       float64         `json:"cascadeMs"`
}

func (s Stats) shieldStacks() int {
	n := 0
	for _, v := range []int{s.S1, s.S2, s.S3} {
		if v > 0 {
			n++
		}
	}
	return n
}

func (s *Stats) shield(r Rules) {
	stacks := []*int{&s.S1, &s.S2, &s.S3}
	for i, t := range stacks {
		if i < r.ShieldMax && *t <= 0 {
			*t = r.ShieldDuration
			break
		}
	}
	for _, t := range stacks {
		if *t > 0 {
			*t = r.ShieldDuration
		}
	}
}

func (in Input) check() error {
	if len(in.Board) != width*height || (in.Bot == nil && len(in.Queues) != width) {
		return errors.New("incomplete board")
	}
	tilesOK := func(tiles []int) bool {
		for _, v := range tiles {
			if v < 1 || v > 5 {
				return false
			}
		}
		return true
	}
	if !tilesOK(in.Board) {
		return errors.New("invalid Classic board")
	}
	for _, q := range in.Queues {
		if len(q) != queueLength || !tilesOK(q) {
			return errors.New("invalid Classic spawn queue")
		}
	}
	if in.BoardOnly {
		if in.Action.Kind < 1 || in.Action.Kind > 3 {
			return errors.New("action does not change the field")
		}
		return nil
	}
	if len(in.Rules.GemMana) != 3 || in.Rules.ShieldMax < 1 || in.Rules.ShieldMax > 3 ||
		in.Rules.ShieldDuration < 1 || in.Actor.MaxHP < 1 || in.Opponent.MaxHP < 1 {
		return errors.New("incomplete Classic snapshot")
	}
	if in.Combat == nil {
		switch in.Affix {
		case "", "overload", "frozen", "scree", "bare_current", "mana_vampire":
		default:
			return errors.New("unsupported Classic affix")
		}
	} else if in.Combat.Race && (in.Combat.RaceMaxMana < 1 || in.Rules.RaceBonusEvery < 1) {
		return errors.New("incomplete race rules")
	}
	return nil
}

func Resolve(in Input, random Random, profile bool) (Result, error) {
	if in.ModeStep != nil {
		return ResolveModeStep(*in.ModeStep)
	}
	if err := in.check(); err != nil {
		return Result{}, err
	}
	if in.Bot != nil {
		return chooseBot(in, random)
	}
	return resolveAction(in, random, profile, nil)
}

// A forecast processes the same combat effects as a real action. It observes
// the bot's configured rows and predicts new tiles without reading the queues.
func resolveAction(in Input, random Random, profile bool, forecast *botForecast) (Result, error) {
	result := Result{Frames: []Frame{}}
	if in.Combat != nil {
		result.CombatVersion = 1
	}
	b := board(in.Board)
	combat := combatTurn{actor: in.Actor, opponent: in.Opponent, rules: in.Rules, affix: in.Affix, result: &result, forecast: forecast}
	if in.Combat != nil {
		combat.mode = *in.Combat
	}
	r := in.Rules
	a := in.Action
	var queues [][]int
	if forecast == nil {
		queues = make([][]int, width)
		for i, q := range in.Queues {
			queues[i] = append([]int(nil), q...)
		}
	}
	if combat.mode.ChargeAbility && a.Kind >= 2 && a.Kind <= 6 {
		if (a.Kind == 2 || a.Kind == 3) && !inside(a.CX, a.CY) {
			result.Reason = "out_of_bounds"
			return result, nil
		}
		if reason := combat.chargeAbility(a.Kind); reason != "" {
			result.Reason = reason
			return result, nil
		}
	}
	combat.manaBefore = combat.actor.Mana

	var initial lines
	var cells uint64
	switch a.Kind {
	case 1:
		if !inside(a.FromX, a.FromY) || !inside(a.ToX, a.ToY) ||
			math.Abs(float64(a.FromX-a.ToX))+math.Abs(float64(a.FromY-a.ToY)) != 1 {
			result.Reason = "invalid_swap"
			return result, nil
		}
		i, j := top+a.FromY*width+a.FromX, top+a.ToY*width+a.ToX
		b[i], b[j] = b[j], b[i]
		initial = b.matches()
		cells = initial.cells
		if cells == 0 {
			result.Reason = "invalid_swap"
			return result, nil
		}
	case 2, 3:
		if !inside(a.CX, a.CY) {
			result.Reason = "out_of_bounds"
			return result, nil
		}
		cells = abilityCells(a.Kind, a.CX, a.CY)
	case 4:
		if combat.mode.Race {
			combat.drainMana(min(r.RaceBankCap, combat.actor.PetardBank))
			combat.actor.PetardBank = 0
		} else {
			combat.damage(r.PetardDamage, random)
		}
		result.Keep = true
	case 5:
		combat.actor.shield(r)
		result.Keep = true
	case 6:
		combat.actor.Fury = true
		combat.actor.FuryBonus = 0
		for _, v := range b[top:] {
			if v == 4 {
				combat.actor.FuryBonus++
			}
		}
		result.Keep = true
	default:
		result.Reason = "unknown_action"
		return result, nil
	}
	if !result.Keep {
		var start perfclock.Stamp
		if profile {
			start = perfclock.Now()
		}
		frame := func(phase int) {
			if forecast == nil {
				result.Frames = append(result.Frames, Frame{phase, append([]int(nil), b[top:]...)})
			}
		}
		area := a.Kind == 2 || a.Kind == 3
		for {
			result.Lines5 += initial.fives
			result.Lines6 += initial.sixes
			var counts [5]int
			for i := top; i < len(b); i++ {
				if cells&(1<<i) == 0 {
					continue
				}
				counts[b[i]-1]++
				b[i] = 0
			}
			if in.BoardOnly {
				result.Waves = append(result.Waves, Wave{Counts: counts, Fives: initial.fives, Sixes: initial.sixes})
			} else {
				combat.applyWave(counts, area)
			}
			area = false
			frame(1)
			if forecast == nil {
				b.refill(queues, random)
			} else {
				forecast.refill(&b, random)
			}
			frame(2)
			initial = b.matches()
			cells = initial.cells
			if cells == 0 {
				break
			}
		}
		result.Shuffled = b.shuffle(random)
		if profile {
			result.CascadeMS = perfclock.SinceMillis(start)
		}
		if !in.BoardOnly {
			combat.finish(random)
		}
		result.StreakEligible = true
		result.Extra = result.Lines5 > 0
	}
	result.OK = true
	result.Board = b[:]
	result.Queues = queues
	result.Actor = combat.actor
	result.Opponent = OpponentUpdate{combat.opponent.HP, combat.opponent.Mana}
	if in.BossTurn != nil {
		heroHP := result.Actor.HP
		if in.BossTurn.ActorIsBoss {
			heroHP = result.Opponent.HP
		}
		finish := FinishBossTurn(*in.BossTurn, float64(heroHP), result.Keep, result.Extra)
		result.BossFinish = &finish
	} else if in.Turn != nil && in.Combat != nil {
		planTurn(in, &result, random)
	}
	return result, nil
}
