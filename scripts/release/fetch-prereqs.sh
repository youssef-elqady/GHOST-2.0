#!/usr/bin/env bash
# Fetches the third-party media the release package must carry, and proves it is the exact file we pinned.
#
# The venue PC has no internet, so the package has to carry SQL Server Express itself. That file is 714 MB, so it is
# not committed: it is downloaded here, checked against deploy/prereq/prereq.lock.json (exact byte count and SHA256),
# and only then packaged. A file that does not match stops the build, which is the point: a corrupted or swapped
# installer must never reach the owner's PC.
#
# Usage:
#   scripts/release/fetch-prereqs.sh            # download what is missing, verify everything
#   scripts/release/fetch-prereqs.sh --check    # verify only, never download (used before packaging)
#   scripts/release/fetch-prereqs.sh --list     # print the file names the lock requires, one per line
#   scripts/release/fetch-prereqs.sh --record   # re-pin: accept the hash of a deliberately replaced file
#
# The Microsoft Authenticode signature is checked on Windows in the release workflow, because that is where the
# signature API exists. This script proves identity; that check proves the signer.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
LOCK="${GHOST_PREREQ_LOCK:-$ROOT/deploy/prereq/prereq.lock.json}"
DEST="${GHOST_PREREQ_DIR:-$ROOT/deploy/prereq}"
MODE="${1:---fetch}"
case "$MODE" in
  --fetch|--check|--list|--record) ;;
  *) echo "Unknown option '$MODE'. Use --fetch, --check, --list or --record." >&2; exit 2 ;;
esac

[ -f "$LOCK" ] || { echo "No lock file at $LOCK" >&2; exit 1; }

rows="$(python3 - "$LOCK" <<'PY'
import json, sys
lock = json.load(open(sys.argv[1]))
for item in lock["items"]:
    print("\t".join([item["file"], item["url"], str(item["bytes"]), item["sha256"]]))
PY
)"
[ -n "$rows" ] || { echo "The lock file lists no items." >&2; exit 1; }

# The package build copies exactly these names into the tree, whatever their extension: the installer and the license
# terms document that has to travel with it.
if [ "$MODE" = "--list" ]; then
  printf '%s\n' "$rows" | cut -f1
  exit 0
fi

failed=0
while IFS=$'\t' read -r file url bytes sha; do
  [ -n "$file" ] || continue
  target="$DEST/$file"
  if [ -f "$target" ]; then
    have_bytes="$(wc -c < "$target" | tr -d ' ')"
    have_sha="$(sha256sum "$target" | awk '{print $1}')"
    if [ "$have_bytes" = "$bytes" ] && [ "$have_sha" = "$sha" ]; then
      echo "  $file: present and verified ($have_bytes bytes, sha256 $have_sha)"
      continue
    fi
    echo "  $file: on disk but not the pinned file ($have_bytes bytes, sha256 $have_sha)"
    if [ "$MODE" = "--check" ]; then
      echo "FAIL: $file does not match the lock. Nothing is packaged with a file we cannot identify." >&2
      failed=1; continue
    fi
    rm -f "$target"
  fi
  if [ "$MODE" = "--check" ]; then
    echo "FAIL: $file is missing from $DEST. Run scripts/release/fetch-prereqs.sh first." >&2
    failed=1; continue
  fi
  mkdir -p "$DEST"
  echo "  $file: downloading $url"
  # -C - resumes a partial file, so a dropped connection does not restart 714 MB from zero. If the server will not
  # resume, the partial file is dropped and the download starts again rather than failing the build on a stale .part.
  if ! curl -fL --retry 3 --retry-delay 5 -C - -o "$target.part" "$url"; then
    rm -f "$target.part"
    curl -fL --retry 3 --retry-delay 5 -o "$target.part" "$url"
  fi
  got_bytes="$(wc -c < "$target.part" | tr -d ' ')"
  got_sha="$(sha256sum "$target.part" | awk '{print $1}')"
  if [ "$got_bytes" != "$bytes" ] || [ "$got_sha" != "$sha" ]; then
    if [ "$MODE" = "--record" ]; then
      echo "  $file: re-pinning $bytes/$sha -> $got_bytes/$got_sha"
      python3 - "$LOCK" "$file" "$got_bytes" "$got_sha" <<'PY'
import json, sys
path, name, size, digest = sys.argv[1], sys.argv[2], int(sys.argv[3]), sys.argv[4]
lock = json.load(open(path))
for item in lock["items"]:
    if item["file"] == name:
        item["bytes"], item["sha256"] = size, digest
json.dump(lock, open(path, "w"), indent=2, ensure_ascii=False)
open(path, "a").write("\n")
PY
      bytes="$got_bytes"; sha="$got_sha"
    else
      rm -f "$target.part"
      echo "FAIL: $file does not match the lock." >&2
      echo "      expected $bytes bytes / $sha" >&2
      echo "      got      $got_bytes bytes / $got_sha" >&2
      echo "      If Microsoft replaced the file on purpose, re-pin it with --record and review the new hash." >&2
      failed=1; continue
    fi
  fi
  mv -f "$target.part" "$target"
  echo "  $file: downloaded and verified ($got_bytes bytes, sha256 $got_sha)"
done <<< "$rows"

if [ "$failed" -ne 0 ]; then
  echo "Prerequisite media check failed." >&2
  exit 1
fi
echo "Prerequisite media OK in $DEST"
