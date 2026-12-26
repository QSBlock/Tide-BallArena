#!/bin/sh
set -eu
CDPATH='' cd -P "$(dirname "$0")"
if [ "$(uname -s)" != Linux ] || [ "$(uname -m)" != x86_64 ]; then
    echo "This build needs Linux x86_64 (glibc)." >&2
    exit 1
fi
if [ ! -x ./BallArena.Server ]; then
    echo "Missing executable. Check extraction and run chmod +x BallArena.Server run.sh" >&2
    exit 1
fi
mkdir -p Logs packs/_cache
export PYTHONDONTWRITEBYTECODE=1 PYTHONUTF8=1
exec ./BallArena.Server "$@"
