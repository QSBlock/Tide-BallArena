from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from ai.lib.app import run_brain


if __name__ == "__main__":
    run_brain("balanced", {
        "aggression": 0.55,
        "greed": 0.65,
        "caution": 0.55,
    })
