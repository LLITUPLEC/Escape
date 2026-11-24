package classic

import (
	"errors"
	"math"
)

// These steps resolve independent, server-owned parts of a turn. A boss
// preparation and a scream have separate durable action sequences.
type ModeStep struct {
	Pass *TurnPass        `json:"pass,omitempty"`
	Mine *MinePreparation `json:"mine,omitempty"`
	Boss *BossPreparation `json:"boss,omitempty"`
}

type ModeStepResult struct {
	Pass *PassResult   `json:"pass,omitempty"`
	Mine *MinePrepared `json:"mine,omitempty"`
	Boss *BossPrepared `json:"boss,omitempty"`
}

func ResolveModeStep(step ModeStep) (Result, error) {
	out := &ModeStepResult{}
	switch {
	case step.Pass != nil:
		out.Pass = resolvePass(*step.Pass)
	case step.Mine != nil:
		prepared, err := prepareMine(*step.Mine)
		if err != nil {
			return Result{}, err
		}
		out.Mine = &prepared
	case step.Boss != nil:
		prepared := prepareBoss(*step.Boss)
		out.Boss = &prepared
	default:
		return Result{}, errors.New("missing combat mode step")
	}
	return Result{OK: true, ModeStep: out}, nil
}

type RaceGoal struct {
	Goal           int  `json:"goal"`
	ActorFirst     bool `json:"actorFirst"`
	HasLast        bool `json:"hasLast"`
	ActorLast      bool `json:"actorLast"`
	ThresholdActor bool `json:"thresholdActor"`
}

type RacePass struct {
	Goal         RaceGoal `json:"goal"`
	ActorMana    int      `json:"actorMana"`
	OpponentMana int      `json:"opponentMana"`
}

func DecideRace(goal RaceGoal, actorMana, opponentMana int, keep, extra, passed bool) string {
	if goal.ActorLast && (passed || (!keep && !extra)) {
		if actorMana < goal.Goal {
			if goal.ThresholdActor {
				return "actor"
			}
			return "opponent"
		}
		switch {
		case actorMana > opponentMana:
			return "actor"
		case actorMana < opponentMana:
			return "opponent"
		default:
			return "draw"
		}
	}
	if !passed && !goal.HasLast && actorMana >= goal.Goal {
		if goal.ActorFirst {
			return "last"
		}
		return "actor"
	}
	return "continue"
}

type MinePreparation struct {
	Ability      string  `json:"ability"`
	Round        int     `json:"round"`
	CheckedRound int     `json:"checkedRound"`
	Cost         int     `json:"cost"`
	Mana         int     `json:"mana"`
	Damage       float64 `json:"damage"`
	InitialArmor float64 `json:"initialArmor"`
	Armor        float64 `json:"armor"`
	Casts        int     `json:"casts"`
}

type MinePrepared struct {
	CheckedRound int     `json:"checkedRound"`
	Casts        int     `json:"casts"`
	Mana         int     `json:"mana"`
	Damage       float64 `json:"damage"`
	Armor        float64 `json:"armor"`
	Triggered    bool    `json:"triggered"`
}

func prepareMine(in MinePreparation) (MinePrepared, error) {
	out := MinePrepared{CheckedRound: in.CheckedRound, Casts: in.Casts, Mana: in.Mana, Damage: in.Damage, Armor: in.Armor}
	if in.Round <= 0 || in.CheckedRound == in.Round {
		return out, nil
	}
	out.CheckedRound = in.Round
	if in.Mana < in.Cost {
		return out, nil
	}
	switch in.Ability {
	case "sticky_wrath":
		out.Mana -= in.Cost
		out.Damage = math.Ceil(in.Damage * 110 / 100)
		out.Triggered = true
	case "quiet_corrosion":
		if in.Casts < 10 && in.InitialArmor > 0 {
			out.Casts++
			out.Armor = math.Floor(in.InitialArmor*float64(10-out.Casts)/10 + 0.5)
			out.Triggered = true
		}
	default:
		return out, errors.New("unknown mine preparation")
	}
	return out, nil
}

type BossTurnState struct {
	ActorIsBoss       bool   `json:"actorIsBoss"`
	PlayerTurns       int    `json:"playerTurns"`
	MaxTurns          int    `json:"maxTurns"`
	BossPrepared      bool   `json:"bossPrepared"`
	ActorShields      [3]int `json:"actorShields"`
	OpponentCooldowns []int  `json:"opponentCooldowns"`
}

