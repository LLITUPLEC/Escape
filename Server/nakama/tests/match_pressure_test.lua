-- Real combat sampling and admission calls with a deterministic node cache.
package.path="Server/nakama/modules/?.lua;"..package.path
local now,cache,statements=1000,{},{}
local nk={
  time=function() return now end,
  localcache_put=function(k,v,ttl) cache[k]={value=v,expires=ttl and now+ttl*1000} end,
  localcache_get=function(k)
    local e=cache[k]
    if e and (not e.expires or e.expires>now) then return e.value end
  end,
  sql_query=function(q,args)
    statements[#statements+1]={q=q,budget=args[5]}
    return {{state="near",granted=false}}
  end,
  uuid_v4=function() return "fixture-room" end,
  json_encode=function() return "[]" end
}
package.loaded.nakama=nk
local capacity=require("duel_match_capacity")
nk.sql_exec=function() end
assert(not pcall(capacity.bootstrap,{node="escape",env={ESCAPE_MATCH_CAPACITY="65",ESCAPE_LOCAL_CAPACITY_BENCH="1"}}))
assert(not pcall(capacity.bootstrap,{node="escape-test",env={ESCAPE_MATCH_CAPACITY="65"}}))
assert(not pcall(capacity.bootstrap,{node="escape-test",env={ESCAPE_MATCH_CAPACITY="251",ESCAPE_LOCAL_CAPACITY_BENCH="1"}}))
capacity.bootstrap({node="escape-test",env={ESCAPE_MATCH_CAPACITY="250",ESCAPE_LOCAL_CAPACITY_BENCH="1"}})
assert(nk.localcache_get("escape:capacity:budget")==250)
print("PASS only the explicitly enabled disposable node may use a 250-room test budget")
local room={started=true,presences={human={}}}
local function setup()
  now,cache,statements=1000,{},{}
  room={started=true,presences={human={}}}
  nk.localcache_put("escape:capacity:probe",true)
  nk.localcache_put("escape:capacity:node","fixture")
  nk.localcache_put("escape:capacity:budget",16)
end
local function sample(ms) now=now+ms;capacity.observe_tick(room) end
local function budget()
  capacity.take("guest","mine","attempt")
  return statements[#statements].budget
end
setup()
sample(5000);sample(1000);sample(165);sample(1000)
assert(#statements==0 and budget()==16)
sample(1000)
assert(budget()==0)
capacity.claim("classic",{"guest","second"})
assert(statements[#statements].budget==-16)
now=now+4999
assert(budget()==0)
now=now+1
assert(budget()==16)
capacity.claim("classic",{"guest","second"})
assert(statements[#statements].budget==16)
print("PASS consecutive delayed ticks pause new allocation for five seconds and resume without an operator")

setup()
sample(0);sample(2001)
assert(#statements==0 and budget()==0)
sample(4500)
now=now+1000
assert(budget()==0)
now=now+4001
assert(budget()==16)
print("PASS a single severe stall signals overload and a second stall renews its TTL without SQL in the match")

setup()
sample(0)
room.presences={};sample(4000)
room.presences={human={}};sample(5000)
room.ended=true;sample(4000)
room.ended=false;room._prestart_cancel=true;sample(5000)
room._prestart_cancel=false;room.started=false;sample(5000)
room.started=true;sample(5000)
assert(#statements==0 and budget()==16)
nk.localcache_put=nil;sample(4000)
assert(#statements==1 and budget()==16)
print("PASS first, unstarted, empty and terminal matches and runtimes without cache never signal pressure")
