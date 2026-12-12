# WG-Easy Desktop (Windows)

Runs the wg-easy web UI on this PC in its own app window. Double-click
`WG-Easy.exe` in the repository root. Closing the window stops everything.

## What it is (and isn't)

A **local preview** of the wg-easy admin UI. Windows has none of the Linux
tools wg-easy drives (`wg`, `ip`, `iptables`), so on Windows:

- no VPN tunnel runs and no device can connect;
- keys are not generated, so client configs and QR codes are blank templates.

To run the real VPN, deploy the Docker image on a Linux server with
`docker-compose.yml`.

## How it works

`WG-Easy.exe`:

1. maps `desktop-app\runtime` to a spare drive letter (wg-easy keeps its data
   in `\etc\wireguard` of its working drive);
2. starts the bundled server with Node.js on `127.0.0.1:51821`, so it is
   reachable from this PC only (it picks another port if that one is busy);
3. opens it in an Edge (or Chrome) app window with its own profile;
4. stops the server and removes the drive letter when that window closes.

While it runs, a tray icon offers Open, data folder, server log and Quit.
A second double-click opens another window on the running server.

| Path (under `desktop-app\runtime`) | Contents |
|---|---|
| `etc\wireguard\` | Your local wg-easy database. Delete it to start over. |
| `logs\server.log` | Server output from the last run (`server.previous.log` before that). |
| `browser\` | The app window's private browser profile. |

## Building

Needs Node.js and the .NET Framework 4 (included with Windows 10/11).

```powershell
powershell -ExecutionPolicy Bypass -File desktop-app\build.ps1
```

`-SkipInstall` reuses `src\node_modules`; `-LauncherOnly` rebuilds just the
exe. Rebuilding keeps your data and browser profile.

The source change that makes this work on Windows is a non-Linux guard in
`src/server/features/vpn/tunnelRecord.ts` (`writeHookMarker`); Linux is
unaffected.
