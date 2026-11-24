package classic

// A pass has no board action. A mirrored tournament pass moves through both
// participants in one update so the bot gets no attack or mana gain.
type PassStats struct {
	Shields   [3]int `json:"shields"`
	Cooldowns [5]int `json:"cooldowns"`
}

type TurnPass struct {
	Timeout       bool      `json:"timeout"`
	PVP           bool      `json:"pvp"`
	Tournament    bool      `json:"tournament"`
	ActorIsPVEBot bool      `json:"actorIsPveBot"`
	NextIsPVEBot  bool      `json:"nextIsPveBot"`
	PriorMisses   int       `json:"priorMisses"`
	Race          *RacePass `json:"race,omitempty"`
	Actor         PassStats `json:"actor"`
	Opponent      PassStats `json:"opponent"`
}

type PassResult struct {
	Next         string      `json:"next"`
	RaceDecision string      `json:"raceDecision,omitempty"`
	Misses       *int        `json:"misses,omitempty"`
	ClearStreak  bool        `json:"clearStreak"`
	Switch       *TurnSwitch `json:"switch,omitempty"`
	Mirror       *TurnSwitch `json:"mirror,omitempty"`
}

func passSwitch(actor, opponent PassStats) *TurnSwitch {
	stats := Stats{S1: actor.Shields[0], S2: actor.Shields[1], S3: actor.Shields[2]}
	DecayShields(&stats)
	return &TurnSwitch{Shields: [3]int{stats.S1, stats.S2, stats.S3}, Cooldowns: EndCooldowns(opponent.Cooldowns[:])}
}

func resolvePass(in TurnPass) *PassResult {
	if race := in.Race; race != nil {
		decision := DecideRace(race.Goal, race.ActorMana, race.OpponentMana, false, false, true)
		if decision != "continue" {
			return &PassResult{Next: "race", RaceDecision: decision}
		}
	}
	result := &PassResult{Next: "switch", ClearStreak: in.Timeout}
	if in.Timeout && in.Race == nil && (in.PVP || in.Tournament) && !in.ActorIsPVEBot {
		misses := in.PriorMisses + 1
		result.Misses = &misses
		if misses >= 2 {
			result.Next = "forfeit"
			return result
		}
		if in.NextIsPVEBot {
			result.Mirror = passSwitch(in.Opponent, in.Actor)
		}
	}
	result.Switch = passSwitch(in.Actor, in.Opponent)
	return result
}
