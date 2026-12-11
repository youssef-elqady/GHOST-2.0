#!/usr/bin/env python3
"""Writes build-info.json for a release tree.

The installer reads this file to say which build it is, and (from this change) whether the package it was handed
carries the SQL Server media. A package that claims to be complete and is not is worse than one that is late, so the
file is written from what is actually on disk: the size and SHA256 of every prerequisite come from the packaged file,
and a file that is missing from the tree is an error, not a blank field.
"""
import argparse
import hashlib
import json
import os
import sys


def sha256_of(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--tree", required=True)
    parser.add_argument("--kind", required=True, choices=["full", "update"])
    parser.add_argument("--version", required=True)
    parser.add_argument("--commit", default="unknown")
    parser.add_argument("--short", default="unknown")
    parser.add_argument("--built-at", required=True)
    parser.add_argument("--lock", required=True)
    args = parser.parse_args()

    prereq = []
    if args.kind == "full":
        lock = json.load(open(args.lock, encoding="utf-8"))
        for item in lock["items"]:
            path = os.path.join(args.tree, "prereq", item["file"])
            if not os.path.isfile(path):
                sys.stderr.write(
                    "FAIL: %s is listed in the lock but is not in the package tree. "
                    "The package would install without the media it promises.\n" % item["file"]
                )
                return 1
            size = os.path.getsize(path)
            digest = sha256_of(path)
            if size != item["bytes"] or digest != item["sha256"]:
                sys.stderr.write(
                    "FAIL: %s is not the pinned file (expected %s bytes / %s, found %s / %s).\n"
                    % (item["file"], item["bytes"], item["sha256"], size, digest)
                )
                return 1
            prereq.append(
                {
                    "file": item["file"],
                    "product": item["product"],
                    "version": item["version"],
                    "bytes": size,
                    "sha256": digest,
                }
            )

    manifest = {
        "commit": args.commit,
        "short": args.short,
        "version": args.version,
        "builtAt": args.built_at,
        "packageType": args.kind,
        "prereq": prereq,
    }
    out = os.path.join(args.tree, "build-info.json")
    with open(out, "w", encoding="utf-8") as handle:
        json.dump(manifest, handle, indent=2, ensure_ascii=False)
        handle.write("\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
