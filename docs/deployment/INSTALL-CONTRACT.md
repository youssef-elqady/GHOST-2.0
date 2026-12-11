# GHOST install contract (one Windows PC, offline)

One page that says what the installer promises. Code, tests and the acceptance report all answer to it, so a
behaviour change is a change here first. Decided 11 Dec 2026 with the owner, after he approved that the Windows build
he installs must have everything it needs accounted for and installed with the machine.

## The machine

- One Windows PC in the shop, Windows 11 (build 22000 or newer), 64-bit, arriving with Windows installed and
  activated by the seller. GHOST never installs Windows.
- **Windows 10 is refused.** Support ended October 2025 and the PC is offline, so it would never receive a security
  update. `-AllowUnsupportedWindows` proceeds deliberately and records the decision in the install log.
- **Windows 11 Home proceeds with a recorded warning.** Home runs everything GHOST uses; Pro is the purchase
  requirement because the clean-install verification runs in a Hyper-V VM on the same class of machine.
- 10 GB free on the install drive and on the SQL data drive; 8 GB RAM minimum, 16 GB comfortable. More RAM does not
  help the database: Express caps its buffer pool at 1,410 MB.
- The PC never needs the internet for GHOST. Every installer travels inside the package.

## Package kinds

| Artifact | Size | For |
| --- | --- | --- |
| `GHOST-Setup-<version>.zip` | ~1.13 GB | a PC with no GHOST and no SQL Server: carries the SQL Server Express media |
| `GHOST-Update-<version>.zip` | ~419 MB | a PC that already runs GHOST: same tree, no media |

Both contain the same `GHOST-Release-<version>/` folder. `build-info.json` says which one it is
(`packageType: full | update`) and lists every prerequisite with its size and SHA256 (`prereq: []`), so the installer
never guesses from a file name.

## Frozen behaviours

1. **Operating system.** Windows 11 proceeds. Windows 10 stops unless `-AllowUnsupportedWindows`. Home warns and is
   recorded; Pro is normal.
2. **Which SQL Server.** An instance that already hosts a GHOST database wins. Then `-SqlInstance`. Then
   `-UseExistingInstance`. Otherwise install `GHOSTSQL` from the bundled media. Never create a second instance beside
   one that already holds GHOST.
3. **Package kind.** Media present means full. An update package on a machine with no SQL Server refuses and names the
   setup package instead of half installing.
4. **Accounts.** SQL engine as `NT Service\MSSQL$GHOSTSQL`; API as `NT SERVICE\GHOSTAPI`; frontend task as
   `LocalService`; watchdog as `SYSTEM`; installer elevated.
5. **The only server-level grant.** `GRANT CREATE ANY DATABASE` to the API login, on `GHOSTSQL` only, so the restore
   rehearsal can create and drop `GHOST_SCRATCH_RESTORE_*`. SQL Server cannot scope that permission to a name, which
   is exactly why the instance is ours and not the machine's existing one.

## Cases

| The PC | What happens |
| --- | --- |
| No SQL Server | Install `GHOSTSQL` from the media (10-20 minutes), then the database |
| SQL Server, no GHOST database | Install `GHOSTSQL` and use it; `-UseExistingInstance` reuses the machine's instance and is logged as non-standard |
| SQL Server with a GHOST database | Use that instance, never fork a second one |
| More than one instance, one hosts GHOST | Use it |
| More than one instance, none hosts GHOST | Install `GHOSTSQL` |
| Instance older than SQL Server 2016 | Refuse to use it, offer `GHOSTSQL` alongside |
| Instance installed but stopped | Start it; if it will not start, stop before changing anything and say why |
| Current user is not sysadmin on the instance | Stop before any change and print the SQL to run as the real admin |
| Second install over an existing install | Refresh files and services, keep secrets, data and backups, keep the old program folder as `app.prev` |
| Upgrade with schema changes | Backup and `RESTORE VERIFYONLY` first; migrations run only after the owner approves them |
| Update package, no SQL Server on the PC | Refuse and name the setup package |

The database is never touched by an upgrade except by migrations, which are additive and gated on approval. Uninstall
never removes the instance or its data.

## The database

Create `GHOST` after the typed `CREATE GHOST`; apply migrations with `ghost-migrate.exe` through
`Apply-Migrations.ps1`; create the first admin with `GHOST.Bootstrap.exe`; load `seed\venue-seed.json` only on a new
database. Backups to `C:\GHOST\backups` at 3 AM and on every shift close, last 7 kept, and the backup target must be a
different physical device from the system disk (the product refuses a same-volume copy). The restore rehearsal creates,
restores, compares and drops `GHOST_SCRATCH_RESTORE_*` only, with the name guard checked before the first connection.

## Verification levels

| Level | What counts as evidence |
| --- | --- |
| Exists in code | The file, function and line in the repository |
| Logic sound | Installer logic tests in `scripts/release/tests/`, run in CI on every package build |
| Tested | A clean Windows 11 install from the exact artifact, network adapter disabled, on a VM or a spare PC |
| Actually worked | The venue PC: install, restart, both screens, a full shift, a backup, the restore rehearsal, 1920x1080 screenshots |

Standing as of 11 Dec 2026: the 80 mm print path is **not verified** and is reported as pending, because the printer
is deferred and will be tested by the owner at home before the case goes to the venue. CI proves the code on SQL Server
2025 Developer in Linux; Express on Windows is only proven by the clean-machine step.

## Pinned media

`deploy/prereq/prereq.lock.json` pins each bundled installer by exact byte count and SHA256. The media is never
committed. `scripts/release/fetch-prereqs.sh` downloads it and fails on any mismatch; the release workflow verifies the
Microsoft Authenticode signature on Windows before packaging. To move to a new SQL Server build: replace the URL and
version in the lock, run `fetch-prereqs.sh --record`, review the new hash in the diff, and let CI prove the signature.

## Not in the tree yet

Steps 2 to 4 of this change (the preflight check script, the SQL install path and the service-account change) are not
written yet. This page is the reference they must match.
