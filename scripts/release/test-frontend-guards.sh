#!/usr/bin/env bash
# Tests the two guards in build-release.sh that keep a frontend which cannot start out of the package. On 5 Dec 2026 the
# shipped screen died on the owner's PC with MODULE_NOT_FOUND for @swc/helpers: pnpm reaches most packages through symlinks,
# `cp -r` kept them and `zip` dropped them, and nothing in the build noticed. The functions are read out of the real script,
# so a guard that loses its body fails here instead of shipping.
set -uo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
SRC="$HERE/build-release.sh"

eval "$(awk '/^verify_frontend\(\) \{/,/^\}/' "$SRC")"
eval "$(awk '/^materialise_links\(\) \{/,/^\}/' "$SRC")"

command -v verify_frontend >/dev/null || { echo "FAIL: verify_frontend is missing from build-release.sh"; exit 1; }
command -v materialise_links >/dev/null || { echo "FAIL: materialise_links is missing from build-release.sh"; exit 1; }

fail=0
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

# 1. A screen whose server cannot resolve a module must fail the guard.
mkdir -p "$tmp/broken"
printf "require('./missing-package')\n" > "$tmp/broken/server.js"
if verify_frontend "$tmp/broken" "broken" >/dev/null 2>&1; then
  echo "FAIL: a server that cannot start passed the guard"; fail=1
else
  echo "ok: a screen that cannot start is rejected"
fi

# 2. A screen that starts passes.
mkdir -p "$tmp/good/node_modules/needed"
printf "require('needed')\nrequire('http').createServer((q, s) => s.end('ok')).listen(process.env.PORT || 3123, '127.0.0.1')\n" > "$tmp/good/server.js"
printf "module.exports = 1\n" > "$tmp/good/node_modules/needed/index.js"
if verify_frontend "$tmp/good" "good" >/dev/null 2>&1; then
  echo "ok: a screen that starts is accepted"
else
  echo "FAIL: a working screen was rejected"; fail=1
fi

# 3. A symlink left in the tree is rejected before anything is started.
mkdir -p "$tmp/linked/node_modules"
ln -s "$tmp/good/node_modules/needed" "$tmp/linked/node_modules/needed"
if verify_frontend "$tmp/linked" "linked" >/dev/null 2>&1; then
  echo "FAIL: a tree with symlinks passed the guard"; fail=1
else
  echo "ok: a tree with symlinks is rejected"
fi

# 4. materialise_links turns a linked package into a real folder with the same contents.
mkdir -p "$tmp/store/pkg@1/node_modules/pkg"
printf "module.exports = 42\n" > "$tmp/store/pkg@1/node_modules/pkg/index.js"
mkdir -p "$tmp/app/node_modules"
ln -s "$tmp/store/pkg@1/node_modules/pkg" "$tmp/app/node_modules/pkg"
materialise_links "$tmp/app"
if [ -L "$tmp/app/node_modules/pkg" ]; then
  echo "FAIL: materialise_links left the link in place"; fail=1
elif [ "$(node -e "console.log(require('$tmp/app/node_modules/pkg'))" 2>/dev/null)" = "42" ]; then
  echo "ok: a linked package became a real folder"
else
  echo "FAIL: the copied package is not loadable"; fail=1
fi

# 5. A scoped package one level down is materialised too.
mkdir -p "$tmp/store2/@swc+helpers@0.5.23/node_modules/@swc/helpers"
printf "module.exports = 7\n" > "$tmp/store2/@swc+helpers@0.5.23/node_modules/@swc/helpers/index.js"
mkdir -p "$tmp/app2/node_modules/@swc"
ln -s "$tmp/store2/@swc+helpers@0.5.23/node_modules/@swc/helpers" "$tmp/app2/node_modules/@swc/helpers"
materialise_links "$tmp/app2"
if [ -L "$tmp/app2/node_modules/@swc/helpers" ]; then
  echo "FAIL: a scoped link was left in place"; fail=1
elif [ "$(node -e "console.log(require('$tmp/app2/node_modules/@swc/helpers'))" 2>/dev/null)" = "7" ]; then
  echo "ok: a scoped package became a real folder"
else
  echo "FAIL: the copied scoped package is not loadable"; fail=1
fi

if [ "$fail" -eq 0 ]; then echo "All frontend package guards passed."; fi
exit "$fail"
