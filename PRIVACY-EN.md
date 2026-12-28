# Privacy and the data we send

[Back to README](./README-EN.md) | [日本語](./PRIVACY.md)

**Last updated: 2026-12-18**

This page lists the information More Roles Plus (MRP) sends from your device and what it is used for. There are no ads or usage analytics.

## 1. What is sent, and where

| When | Sent to | Information | Purpose |
| :--- | :--- | :--- | :--- |
| At startup (PC version) | GitHub | Only a request for the latest release | Update notice |
| The first time you join a lobby on MRP Server | MRP Server (`amongus.nkzk.win`) | In-game name | Creating your MRP account |
| While you are in a lobby on MRP Server (every 8 seconds) | MRP Server | Account ID, lobby code | Showing the ranks and items of people in the same lobby |
| When you create a lobby on MRP Server | MRP Server | Lobby code, MRP version | Telling players which MRP version the lobby needs, and checking server features |
| When you buy something in the shop, or a ranked match ends | MRP Server | Account ID, item bought, lobby code, winners (their numbers in the lobby) | Shop and ranked matches |
| When you send a bug report | MRP Server → the team's Discord | See "2. Bug reports" below | Investigating the bug and replying |
| While you have a sent report (every 3 minutes in the lobby) | MRP Server | Report number and that report's key | Telling you about replies from the team |
| While you use voice chat | MRP Server (relay) or LAN | Microphone audio | Delivering it to people in the lobby |
| When you join a lobby | The lobby host (through the game connection) | MRP version, plus the names and versions of your other BepInEx mods (up to 24) | Checking for version mismatches and cheat tools |

MRP Server receives your IP address when you connect to it. No MRP data is included in requests to GitHub.

## 2. Bug reports

A bug report is sent only when you press "Send" on the in-game report screen. It contains:

* The text you wrote, and any images or videos you chose
* Your friend code, EOS player ID (PUID) and in-game name
* MRP and Among Us versions, OS, region, language, current screen, and lobby code (if you are in one)
* Screen resolution, GPU, amount of memory, and the names and sizes of the DLLs in `BepInEx/plugins`
* Logs (MRP logs from this launch and the previous one, the BepInEx error log, and Unity's `Player.log`; up to the last 2 MB of each)

Your PC user name is masked in the logs before they are sent. Logs may still contain lobby codes and the names of people who were in the same lobby. Reports are forwarded to the team's Discord, and replies come from there too.

## 3. How to turn it off

You can change these settings in the MRP config file in `BepInEx/config`.

| What to stop | How |
| :--- | :--- |
| Update check at startup | Set `CheckForUpdates` under `[Update]` to `false` |
| Communication with MRP Server (account, rank, lobby information) | Play in a region other than MRP Server. Setting `AutoSelect` under `[Server]` to `false` stops MRP Server from being selected at startup, and setting `AddMrpServer` to `false` removes it from the region list |
| Voice chat | The host setting and your microphone are both off by default |
| Bug reports | Nothing is sent unless you send a report |

Your version and mod list are always sent to the host when you join a lobby.

## 4. What is stored on your device

The following is stored only on your device. Apart from the logs included in bug reports, none of it is sent anywhere.

* Logs: `AppData\LocalLow\Innersloth\Among Us\MoreRolesPlus\Logs` (the oldest are deleted once the total exceeds 300 MB on PC or 50 MB on Android)
* Your MRP account ID and key (`BepInEx/config/MoreRolesPlus/account.json`), and the numbers and keys of reports you have sent (`BepInEx/config/mrp-reports.json`)
* The host's ban list, whitelist and VIP list (friend codes, values derived from PUIDs, and names), and a list of players from the last 5 matches
* Voice chat volume for each person (by friend code)

## 5. Deletion requests and questions

To have your account or reports deleted from MRP Server, or to ask about this page, use the in-game report screen or [GitHub Issues](https://github.com/haru03741-glitch/More-Roles-Plus/issues). Changes to this page will be announced here and in the release notes.
