import subprocess as sp,os,time,sys,re,shutil
from pathlib import Path
w=Path(os.environ['RA_LAB_ROOT']).resolve()
lab=w/'lab'
tag=sys.argv[1]; out=w/tag;out.mkdir()
n=int(sys.argv[2]);dur=int(sys.argv[3])
if not 1<=n<=10 or not (lab/'.ra-isolated-lab').is_file(): raise ValueError('prepare a private lab first')
env=dict(os.environ,BARO_DIR=str(lab),LOCALAPPDATA=str(lab/'local'),APPDATA=str(lab/'roaming'),USERPROFILE=str(lab/'user'))
def proc(args,fn,extra={}):
 return sp.Popen(list(map(str,args)),cwd=lab,stdin=sp.PIPE,stdout=open(out/fn,'wb'),stderr=sp.STDOUT,env=dict(env,**extra),creationflags=sp.CREATE_NO_WINDOW)
s=proc([lab/'DedicatedServer.exe','-name','RALab','-port','42751','-queryport','42752','-public','false','-enableupnp','false','-simpleio'],'server.txt',dict(DOTNET_STARTUP_HOOKS=str(w/'bin/loopback/loopback.dll')))
def send(cmd):
 print('>',cmd,flush=True);s.stdin.write((cmd+'\n').encode());s.stdin.flush()
def wait(text,seconds,c=1):
 for _ in range(2*seconds):
  if s.poll() is not None:raise Exception(s.returncode)
  if (out/'server.txt').read_bytes().lower().count(text.lower().encode())>=c:return
  time.sleep(.5)
 raise Exception('timeout '+text)
bots=[]
try:
 wait('[lab] loopback only',75)
 wait('LuaCs running state',90)
 wait('test harness loaded',45)
 if n:
  bots.append(proc(['dotnet',w/'bin/fakeclients/fakeclients.dll','127.0.0.1','42751',n,dur+100,'Lab','0'],'bots.txt'))
  time.sleep(12)
  if ('lobby='+str(n)+' ') not in (out/'bots.txt').read_text(): raise Exception('lobby failed')
 send('seed rgstress');time.sleep(.8);send('start')
 for i in range(100):
  if ('ingame='+str(n)+' ') in (out/'bots.txt').read_text():break
  if s.poll() is not None:raise Exception(s.returncode)
  time.sleep(1)
 else:raise Exception('no round')
 time.sleep(3)
 for cmd in sys.argv[4:]:
  send(cmd);time.sleep(3)
 if os.getenv('RA_REJOIN')=='1':
  time.sleep(23)
  for i in range(2):
   late=proc(['dotnet',w/'bin/fakeclients/fakeclients.dll','127.0.0.1','42751',1,34,'Visitor','0'],'visit%d.txt'%i,dict(FAKE_JOIN_ONGOING='1'))
   bots.append(late)
   late.wait(timeout=43)
   if late.returncode: raise Exception('late client error')
   time.sleep(3)
 else:
  time.sleep(dur)
 send('rgstress players');send('rgstress report');time.sleep(2)
 send('end');time.sleep(4)
finally:
 if s.poll() is None:
  try:send('exit');s.wait(timeout=8)
  except:s.kill();s.wait()
 for b in bots:
  if b.poll() is None:b.kill();b.wait()
 for f in (lab/'ReboundGuardReports').glob('*'):
  if f.stat().st_mtime>=(out/'server.txt').stat().st_ctime-1:shutil.copy2(f,out)
