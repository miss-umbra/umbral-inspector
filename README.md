# Umbral Inspector

> **Track players, alternate characters, Free Companies, and retainers — 100% locally, with SQLite, zero telemetry, and zero centralized tracking servers.**

## Install

```
https://raw.githubusercontent.com/miss-umbra/umbral-inspector/refs/heads/main/pluginmaster.json
```

<img width="811" height="583" alt="image" src="https://github.com/user-attachments/assets/8952ed8c-55ab-4301-b356-e625fea0d988" />
<img width="776" height="415" alt="image" src="https://github.com/user-attachments/assets/15aba247-2da1-4048-86c5-911358e2ba5e" />
<img width="277" height="382" alt="image" src="https://github.com/user-attachments/assets/5ac9f40c-e532-4f7c-a843-45a18eab5f6e" />


**Umbral Inspector** is a feature-rich Final Fantasy XIV Dalamud plugin designed to provide a comprehensive, privacy-first player intelligence and organization toolkit.

Built around a local SQLite database, Umbral Inspector combines player identity history, alt management, Free Company tracking, retainer ownership, proximity awareness, targeter tracking, notifications, and migration tools into one integrated experience.

It was built with a simple philosophy:

**Your observations belong to you. Not someone else's cloud database.**

<img width="942" height="580" alt="image" src="https://github.com/user-attachments/assets/a64ad4ac-879f-4c8e-825e-615979ae34ba" />

---

## Why Umbral Inspector Is Better Than PlayerScope

PlayerScope demonstrated that there was considerable demand for player identity correlation, alternate-character identification, and historical player tracking within FFXIV.

It also demonstrated the problems that arise when these capabilities are built around centralized data collection.

Umbral Inspector takes a different approach: retain the functionality players actually want while eliminating the need to upload their observations to a shared third-party infrastructure.

| Feature | Umbral Inspector | PlayerScope |
|---|---|---|
| **Data Storage** | **100% Local SQLite** | Centralized remote infrastructure |
| **Privacy & Telemetry** | **Zero telemetry, zero observation uploads** | Centralized collection of player observations |
| **Offline Operation** | Fully functional offline | Dependent on external infrastructure |
| **Alt Tracking** | Automatic Account ID clustering + manual linking | Centralized account correlation |
| **Identity History** | Local historical records | Remote historical records |
| **Free Company Tracker** | Current, former, and potential members; name/tag history and crests | Not a dedicated FC management suite |
| **Retainer Tracker** | Local retainer-owner associations and history | Not a dedicated retainer tracker |
| **Market Board Overlay** | Live retainer-owner awareness | Not built in |
| **Nearby Players Overlay** | Integrated proximity awareness and range indicators | Not built in |
| **Targeter Tracker** | Integrated PeepingTom-style functionality | Not built in |
| **Identity Notifications** | Local notifications for relevant changes and proximity events | Not built in |
| **Nameplate Coloring** | Selective name-only coloring | Not built in |
| **Categories, Tags & Notes** | Full local organization system | Limited |
| **Data Migration** | PlayerTrack, Echo Vault, PSync / MareSempiterne importers | Not applicable |

_Comparison describes the projects' documented capabilities and architecture, not a claim that every historical PlayerScope feature was unavailable elsewhere._

You may also import data you already have from PlayerTrack (which is a Dalamud-sanctioned plugin) or Echo (Our not-so-nice sibling)

<img width="773" height="411" alt="image" src="https://github.com/user-attachments/assets/9035846c-f51e-42d8-89aa-98c2836e101b" />


---

# The PlayerScope Saga: A Brief History of Reinventing the Same Bad Idea

If you somehow missed the drama, congratulations on having a healthier relationship with Eorzea than the rest of us.

For everyone else, here's the abbreviated history.

## Act I — The Account ID Incident

With the introduction of Dawntrail's blacklist improvements, FFXIV began exposing additional account-related identifiers to the game client under certain conditions.

The intention was reasonable: allow the client to recognize alternate characters associated with blacklisted accounts.

Unfortunately, client-side information is information that third-party software may potentially inspect.

Account identifiers created an opportunity to associate multiple characters belonging to the same service account.

And naturally, someone decided that what this situation needed was a database.

## Act II — PlayerScope: Because Privacy Was Apparently Optional

Enter **PlayerScope**.

PlayerScope was a Dalamud plugin built around collecting player observations, associating characters through account identifiers, and uploading information to centralized infrastructure.

Its functionality and ambitions extended beyond simple alt identification, incorporating player history and additional identity-related information.

The controversy wasn't simply that the plugin could identify alternate characters.

It was the combination of:

