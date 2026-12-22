#!/bin/bash
# Starts the finished app on a temporary folder and checks it from the outside. Used by the build on GitHub.
set -euo pipefail
cd "$(dirname "$0")/../.."
t=$(mktemp -d); t=$(cd "$t" && pwd -P); root="$t/drive"; mkdir -p "$root/sub" dist/pictures
bin="dist/iCloud Sync Status.app/Contents/MacOS/iCloudSyncStatus"
swiftc -o "$t/publish" macos/Tests/publish.swift
echo old > "$root/sub/old.txt"
defaults write io.github.hamsterb0t.iCloudSyncStatus fixNames -bool true
"$bin" --root "$root" --data "$t/data" --lang en --log --show 1 > "$t/log" 2>&1 & app=$!
trap 'kill $app 2>/dev/null || true; defaults delete io.github.hamsterb0t.iCloudSyncStatus || true' EXIT
until_log() { for _ in $(seq 60); do grep -q "$1" "$t/log" && { echo "ok: $2"; return; }; sleep 0.5; done; echo "FAIL: $2"; tail -30 "$t/log"; exit 1; }
until_log "up to date" "starts and scans"

python3 - "$root" <<'P'
import os, sys, unicodedata
open(os.path.join(sys.argv[1].encode(), unicodedata.normalize('NFD', '한글 이름.txt').encode()), 'w').write('content')
P
for _ in $(seq 100); do python3 -c 'import os,sys,unicodedata as u; n=[x for x in os.listdir(sys.argv[1].encode()) if x.endswith(b".txt")]; sys.exit(n!=[u.normalize("NFC","한글 이름.txt").encode()])' "$root" && break; sleep 0.5; done
python3 -c 'import os,sys,unicodedata as u; n=[x for x in os.listdir(sys.argv[1].encode()) if x.endswith(b".txt")]; print(n); assert n==[u.normalize("NFC","한글 이름.txt").encode()]' "$root"
grep -q content "$root/한글 이름.txt"; echo "ok: repairs a split name by itself"

head -c 50000000 /dev/zero > "$root/movie.mp4"
"$t/publish" "$root/movie.mp4" & pub=$!
until_log "↑ 1 .*MB/s" "sees the progress and speed that another program publishes"
screencapture -x dist/pictures/screen.png || true
ps -o %cpu,rss,etime -p $app
wait $pub
kill -0 $app; echo "ok: still running"
grep -m3 "MB/s" "$t/log"
