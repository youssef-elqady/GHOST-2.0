# Third-party notices

## next-shadcn-admin-dashboard (design reference)

Parts of the admin layout (stat cards, chart card, grouped sidebar patterns) were adapted from the layout ideas of
https://github.com/arhamkhnz/next-shadcn-admin-dashboard, re-implemented for this project (Arabic, RTL, own palette and data).
No source files were copied. The project is MIT licensed:

MIT License. Copyright (c) the repository author (arhamkhnz). Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files, to deal in the software without restriction, subject to including the copyright notice and this permission notice in copies or substantial portions of the software. The software is provided "as is", without warranty of any kind.

## Opening recitation (audio)

`frontend/public/brand/opening-recitation.mp3` is joined from three per-ayah recordings of Sheikh Mohamed Siddiq Al-Minshawi (Murattal), taken from the public archive everyayah.com: the basmala (whole), the last phrase of At-Talaq 2 and the first phrase of At-Talaq 3 (the two phrases shown on the splash):
https://everyayah.com/data/Minshawy_Murattal_128kbps/001001.mp3, https://everyayah.com/data/Minshawy_Murattal_128kbps/065002.mp3, https://everyayah.com/data/Minshawy_Murattal_128kbps/065003.mp3

## NBomber 4.1.0 (load and concurrency test)

`backend/tests/GHOST.LoadTests` uses NBomber, pinned to exactly **4.1.0**, the last release published under the Apache
License 2.0 (https://github.com/PragmaticFlow/NBomber, licence text at
https://github.com/PragmaticFlow/NBomber/blob/v4.1.0/LICENSE). NBomber 5.x and 6.x ship a commercial licence: 6.x is
free for personal and academic use only and states that any use by or for an organisation needs a paid licence, so the
version is pinned and never floated. The package is used by a test project only; no NBomber code is shipped in the
release package.

## Microsoft SQL Server 2025 Express (bundled installer media)

The release package carries Microsoft's own `SQLEXPR_x64_ENU.exe` (SQL Server 2025 Express, engine only) in `prereq/`,
because the venue PC has no internet and the database engine has to be installed from the package. The file is
unmodified, is not committed to this repository, and is fetched at build time and verified against
`deploy/prereq/prereq.lock.json` (exact byte count and SHA256) and against its Microsoft Authenticode signature.
Microsoft distributes SQL Server Express free of charge and states that it is intended for redistribution by ISVs
(Download Center, SQL Server 2025 Express). The licence terms travel with the installer and are accepted on the
machine by the setup command (`/IACCEPTSQLSERVERLICENSETERMS`); GHOST does not modify, repackage or rebrand it.
Express edition limits that apply to the venue database: one socket or four cores, a 1,410 MB buffer pool, and 50 GB
per database.