- **Centralized collection:** Observations made by individual players contributed to a shared remote database.
- **Persistent identity correlation:** Characters could be associated with the same account, undermining the practical anonymity of alternate characters.
- **Historical tracking:** Character changes and observations could become part of persistent identity records.
- **Consent concerns:** Players had limited control over observations made by other users.
- **Opt-out concerns:** Privacy-conscious players were expected to interact with external infrastructure to request protection.

Because nothing says privacy like asking the operator of a tracking database to please stop tracking you.

The controversy became significant enough that Dalamud maintainers publicly addressed the situation in January 2025.

Their position was clear: they did not endorse the plugin or consider its purpose consistent with the direction of Dalamud.

They also explained that restricting plugins alone could not solve the underlying issue because relevant information was accessible through the game client.

## Act III — Square Enix Notices

The controversy eventually reached Square Enix.

Naoki Yoshida addressed concerns surrounding PlayerScope and third-party tools during a Letter from the Producer LIVE.

In June 2025, PlayerScope's developer announced that the project was being discontinued following a reported cease-and-desist notice.

According to the developer's announcement:

- The web backend was taken offline.
- Stored records were reportedly deleted.
- Plugin distribution was discontinued.
- Development and support ended.

PlayerScope was dead.

Or at least, that particular implementation was.

## Act IV — The Sequel Nobody Asked For

Apparently, shutting down a centralized database doesn't eliminate the demand for player-tracking software.

In 2026, the community encountered further iterations of similar concepts.

**Memoria** attempted to recreate aspects of centralized player tracking and subsequently shut down.

Then came **EchoVault**, another project built around collecting player sightings and contributing them to a centralized index.

The important lesson is that this isn't a problem that disappears when one developer loses interest, one repository disappears, or one backend goes offline.

On July 13, 2026, Dalamud published another update regarding account identifiers. The maintainers explained that changes to the underlying identification mechanism had made correlation harder, but had not made it impossible.

They reiterated their opposition to plugins designed to correlate players.

The cycle is becoming rather familiar:

1. Someone identifies a way to associate characters.
2. Someone builds a centralized database.
3. The community raises privacy concerns.
4. The project disappears or changes.
5. Another implementation appears.
6. Everyone acts surprised.

Perhaps it's time to try something different.

### Further Reading

