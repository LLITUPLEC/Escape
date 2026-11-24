package classic

type botMoveScore struct {
	Extra                            bool
	Damage, Red, Yellow, Green, Ankh int
	ManaValue, ManaAfter             int
}

type botForecast struct {
	firstRow int
	score    botMoveScore
}

func (f *botForecast) refill(b *board, random Random) {
	b.compact(f.firstRow)
	for i := f.firstRow * width; i < len(b); i++ {
		if b[i] == 0 {
			b[i] = 1 + random.IntN(5)
		}
	}
}

func botScore(in Input, action Action, ymin int, random Random) *botMoveScore {
	// Resource costs use the actual arena/mine affix. The forecast sees only
	// the PvP aura and the boss's identity, matching the bot's information.
	if in.Bot == nil || in.Combat == nil {
		return nil
	}
	if action.Kind >= 2 && action.Kind <= 6 {
		payment := combatTurn{rules: in.Rules, affix: in.Affix}
		in.Actor.Mana = max(0, in.Actor.Mana-payment.cost(action.Kind))
		if action.Kind == 5 {
			in.Actor.shield(in.Rules)
		}
	}
	mode := *in.Combat
	mode.ChargeAbility = false
	mode.PVE, mode.Pro, mode.ActorIsBot = mode.GlobalBoss, false, mode.GlobalBoss
	in.Action, in.Affix, in.Combat = action, in.Bot.Aura, &mode
	in.Bot, in.BossTurn, in.Turn = nil, nil, nil
	forecast := botForecast{firstRow: max(0, min(height-1, ymin))}
	res, err := resolveAction(in, random, false, &forecast)
	if err != nil || !res.OK {
		return nil
	}
	s := &forecast.score
	s.Extra, s.Damage = res.Extra, max(0, in.Opponent.HP-res.Opponent.HP)
	s.ManaValue = s.Red*in.Rules.GemMana[0] + s.Yellow*in.Rules.GemMana[1] + s.Green*in.Rules.GemMana[2]
	s.ManaAfter = max(0, res.Actor.Mana)
	return s
}
