"""Integration checks for the released server, using only Python's standard library."""
import json, socket, subprocess, sys, tempfile, time
from contextlib import contextmanager
from pathlib import Path

EXE = Path(sys.argv[1]).resolve() if __name__ == '__main__' else None

class Player:
    def __init__(self, port, name):
        self.sock = socket.create_connection(('127.0.0.1', port), timeout=5)
        self.stream = self.sock.makefile('rb')
        self.send('HELLO 4 ' + name + '\nSYNC')
        self.id = self.until('WELCOME ').split()[1]
        self.phase = self.until('PHASE ').split()[1]
        self.until('CONFIG ')
        self.until('PLAYERS ')

    def close(self):
        self.stream.close()
        self.sock.close()

    def send(self, msg):
        self.sock.sendall((msg+'\n').encode())

    def until(self, prefix, seconds=5):
        deadline = time.monotonic()+seconds
        while time.monotonic() < deadline:
            line = self.stream.readline().decode().strip()
            if line.startswith(prefix):
                return line
            assert line and not line.startswith(('STOP ', 'END ', 'ERROR ', 'EXIT')), (prefix, line)
        raise AssertionError('Expected '+prefix)

    def stopped(self):
        assert self.until('STOP ') == 'STOP no_humans'
        assert self.until('PHASE ') == 'PHASE lobby 0'
        roster = self.until('PLAYERS ').split()[2:]
        assert roster and all(row.split(',')[2]=='0' for row in roster), roster

def start(*players):
    for p in players:
        p.send('READY 1')
    for p in players:
        p.until('START ')
        p.until('PHASE playing ')
        p.until('SNAP ')

@contextmanager
def server(enabled=True, timeout=15, bots=True, dash=25):
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        path = root/'config.json'
        with socket.socket() as one, socket.socket() as two:
            one.bind(('127.0.0.1',0))
            two.bind(('127.0.0.1',0))
            port, http = one.getsockname()[1], two.getsockname()[1]
        def configure(flag):
            cfg = dict(server=dict(port=port,httpPort=http,bindAddress='127.0.0.1',minPlayers=1,
                                   maxPlayers=4,playerTimeoutSeconds=timeout,autoStart=True),
                       match=dict(seed=31,playerCount=4,autoStopWhenNoHumans=flag,postMatchSeconds=1,
                                  aiEnabled=bots,xpEnabled=False,maxMatchSeconds=120),
                       map=dict(cols=12,zoneWeightBig=1,zoneWeightMaze=0,zoneWeightParkour=0,zoneWeightVertical=0),
                       collapse=dict(enabled=False,killY=-.5), ball=dict(dashSpeed=dash),
                       ai=dict(brain=dict(builtin=1)))
            path.write_text(json.dumps(cfg),encoding='utf8')
        configure(enabled)
        players = []
        def join(name):
            p = Player(port, name)
            players.append(p)
            return p
        log = root/'server.log'
        with log.open('wb') as out:
            proc = subprocess.Popen([str(EXE),'--root',temp,'--config',str(path)],cwd=temp,
                                    stdin=subprocess.PIPE,stdout=out,stderr=subprocess.STDOUT)
            def cmd(line):
                proc.stdin.write((line+'\n').encode())
                proc.stdin.flush()
            def reload_switch(flag):
                configure(flag)
                cmd('reload')
            try:
                for _ in range(80):
                    time.sleep(.1)
                    assert proc.poll() is None
                    try:
                        first = join('Alice')
                        break
                    except ConnectionRefusedError:
                        continue
                else:
                    raise RuntimeError('server startup timeout')
                yield first, join, reload_switch
            except Exception:
                print(log.read_text(encoding='utf8',errors='replace')[-1100:])
                raise
            finally:
                for p in players:
                    p.close()
                if proc.poll() is None:
                    try:
                        cmd('quit')
                        proc.wait(4)
                    except (subprocess.TimeoutExpired,OSError):
                        proc.kill()
                        proc.wait()
                proc.stdin.close()

def check():
    with server() as (a, join, reload_switch):
        b = join('Bob')
        start(a,b)
        a.send('LEAVE')
        assert a.id+',Alice,0,' in b.until('PLAYERS ')
        b.until('SNAP ')
        c = join('Carol')
        assert c.phase == 'playing'
        c.send('READY 1')
        assert c.id+',Carol,0,' in c.until('PLAYERS ')
        b.close()
        c.stopped()
        a.stopped()
        start(a,c)
        a.send('LEAVE')
        c.send('LEAVE')
        a.stopped()
        c.stopped()
        print('PASS remaining player, late join, socket close, fresh lobby, second match, LEAVE')
    with server(enabled=False) as (a, join, reload_switch):
        start(a)
        a.send('LEAVE')
        a.until('PLAYERS ')
        for _ in range(10):
            a.until('SNAP ')
        reload_switch(True)
        a.stopped()
        print('PASS disabled switch and live reload')
    with server(timeout=1.6) as (a, join, reload_switch):
        start(a)
        time.sleep(.65)
        b = join('Bob')
        assert b.phase == 'playing'
        b.stopped()
        print('PASS heartbeat timeout')
    with server(bots=False) as (a, join, reload_switch):
        b = join('Bob')
        start(a,b)
        a.send('LEAVE')
        assert 'Bob' in b.until('END ')
        b.until('EXIT')
        print('PASS normal victory and settlement')
    with server(dash=900) as (a, join, reload_switch):
        start(a)
        time.sleep(.65)
        a.send('INPUT 1 1 0 0 2')
        a.until('EVT DIE 0 ',3)
        for _ in range(10):
            a.until('SNAP ')
        a.send('LEAVE')
        a.stopped()
        print('PASS spectator remains until explicit leave')

if __name__ == '__main__':
    check()
