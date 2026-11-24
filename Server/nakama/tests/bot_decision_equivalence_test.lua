local E=dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local cfg=E.CFG
local function seeded(seed)
  local n=seed
  math.random=function(low,high)
    n=(n*48271)%2147483647
    local value=(n-1)/2147483646
    if not low then return value end
    if not high then high=low;low=1 end
    return low+math.floor(value*(high-low+1))
  end
  return function()return n end
end
-- Numeric fields and frame boards are sufficient to reproduce the decision,
-- resolution, animation sequence and next random value on any Lua platform.
local function sample(seed,mana)
  local current=seeded(seed)
  local s=E.init_state({max_hp=192,base_armor=3},{max_hp=187,base_damage=12,base_crit=.19})
  s.global_boss=nil
  local bot=s.bot_user_id
  s.stats[bot].mana=mana
  local action=assert(E.choose(s,bot,"hero"))
  local after_choice=current()
  local ok,_,extra,keep,frames=E.resolve(s,action,bot,"hero")
  assert(ok)
  local checksum=0
  local function feed(v)checksum=(checksum*131+v)%2147483647 end
  for _,v in ipairs(s.board) do feed(v) end
  for _,frame in ipairs(frames) do
    feed(frame.phase)
    for _,v in ipairs(frame.board) do feed(v) end
  end
  return table.concat({action.actionType,action.fromX or -1,action.fromY or -1,action.toX or -1,action.toY or -1,
    action.cx or -1,action.cy or -1,after_choice,s.stats.hero.hp,s.stats[bot].mana,#frames,
    extra and 1 or 0,keep and 1 or 0,checksum,current()},",")
end
local golden={
 {120,0,"1,3,4,4,4,-1,-1,1632546859,192,20,2,0,0,506563360,1945937079"},
 {229,30,"3,-1,-1,-1,-1,3,3,1146825923,175,37,2,0,0,1330201588,662554845"},
 {998,70,"4,-1,-1,-1,-1,-1,-1,573511431,168,70,0,0,1,1988423841,758592324"},
 {1767,100,"6,-1,-1,-1,-1,-1,-1,413456580,192,100,0,0,1,470640216,413456580"},
}
for _,case in ipairs(golden) do
  assert(sample(case[1],case[2])==case[3],"decision, RNG consumption or real animation changed")
end
print("PASS four pre-optimization bot decisions, resulting boards, animations, stats and RNG positions reproduced")

local function all_reference(board)
  local list={}
  local function consider(x,y,nx,ny)
    local i=(y+cfg.ACTIVE_Y_MIN)*cfg.SIZE+x+1
    local j=(ny+cfg.ACTIVE_Y_MIN)*cfg.SIZE+nx+1
    board[i],board[j]=board[j],board[i]
    if #E.Runtime.find_matches(board)>0 then list[#list+1]=table.concat({x,y,nx,ny},",") end
    board[i],board[j]=board[j],board[i]
  end
  for y=0,cfg.ACTIVE_ROWS-1 do for x=0,cfg.SIZE-1 do
    if x+1<cfg.SIZE then consider(x,y,x+1,y) end
    if y+1<cfg.ACTIVE_ROWS then consider(x,y,x,y+1) end
  end end
  return list
end
seeded(7783)
for i=1,150 do
  local board=E.new_board()
  if i%3==0 then for j=1,#board do board[j]=math.random(0,5) end end
  if i==1 then for j=1,#board do board[j]=j end end
  local original=table.concat(board,",")
  local expect,actual=all_reference(board),{}
  for _,a in ipairs(E.Runtime.enumerate_valid_swaps(board)) do
    actual[#actual+1]=table.concat({a.fromX,a.fromY,a.toX,a.toY},",")
  end
  assert(table.concat(expect,";")==table.concat(actual,";"))
  assert(E.Runtime.enumerate_valid_swaps(board,true)==(#expect>0))
  assert(table.concat(board,",")==original)
end
print("PASS all legal swaps in original order across 150 stable, pre-matched, empty-tile and dead boards")

local s=E.init_state({max_hp=150},{max_hp=150})
s.global_boss=nil
local original=table.concat(s.board,",")
for _,action in ipairs({{actionType=1,fromX=.5,fromY=2,toX=1.5,toY=2},{actionType=2,cx=1.5,cy=3}}) do
  local ok,why=E.validate(s,"hero",action,0)
  assert(not ok and why=="out_of_bounds" and table.concat(s.board,",")==original)
end
print("PASS invalid fractional swaps and ability centres reject before board changes")
