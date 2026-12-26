from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from ai.lib.app import run_brain


if __name__ == "__main__":
    run_brain("collector", {
        "aggression": 0.25,
        "greed": 0.95,
        "caution": 0.70,
    })