type BossFinish struct {
	Reason            string `json:"reason,omitempty"`
	PlayerTurns       int    `json:"playerTurns"`
	Prepared          bool   `json:"prepared"`
	SwitchTurn        bool   `json:"switchTurn"`
	ActorShields      [3]int `json:"actorShields"`
	OpponentCooldowns []int  `json:"opponentCooldowns,omitempty"`
}

func FinishBossTurn(in BossTurnState, heroHP float64, keep, extra bool) BossFinish {
	out := BossFinish{PlayerTurns: in.PlayerTurns, Prepared: in.BossPrepared}
	if heroHP <= 0 {
		out.Reason = "hero_defeated"
		return out
	}
	if keep {
		return out
	}
	if in.ActorIsBoss {
		out.Prepared = false
	} else {
		out.PlayerTurns++
		if out.PlayerTurns >= in.MaxTurns {
			out.Reason = "turn_limit"
		}
	}
	if !extra {
		out.SwitchTurn = true
		st := Stats{S1: in.ActorShields[0], S2: in.ActorShields[1], S3: in.ActorShields[2]}
		DecayShields(&st)
		out.ActorShields = [3]int{st.S1, st.S2, st.S3}
		out.OpponentCooldowns = EndCooldowns(in.OpponentCooldowns)
	}
	return out
}

type BossPreparation struct {
	Turn                    BossTurnState `json:"turn"`
	Pass                    bool          `json:"pass"`
	OwnTurn                 int           `json:"ownTurn"`
	NextScreamTurn          int           `json:"nextScreamTurn"`
	Damage                  float64       `json:"damage"`
	Crit                    float64       `json:"crit"`
	HeroHP                  float64       `json:"heroHP"`
	HeroInitialHP           float64       `json:"heroInitialHP"`
	BastionPercent          float64       `json:"bastionPercent"`
	AdaptationDamagePercent float64       `json:"adaptationDamagePercent"`
	AdaptationCritPercent   float64       `json:"adaptationCritPercent"`
	ScreamHPPercent         float64       `json:"screamHPPercent"`
	ScreamCooldown          int           `json:"screamCooldown"`
}

type BossPrepared struct {
	Kind           string      `json:"kind"`
	OwnTurn        int         `json:"ownTurn"`
	NextScreamTurn int         `json:"nextScreamTurn"`
	Damage         float64     `json:"damage"`
	Crit           float64     `json:"crit"`
	HeroHP         float64     `json:"heroHP"`
	ScreamDamage   float64     `json:"screamDamage"`
	Finish         *BossFinish `json:"finish,omitempty"`
}

func prepareBoss(in BossPreparation) BossPrepared {
	out := BossPrepared{Kind: "play", OwnTurn: in.OwnTurn, NextScreamTurn: in.NextScreamTurn,
		Damage: in.Damage, Crit: in.Crit, HeroHP: in.HeroHP}
	keep := false
	switch {
	case in.Turn.ActorIsBoss && !in.Pass && !in.Turn.BossPrepared:
		out.Kind = "adapt"
		out.OwnTurn++
		n := float64(out.OwnTurn)
		out.Damage = math.Min(1e6, in.Damage*(1+n*in.AdaptationDamagePercent/100))
		out.Crit = math.Min(1, in.Crit+n*in.AdaptationCritPercent/100)
		in.Turn.BossPrepared, keep = true, true
	case in.Turn.ActorIsBoss && !in.Pass && in.OwnTurn >= in.NextScreamTurn:
		out.Kind = "scream"
		raw := math.Ceil(math.Max(1, in.HeroInitialHP) * in.ScreamHPPercent / 100)
		out.ScreamDamage = raw - math.Floor(raw*in.BastionPercent/100+0.5)
		out.HeroHP = math.Max(0, in.HeroHP-out.ScreamDamage)
		out.NextScreamTurn = in.OwnTurn + in.ScreamCooldown
		keep = true
	case in.Pass || in.HeroHP <= 0:
		out.Kind = "pass"
	default:
		return out
	}
	finish := FinishBossTurn(in.Turn, out.HeroHP, keep, false)
	out.Finish = &finish
	return out
}
