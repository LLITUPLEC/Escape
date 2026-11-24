#!/usr/bin/env python3
"""Publish verified static files for the existing Aura dashboard.

Default is preflight for the original three-file login hotfix.
Prepare the four-file schedule update locally with --prepare-schedule BUNDLE
and --baseline-json FILE containing the four independently verified live hashes.
In the uploaded private bundle, use --schedule --expected-manifest-sha256 HASH
to preflight. Add --apply to back up and replace the selected files, check HTTPS,
and restore the previous bytes if verification fails.
"""
import argparse
from datetime import datetime,timezone
import hashlib,json,os,re,stat,sys,uuid
from pathlib import Path
from urllib.request import Request,build_opener,HTTPRedirectHandler

ROOT=Path('/opt/escape')
ASSETS=frozenset({'index.html','aura.css','aura-model.js','aura-page.js'})
CHANGED=frozenset({'index.html','aura-model.js','aura-page.js'})
SCRIPT='install_aura_static_hotfix.py'
TARGET=ROOT/'admin/aura'
BASE='https://console.prokrust-play.ru/escape-admin/aura/'
HEX=re.compile(r'[0-9a-f]{64}\Z')
SCHEDULE_PREFIX='aura-schedule'
LEGACY_PREFIX='aura-login-fix0314'
class HotfixError(Exception):pass
def digest(data):return hashlib.sha256(data).hexdigest()
def permissions(path):return path.stat().st_mode&0o777
def regular(path):
 if path.is_symlink()or not path.is_file()or path.resolve()!=path or ROOT not in path.parents:raise HotfixError('Unsafe or missing scoped file')
 return path
def identity():
 if TARGET.is_symlink()or not TARGET.is_dir()or TARGET.resolve()!=TARGET or permissions(TARGET)!=0o755:raise HotfixError('Existing public bind directory changed or is not0755')
 s=TARGET.stat();return(s.st_dev,s.st_ino)
