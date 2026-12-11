# GHOST release checklist

Before a package goes to the venue. Owner of the list: whoever releases, not the venue. Each line needs evidence,
not a tick: the CI run, the file, or the screenshot it points at.

## Gates on the exact commit

- [ ] Browser suite green. The release job is gated on it by design, so a red browser run blocks the package too.
- [ ] SQL Server suite green on the same head.
- [ ] Backend and frontend totals recorded in the release note.

## The package

- [ ] Built by the workflow, never by hand: `GHOST-Setup-<v>.zip` and `GHOST-Update-<v>.zip`.
- [ ] `build-info.json` says `packageType: full` in Setup and `update` in Update, and lists the media with its size and
      SHA256.
- [ ] The media in the package matches `deploy/prereq/prereq.lock.json` (the build fails otherwise; put the hash in the
      release note).
- [ ] The Windows job reported the media's Authenticode signature as Valid and signed by Microsoft Corporation.
- [ ] **The Microsoft license terms are in the package** (`prereq\SQL_Server_2025_Express_License_Terms.pdf`), pinned
      in the lock like the media. A package without them is not distributable, whatever else is green.
- [ ] `THIRD_PARTY_NOTICES.md` is in the package root.
- [ ] **Proposed test, not yet written** (owner's decision pending: a tenth installer test, or a check in the package
      job). What it would assert, so the requirement stops living in two shell lines inside a job: the Setup zip contains
      exactly the files the lock lists, the Update zip contains nothing at all under `prereq/`, and a lock entry missing
      from either side fails the build. The two lines that guard this today are the Setup loop in `build-release.sh` and
      the Update grep in `release-package.yml`; nothing fails on its own if either is edited away.
- [ ] Real sizes of both artifacts recorded from the run. The estimates (~1.13 GB Setup, ~419 MB Update) are not
      acceptable in a release note.
- [ ] SHA256 of both zips recorded.

## Known limits of the pipeline

- The prerequisite media artifact is kept 3 days and the release artifact 14. A re-run of the package job from a commit
  older than three days finds the media gone and stops at "The media is where the build expects it". Re-fetch the media
  or re-run from a fresh head rather than reading that failure as a product fault.

## The installer on a clean Windows 11 machine

- [ ] **Acceptance**: the installer shows where the terms are and will not continue without an explicit confirmation
      before the silent install. Nothing is accepted on the owner's behalf.
- [ ] **Preflight stop**: on a machine that already runs any SQL Server GHOST did not install, the installer stops and
      prints the reviewed-plan message instead of installing. Proven on a machine or VM that already has SQL Server,
      not only on a clean one.
- [ ] On a machine with no SQL Server, the install completes and the engine version is written to the install log.
- [ ] The whole install runs with the network adapter disabled from start to finish.

## Handover

- [ ] The GHOST licence document exists and is what the owner accepts. Open: not written yet.
- [ ] Print path: pending. The 80 mm printer is deferred, so the release note says "not verified", never "works".
- [ ] Docs updated: README-FIRST, INSTALL-GUIDE, CLIENT-SETUP-AR.
