"""Run from the extracted server directory with Python 3.10+. No third-party packages."""
import base64, json, os, re, shutil, socket, subprocess, sys, tempfile, time
from http.client import HTTPConnection
from pathlib import Path

BASE = Path(__file__).resolve().parent
HOST = '127.0.0.1'

def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)

def check(root, command):
    # Isolate both runtime logs and the writable pack cache from the live instance.
    for name in ('ai', 'packs'):
        shutil.copytree(BASE/name, root/name, ignore=shutil.ignore_patterns('_cache','_src','__pycache__'))
    source = (BASE/'config/server.json').read_text(encoding='utf-8-sig')
    cfg = json.loads(re.sub(r'("(?:\\.|[^"\\])*")|//[^\n]*', lambda m:m[1] or '',source))
    with socket.socket() as one, socket.socket() as two:
        one.bind((HOST,0))
        two.bind((HOST,0))
        port, http = one.getsockname()[1], two.getsockname()[1]
    cfg['server'].update(port=port,httpPort=http,bindAddress=HOST,minPlayers=1,maxPlayers=4,autoStart=True)
    cfg['match'].update(seed=31,playerCount=4,aiEnabled=True,autoStopWhenNoHumans=True)
    cfg['map']['cols']=12
    cfg['packs']['directory']='packs'
    cfg['ai']['python']=sys.executable
    config=root/'check.json'
    config.write_text(json.dumps(cfg),encoding='utf8')
    log=root/'smoke.log'
    def fetch(path):
        c=HTTPConnection(HOST,http,timeout=5)
        try:
            c.request('GET',path)
            r=c.getresponse()
            require(r.status==200,path)
            return r.read()
        finally:
            c.close()
    def logs():
        return log.read_text(encoding='utf8',errors='replace')
    with log.open('wb') as output:
        proc=subprocess.Popen([*command,'--root',str(root),'--config',str(config)],cwd=BASE,
                stdin=subprocess.PIPE,stdout=output,stderr=subprocess.STDOUT)
        try:
            for _ in range(300):
                require(proc.poll() is None,'Server exited early')
                try:
                    if fetch('/health')==b'ok': break
                except OSError:
                    time.sleep(.1)
            else:
                raise RuntimeError('No health response')
            names={p['name'] for p in json.loads(fetch('/packs'))}
            require('tide-pack' in names,'Missing tide-pack')
            require(fetch('/packs/tide-pack/textures/XpSun.png').startswith(b'\x89PNG'),'PNG download')
            print('PASS HTTP health, packs, PNG',sorted(names))
            with socket.create_connection((HOST,http),5) as ws:
                key=base64.b64encode(os.urandom(16)).decode()
                ws.sendall((f'GET /play HTTP/1.1\r\nHost: {HOST}:{http}\r\nUpgrade: websocket\r\n'
                            f'Connection: Upgrade\r\nSec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n').encode())
                with ws.makefile('rb') as stream:
                    require(b' 101 ' in stream.readline(),'WebSocket upgrade')
                    while stream.readline() not in (b'\r\n',b''): pass
                    require(b'WELCOME ' in stream.read(10),'WebSocket WELCOME')
                ws.sendall(b'\x88\x80'+os.urandom(4))
            print('PASS WebSocket /play')
            with socket.create_connection((HOST,port),45) as sock, sock.makefile('rb') as stream:
                def until(prefix):
                    deadline=time.monotonic()+45
                    while time.monotonic()<deadline:
                        msg=stream.readline().decode().strip()
                        require(msg and not msg.startswith('ERROR '),msg or 'Disconnected')
                        if msg.startswith(prefix):return msg
                    raise TimeoutError(prefix)
                sock.sendall(b'HELLO 4 LinuxCheck\nSYNC\n')
                until('WELCOME ')
                data=json.loads(until('CONFIG ')[7:])
                require(data['shrines']==cfg['shrines'],'Shrine settings mismatch')
                require(len(data['upgrades']['cards'])==len(cfg['upgrades']['cards']),'Card count')
                sock.sendall(b'READY 1\n')
                until('START ')
                until('MAP ')
                until('SNAP ')
                for _ in range(100):
                    if len(set(re.findall(r'AI#(\d+) \w+ 开始控制',logs())))>=3:break
                    time.sleep(.1)
                else: raise RuntimeError('Expected three active Python AI')
                print('PASS TCP v4,',len(data['upgrades']['cards']),'cards, shrine settings, map, snapshot, 3 AI')
                sock.sendall(b'LEAVE\n')
                until('STOP no_humans')
                until('PHASE lobby ')
                sock.sendall(b'READY 1\n')
                until('START ')
                until('SNAP ')
                print('PASS auto-stop and next round')
                if sys.platform.startswith('linux'):
                    proc.terminate()  # Test SIGTERM during a running match.
                else:
                    proc.stdin.write(b'quit\n')
                    proc.stdin.flush()
                require(proc.wait(timeout=35)==0,'Server shutdown')
                print('PASS shutdown')
        except BaseException:
            print(logs()[-2200:],file=sys.stderr)
            raise
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait()
            proc.stdin.close()

if __name__=='__main__':
    require(sys.version_info>=(3,10),'Use Python 3.10+')
    with tempfile.TemporaryDirectory(prefix='arena-') as temp:
        check(Path(temp),[str(BASE/'run.sh')])
