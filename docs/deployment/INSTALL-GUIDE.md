# GHOST Install Guide (technician, one Windows PC, no programming needed)
دليل التثبيت مختصر بالعربي في آخر الصفحة.

STATUS: NOT TESTED on a real Windows PC. The package builds (see release notes) but the install, restart, power-cut and restore steps must pass the clean-machine checklist (CLEAN-MACHINE-TEST-CHECKLIST.md) before GHOST is used for real work.

## Before you start
- Windows 11, 64-bit, 10 GB free, administrator rights (INSTALL-CONTRACT.md is the authority on this). Edge or Chrome is only needed if the package has no desktop app (the package now installs GHOST as a Windows app and opens it directly).
- The GHOST release folder (copied to the PC; do not move files out of it). The package carries Microsoft's SQL Server Express installer and its license terms, so nothing is downloaded on the PC.
- Optional: the external backup drive.
- The PC must not already run SQL Server. If it does (any edition, installed by someone else), the installer stops and
  changes nothing, because Microsoft's SQL Server 2025 installer replaces shared files in the earlier edition and that
  cannot be switched off. A PC that already runs GHOST on an older SQL Server still upgrades normally; it is the first
  install there that stops.
- An instance running a Developer or Evaluation edition is refused even on an upgrade: those editions may not be used
  for real work, and Evaluation stops running 180 days after it is installed. For a test machine only, `-AllowNonProductionEdition`
  plus typing the edition's name lets it through, and both are written into the install log.

## Install
1. (Optional, once) Plug in the external drive. Double click `installer\Prepare-BackupDrive.cmd`, type the drive letter. Write down the printed ExternalDriveId (it looks like `<marker>@<volume serial>`). The drive is recognised by the marker plus the volume serial, not by its letter; a copied marker file on another drive is refused.
2. Right click `installer\Install-GHOST.cmd`, choose Run as administrator.
   - With a backup drive: open PowerShell as administrator in the `installer` folder and run `.\Install-GHOST.ps1 -ExternalBackupDir E:\GhostBackups -ExternalDriveId <id>`.
3. The installer checks the PC and verifies the files. If the PC has no SQL Server it shows the Microsoft SQL Server Express license terms that travel in the package (type `O` to open them) and will not install anything until you type `ACCEPT`; the install takes 10 to 20 minutes. It then asks you to type `CREATE GHOST` to make a NEW empty database. If a database named GHOST already exists it stops and changes nothing.
4. When it says the API is READY, answer `y` to create the first Admin account and follow the prompts (it asks you to type a confirmation phrase and a password).
5. Two icons on the Desktop: **GHOST Staff** and **GHOST Admin**. Each opens its own screen, and both can be open at once on the one PC (one window per screen, one shared backend and database, the two logins stay separate). The GHOST icon in the Start Menu, and the shortcut that starts with Windows, open the picker: it asks which screen to open and then opens that screen. Nothing opens a screen on its own.

## Upgrade (a newer package on a PC that already runs GHOST)
1. Copy the new release folder to the PC (anywhere; do not move files out of it).
2. Right click `installer\Install-GHOST.cmd`, Run as administrator. It finds the existing installation and its database and prints UPGRADE.
3. It stops the services, moves the old program to `C:\GHOST\app-previous`, copies the new files and starts the services. The database, its data, the users and the backups are not touched: no database question, no schema change, no starting data.
4. Run `Check-GHOST.ps1`. If `/health/ready` reports pending migrations, apply them only with the owner's written approval.
5. Once the upgrade is checked, delete `C:\GHOST\app-previous`.

## Check
Run `installer\Check-GHOST.ps1` in PowerShell: every line must say OK, including "Listening on this PC only".

## Daily life
- GHOST starts by itself when Windows starts. The screen opens only after the database is ready.
- If a service crashes Windows restarts it (after 5, 15, then 60 seconds).
- Backups: every day at 03:00 and every time a shift closes, into `C:\GHOST\backups` (last 7 kept) and, if the drive is plugged in, onto the external drive. A missing or wrong drive never blocks work: GHOST shows an alert.

## After a power cut
Start the PC. GHOST marks sessions that were running as needing review. The Admin opens the overview, sets the real end time for each and approves. GHOST never guesses the cut moment.

## Restore (technician only, never on the live database)
Run `installer\Test-BackupRestore.ps1` as administrator: it restores the newest backup into a scratch database called `GHOST_RestoreTest`, counts the rows, and drops it again. The live database is never touched. The Arabic one-page runbook is `docs\deployment\RESTORE-RUNBOOK-AR.md`. Never restore over the live database without the owner's written approval.

## Uninstall
Right click `installer\Uninstall-GHOST.cmd`, Run as administrator. It removes services and icons. The database and backups are kept. Backups can be deleted only by running `Uninstall-GHOST.ps1 -RemoveBackups` and typing `DELETE BACKUPS`. The database is never deleted by GHOST tools.

## Problems
- Egypt summer time: GHOST reads the shop's day and its timestamps from the Windows time-zone rules for Cairo, and the offline PC only has the rules that came with its Windows updates. After a big Windows update (and once before the first summer after install), run `installer\Check-GHOST.ps1`: it prints the time zone it found and the offset in force now. If the offset stays +02:00 in summer when Cairo is on +03:00, the PC's time-zone data is out of date: apply the Windows update that refreshes it. Until then every day boundary and every printed time is an hour off, and the API says so in its startup log.
Logs: `C:\GHOST\logs` (api and frontend, install-*.log). Run Check-GHOST.ps1 and send its output plus the latest log to the developer. Do not send passwords or connection strings.

## بالعربي (مختصر)
1. انسخ مجلد GHOST على الجهاز. لو مفيش SQL Server حط ملف SQL Server Express في مجلد prereq.
2. كليك يمين على Install-GHOST.cmd ثم Run as administrator.
3. اكتب CREATE GHOST لما يسألك (هيعمل قاعدة جديدة فاضية فقط، ولو فيه قاعدة بنفس الاسم هيقف من غير ما يلمسها).
4. أنشئ حساب الأدمن الأول لما يسألك.
5. توقيت مصر الصيفي: الجهاز بياخد قواعد التوقيت من ويندوز نفسه، فبعد أي تحديث كبير لويندوز (وكمان مرة قبل أول صيف بعد التركيب) شغّل Check-GHOST.ps1: بيقول لك المنطقة الزمنية والفارق الحالي. لو الفارق فضل +02:00 في الصيف و القاهرة على +03:00 يبقى تحديثات التوقيت في ويندوز قديمة ولازم تتحدّث، وإلا كل بداية يوم وكل وقت مطبوع يبقى ساعة غلط.
6. على سطح المكتب أيقونتين: GHOST Staff و GHOST Admin، وكل واحدة بتفتح شاشتها والاتنين ينفع يبقوا مفتوحين مع بعض. الإزالة لا تحذف القاعدة ولا النسخ الاحتياطية.
