# GHOST desktop shell (Electron) — design and status

Date: 30 Nov 2026. Status: **code written and exercised on Electron 33; not yet run on
Windows**. No database change, no API change, no frontend change.

This implements Phase 2 of the decision recorded on 25 Nov 2026 (two independent windows,
role picker, backend stays a Windows Service, no login surviving a full close).

## What problem it solves beyond "a nicer launcher"

The browser version shares one refresh cookie (`ghost_refresh`) across every tab. Design
note `docs/AUTH-TAB-ISOLATION-DESIGN-ar.txt` proposed a per-tab session slot in the backend
to fix it. The desktop shell removes the problem at the source instead: each window owns its
own Electron session partition, so each window has its own cookie jar. Two logins cannot
overwrite each other, and no backend change or migration is needed.

Because both partitions are created **without** the `persist:` prefix, they are memory-only:
cookies, localStorage and cache disappear when the app closes. That is exactly the required
"login does not survive a full close" rule, with no cleanup job to trust.

## Components

| File | Role |
| --- | --- |
| `desktop/main.js` | Electron main process: role picker, role windows, service probing, single-instance lock, menu, logging, security hardening |
| `desktop/preload.js` | The only bridge: `window.ghostDesktop` (state, openRole, recheck, retry, quit). Context isolation on, Node off, sandbox on |
| `desktop/renderer/picker.html` | Role picker, RTL Arabic, same dark/gold tokens as the app, self-hosted IBM Plex Sans Arabic |
| `desktop/renderer/offline.html` | Waiting screen when the API or the screen is not up yet; retries itself every 5s |
| `desktop/tools/*` | Test-only: a fake API/frontend pair and a screenshot harness |

## Behaviour

- **Roles.** Staff window loads `/`, Admin window loads `/admin`, each in its own partition
  (`ghost-staff`, `ghost-admin`). Opening a role that is already open focuses that window.
- **Single instance.** One app instance owns all windows. A second launch (including a
  shortcut with `--role=admin`) hands its role to the running instance, which focuses or
  opens that window. This is what makes two desktop shortcuts with two icons safe.
- **No service management.** The shell only reads `GET {api}/health/ready` and `GET {frontend}`
  every 4 seconds. It never starts, stops or restarts the Windows Service or the Next.js
  process; the installer keeps owning that.
- **Waiting screen.** If the frontend is not reachable the role window shows a local page
  (no network) with the service addresses, a manual retry and an automatic retry every 5s.
- **Security.** `contextIsolation: true`, `nodeIntegration: false`, `sandbox: true`, no
  `webview`, permission requests denied (camera, microphone, geolocation), navigation and
  `window.open` restricted to the local frontend origin; anything external opens in the
  default browser.
- **Logging.** `%APPDATA%/GHOST/logs/desktop.log` (rotated at 1 MB), reachable from the
  Help menu, so a venue problem can be diagnosed without a developer.
- **Window state.** Position and size per role are remembered and validated against the
  current monitors, so a window never reopens off-screen.

## Build

Windows build: `npm run dist` / `dist:staff` / `dist:admin` (electron-builder, portable
target, `signAndEditExecutable: true` so the icon and version info are written into the exe).
CI: `.github/workflows/desktop-windows.yml` on `windows-latest`, artifact
`GHOST-desktop-windows`.

On a Linux machine electron-builder cannot edit exe resources without Wine, so
`electron-builder.preview-linux.yml` is provided for a preview build only.

## Verification so far

- `node --check` on every JS file.
- Real run under Xvfb: picker renders, both role windows open, both show the loaded page,
  the waiting screen appears when the frontend is down, single-instance focusing works.
- The **real** frontend (`next build` + `next start` of this branch) was loaded inside the
  shell: the Staff window showed the Staff login screen and the Admin window showed the
  Admin login screen, each in its own window. Screenshots: `desktop/docs/screenshots/`
  (`staff-login-real.png`, `admin-login-real.png`).
- The packaged build (asar, role baked in, no dev paths) starts and opens the right window:
  checked with the Linux dir build; the Windows exe uses the same packaging.
- Closing the app used to throw "Object has been destroyed" from the window-closed handler
  (webContents read after destruction). Found by running it, fixed, re-run clean.
- Windows exe produced by electron-builder (win-unpacked + portable), **not executed**.

## Still open (needs Youssef)

1. Open the built exe on the venue/laptop PC and confirm both windows and the taskbar icons.
2. Phase 3: installer creates the two shortcuts (Staff / Admin) with `desktop/build/icon-staff.ico`
   and `icon-admin.ico`, installs `dist/win-unpacked` under the existing app folder, and the
   uninstaller removes it. Backups, DB and settings stay untouched.
3. Decide whether to buy a code-signing certificate: unsigned exe means a SmartScreen warning
   on first run.
