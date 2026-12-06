#!/usr/bin/env bash
# Builds the offline GHOST release package (Windows x64) on a build machine WITH internet. Not for the customer PC.
# Needs: dotnet SDK 10 (+ dotnet-ef tool), node + pnpm, curl, zip. Output: dist/GHOST-Release-<version>.zip
# Contents: api (self-contained, no .NET install needed), bootstrap tool, migration bundle, frontend (standalone) + node.exe,
# desktop app (the Electron window, from desktop/dist/win-unpacked), installer scripts, docs.
# SQL Server Express is NOT bundled (licence and size): put the Microsoft installer into prereq\.
#
# Provenance (6 Dec 2026): the code in this package is the tree the browser suite verified on abb1989, unchanged; this
# revision of the script carries no build logic change and exists so the package is rebuilt from that verified tree.
set -euo pipefail
VERSION="${1:-$(date +%Y%m%d)-$(git rev-parse --short HEAD)}"

# The screen (frontend) is the only part of this package that can be broken with every build step green: pnpm reaches most
# packages through symlinks (node_modules/@swc/helpers -> .pnpm/@swc+helpers@0.5.23/...), `cp -r` keeps them and `zip`
# drops them, so the shipped tree could resolve next, react and react-dom and nothing else. On the owner's PC the screen
# died on 5 Dec 2026 with MODULE_NOT_FOUND for @swc/helpers, which is Next's very first require. The three guards below
# are what make that impossible to ship again: a link-free install, no link left in the copy, and a real start of the
# packaged server, checked once in the build folder and once from the finished zip.
verify_frontend() {
  local src="$1" label="$2" work log port=3123 pid ok=1
  local links
  links="$(find "$src" -type l | head -5)"
  if [ -n "$links" ]; then
    echo "FAIL: $label still contains symlinks, and a zip cannot keep them:"; echo "$links"; return 1
  fi
  work="$(mktemp -d)"; log="$(mktemp)"
  cp -a "$src/." "$work/"
  PORT=$port HOSTNAME=127.0.0.1 NODE_ENV=production NEXT_TELEMETRY_DISABLED=1 \
    bash -c "cd '$work' && exec node server.js" >"$log" 2>&1 &
  pid=$!
  for _ in $(seq 1 60); do
    if curl -s -o /dev/null --max-time 2 "http://127.0.0.1:$port/"; then ok=0; break; fi
    kill -0 "$pid" 2>/dev/null || break
    sleep 1
  done
  kill "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
  if [ "$ok" -ne 0 ]; then
    echo "FAIL: $label does not start. Every screen on the counter PC would die the same way:"
    tail -n 25 "$log"
    rm -rf "$work"; rm -f "$log"; return 1
  fi
  echo "   $label starts on port $port ($(grep -m1 -o 'Ready in [0-9.]*m\?s' "$log" || echo 'answered'))"
  rm -rf "$work"; rm -f "$log"
}

# A store layout that still links would slip past the guard above, so every link in the copy is replaced by the real folder
# it pointed at. Next writes its standalone node_modules in pnpm's store shape (node_modules/.pnpm/...), links included, and
# those links sit deeper than the first two levels, so this runs until no link is left.
materialise_links() {
  local root="$1" pass=0 entry target tmp left list
  list="$(mktemp)"
  while [ "$pass" -lt 10 ]; do
    find "$root" -type l > "$list"
    left="$(wc -l < "$list")"
    if [ "$left" -eq 0 ]; then rm -f "$list"; return 0; fi
    while IFS= read -r entry; do
      [ -n "$entry" ] || continue
      target="$(readlink -f "$entry" 2>/dev/null || true)"
      if [ -z "$target" ] || [ ! -e "$target" ]; then rm -f "$entry"; continue; fi
      tmp="$entry.__real"
      rm -rf "$tmp"
      cp -r --dereference "$target" "$tmp"
      rm -f "$entry"
      mv "$tmp" "$entry"
    done < "$list"
    pass=$((pass+1))
  done
  rm -f "$list"
  echo "FAIL: $root still has links after $pass passes:"; find "$root" -type l | head -5; return 1
}

