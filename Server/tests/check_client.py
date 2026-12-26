"""Run two real Unity matches on loopback using an unpacked Windows release."""
import socket, json, os, re, shutil, subprocess, sys, time
from pathlib import Path

release=Path(sys.argv[1]).resolve()
work=Path(sys.argv[2]).resolve()
work.mkdir(exist_ok=True,parents=True)
sv=release/'Server'
cli=release/'Client'
cfg=json.loads(re.sub(r'//.*','',(sv/'config/server.json').read_text(encoding='utf-8-sig')))
cfg['server'].update(port=19671,httpPort=19672,bindAddress='127.0.0.1',maxPlayers=4)
cfg['match'].update(seed=31,autoStopWhenNoHumans=True)
cfg["xp"].update(levelXpTable=[0,1,10000],magnetRange=16,pickupRadius=12)
config=work/'check.json'
config.write_text(json.dumps(cfg),encoding='utf8')
env=dict(os.environ,BALLARENA_AI_TRACE_DIR=str(work/'traces'),PYTHONDONTWRITEBYTECODE='1')
log=work/'lcheck.log'
(cli/'BallArena_Data'/'Logs').mkdir(exist_ok=True)
with (work/'lsrv.txt').open('w') as out:
    srv=subprocess.Popen([str(sv/'bin/BallArena.Server.exe'),'--root',str(sv),'--config',str(config)],stdin=subprocess.PIPE,stdout=out,stderr=subprocess.STDOUT,cwd=sv,env=env,creationflags=subprocess.CREATE_NO_WINDOW)
    def send(cmd):
        srv.stdin.write((cmd+'\n').encode())
        srv.stdin.flush()
    client=peer=None
    try:
        time.sleep(2)
        assert srv.poll() is None
        log.write_text('')
        client=subprocess.Popen([str(cli/'BallArena.exe'),'-force-d3d11','-screen-fullscreen','0','-screen-width','1440','-screen-height','900','--server','127.0.0.1:19671','--pack','tide-pack','--autoready','--page','connect','--lobby-check','--card-check','-logFile',str(log)],cwd=cli,creationflags=subprocess.CREATE_NO_WINDOW)
        actions={'stop-now':'stop','drop-now':'quit'}
        deadline=time.monotonic()+90
        while client.poll() is None and time.monotonic()<deadline:
            time.sleep(.2)
            content=log.read_text(encoding='utf8',errors='replace')
            if 'LOBBY_CHECK check-ready' in content and peer is None:
                peer=socket.create_connection(('127.0.0.1',19671),timeout=4)
                peer.sendall(b'HELLO 4 Peer\nSYNC\n')
            for key in list(actions):
                if 'LOBBY_CHECK '+key in content:
                    send(actions.pop(key))
        content=log.read_text(encoding='utf8',errors='replace')
        print('\n'.join(line for line in content.splitlines() if 'LOBBY_CHECK' in line))
        assert client.poll()==0 and 'LOBBY_CHECK PASS' in content and not actions
        for name in ['check-left.png','check-connected.png','card-start.png','card-path.png','card-hit.png']:
            shutil.copyfile(cli/'BallArena_Data'/'Logs'/name,work/name)
    finally:
        if peer:
            peer.close()
        if client and client.poll() is None:
            client.kill()
            client.wait()
        if srv.poll() is None:
            try:
                send('quit')
                srv.wait(6)
            except (OSError,subprocess.TimeoutExpired):
                srv.kill()
                srv.wait()
