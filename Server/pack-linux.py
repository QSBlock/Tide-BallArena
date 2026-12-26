"""Usage: python pack-linux.py PUBLISHED_DIRECTORY DESTINATION.tar.gz"""
import hashlib
from pathlib import Path
import sys,tarfile,io
from tempfile import TemporaryDirectory

src=Path(__file__).resolve().parent
pub=Path(sys.argv[1]).resolve()
out=Path(sys.argv[2]).resolve()
root='BallArenaServer-linux-x64'
executable={'BallArena.Server','createdump','run.sh'}
files={p.name:p for p in pub.iterdir() if p.is_file() and (p.name in executable or p.suffix in {'.dll','.json','.so'})}
for name in ('run.sh','check-linux.py','ballarena.service','README-linux.txt','配置生效清单.html','协议.md'):
    files[name]=src/name
for pattern in ('config/*.json','ai/**/*.py','ai/README.md','packs/*.zip'):
    for p in src.glob(pattern):
        files[p.relative_to(src).as_posix()]=p
for name in ('BallArena.Server','libhostfxr.so','libcoreclr.so'):
    with files[name].open('rb') as f:
        header=f.read(20)
        if header[:6]!=b'\x7fELF\x02\x01' or header[18:20]!=b'\x3e\x00':
            raise ValueError('Expected Linux x64 ELF: '+name)
for name in ('BallArena.Server.dll','BallArena.Sim.dll','BallArena.Server.deps.json','BallArena.Server.runtimeconfig.json',
             'config/server.json','packs/tide-pack.zip','ai/brains/hunter.py','ai/brains/collector.py','ai/brains/balanced.py'):
    if not files[name].is_file():raise FileNotFoundError(name)
out.parent.mkdir(exist_ok=True,parents=True)
with TemporaryDirectory(dir=out.parent) as temp:
    target=Path(temp)/out.name
    with tarfile.open(target,'w:gz',compresslevel=5) as archive:
        for name,p in sorted(files.items()):
            info=archive.gettarinfo(str(p),root+'/'+name)
            info.uid=info.gid=0
            info.uname=info.gname='root'
            info.mode=0o755 if name in executable else 0o644
            if name=='run.sh':
                body=p.read_text(encoding='utf-8-sig').encode()
                info.size=len(body)
                archive.addfile(info,io.BytesIO(body))
            else:
                with p.open('rb') as f:archive.addfile(info,f)
    target.replace(out)
sha=hashlib.sha256()
with out.open('rb') as f:
    for chunk in iter(lambda:f.read(1024*1024),b''):sha.update(chunk)
out.with_name(out.name+'.sha256').write_bytes((sha.hexdigest()+'  '+out.name+'\n').encode())
print(out,len(files),'files',sha.hexdigest())