# Replacing a link with a copy of its target is not enough for Next: in the store, next's dependencies are its siblings
# (node_modules/.pnpm/next@.../node_modules/@swc/helpers), so once next itself is a real folder its requires walk up to
# node_modules/@swc/helpers, which the standalone copy never had. That is the MODULE_NOT_FOUND the owner's screen died with
# (@swc/helpers, then @next/env). Every dependency next declares is placed at the top of the packaged node_modules.
complete_next_deps() {
  local nm="$1/node_modules" dep src list
  [ -f "$nm/next/package.json" ] || return 0
  list="$(mktemp)"
  node -e 'const fs=require("fs");const p=JSON.parse(fs.readFileSync(process.argv[1],"utf8"));const d=Object.keys({...p.dependencies,...p.peerDependencies});process.stdout.write(d.join("\n"))' "$nm/next/package.json" > "$list"
  while IFS= read -r dep; do
    [ -n "$dep" ] || continue
    [ -e "$nm/$dep" ] && continue
    src="$(find "$nm/.pnpm" -maxdepth 3 -type d -path "*/node_modules/$dep" 2>/dev/null | head -1)"
    if [ -z "$src" ]; then echo "   (optional for next, not in the store: $dep)"; continue; fi
    mkdir -p "$(dirname "$nm/$dep")"
    cp -r --dereference "$src" "$nm/$dep"
    echo "   placed $dep next to next"
  done < "$list"
  rm -f "$list"
}
NODE_VERSION="${NODE_VERSION:-22.11.0}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/dist/GHOST-Release-$VERSION"
rm -rf "$OUT"; mkdir -p "$OUT"/{api,bootstrap,migrations,frontend,prereq,installer,docs,seed}
cd "$ROOT/backend"
echo "1/8 API (self-contained win-x64)"
dotnet publish src/GHOST.API/GHOST.API.csproj -c Release -r win-x64 --self-contained true -o "$OUT/api" --nologo
echo "2/8 Bootstrap tool"
dotnet publish src/GHOST.Bootstrap/GHOST.Bootstrap.csproj -c Release -r win-x64 --self-contained true -o "$OUT/bootstrap" --nologo
echo "3/8 Migration bundle"
export ConnectionStrings__DefaultConnection='Server=localhost;Database=GHOST_EF_DESIGN_ONLY;Integrated Security=True;TrustServerCertificate=True'
export Authentication__Jwt__Issuer=x Authentication__Jwt__Audience=y Authentication__Jwt__SigningKey=0123456789012345678901234567890123456789 Authentication__Jwt__AccessTokenLifetimeMinutes=10
dotnet-ef migrations bundle -p src/GHOST.Infrastructure -s src/GHOST.API --self-contained -r win-x64 --force -o "$OUT/migrations/ghost-migrate.exe"
unset ConnectionStrings__DefaultConnection
echo "4/8 Frontend (standalone)"
cd "$ROOT/frontend"
export NEXT_TELEMETRY_DISABLED=1 NEXT_PUBLIC_GHOST_API_BASE_URL="http://localhost:5153"
# hoisted: a flat, link-free node_modules, which is the only layout a zip can carry to a Windows PC intact.
pnpm install --frozen-lockfile --node-linker=hoisted
pnpm build
cp -r .next/standalone/. "$OUT/frontend/"
mkdir -p "$OUT/frontend/.next"; cp -r .next/static "$OUT/frontend/.next/static"
[ -d public ] && cp -r public "$OUT/frontend/public"
rm -f tsconfig.tsbuildinfo next-env.d.ts
materialise_links "$OUT/frontend"
complete_next_deps "$OUT/frontend"
verify_frontend "$OUT/frontend" "frontend (build folder)"
echo "5/8 Seed tool (loads the venue's starting data at install)"
cd "$ROOT/backend"   # step 4 left us in frontend/
dotnet publish src/GHOST.Seed/GHOST.Seed.csproj -c Release -r win-x64 --self-contained true -o "$OUT/seed" --nologo
SEED_SRC="$ROOT/deploy/seed/venue-seed.json"
[ -f "$SEED_SRC" ] || SEED_SRC="$ROOT/deploy/seed/venue-seed.example.json"
cp "$SEED_SRC" "$OUT/seed/venue-seed.json"
echo "6/8 Node runtime $NODE_VERSION"
curl -fsSL "https://nodejs.org/dist/v$NODE_VERSION/win-x64/node.exe" -o "$OUT/frontend/node.exe"
echo "7/8 Desktop app (Electron window)"
if [ -f "$ROOT/desktop/dist/win-unpacked/GHOST.exe" ]; then
  mkdir -p "$OUT/desktop"
  cp -r "$ROOT/desktop/dist/win-unpacked/." "$OUT/desktop/"
  echo "   desktop app copied ($(du -sh "$OUT/desktop" | cut -f1))"
else
  echo "   WARNING: desktop/dist/win-unpacked/GHOST.exe not found."
  echo "   Build it first on Windows: cd desktop && npm ci && npx electron-builder --win --x64 --dir --config electron-builder.yml"
  echo "   The package will install the browser version instead."
fi
echo "8/8 Installer and docs"
cp "$ROOT"/deploy/installer/* "$OUT/installer/"
cp "$ROOT/docs/deployment/INSTALL-GUIDE.md" "$ROOT/docs/deployment/CLEAN-MACHINE-TEST-CHECKLIST.md" "$ROOT/docs/deployment/CLIENT-SETUP-AR.md" "$OUT/docs/"
cp "$ROOT/deploy/installer/README-FIRST.txt" "$OUT/README-FIRST.txt"
# Which build this package is. The installer prints it, compares the files that identify a build against the tree it
# wrote, and refuses to report success over a tree it did not replace; without this file a hand-assembled package can
# only be identified by its folder name (reviewer, round 19).
BUILD_COMMIT="$(git -C "$ROOT" rev-parse HEAD 2>/dev/null || echo unknown)"
BUILD_SHORT="$(git -C "$ROOT" rev-parse --short HEAD 2>/dev/null || echo unknown)"
cat > "$OUT/build-info.json" <<JSON
{
  "commit": "$BUILD_COMMIT",
  "short": "$BUILD_SHORT",
  "version": "$VERSION",
  "builtAt": "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
}
JSON
echo "   build-info.json: $BUILD_SHORT ($VERSION)"
( cd "$OUT" && find . -type f ! -name SHA256SUMS.txt -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS.txt )
( cd "$ROOT/dist" && zip -qr "GHOST-Release-$VERSION.zip" "GHOST-Release-$VERSION" )
# Checked again from inside the finished archive: this is the copy the owner unpacks, and the step that broke it last time
# was the zip itself, not the build.
VERIFY_DIR="$(mktemp -d)"
unzip -q "$ROOT/dist/GHOST-Release-$VERSION.zip" -d "$VERIFY_DIR"
verify_frontend "$VERIFY_DIR/GHOST-Release-$VERSION/frontend" "frontend (inside the zip)"
rm -rf "$VERIFY_DIR"
echo "Done: $ROOT/dist/GHOST-Release-$VERSION.zip"
