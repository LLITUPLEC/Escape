// Observe the public BoardSync already decoded by the stock load client.
export function checkHealth(expected) {
  const rooms = new Map(), members = new Set();
  let classicBoards = 0, mineBoards = 0, damaged = 0, mismatches = 0;
  return {
    observe(s, data) {
      if (s.role === 'mine') {
        mineBoards++;
        if (data.aMaxHp === expected || data.bMaxHp === expected) mismatches++;
        return;
      }
      classicBoards++;
      if (s.rules !== 'classic' || !s.mid || data.aMaxHp !== expected || data.bMaxHp !== expected ||
          !Number.isInteger(data.aHp) || !Number.isInteger(data.bHp) ||
          data.aHp < 0 || data.bHp < 0 || data.aHp > expected || data.bHp > expected) {
        mismatches++;
        return;
      }
      let room = rooms.get(s.mid);
      if (!room) {
        room = {receivers: new Set()};
        rooms.set(s.mid, room);
      }
      room.receivers.add(s.uid);
      members.add(s.uid);
      const at = data.serverNowUnixMs;
      if (data.actionType === 0 && data.roundNumber === 1 && data.aHp === expected && data.bHp === expected &&
          data.activeUserId && (!room.start || at < room.start.at))
        room.start = {at, actor: data.activeUserId};
      if (data.actionType === 1 && data.actionActorUserId) {
        if (!room.swap || at < room.swap.at) room.swap = {at, actor: data.actionActorUserId};
        if (data.aHp < expected || data.bHp < expected) {
          damaged++;
          if (!room.hit || at < room.hit.at)
            room.hit = {at, attacker: data.actionActorUserId, aHp: data.aHp, bHp: data.bHp};
        }
      }
    },
    summary() {
      const first = {starterA: 0, starterB: 0, knownStarterAndSwap: 0, firstSwapByStarter: 0,
        firstDamageToA: 0, firstDamageToB: 0, firstDamageByOpponent: 0, firstDamageToStarter: 0,
        ambiguousFirstDamage: 0, alreadyInjuredOnJoin: 0, roomsWithBothReceivers: 0};
      let starts = 0;
      for (const room of rooms.values()) {
        if (room.start) starts++;
        if (room.receivers.size !== 2) continue;
        first.roomsWithBothReceivers++;
        // The authoritative Classic handler orders seats A and B by participant UUID.
        const [a,b] = [...room.receivers].sort();
        if (!room.start || ![a,b].includes(room.start.actor)) continue;
        if (room.start.actor === a) first.starterA++; else first.starterB++;
        if (room.swap && room.swap.at >= room.start.at) {
          first.knownStarterAndSwap++;
          if (room.swap.actor === room.start.actor) first.firstSwapByStarter++;
        }
        if (!room.hit) continue;
        if (room.hit.at < room.start.at) { first.alreadyInjuredOnJoin++; continue; }
        const hitA = room.hit.aHp < expected, hitB = room.hit.bHp < expected;
        if (hitA === hitB) { first.ambiguousFirstDamage++; continue; }
        if (hitA) first.firstDamageToA++; else first.firstDamageToB++;
        if (room.hit.attacker === (hitA ? b : a)) first.firstDamageByOpponent++;
        if (room.start.actor === (hitA ? a : b)) first.firstDamageToStarter++;
      }
      return {expected, classicBoards, mineBoards, mismatches, boardsShowingDamage: damaged,
        rooms: rooms.size, roomsSeenAtFullStart: starts, players: members.size, first};
    }
  };
}
