package classic

import "math"

// TurnInput contains room-owned facts that don't belong to a player's profile.
// The resolver plans the transition on the same snapshot and random stream as the move.
type TurnInput struct {
	PVE           bool      `json:"pve"`
	BotActing     bool      `json:"botActing"`
	BotTurns      int       `json:"botTurns"`
	InitialHP     int       `json:"initialHp"`
	AcidFraction  float64   `json:"acidFraction"`
	RegenFraction float64   `json:"regenFraction"`
	OpponentCDs   []int     `json:"opponentCDs"`
	RaceGoal      *RaceGoal `json:"raceGoal,omitempty"`
}

type TurnSwitch struct {
	Shields   [3]int `json:"shields"`
	Cooldowns []int  `json:"cooldowns"`
}

type TurnResult struct {
	Next         string      `json:"next"` // keep, extra, switch, or ended
	Winner       string      `json:"winner,omitempty"`
	RaceDecision string      `json:"raceDecision,omitempty"`
	ActorHP      int         `json:"actorHp"`
	ActorArmor   *int        `json:"actorArmor,omitempty"`
	BotTurns     *int        `json:"botTurns,omitempty"`
	Switch       *TurnSwitch `json:"switch,omitempty"`
	Board        []int       `json:"board,omitempty"`
}

func DecayShields(actor *Stats) {
	for _, turns := range []*int{&actor.S1, &actor.S2, &actor.S3} {
		if *turns > 0 {
			*turns--
		}
	}
	actor.Fury = false
	actor.FuryBonus = 0
}

func EndCooldowns(cooldowns []int) []int {
	next := append([]int(nil), cooldowns...)
	for i, turns := range next {
		if turns > 0 {
			next[i]--
		}
	}
	return next
}

func fractionOfHP(hp int, fraction float64) int {
	if fraction <= 0 {
		return 0
	}
	return max(1, int(math.Floor(float64(max(1, hp))*fraction+0.5)))
}

func planTurn(in Input, result *Result, r Random) {
	t := in.Turn
	actor := result.Actor
	end := &TurnResult{ActorHP: actor.HP}
	result.Turn = end
	if t.PVE && !result.Keep {
		switch in.Affix {
		case "acid":
			loss := fractionOfHP(t.InitialHP, t.AcidFraction)
			end.ActorHP = max(0, actor.HP-loss+actor.blockRelic(loss))
		case "regeneration":
			if t.BotActing {
				end.ActorHP = min(actor.MaxHP, actor.HP+fractionOfHP(actor.MaxHP, t.RegenFraction))
			}
		case "stone_skin":
			if t.BotActing && !result.Extra {
				n := t.BotTurns + 1
				end.BotTurns = &n
				if n%3 == 0 {
					armor := max(0, actor.BaseArmor) + 15
					end.ActorArmor = &armor
				}
			}
		}
	}
	if t.RaceGoal != nil {
		end.RaceDecision = DecideRace(*t.RaceGoal, actor.Mana, result.Opponent.Mana, result.Keep, result.Extra, false)
	}
	switch {
	case end.RaceDecision == "last":
		end.Next = "switch"
	case end.RaceDecision == "actor" || end.RaceDecision == "opponent" || end.RaceDecision == "draw":
		end.Next, end.Winner = "ended", end.RaceDecision
	case end.ActorHP <= 0 || result.Opponent.HP <= 0:
		end.Next, end.Winner = "ended", "opponent"
		if end.ActorHP > 0 {
			end.Winner = "actor"
		}
	case result.Keep:
		end.Next = "keep"
	case result.Extra:
		end.Next = "extra"
	default:
		end.Next = "switch"
	}
	if end.Next == "switch" {
		DecayShields(&actor)
		end.Switch = &TurnSwitch{Shields: [3]int{actor.S1, actor.S2, actor.S3}, Cooldowns: EndCooldowns(t.OpponentCDs)}
		if end.RaceDecision != "last" && t.PVE && t.BotActing && in.Affix == "instability" {
			var b board
			copy(b[:], result.Board)
			b.regenerateVisible(r)
			b.shuffle(r)
			end.Board = b[:]
		}
	}
}