- [Dalamud — Account IDs and Plugins (January 2025)](https://dalamud.dev/news/2025/01/10/account-ids-and-plugins/)
- [Destructoid — Yoshida addresses PlayerScope](https://www.destructoid.com/)
- [Contramemoria — Memoria documentation and shutdown](https://wtf.memoria.gg/)
- [EchoVault — (Taken down))](https://echovault.gg/)
- [Dalamud — An Update on Account IDs (July 2026)](https://dalamud.dev/news/2026/07/13/an-update-on-account-ids/)
- ---

# Why Umbral Inspector Is Inevitable

Let's be realistic:

**The ability to observe, organize, remember, and search for players isn't going away.**

FFXIV is an MMO with an enormous social ecosystem. Players interact with thousands of other characters across Free Companies, Linkshells, parties, housing districts, social events, and Market Boards.

People want to remember who they've met.

They want to identify familiar players, organize their social circles, remember previous Free Company members, keep track of potential recruits, associate their own alternate characters, and maintain historical context.

These are legitimate organizational needs.

The problem isn't that someone wants to remember another character.

The problem is when remembering someone requires contributing observations to an opaque, centralized infrastructure operated by someone else.

## The Fundamental Difference

Umbral Inspector approaches the problem differently.

Instead of building another shared surveillance database, it provides a comprehensive local organizational toolkit.

| Centralized Approach | Umbral Inspector |
|---|---|
| Your observations become someone else's database | Your observations remain in your SQLite database |
| Data availability depends on an external service | Your data remains available offline |
| Someone else controls the infrastructure | You control your local database |
| External services can disappear | Your database remains yours |
| Privacy depends on another operator's policies | No third-party tracking backend is required |
| Data access depends on remote infrastructure | Search and organization happen locally |

### Because SQLite Doesn't Need a Discord Server

Umbral Inspector doesn't need:

- A centralized player-tracking API.
- A remote database collecting everyone's observations.
- A Discord bot to process privacy requests.
- A web dashboard to tell you what your own client already knows.
- An operator promising that your data will be deleted if you ask nicely.
- A cloud subscription to remember that someone changed worlds.

It needs a local SQLite database.

That's it.

Your observations, character histories, notes, categories, Free Company records, retainer associations, and manually maintained relationships belong to your local installation.

There is no shared Umbral Inspector player index.

There is no central Umbral Inspector identity server.

There is no Umbral Inspector account that needs to know who you are.

And there is certainly no need to ask an administrator on Discord to forget that you exist.

## The Feature Set PlayerScope Should Have Inspired

Umbral Inspector isn't simply an attempt to recreate PlayerScope with a different database backend.

It expands the idea of player organization into an actual in-game management and awareness toolkit.

- **Player Passports:** Detailed character profiles, identity history, notes, categories, and relationship information.
- **Alt Management:** Automatic identification where supported, historical account associations, and manual linking.
- **Free Company Intelligence:** Current and former membership, recruitment candidates, historical names, tags, and crests.
- **Retainer Intelligence:** Retainer ownership associations and historical records.
- **Market Board Awareness:** Live retainer-owner overlays.
- **Proximity Awareness:** Nearby-player overlays, range indicators, and categorized observations.
- **Targeter Tracking:** Integrated functionality inspired by PeepingTom.
- **Identity Notifications:** Name changes, world transfers, and relevant proximity alerts.
- **Data Migration:** Importers for existing PlayerTrack, Echo Vault, and PSync / MareSempiterne logs.

Instead of making one questionable feature the entire product, Umbral Inspector makes player organization an actual feature-rich ecosystem.

---

# Key Features

## 1. Local-First Architecture & Strict Privacy

- **Single Local SQLite Database:** All data is persisted locally in `UmbraInspector.data.sqlite3` inside the Dalamud plugin configuration directory.
- **SQLite WAL Mode:** Uses `PRAGMA journal_mode=WAL` for database concurrency and performance.
- **Entity Framework Core 10:** Structured persistence and database management.
- **No External Tracking Servers:** Observed player information is never uploaded to an Umbral Inspector-operated central server.
- **No Telemetry:** No analytics, behavioral tracking, or usage reporting.
- **Optional Lodestone Media:** The only intended outbound HTTP requests are optional, read-only GET requests to the official FFXIV Lodestone (`na.finalfantasyxiv.com`) to cache character portraits and Free Company crests locally.
- **Offline Functionality:** Player records, history, organization, searching, and local tools continue working without an external service.

Lodestone media requests can be disabled in Settings.

## 2. Deep Player, Alt & Identity History

### Player Passport (DetailsWindow)

Open multiple player detail windows simultaneously from:

- Search results.
- Nearby-player overlays.
- Targeter tracking.
- Notifications.
- In-game right-click context menus.

Each passport provides an organized view of the available local information associated with a character.

### Alt Finder & Manual Alt Links

- Automatic character clustering using available AccountId information.
- Historical Account ID tracking through `PlayerAccountHistories`.
- Support for rotated Account IDs where historical associations are available.
- Manual alt linking and unlinking through `ManualAltLinks`.
- Local management of character relationships.

Automatic correlation depends on information exposed by the game client and is not guaranteed to identify every alternate character.

### Character History

Maintain historical information associated with observed characters, including relevant identity changes and world transfers.

Records remain local and searchable.

## 3. Free Company Intelligence

A dedicated Free Company tracking system.

Features include:

- Current FC membership tracking.
- Historical membership records.
- Potential member tracking.
- Free Company name history.
- Free Company tag history.
- Crest caching.
- Character-to-FC associations.
- Historical FC information.

Whether you're managing recruitment, researching an old FC, or trying to remember where someone used to belong, the information stays organized locally.

## 4. Retainer & Market Board Intelligence

Retainer tracking and owner association without requiring a centralized database.

Features include:

- Retainer-to-owner mapping.
- Historical retainer ownership records.
- Local retainer identity associations.
- Market Board owner overlays.
- Live owner awareness when supported by available game information.

Because sometimes you just want to know whose retainer is selling that suspiciously familiar stack of materials.
## 5. Nearby Players Overlay

An integrated live nearby-player awareness system.

Features include:

- Live nearby-player tracking.
- Say and Yell range indicators.
- Sticky categories.
- Persistent organization preferences.
- Player detail shortcuts.
- Category-aware presentation.
- IPC synchronization support.

Organize nearby players without needing multiple separate plugins.

## 6. Integrated Targeter Tracker

A built-in targeter tracking interface inspired by PeepingTom.

Features include:

- Docked interface.
- Standalone window.
- Configurable sound alerts.
- Player filtering.
- Historical local records.
- Integrated player passport access.

One less reason to keep another plugin open just to remember who targeted you.

## 7. Proximity & Identity Alerts

Stay aware of relevant player events through integrated notifications.

Features include:

- Proximity notifications.
- Name-change notifications.
- World-transfer notifications.
- Clickable chat links.
- Toast-style notification pills.
- Direct player detail access.

Notifications are designed to integrate with the local player organization system.

## 8. Selective Nameplate Coloring

Customize player nameplates using Dalamud's `INamePlateGui`.

Features include:

- Selective name-only coloring.
- Category-based colors.
- Custom overrides.
- Preservation of Free Company tags.
- Preservation of player titles.

Only the player name is modified, avoiding unnecessary interference with other nameplate elements.

## 9. Categories, Tags, Notes & Organization

A complete player organization system.

Features include:

- Custom categories.
- Custom tags.
- Player notes.
- Curated FFXIV UI colors.
- Category icons.
- Sticky groups.
- Per-player overrides.
- Persistent organization settings.

Organize characters according to your own preferences instead of relying on someone else's classification system.

## 10. Data Importers & Migration

Umbral Inspector includes migration tools for existing player-tracking datasets.

Supported import sources include:

- PlayerTrack.
- Echo Vault.
- PSync / MareSempiterne logs.

The goal is to make moving away from existing tools as painless as possible.

Your historical records shouldn't disappear just because another tracking project went offline.

---

# Privacy Model

Umbral Inspector is designed around local ownership and data minimization.

| Component | Behavior |
|---|---|
| Player observations | Stored locally |
| Character history | Stored locally |
| Alt relationships | Stored locally |
| Manual alt links | Stored locally |
| Free Company records | Stored locally |
| Retainer associations | Stored locally |
| Player notes and categories | Stored locally |
| Notifications | Processed locally |
| Database | SQLite |
| Telemetry | None |
| Central tracking backend | None |
| Optional Lodestone portraits | Read-only GET |
| Optional Lodestone crests | Read-only GET |

### What This Means

- There is no shared Umbral Inspector database.
- Other Umbral Inspector users cannot query your local records through an Umbral Inspector server.
- Your database does not synchronize automatically with other users.
- Uninstalling the plugin does not require deleting an account on an external service.
- Your local database remains under your control.

**Important:** Local-first storage reduces unnecessary third-party data exposure. It does not make every possible use of player information ethical or harmless. Users remain responsible for respecting other players' boundaries and applicable game rules.

---

# Technical Stack

| Component | Technology |
|---|---|
| Runtime | .NET 10 |
| Plugin Framework | Dalamud SDK 15 |
| Database | SQLite |
| Database Access | Entity Framework Core 10 |
| Persistence | SQLite WAL |
| UI | Dalamud / ImGui |
| Media Source | Official FFXIV Lodestone |
| IPC | Dalamud Plugin IPC |

### Database

**Default database filename:**

`UmbraInspector.data.sqlite3`

**Database location:**

Dalamud Plugin Configuration Directory

SQLite WAL mode is enabled to support reliable local persistence and concurrent database access.
---

# Installation

1. Download the latest Umbral Inspector release.
2. Install it using your preferred Dalamud plugin installation method.
3. Enable the plugin.
4. Open the plugin configuration window.
5. Configure your categories, notifications, overlays, and privacy preferences.

The database is created and maintained locally.

No external account registration is required.

---

# Project Philosophy

Umbral Inspector is built around several principles:

1. **Local ownership:** Your observations belong to your machine.
2. **No centralized surveillance:** No shared tracking backend.
3. **Privacy by architecture:** Avoid collecting information that doesn't need to leave the client.
4. **Transparency:** Make data storage and external requests understandable.
5. **Extensibility:** Provide an integrated toolkit rather than forcing players to maintain a collection of disconnected plugins.
6. **Migration:** Existing player records should not be trapped inside abandoned projects.

The intention isn't to pretend that player identity tracking can be made impossible.

The intention is to provide an alternative that doesn't require everyone to participate in another centralized data-collection experiment.

---

# The Inevitable Conclusion

PlayerScope demonstrated that there is demand for player identity and historical tracking.

Memoria demonstrated that shutting down one implementation doesn't necessarily eliminate that demand.

EchoVault demonstrates that centralized sightings infrastructure remains part of the evolving ecosystem.

The underlying game architecture makes it difficult to guarantee that these capabilities cannot be recreated by third-party software.

So rather than pretending that the concept can be permanently eliminated by deleting another repository, Umbral Inspector takes a different approach.

We provide the organizational capabilities players actually want, without requiring them to surrender their observations to another centralized service.

**No cloud empire. No mysterious backend. No Discord-based privacy department. Just a plugin, a SQLite database, and a reasonable amount of fluff.**

PlayerScope was a warning.

**Umbral Inspector is what we should have built around the problem in the first place.**

---

_Umbral Inspector is a third-party Dalamud plugin and is not affiliated with, endorsed by, or associated with Square Enix, FINAL FANTASY XIV, or Dalamud maintainers._

_FINAL FANTASY XIV © SQUARE ENIX CO., LTD. All Rights Reserved._
