#!/bin/bash
# release ビルドから SpireScope.app を組み立てて署名する（本人利用向け）。
# 出力: macos/out/SpireScope.app
#
# 画面収録（ライブキャプチャ）の TCC 権限は署名の指定要件単位で付与される。ad-hoc 署名は
# 指定要件が cdhash になるため、リビルドのたびに別アプリ扱いになり再許可が要る
# （システム設定では許可済みに見えるのに効かない）。そのため署名 ID は次の順で決める:
#   1. CODESIGN_IDENTITY が設定されていればそれ（"-" を指定すると ad-hoc を強制）
#   2. Keychain にある有効なコード署名用証明書の先頭（自動検出）
#   3. どちらも無ければ ad-hoc
# ad-hoc から証明書署名へ切り替えた直後は、古い許可を一度リセットすること:
#   tccutil reset ScreenCapture com.lichtenlab.spirescope
set -euo pipefail

cd "$(dirname "$0")/.."

swift build -c release

OUT="out/SpireScope.app"
BIN_DIR="$(swift build -c release --show-bin-path)"
BIN="$BIN_DIR/SpireScopeApp"
BUNDLE="$BIN_DIR/SpireScopeMac_SpireScopeCore.bundle"
# リソースバンドルの中身は SwiftPM のビルドシステムで配置が違う
# （新: Contents/Resources/data、旧: 直下の data）。
DATA="$BUNDLE/Contents/Resources/data"
[ -d "$DATA" ] || DATA="$BUNDLE/data"

rm -rf "$OUT"
mkdir -p "$OUT/Contents/MacOS" "$OUT/Contents/Resources"
cp Resources/Info.plist "$OUT/Contents/Info.plist"
cp "$BIN" "$OUT/Contents/MacOS/SpireScopeApp"
# リソース（data/）は Contents/Resources へ直接コピーする。
# ResourceStore が Bundle.main → Bundle.module の順で解決する前提。
cp -R "$DATA" "$OUT/Contents/Resources/data"
# アプリアイコン（原本は SpireScopeApp ターゲットのリソース。Scripts/make-icon.sh で再生成）
cp Sources/SpireScopeApp/Resources/AppIcon.icns "$OUT/Contents/Resources/AppIcon.icns"

IDENTITY="${CODESIGN_IDENTITY:-}"
if [ -z "$IDENTITY" ]; then
    # 出力例:   1) ABA9…850D "Apple Development: Name (TEAMID)" → SHA-1 を取り出す
    IDENTITY="$(security find-identity -v -p codesigning 2>/dev/null \
        | awk '/^ *[0-9]+\) /{print $2; exit}')"
fi
if [ -z "$IDENTITY" ]; then
    IDENTITY="-"
    echo "署名: ad-hoc（コード署名用証明書なし。リビルドごとに画面収録の再許可が必要になり得る）"
elif [ "$IDENTITY" = "-" ]; then
    echo "署名: ad-hoc"
else
    echo "署名: $IDENTITY"
fi
codesign --force --sign "$IDENTITY" "$OUT"

echo "生成: $(pwd)/$OUT"