def atomic(path,data,mode,*,schedule=False):
 if path.parent!=TARGET or path.name not in (ASSETS if schedule else CHANGED):raise HotfixError('Write outside the reviewed static assets')
 temp=TARGET/('.aura-hotfix-'+uuid.uuid4().hex)
 fd=os.open(temp,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
 try:
  if hasattr(os,'fchmod'):os.fchmod(fd,mode)
  else:os.chmod(temp,mode)
  with os.fdopen(fd,'wb')as out:out.write(data);out.flush();os.fsync(out.fileno())
  os.replace(temp,path)
 finally:
  if temp.exists():temp.unlink()
def write_new(path,value):
 fd=os.open(path,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
 with os.fdopen(fd,'w',encoding='utf-8')as out:json.dump(value,out,ensure_ascii=False,indent=2)
class NoRedirect(HTTPRedirectHandler):
 def redirect_request(self,*_):raise HotfixError('Unexpected public redirect')
def verify_public(expected):
 opener=build_opener(NoRedirect())
 for name in sorted(ASSETS):
  with opener.open(Request(BASE+(''if name=='index.html'else name),headers={'Accept-Encoding':'identity','Cache-Control':'no-cache'}),timeout=20)as response:
   if response.status!=200 or digest(response.read(1024*1024))!=expected[name]:raise HotfixError('Public asset SHA differs')
   if 'no-store'not in response.headers.get('Cache-Control','')or "script-src 'self'"not in response.headers.get('Content-Security-Policy',''):raise HotfixError('Existing private cache/CSP protection differs')
 return {'assets':4,'exactSha256':True,'privateNoStore':True,'csp':True}
def valid_hashes(values, names):
 return isinstance(values,dict) and values.keys()==names and all(isinstance(v,str) and HEX.fullmatch(v) for v in values.values())
def prepare_schedule(bundle, baseline):
 if not re.fullmatch(SCHEDULE_PREFIX+r'-[0-9a-f]{12}',bundle.name):
  raise HotfixError('Schedule bundle name must be aura-schedule-<12 lowercase hex digits>')
 before=json.loads(baseline.read_text(encoding='utf-8-sig'))
 if not valid_hashes(before,ASSETS):raise HotfixError('Baseline must pin exactly the four live asset SHA-256 hashes')
 source=Path(__file__).resolve()
 assets=source.parents[1]/'admin/aura'
 data={name:(assets/name).read_bytes() for name in ASSETS}
 data[SCRIPT]=source.read_bytes()
 bundle.mkdir(mode=0o700,exist_ok=False)
 for name,content in data.items():
  fd=os.open(bundle/name,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
  with os.fdopen(fd,'wb') as out:out.write(content)
 hashes={name:digest(content) for name,content in data.items()}
 manifest={'schema':2,'purpose':'schedule','bundleId':bundle.name,'baseAssets':before,
  'newAssets':{name:hashes[name] for name in ASSETS},'files':hashes}
 write_new(bundle/'manifest.json',manifest)
 print(json.dumps({'mode':'prepared','bundle':str(bundle),'manifestSha256':digest((bundle/'manifest.json').read_bytes())}))
def load(bundle,schedule=False,expected_manifest_sha256=None):
 prefix=SCHEDULE_PREFIX if schedule else LEGACY_PREFIX
 changed=ASSETS if schedule else CHANGED
 if ROOT.resolve()!=ROOT or bundle.parent!=ROOT or bundle.resolve()!=bundle or bundle.is_symlink()or not re.fullmatch(prefix+r'-[0-9a-f]{12}',bundle.name)or bundle.stat().st_mode&0o077:raise HotfixError('Use the exact private reviewed hotfix bundle')
 manifest=regular(bundle/'manifest.json').read_bytes()
 if schedule and digest(manifest)!=expected_manifest_sha256:raise HotfixError('Schedule manifest SHA-256 differs from the reviewed pin')
 m=json.loads(manifest)
 payload=set(changed)|{SCRIPT}
 expected_header={'schema':2,'purpose':'schedule'} if schedule else {'schema':1,'version':'0.3.14'}
 if not isinstance(m,dict) or any(m.get(k)!=v for k,v in expected_header.items()) or m.get('bundleId')!=bundle.name or not valid_hashes(m.get('files'),payload) or {p.name for p in bundle.iterdir()}!=payload|{'manifest.json'}:raise HotfixError('Unexpected hotfix bundle files')
 for name,sha in m['files'].items():
  if not isinstance(sha,str)or not HEX.fullmatch(sha)or digest(regular(bundle/name).read_bytes())!=sha:raise HotfixError('Hotfix payload hash mismatch')
 before,after=m.get('baseAssets',{}),m.get('newAssets',{})
 if not valid_hashes(before,ASSETS) or not valid_hashes(after,changed):raise HotfixError('Unexpected baseline or replacement hash map')
 if any(after[n]!=m['files'][n]for n in changed):raise HotfixError('Replacement map differs from sealed payload')
 return m,before,{**before,**after}
def live_matches(expected,original_inode=None):
 current=identity()
 if original_inode is not None and current!=original_inode:raise HotfixError('Existing bind directory inode changed; stop')
 for name,sha in expected.items():
  p=regular(TARGET/name)
  if permissions(p)!=0o644 or digest(p.read_bytes())!=sha:raise HotfixError('Published static baseline changed; rebase instead of overwriting')
 return current
def main():
 parser=argparse.ArgumentParser(description=__doc__)
 parser.add_argument('--apply',action='store_true')
 parser.add_argument('--schedule',action='store_true',help='use the four-file schedule bundle')
 parser.add_argument('--expected-manifest-sha256',help='reviewed SHA-256 for the private schedule manifest')
 parser.add_argument('--prepare-schedule',type=Path,metavar='BUNDLE',help='create a new schedule bundle from the repository')
 parser.add_argument('--baseline-json',type=Path,metavar='FILE',help='mapping of live asset name to SHA-256')
 args=parser.parse_args()
 if args.prepare_schedule is not None:
  if not args.baseline_json or args.apply or args.schedule or args.expected_manifest_sha256:
   parser.error('--prepare-schedule requires --baseline-json and is a standalone operation')
  prepare_schedule(args.prepare_schedule,args.baseline_json)
  return
 if args.baseline_json is not None:parser.error('--baseline-json is only used with --prepare-schedule')
 if args.schedule and not HEX.fullmatch(args.expected_manifest_sha256 or ''):
  parser.error('--schedule requires --expected-manifest-sha256')
 if not args.schedule and args.expected_manifest_sha256:
  parser.error('--expected-manifest-sha256 is only used with --schedule')
 os.umask(0o077);bundle=Path(__file__).absolute().parent
 if Path.cwd()!=bundle:raise HotfixError('Current directory must be the exact reviewed bundle')
 if args.schedule:
  changed=ASSETS
  replace_order=('aura-model.js','aura.css','aura-page.js','index.html')
  _,before,after=load(bundle,schedule=True,expected_manifest_sha256=args.expected_manifest_sha256)
 else:
  changed=CHANGED
  replace_order=sorted(CHANGED)
  _,before,after=load(bundle)
 def replace(path,data):
  if args.schedule:atomic(path,data,0o644,schedule=True)
  else:atomic(path,data,0o644)
 actual={name:digest(regular(TARGET/name).read_bytes())for name in ASSETS}
 if actual==after:
  live_matches(after);checks=verify_public(after);print(json.dumps({'mode':'already_applied','bundleId':bundle.name,'checks':checks,'auraStorageWrites':0,'serviceRestarts':0}));return
 original_inode=live_matches(before);verify_public(before)
 plan={'mode':'preflight','bundleId':bundle.name,'target':str(TARGET),'changedAssets':sorted(changed),'unchangedCss':before['aura.css']==after['aura.css'],'bindDirectoryInodePreserved':True,'auraStorageWrites':0,'consoleLogins':0,'serviceRestarts':0,'configChanges':0}
 if not args.apply:print(json.dumps(plan));return
 originals={name:regular(TARGET/name).read_bytes()for name in changed}
 incoming={name:regular(bundle/name).read_bytes()for name in changed}
 if any(digest(originals[name])!=before[name] or digest(incoming[name])!=after[name] for name in changed):
  raise HotfixError('Baseline or staged payload changed before the backup')
 backups=ROOT/'backups'
 if backups.is_symlink()or(backups.exists()and backups.resolve()!=backups):raise HotfixError('Unsafe backup parent')
 backups.mkdir(mode=0o700,exist_ok=True)
 prefix=SCHEDULE_PREFIX if args.schedule else LEGACY_PREFIX
 backup=backups/(prefix+'-'+datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%S-')+uuid.uuid4().hex[:12]);backup.mkdir(mode=0o700,exist_ok=False)
 for name,data in originals.items():
  fd=os.open(backup/name,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
  with os.fdopen(fd,'wb')as out:out.write(data);out.flush();os.fsync(out.fileno())
 write_new(backup/'before.json',{'plan':plan,'baseAssets':before,'newAssets':after,'directoryIdentity':original_inode})
 expected=dict(before);written=[]
 try:
  for name in replace_order:
   live_matches(expected,original_inode)
   replace(TARGET/name,incoming[name]);written.append(name);expected[name]=after[name]
  live_matches(after,original_inode);checks=verify_public(after)
  result={**plan,'mode':'applied','backup':str(backup),'checks':checks,'oldAssets':before,'newAssets':after}
  write_new(backup/'result.json',result);print(json.dumps(result))
 except Exception:
  restored=[];foreign=[]
  try:current_inode=identity()
  except Exception:current_inode=None
  if current_inode==original_inode:
   for name in reversed(written):
    try:
     current=digest(regular(TARGET/name).read_bytes())
     if current==after[name]:replace(TARGET/name,originals[name]);restored.append(name)
     elif current!=before[name]:foreign.append(name) # Never overwrite an operator's unrelated edit.
    except Exception:
     foreign.append(name) # Missing/unsafe files must not prevent other owned restores.
  else:foreign.append('directory_identity_changed')
  write_new(backup/'failure.json',{'restored':restored,'foreignChangesPreserved':foreign,'backup':str(backup),'auraStorageWrites':0,'serviceRestarts':0})
  raise HotfixError('Static hotfix stopped; inspect private backup: '+str(backup))from None
if __name__=='__main__':
 try:main()
 except Exception as error:
  print('ERROR: '+(str(error)if isinstance(error,HotfixError)else'Hotfix preflight stopped; no sensitive responses printed'),file=sys.stderr);sys.exit(1)
