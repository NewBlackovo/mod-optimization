#!/usr/bin/env bash
# Build the Workshop release package: dist/ReboundGuard-<version>.zip
#   Rebound Guard/        mod folder (copy into Barotrauma/LocalMods, publish from the game)
#   工坊简介.txt          Workshop title, tags and BBCode description
#   发布步骤.txt          how to publish / update the Workshop item
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION=$(grep -o 'ModVersion = "[^"]*"' "$ROOT/ReboundGuard/CSharp/Shared/Plugin.cs" | cut -d'"' -f2)
grep -q "modversion=\"$VERSION\"" "$ROOT/ReboundGuard/filelist.xml" || { echo "filelist.xml modversion != $VERSION"; exit 1; }
# Refresh the per-file SHA256 manifest shipped with the package.
(cd "$ROOT/ReboundGuard" && python3 -I - <<'PY'
import json, hashlib, os
p = 'PUBLIC-PACKAGE.json'; d = json.load(open(p, encoding='utf-8'))
files = []
for root, _, names in os.walk('.'):
    for n in names:
        rel = os.path.relpath(os.path.join(root, n), '.').replace(os.sep, '/')
        if rel != p:
            files.append({'path': rel, 'sha256': hashlib.sha256(open(rel, 'rb').read()).hexdigest().upper()})
d['files'] = sorted(files, key=lambda f: f['path'].lower())
open(p, 'w', encoding='utf-8').write(json.dumps(d, indent=2, ensure_ascii=False) + '\n')
PY
)
STAGE="$ROOT/dist/stage"; rm -rf "$STAGE"; mkdir -p "$STAGE"
cp -r "$ROOT/ReboundGuard" "$STAGE/Rebound Guard"
cp "$ROOT/release/工坊简介.txt" "$ROOT/release/Workshop-Description-EN.txt" "$ROOT/release/更新日志.txt" "$ROOT/release/Changelog-EN.txt" "$ROOT/release/发布步骤.txt" "$STAGE/"
cp "$ROOT/tools/bench/compose_screenshots.py" "$STAGE/封面拼版.py"
OUT="$ROOT/dist/ReboundGuard-$VERSION.zip"; rm -f "$OUT"
(cd "$STAGE" && python3 -I -c "
import os, sys, zipfile
with zipfile.ZipFile(sys.argv[1], 'w', zipfile.ZIP_DEFLATED) as z:
    for root, _, names in os.walk('.'):
        for n in sorted(names):
            p = os.path.join(root, n); z.write(p, os.path.relpath(p, '.'))
" "$OUT")
echo "$OUT"
