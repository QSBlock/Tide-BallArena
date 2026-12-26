"""Standalone deterministic behavior checks. Run with Python 3.10+."""
import base64
import struct
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from ai.lib.agent import BrainAgent


def scenario(**data):
    field = bytes([12,8]) + struct.pack("<HBB",1000,0,0)*96**2
    agent = BrainAgent({"ball_id": 1, "rules":{"map":{"b64":base64.b64encode(field)}}})
    me = dict(id=1,alive=True,x=0,y=.5,z=0,hp=60,max_hp=60,radius=.5,
              vx=0,vy=0,vz=0,grounded=True,skill_unlocked=True)
    obs = {"self":me,"global":{"time":10,"alive":8},"shrines":[dict(x=1,z=1,sun=True,holder=1)]}
    obs.update(data)
    agent.observe(obs)
    return agent


if __name__ == "__main__":
    brain=scenario()
    assert brain.decide()["move"]==[0,0] and brain.prev_kind=="shrine"
    danger=bytearray(18)
    danger[78//8]|=1<<(78%8)
    brain=scenario(hazards={"warn_mask":base64.b64encode(danger)})
    brain.decide()
    assert brain.prev_kind=="escape_warn"
    enemy=dict(id=2,x=2,y=.5,z=0,alive=True,grounded=True,hp=30,max_hp=60)
    brain=scenario(balls=[enemy],shrines=[],**{"global":{"time":10,"alive":2}})
    assert "skill" in brain.decide()["press"] and brain.prev_kind=="combat"
    enemy["y"]=4
    brain=scenario(balls=[enemy],shrines=[])
    assert "skill" not in brain.decide()["press"]
    brain=scenario(offers=[dict(effects=[dict(stat="SkillUnlock",value=1)]),
                           dict(effects=[dict(stat="LastStand",value=.25)])])
    assert brain.decide()["pick"]==1
    print("PASS: hold / evacuate / duel / height / card selection")
