"""Build the client manifest and server zip from an existing local pack."""
from pathlib import Path
import json, sys, zipfile, re

if len(sys.argv)!=2 or not re.fullmatch(r"[a-zA-Z0-9_-]+",sys.argv[1]):
    raise SystemExit("Usage: python Tools/export_pack.py pack-id")
name=sys.argv[1]
project=Path(__file__).resolve().parents[1]
folder=project/"Packs"/name
meta=json.loads((folder/"pack.json").read_text(encoding="utf-8-sig"))
entries=[]
seen=set()
for path in sorted(folder.rglob("*")):
    if not path.is_file() or path.is_symlink(): continue
    ext=path.suffix.lower()
    if path==folder/"pack.json":kind="json"
    elif ext in {".png",".jpg",".jpeg"}:kind="texture"
    elif ext in {".wav",".ogg",".mp3"}:kind="audio"
    else:continue
    rel=path.relative_to(folder).as_posix()
    key=(kind,path.stem.lower())
    if key in seen:raise ValueError("Duplicate resource: "+rel)
    seen.add(key)
    entries.append(dict(path=rel,kind=kind,name=path.stem,size=path.stat().st_size,url=f"/packs/{name}/{rel}"))
manifest=dict(name=name,artStyle=meta.get("artStyle","toon"),bytes=sum(x["size"] for x in entries),files=entries)
(folder/"_manifest.json").write_text(json.dumps(manifest,ensure_ascii=False),encoding="utf8")
with zipfile.ZipFile(project/"Server"/"packs"/(name+".zip"),"w",compression=zipfile.ZIP_DEFLATED) as archive:
    for e in entries:archive.write(folder/e["path"],e["path"])
print(name,len(entries),"entries")
