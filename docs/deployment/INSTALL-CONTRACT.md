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
2. **Which SQL Server.** `GHOSTSQL` (the instance this product installs) if it exists. Otherwise the instance that
   already hosts a GHOST database. Otherwise: if the machine has no SQL Server at all, install `GHOSTSQL` from the
   bundled media; if the machine already has any SQL Server that GHOST did not install, **stop** and require a reviewed
   plan (see "SQL Server already on the machine"). `-UseExistingInstance` is withdrawn: reusing a machine's own
   instance is now a reviewed plan, not a switch.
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
| `GHOSTSQL` already exists (installed by GHOST) | Use it, subject to the edition gate; this is the normal upgrade path |
| Any SQL Server GHOST did not install, no GHOST database | **Stop.** A reviewed plan is required first: the bundled 2025 media replaces shared files in the earlier edition automatically (see below) |
| SQL Server with a GHOST database | Use that instance, never fork a second one; subject to the edition gate |
| More than one instance, one of them `GHOSTSQL` | Use `GHOSTSQL` |
| More than one instance, none is `GHOSTSQL` | **Stop.** Reviewed plan |
| Instance older than SQL Server 2016 | **Stop.** Reviewed plan; installing 2025 beside it would replace its shared components |
| Instance installed but stopped | Start it; if it will not start, stop before changing anything and say why |
| Current user is not sysadmin on the instance | Stop before any change and print the SQL to run as the real admin |
| Second install over an existing install | Refresh files and services, keep secrets, data and backups, keep the old program folder as `app.prev` |
| Upgrade with schema changes | Backup and `RESTORE VERIFYONLY` first; migrations run only after the owner approves them |
| Update package, no SQL Server on the PC | Refuse and name the setup package |

The database is never touched by an upgrade except by migrations, which are additive and gated on approval. Uninstall
never removes the instance or its data.

## SQL Server already on the machine

Microsoft's SQL Server 2025 terms carry an Important Notice: installing 2025 on a server or device that runs a
supported earlier edition automatically updates and replaces certain files or features inside that edition, the
behaviour cannot be switched off, removing the replaced files may break the earlier edition and the originals may not
be recoverable, and installing on such a device is consent to those updates in every copy of SQL Server on it.

A separate `GHOSTSQL` instance is therefore **not** zero impact on a machine that already runs SQL Server. The
installer stops when it finds any SQL Server it did not install and asks for a reviewed plan: which instance, what
gets replaced, what else on that machine depends on those files, and a verified backup of the other instance taken
before anything runs. A machine with no SQL Server has none of that risk and installs normally, which is the path the
venue PC is on.

The installer does not guess. It lists every SQL Server instance it can see with its edition, version, service state
and whether that instance already holds the GHOST database, and then decides: `GHOSTSQL` itself is reused; the one
instance that already holds GHOST is reused (this is an upgrade); no SQL Server at all installs `GHOSTSQL`; anything
else stops, printing what it found and why, with the machine untouched. An instance it cannot read stops it too, since
an unreadable instance is not evidence of a safe one. A PC with no SQL Server sees none of this: no extra screen, no
extra question, no extra step.

One consequence, said plainly: **a PC that already runs SQL Server cannot be used to rehearse a fresh install**, the
developer's own laptop included. Upgrading an existing GHOST installation on such a PC still works, because nothing new
is installed there; it is the first install that stops.

**The edition gate.** Before either reuse path is taken, the edition of the instance being reused is read from
`SERVERPROPERTY('EditionID')` - a stable number, while the edition string varies by bitness and licensing model. Express,
Express with Advanced Services, Standard, Enterprise, Enterprise Core-based and Web are allowed. **Developer and
Evaluation stop the install**: Microsoft's terms forbid using either in a production environment, and Evaluation
additionally stops running one hundred eighty (180) days after it is installed, which at a venue is a database that dies
mid-year without notice. An edition this installer does not recognise also stops, because an edition nobody can classify
is not evidence of a safe one.

**The restore rehearsal on an instance GHOST did not install.** The rehearsal creates and drops a
`GHOST_SCRATCH_RESTORE_*` database, which needs `CREATE DATABASE`. On `GHOSTSQL` the service account is sysadmin on the
instance GHOST created, so it works. On an instance GHOST did not install it is only `db_owner`, so the rehearsal
reports a permission error while sales, reports and backups keep working. The installer says so during the install and
prints the statement a server administrator runs once on that instance:

```sql
USE master;
GRANT CREATE ANY DATABASE TO [NT AUTHORITY\SYSTEM];
```

It does not grant it itself. The installer only changes permissions on the instance it creates, and a server-level grant
on someone else's instance belongs to that instance's owner. Post-handover improvement, recorded and not done: the
product's entire server-level SQL surface is `db_owner` on GHOST plus `CREATE ANY DATABASE` (no `CREATE LOGIN`, no
`ALTER ANY`, no `xp_cmdshell`), so `GHOSTSQL` could drop `NT AUTHORITY\SYSTEM` from sysadmin and hold exactly those two
rights instead. That needs a real Windows machine to prove, so it waits.

The only way past that gate is `-AllowNonProductionEdition` **and** typing the edition's own name at the prompt: the
switch alone would let a script through with nobody looking, the prompt alone would let someone press Enter. Both, with
the edition id and the clause that was overridden, are written into the install log, so an upgrade on a test machine
reads as a deliberate decision. Nothing is stored anywhere: it applies to one run on one machine, because a saved flag
would quietly become the default for the next person.

## Redistribution and acceptance

Microsoft's terms for Express (section 2.b) allow distributing the object code inside programs we develop, on
conditions: the setup travels only as part of our setup program and unmodified; our programs add significant primary
functionality; distributors and external end users must agree to terms that protect the software at least as much as
Microsoft's; our programs carry a valid copyright notice; and we indemnify Microsoft.

Where each piece lives in the package:

| Requirement | Where it lives |
| --- | --- |
| The media, unmodified | `prereq\SQLEXPR_x64_ENU.exe`, hash-pinned in `deploy/prereq/prereq.lock.json`, Authenticode-checked on Windows CI |
| The applicable terms, readable offline | `prereq\SQL_Server_2025_Express_License_Terms.pdf`, the exact Microsoft document, pinned and checked the same way |
| The notice | `THIRD_PARTY_NOTICES.md` in the package root |
| Acceptance before a silent install | The installer prints where the terms are, says that continuing accepts them, and requires an explicit confirmation before it runs setup with `/IACCEPTSQLSERVERLICENSETERMS`. Nothing is accepted silently on the owner's behalf |
| Terms the owner accepts at handover | A GHOST licence document carrying the protective terms, the copyright notice and the Microsoft indemnity. **It does not exist yet** |

Not applicable: the hosting section (GHOST is not a hosting service) and the Developer-edition restrictions (GHOST
ships Express; the CI container runs Developer for tests only). The CI signature check proves who made the file; it
says nothing about acceptance, which is the installer's job.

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

Steps 2 to 4 of this change are not written yet, and this page is the reference they must match:

- the preflight check script, including the stop on any SQL Server GHOST did not install;
- the SQL install path, including the acceptance prompt and the terms file in the package and in the lock;
- the service-account change (API as `NT SERVICE\GHOSTAPI`, frontend as `LocalService`);
- the GHOST licence document the owner accepts at handover (the owner's decision, not the installer's).
