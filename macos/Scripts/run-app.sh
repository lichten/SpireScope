#!/bin/bash
# Mac 版をビルドして起動する（make-app.sh → out/SpireScope.app を open）。
#
# swift run ではなく .app を起動するのは、画面収録（ライブキャプチャ）の TCC 権限が
# 署名済み .app に付与されるため。署名 ID は make-app.sh が自動で選ぶ（CODESIGN_IDENTITY で上書き可）:
#   CODESIGN_IDENTITY="SpireScope Dev" Scripts/run-app.sh
set -euo pipefail

cd "$(dirname "$0")/.."

Scripts/make-app.sh

# 起動中の旧プロセスが残っていると open は旧版を前面に出すだけなので、先に終了させる。
if pgrep -x SpireScopeApp >/dev/null; then
    echo "起動中の SpireScope を終了します"
    pkill -x SpireScopeApp || true
    for _ in $(seq 1 50); do
        pgrep -x SpireScopeApp >/dev/null || break
        sleep 0.1
    done
    if pgrep -x SpireScopeApp >/dev/null; then
        pkill -9 -x SpireScopeApp || true
        sleep 0.2
    fi
fi

open "out/SpireScope.app"
echo "起動: $(pwd)/out/SpireScope.app"
