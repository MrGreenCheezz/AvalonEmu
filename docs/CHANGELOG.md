# Changelog

## 2026-12-09 — Abyssal Depths loot, item recovery, more spell effects, a faster world tick

The world server now handles 355 operations, combining this branch's Dragon Area, Mists and spell work with upstream's recovery operations. The database schema remains v56: this branch's released v54 personal statement and v55 Journey Back block keep their version numbers, while upstream's recovery vaults now run as v56. The migration accepts an already-present v54/v55 column so both branch histories upgrade to the same file. SQLite runs with a write-ahead log, so the first start creates `-wal` and `-shm` files beside `albionlocal.db`; back up `data/` before restarting.

- **Abyssal Depths**: mobs drop their loot; boss and miniboss chests unlock when their guards are gone; floor coffers and chests appear on the client's schedule; souls feed the local three-slot shrine, a resurrection shrine or the soul exit; key deliveries unlock the key chest and its exit; shutdown damage starts at the configured time. All carriable deliveries now use the upstream delivery engine and one shared `Busy`/cancel path; the local layer adds only the three-slot shrine and its reward chests. The branch also keeps upstream's mob camps and shutdown stack details.
- **Item recovery**: vaults from destroyed or removed hideouts move to a city-bank recovery tab, with the configured wait and weight fee. This adds schema v56 and the new recovery handlers.
- **Spell effects**: the merged branch keeps the 123 runnable effect kinds and two intentional no-ops from Day 6, while taking upstream's second-round effects: standing/challenge rewards, Make it Rain silver, hideout spawn buffs, summon repositioning and fire-dragon effects.
- **Performance**: upstream's cheaper mob AI scans, gatherer grid, WAL plus separate save connection, one serialization per broadcast, narrow web/API queries and asynchronous console logging are retained. Console logging no longer lets a paused Windows console block the world.

## 2026-12-08 - Morgana shoes blink VFX

- `DMG_BLINK` now sends the `DMG_BLINK_BUFF` `CastHit` (4089) after the caster's active-effect list and blink
  `ForcedMovement`. Its client spell data uses that hit event for the repeating light VFX, so the buff applied correctly
  before but the visual was missing or differed from the official server.
- Visual-only `applyspell` children with `spellvfx event="OnSpellHit"` get one standalone hit per target. Applied spells
  that already emit a health/energy `CastHit` are left alone, preventing duplicate hit events.

## 2026-12-07 — Dragon key channels stop on movement

- Placing or retrieving a Dragon Area island key now cancels after the player moves more than one metre from
  the interaction position. The key remains carried or stays on the active pedestal respectively, and the native
  carriable/channel cancel events close the client action bar instead of letting a moving character finish the action.
- Before the authoritative 336/681 channel, the server resets the matching predicted delivery/retrieval state. This
  prevents the client from cancelling and re-entering the same action state in one frame, which left the progress component
  missing even though the animation completed.

## 2026-12-07 — Bear W multispell cooldown

- Bear form's W (`BEAR_DASH_THROUGH`) now follows its client data's multispell contract: the holder is blocked during
  the 8-second window that offers `BEAR_ROAR`, an unused window applies the authored 7-second `timeoutcooldown`, and using
  `BEAR_ROAR` carries its 18-second recast back to the returned holder W. Transformation slot names now resolve to
  CharacterSpellSlot 15-20 instead of being rejected as unsupported.

## 2026-12-06 — Dragon teleporter connection sync

- `TeleporterConnectionsFullStateUpdate` (679) still carries all 60 island connections, while `NewTeleporterNode` (677)
  now registers only the player's current island (normally 3-4 pedestals). Carrying an island key therefore no longer
  makes the client paint every island's pedestals on the minimap. Crossing to another island leaves the old pedestals and
  registers the new island's set.
- The instance hint now states whether the key-bearing Spirit Weaver is still alive on an outer island. Its key is generated
  on the client layout's `DRAGON_KPR_FANATICS_KEY_MARKER_B` pedestal beside the matching outer-island chest, not on the
  corpse; ordinary Keeper fanatics, druids and giants are not the key bearer. The Keeper, pedestal and chest are selected as
  one outer-island group. If a generated layout omitted the authored key camp, the fallback Keeper is placed beside that chest.
- Added `.dragon key` for GM/client validation: it puts a `DRAGON_AREA_ISLAND_KEY` next to the GM inside an Ancient Lands
  instance, without having to find the key-bearing Spirit Weaver first.
- Ancient Lands now parses `localquestmission` and `localquestrewardspawnlocation`. Joining sends `LocalQuestInfos` (539) with
  the four young-drake objective positions, and each drake kill finishes its matching objective with `LocalQuestProgressUpdate`
  (543). `DragonAreaPlayerJoinedInfo` (690) and state updates (691) keep the task tracker in sync.
- Key pedestals now use the client's `localquestrewardspawnlocation` points instead of decorative marker names. Every outer
  island chest is paired with its own key-bearing Keeper or camp boss; killing that guardian creates the key at that island's
  pedestal and sends `DragonAreaTeleporterKeyUpdate` (698) for the key location.
- Fixed the unbound-struct lookup that made unrelated mob deaths drop island keys at `(0, 0)`. Teleporter connection state
  (679) is now sent after the client has applied the `NewTeleporterNode` events, with one retry, so pedestals can accept the
  carried key. The primary-quest text argument now matches the client's
  `RelevantMobCountForKillPercentageInArea` variable.
- `NewTeleporterNode` and `TeleporterNodeStateChanged` carry the actual key-present flag instead of a constant `true`.
  Retrieving a key clears the pedestal model; the hidden endpoint on the far island receives the current state when its
  island is registered later.
- Teleporter state changes update a registered node with 678, and only viewers that currently know that node receive it.
  Joining sends the current island's 677 set before the full 679 connection table, allowing the minimap overlay to
  distinguish inactive, recently activated and established routes.
- The Ancient Lands main quest now sends `edl=target` and `edm=progress` as the client expects, fixing the young-drake
  tracker from `4/0` to `0/4`. `LocalQuestInfos` (539) also carries the real local-quest index in `d8q`.
- A teleporter key is now stored only on the endpoint where it was inserted. Both endpoints keep the open route, but only
  the source pedestal exposes the key and can retrieve it; the destination cannot reclaim it remotely.
- Inserting and retrieving a teleporter key send their operation response before the native `DeliverCarriableObjectStart`
  (336) or `RetrieveCarriableObjectStart` (681) state events. No generic `SimpleAction 12` event is aliased onto the key
  interaction: it replaces the native carriable state and makes the progress bar flash and disappear.
- Key pedestal placement and retrieval now share one request-to-completion state machine. Their visible channels start
  200 ms after the operation response, receive a fresh full-duration timestamp there, and are completed or cancelled only
  by the same action record, preventing the request response from painting and then immediately clearing the progress bar.
- Dragon-area drake islands now adopt the `M_DR_Drake_01` template's authored neutral drake instead of adding a second
  young drake at the island centre. Only an explicitly mapped key guardian creates a key, and each guardian can do so once.
- Self-target pulls now retain the original hit target as their movement anchor. `SKILLSHOT_TELEPORT`/Shadow Edge and
  `GHOSTSTRIKE` therefore move the caster through the victim by their negative `enddistance` instead of receiving a zero-length
  path and staying in place.
- Self knockbacks with `fromwhere="FromCollisionPoint"` now use the cast/collision point rather than the caster's own position.
  `JUMPSHOT2` and `BACK_SLASH` therefore launch the caster opposite the aim instead of along the shooting direction.
- `TRIPLE_KICK` now applies its hostile-player drag at the final damage pulse (0.5 s), after all three
  `TRIPLE_KICK_EFFECT_IMPACT` hits. Previously the immediate drag moved the player out of the 4 m pulse area and only the first
  hit landed. Mobs still take the three hits without dragging, as the spell's `dragtarget="enemyplayers"` requires.
- `TRIPLE_KICK` also sends the caster's Drag ForcedMovement (kind 5), so the character advances through the kicks instead of
  only damaging from the original position.
- A successful `KNUCKLE_COUNTER` trigger ends its defensive channel before swapping W2, moving the client out of the channel
  state so the stored-target follow-up can be cast.
- `storetargets` and `removestoredtargets` now send `StoredTargetsUpdate` (23) with the object ids, expiry, target class,
  storage kind, tag and removed ids. The client can therefore resolve stored-target follow-ups such as Knuckle Counter's dash.
- Knockback and pull paths stopped by terrain now run their data-defined collision effect on the moving target.
  `BACKHAND_KNOCKBACK` therefore applies `BACKHAND_KNOCKBACK_COLLISION`'s extra damage and 5 s resistance debuff on impact,
  instead of only ending the forced path at the wall.
- Teleporter activation and retrieval send only the changed `TeleporterConnectionStateChanged` (680) entry after the initial
  join snapshot. They no longer repeat the full 679 table, which made the client re-register all teleporter map labels while
  a retrieved key was carried.

## 2026-12-06 — Day 7 Abyssal Depths closed loop

- **Souls**: `helldungeons.xml`'s `helldungeonsouldropsetup` is applied to mobs by `mobtypecategory`. Orange Depths use
  2% for standard and champion mobs and 100% for minibosses and bosses. A drop is the actual `HELL_DUNGEON_SOUL`
  carriable, so the normal pickup, carry buff, mount lock and loss-on-death paths apply.
- **Soul shrines**: each live floor receives a three-slot `helldungeonsoulshrine`. The client's 625/626 protocol carries the
  Protected, WaitingForSoul, AllSlotsOccupied and Depleted states plus each soul's character and timestamp. Nearby DEMON
  guards keep it protected; three delivered souls create the three `HD_DEMON_SOUL_REWARD` chests at the client-authored
  reward positions.
- **Treasures and keys**: the mode's CHEST and COFFER rules now use `treasuredistribution.bin`'s HellDungeon draws and
  block windows, with real loot chest rolls. The final floor schedules its key carriables, a duo vault requires 3 keys and
  a trio vault 5, and the key count is sent in NewLootChest/UpdateLootChest key 29. Opening the vault creates chest exit
  636 and its 60 s return route.
- **Extraction**: a soul delivered to the soul exit opens it for the mode's 30 s. The open exit and the key-vault chest
  exit both return through the floor's preserved Hell Den arrival. A soul can also be offered at a resurrection shrine
  to revive a downed party member at 30% health.
- **Testing**: the Abyss regression now covers exact drop data, a boss soul drop, guard clearing, three shrine offerings
  and rewards, timed chests and coffers, scheduled keys, the 3-key vault, chest exit creation and the soul exit. GM
  testing commands are `.abyss soul` and `.abyss key [count]`.

## 2026-12-06 — Day 6 complete spell coverage and the Ancient Lands loop

- **Spell coverage**: the start-up report now covers all **125 of 125** effect kinds: **123 run** and the two account unlock
  effects remain explicit no-ops. The last batch adds hostile-player drag, dragon turns, standings, Conqueror objectives,
  premium days, hideout entry guards and channel overrides, amplified zerg state, spell markers and marker-only targeting,
  summon repositioning, building/harvestable cleanup, killmob, teleport-home, town portals, leaving an island and the smart
  cluster queue entry command.
- **Marker and hideout rules**: `targetableonlyfrommarker` now consults the attacker's matching marker. A live
  `cannotenterhideout` blocks the surface entry, while `enterobjecttimeoverride type="hideout"` replaces the normal 4 s
  `enterchanneltime`.
- **Progress effects**: smuggler and dragon standing award correctly as fixed-point standing, `triggerpvpchallenge` feeds
  the Conqueror's Challenge, and the three-day premium item now stores its expiry in the character's existing goals JSON.
- **Dragon areas, first complete loop**: an instance now spawns its 45 active chest points, ensures the mode's fire-drake boss,
  tracks party dragon energy and teleporter keys from kills, unlocks the fire-drake reward and the eight main-quest exits on
  the boss kill, and supports opening that reward through the existing loot-chest protocol. The always-active exit remains
  available as the emergency way out.
- **Dragon entrance tiles**: the `dragonarea.xml` SMALL/LARGE references are size markers, not client tiles. Entrances now map
  them through the cluster biome and sub-biome to names such as `FOREST_RED_DRAGON_AREA_ENTRANCE_PORTAL`, fixing the client's
  `DragonAreaEntranceObject: Tile not found` error and the invisible GM/natural entrance.
- **Dragon matchmaking binding**: after the entrance channel reaches `WaitingToEnter`, the server now sends
  `DragonAreaEntranceBindingStateUpdate` (700) with the bound character list. This fixes the client showing the party-size
  requirement cross and a disabled Enter button even in a valid one-player mode.
- **Mists caged wisps**: the independent `CagedWispChance` roll places faction caged wisps through `NewCagedObject` (532), using the exact
  zero-based `cagedobjects.bin` ids and the client's `SimpleAction=3` channel. Living guards keep the cage protected; clearing
  them, the 3 s open, `CagedObjectStateUpdated` (533), duplicate protection, cancellation and instance-close cleanup are covered.
  The reward comes from `PVPCHALLENGE_MISTS_CAGED_WISP`: 780 combat fame and 160 Brecilien standing.
- **Mists hurt-wisp escort**: `WISPS` now uses the client's actual `POWER_CRYSTAL_MOB_WISP_R0-R3` treasure mobs and linked
  carriables. The loop covers pickup, no-mount while carrying, forced PvP outside the party, private `CRYSTAL_DESTINATION` creation,
  the 3 s delivery channel, lethal drop/hand-off and the yellow/black objective rewards. Caged wisps remain available through
  the independent `CagedWispChance` roll.
- The regression covers the boss/reward/exit sequence in the real `DRAGON_001` instance, all effect rows, marker targeting,
  hideout guards, standing and premium awards, forced movement, dragon turn and teleport-home.
- Still not modelled: the official DragonArea quest packets (687-691), the client's Dragon Energy/runestone protocol
  (697/698), interactive `teleporternode` routing and the official party-binding packet. The first loop uses server-side
  energy/key progress and existing chest/exit events instead.

## 2026-12-06 — Auto-attack range at request time

- **Client/server edge margin**: `AttackStart` now measures both units at the request timestamp instead of their positions after
  network delivery. Auto-attacks also get a dedicated `0.5 m` interpolation margin on top of the existing `1 m` tolerance.
- The global spell and interaction tolerance is unchanged. A request outside `attackrange + 1.5 m` still returns `922`, and
  the regression covers a moving target that is outside range on arrival but inside range when the client attacked.

## 2026-12-05 — Day 5 SOUL_LINK transfers

- **Two-target link**: the first `SOUL_LINK` cast leaves one end for the client's 8 s `unconnectedtimeout`; the
  `SOUL_LINK_MULTISPELL2` cast connects it to the second target and starts the 5 s `connectiontime`. The pair breaks beyond
  `maxlinkedtargetsdistance` (15 m).
- **Beam protocol**: each connected end now sends `LinkedToObject` (463) after its active spell list, with the partner,
  caster, spell and friendly/hostile relationship. `LinkToObjectBroken` (464) is sent on manual removal, distance break and
  timeout; new observers receive the link event after the endpoint's active spell list.
- **Allies**: 50% of damage received by one end is copied to the other, and 75% of healing received is copied.
- **Ally and enemy**: 10% of the ally's damage received is copied to the enemy, and 50% of the enemy's healing received is
  copied to the ally.
- **Enemies**: 50% of damage received after the source's own mitigation is dealt to the other enemy as true damage, bypassing
  resilience and the second target's resistances.
- **Mob endpoints**: hostile, targetable, unmounted mobs are valid link ends just like players and bots. Damage on a linked mob
  and self-healing by a linked mob use the same three pairings; the transfer reaches either a mob or a player.
- Transfers use the amount that actually changed health, respect the destination's damage shields and health floor, and do not
  recursively propagate through another link. The rules come from the client's `@SPELLS_SOUL_LINK_V2_DESC` localization and
  the two `link` nodes, rather than being guessed from the effect tag.
- The self-test covers a connection after 6 s of waiting, ally/ally damage and healing, mixed ally/enemy damage and healing,
  enemy/enemy true damage, the 5 s expiry with both entries pruned, and a break beyond 15 m.

## 2026-12-05 — Day 4 stability diagnostics and lock fixes

- **Watchdog false alarms**: the activity fields used by the watchdog could be read across a tick/request transition, pairing the
  old holder with the new start timestamp. That made a one-second watchdog pass report lock times of days and a world tick that had
  not stopped. Updates and reads now take one short gate, and a concurrent stress test checks 100,000 transitions for mixed states.
- **Slow-tick attribution**: the former `instances` bucket is split into expedition instances, shrines and smuggling, hellgate
  instances, portal/arena instances, roads and mists, and hunts/market. A slow tick also reports allocations, gen-0/1/2 collections
  and GC pause time during that tick, so a GC pause is no longer mistaken for world logic.
- **Save backlog**: `.tick` now shows dirty, queued and retrying characters, writer attempts/failures, the last batch size and its
  write time. A writer attempt over 250 ms is logged. Character snapshots are still taken under the world lock, but SQLite writes
  remain on the dedicated writer thread.
- **SQLite lock handling**: a self-test holds a second connection's write lock for 250 ms and verifies that a save waits and then
  commits after the lock clears. The default provider timeout is sufficient, so Day 4 does not change `busy_timeout`, WAL or the
  synchronous setting.
- **Localized module diagnostics**: a non-`coreAccess` module that references `AlbionLocal.Server` now gets the actionable
  `"coreAccess": true` hint under localized .NET SDK output as well as English.
- The four-bot benchmark remains at 2.14 ms average over 1,200 ticks. Its 54.2 ms peak is the one-time `roads and mists` build at
  startup rather than recurring steady-state work.
- **Deferred to the next combat batch**: applying SOUL_LINK's damage and healing transfer factors. The visible link state and beam
  are implemented, but redistribution needs explicit accounting, ordering and prevention rules and is not part of this stability
  change.

## 2026-12-05 — Day 3 carried effects and link state

- **Spell coverage**: the start-up report rises from 95 to **104 of 125** effect kinds and the unsupported nodes fall from
  146 to **36**. `addvanityconsumablecharges` and `claimloresnippet` were already implemented by the victory-emote and Lore
  systems; they are now registered as running instead of being reported as missing.
- **Carried objects**: `playertracking` and `storage` are now active, timed-zero entries on a carry buff, so the client can
  identify the carried object. `dropcarriableobject` drops what the caster carries at its last position, and
  `setcarriable` takes a `carriables.xml` type and rarity through the existing `Carriables` system.
- **Links**: `link` entries are now active for their `connectiontime`; SOUL_LINK and the linked weapon spells therefore
  expose their state and beam VFX to the client. Damage/healing transfer factors are not applied by the server yet.
- **Exit locks**: `cannotuseexit` is listed on the client and enforced by `ChangeCluster` with
  `RcOpChangeCluster 1671`, respecting `onlyinclustertype` for hideout and smuggler-den spawn buffs.
- **Decorative silver**: `silverspawn` creates the vanity armours' configured piles (for example 3 × 4000 silver) without
  touching the player's purse.
- The remaining 19 unsupported kinds are the larger map and boss mechanics: `drag`, `turn`, `killmob`, `destroybuilding`,
  `hideharvestable`, `teleporttohome`, town portals and marker targeting, plus standings/premium and hideout restrictions.

## 2026-12-05 — Day 2 client event fixes

- **Camp quests in the tracker**: `LocalQuestStarted` (540) now carries the localized quest title in field 2 and a
  non-null mission-variable dictionary in field 4. Before, both were absent, so the client's
  `LocalQuestTrackerHudGui.UpdateQuest` threw `NullReferenceException` on quest start, area active/inactive and progress
  updates. The title comes from `localquests.bin`; the current camp quests use `{}` because they need no extra variables.
- **Random and fixed dungeon entrances with the same name**: `randomdungeons.bin` defines names such as `T4_HERETIC` in
  both `RandomExits` and `FixedExits`. The loader previously kept only the fixed definition, so a random marker sent the
  fixed-exit flag (324 keys 5 and 10) and the client tried to read a missing `randomdungeonfixedexit` component. The two
  tables are now kept separately: random distribution uses `RandomExits`, fixed road markers use `FixedExits`, and the
  combined lookup gives `RandomExit` precedence.
- The self-test covers the complete camp quest event, the duplicate `T4_HERETIC` definitions and a random marker carrying
  that shared name. Compilation and the dungeon/world-chest regression groups pass.

## 2026-12-05 — Shapeshift forms reach the client

- **Shapeshifter transformations**: the server listed the shapeshift buff but never sent the client events that change
  the character model. It now sends `Transformation` (547) when a form starts or changes and `TransformationEnd` (548)
  when the form ends, including explicit return to human, timeout and knockdown. A player who comes into view while
  another player is already transformed receives the current form as well.
- The event id is the client definition id shared with `characters.bin`, not a spell, item or entity id. In this build
  the two Character definitions occupy ids 0 and 1, so PANTHER is 2 and BEAR is 4. The server derives that offset from
  the client data and takes the transformation slot from the equipment that granted the cast.
- Transformation abilities now resolve their Q/W/E/armor/head/shoes spells from the active form instead of looking for
  them in ordinary equipment slots. This fixes `PANTHER_CLAWS` (slot 15) and the return-to-human spell (slot 17) being
  refused as `NotInSlot`.
- Shapeshifter Q/W hit events now create `SHAPE_FEROCITY_STACK`, and transformation slot 17 is normalized to the
  passive's ordinary `offhandormainhand3` slot. Pre-transform stacks therefore apply the transformation's health bonus
  instead of remaining cosmetic.
- The self-test covers PANTHER, BEAR, return to human, timeout, knockdown and late-observer synchronization. This is
  built from the local client's protocol and still needs a final in-client appearance check.
## 2026-11-17 (night) — The Abyssal Depths, lore snippets, the official feature switches, gold for play

Four follow-ups to the batch below. The world server now handles 348 operations; the database schema stays at v53. **None of this is checked in the game client yet.** The Abyssal Depths and the lore snippets are built from the client's code and game data alone, without a capture of the official server; each system's part of [REFERENCE.md](REFERENCE.md) says what is inferred and what is not done.

- **Abyssal Depths**: the six Hell Dens show their entrance, open for five minutes and closed for five in turns. Joining as a duo or a trio leads into the first floor with its demons. Downward exits open into floors two and three, upward exits lead back to the Hell Den, resurrection shrines stand, and a floor shuts down after 17 minutes (`AbyssalDepths:Enabled`, `SharedInstances`, `EnterDelaySeconds`, `CheckItemPower`; a GM's `.abyss`). Not done: souls with their shrines and exit, keys and key chests, treasures and loot, the party binding of the entrance, real matchmaking, the shutdown damage.
- **Lore snippets**: the 34 snippets stand where the world data places them and are claimed with the five-second channel, per character. A claim counts for the Albion Journal's Lore achievements and missions, and the unlock scrolls claim their snippet (`LoreSnippets:Enabled`; a GM's `.lore`).
- **Feature switches**: the server now sends the official server's table of the client's 227 feature switches, at login and after every cluster change, instead of the client's own defaults. The one visible change: the world map loses its "cluster value" and "silver value" overlays, which were empty here. One switch stays off although it is on officially: the destiny board's button to buy learning points, which opens the Albion Store. `Client:FeatureSwitches` sets any switch by name or number.
- **Gold for play** (`Gold:Rewards`; **not official**, on under both presets): the official game gives no gold in play, and this server has neither a store nor a gold market, yet the guild crest and emote charges cost gold. A few bounded moments of play now give a little: 100 for the day's first 10,000 fame, 250 for the week's Conqueror's Challenge chest, 10 for each claimed Albion Journal reward (at most 200 a week) and 50 for the faction campaign's last daily reward, which is about 1150 to 1500 gold a week. Gold is counted per character, a chat line names the reason, and `.goldrewards` shows where you stand. `Gold:Rewards:Enabled` false gives the official rule; every amount is a key, and 0 turns its source off.

## 2026-11-17 (evening) — Server modules in `main`, and a wide batch of missing features

A review of the client operations the server did not answer yet led to this batch: the world server now handles 344 operations (243 before). The database schema goes from v47 to v53; the upgrade runs at the first start, so back up `data/` before it. **None of this is checked in the game client yet.** Much of it is built from the client's code and game data without a capture of the official server; each system's part of [REFERENCE.md](REFERENCE.md) says what is inferred and what is not done.

- **Server modules**: the AzerothCore-like module system moves from the `modules` branch into `main`. A module is a folder with C# sources that the server builds and loads, and reloads while it runs. Start with `docs/modules/README.md`; `docs/modules/HOOKS.md` lists every hook, and `modules/examples` holds working modules. Server-wide switches are in the optional `config/modules.jsonc`. Hooks cover players, combat, spells, buffs, items, mounts, mobs, maps and any network message; a module that keeps failing is switched off without stopping the game; a contract test guards the public API (`docs/modules/api-baseline.txt`). The `modules` branch is no longer needed for it.
- **Party**: the ready check, party navigation, requests to join a party, and the party finder (`Party:Finder`; the official server has this feature switch on, the client's own default is off): listings, applications, accept and decline, the equipment snapshot of an applicant.
- **Guilds**: the guild finder with recruitment settings and applications, the crest change for gold (`Guilds:LogoChangeGold`, `Guilds:LogoChangeCooldownMinutes`), banner, codex, the welcome mail, the guild logs. Not done: custom access tags, the zone tax, the guild currency.
- **Items**: studying an item, overcharge (+100 item power for Siphoned Energy, with the break roll at its end), fame credits and the re-spec, and stacks of equal equipment (a stack cannot be worn, awakened or rerolled: split one off first).
- **S.A.F.E. portal** in the Outlands portal towns, with its return portal.
- **Dragon areas (Ancient Lands)**: the entrances in the world, the instance with its mobs, the exits (`DragonAreas:Enabled`, `NaturalSpawn`, `RedrawMinutes`; a GM's `.dragon`). Not done: the main quest, dragon energy, teleporter keys, the boss and the rewards. Set `DragonAreas:NaturalSpawn` to false to keep the entrances out of the world until then.
- **Faction warfare**: faction camps (`FactionWarfare:Camps`), the campaign window with its daily and monthly rewards (`CampaignRewardsWithoutPremium`), the rank on the nameplate, the group bonus, the faction fortresses with their guards and sieges (`Fortresses`, `FortressGuards`; a siege is started by a GM's `.fortress siege`, the official trigger is not built), and the bandit assault in the red zones (`RedZoneEvents`, `RedZoneRegion`; `.redzone`). Not done: guild allegiance, the faction portals, faction points for PvP kills and the zone payouts.
- **Asset overview**: the list of your items over all cities, with tabs and search. Not done: recovering items.
- **Smuggler's dens**: each den has its own bank, the dens share one market as the official Smuggler's Network does (`Smugglers:NetworkMarket`), and the Outlands have crate piles and stashes to carry and deliver for the smugglers' standing (`Smugglers:Crates`).
- **Spell effects**: 95 of the 125 effect kinds of the game data run (82 before).
- **Stations**: cancelling a running station action now stops it on the server too (the request was ignored, so the server finished and charged an action the client had already stopped). On player plots: the owner's fees and earnings, nutrition and access rights; furniture chests on islands. Not done: construction sites and building skins.
- **Statistics**: the kill history, personal might and the Conqueror's weekly challenge. Not done: the daily might bonus and the season rewards.
- **Kills and the market**: victory emotes as charges (`Vanity:KillEmotes`, `Vanity:KillEmoteDropShare`), kill trophies as drops (`Vanity:KillTrophies`), buying a whole loadout from the market, quick sell. Not done: placing a trophy as furniture.
- Gold has no source on this server yet except a GM command, and the crest change and bought emote charges cost gold.

## 2026-11-17 — A dismounted mount keeps its skin

- **Mount skins** (PR #37): a selected mount skin showed while riding and was gone at the dismount: the mount standing beside the character had its plain look. `NewMountObject` carried the skin's selection number (the one `SetMountSkin` and `ChangeMountSkin` use), but the client looks that field up in its item table, as it does for the mount itself. The server now sends the index of the skin's `mountskin` item, which is also what a captured official `NewMountObject` carries.
- **The same field of `Mounted`**: the mount event had the same mistake in its skin field, so the skin of a ridden mount came only from the `ChangeMountSkin` sent right after it. `Mounted` now carries the skin's item index too, as the captured official event does; the `ChangeMountSkin` after it stays.
- Checked in the client by the contributor: the mount on the ground keeps the selected skin. The `Mounted` change is not checked in the client yet.

Thanks to JumpingY for the pull request.

## 2026-11-16 — Mists resources, silver during a chest cast, grown island animals, the melding key

- **Mists resources** (issue #35): a Mists zone had the scenery of its resource nodes but nothing to harvest, and none of the roaming mobs, camps and critters of its prefabs. The server now runs the client's resource placement for a Mists zone as it does for a world cluster: the nodes of the zone's preset for its tier and rarity, enchanted by the rarity's `rareresourcedistribution` (MISTS_E0..E4), and the mob spawn points of the placed prefabs. A T5 solo zone that had 0 nodes now has 518. Random dungeon floors are unchanged: the game data has no resource preset for them.
- **Silver during a chest cast** (issue #34): picking up silver while opening a world chest ended the cast on the server without telling the caster, so the client stayed in the opening pose, unable to act, until a relog. The client collects nearby silver on its own while a cast runs; TakeSilver no longer ends a cast, and the chest opens. Any other action that ends a server cast (a station action, harvesting, mounting) now sends the CastCancel to the caster as well as to the observers.
- **Grown island animals** (issue #24): a baby animal that had finished growing still showed about 44 hours left and could not be collected. The server sent the growth in the fields the client reads for a crop and the nutrition in the fields it reads for an animal's growth, so 480 nutrition was shown as 480 seconds of a 44-hour growth. The growth now goes in the animal's own fields: a grown baby shows no time left and can be collected.
- **Melding key** (PR #36): the foundry accepts only the key the client sends (`6_2_Red`: tier, power level, aspect name) and answers anything else with `ItemNotMeldable`.
- None of this is checked in the client yet. Inferred, not captured: the order in which a Mists layout's tiles are walked during the placement (if the client's differs, nodes stand apart from their scenery), the CastCancel to the caster for the other actions, the dismount on a silver pickup, and field 3 of an animal's `FarmableObjectInfo`.

Thanks to JumpingY for the pull request, the two reports and the database rows that showed the animal bug, and to seira10 for the original animal report.

## 2026-11-15 - Artifact foundry melding

- **Artifact foundry** (op 55 ACT 5, `MeldItem`): the meld tab answered with a generic internal error because the action was not implemented. The server now reads the artifact foundry's 80 `meldingcombinations` from `buildings.bin`, validates the selected tier, power level, aspect and quantity, consumes the required artifact fragments, and rolls the combination's `loot.xml` list once per meld. The action supports the normal progress bar, batch melding, inventory checks and fragment refunds on cancellation. Component failures use the client's `MeldItemErrorCode` values, so insufficient fragments, an invalid combination and a full inventory are reported by the client's own messages.
- Built from the client's ACT 5 request and the game data; the client has been checked with a real T6.2 Red meld.

## 2026-11-13 — Dashes stop at walls and water, guild islands, animal timers, the expedition exit, a world watchdog

- **Dashes and blinks** (issue #27, PR #31, `World:MoveCheck`): a dash aimed across a river or off the map ended on the water or outside the cluster, and the character could go on walking there. A player's dash now ends where the terrain stops it — a character's radius (0.75 m) before a wall, the water's edge or the cluster border — found with one ray over the collision grid, the same cell walk the client's own ray does. A blink is tested at its landing only: it crosses a river or a wall to open ground behind it, as the client allows for such spells, and one aimed into water, rock or off the map lands on the near edge. Knockbacks, pulls, fears and mob dashes end the same way. A position deep in blocked ground (on the water, in rock, outside the cluster) is corrected back to the last open one; `World:MoveCheck: false` switches that off.
- **Party roles** (issue #25, PR #30): a party member's dot on the minimap was invisible. A member without a role is now sent as -1 (none), so the dot has the default party colour, and a chosen role its own.
- **PvP flag cast** (PR #33): after a flag cast (for example the 15 s cast back to Blue) the character could stay in the casting pose, unable to move or cast, until a relog. The server now ends the cast as the official one does: EnergyUpdate, CastFinished, CastSpell and ChangeFlaggingFinished in one batch, with the values of 28 captured flag changes.
- **Island animals** (issue #24, `Islands:GrowthSpeed`): the key already made animals grow faster, but the animal window still showed the official time (44 h for a chicken) because the client counts with its own data. The timer now shows the real time left; a grown animal's product timer is sent too.
- **Expedition finish exit** (issue #29): the spot of the finish exit asked "leave the expedition?" before the last boss was dead. The finish exit is now sent at the completion, to everyone inside, and at the Join to a player who enters a finished instance. An early exit request is still refused.
- **Guild islands** (issue #20): the island merchant's guild tab showed a purchase that was never made. Buying and upgrading a guild island work now: for the guild master and The Right Hand, paid from the guild account (5,000,000 silver for level 0; upgrades 3.75 M, 4 M, 5 M, 6 M and 8 M). Every member can travel to it. Building and farming on a guild island are not there yet.
- **World map requests and a stalled world** (issue #28): the client asks for the clusters that come into view every frame while the map is dragged; that is normal, and answering them takes well under a millisecond each. The request no longer writes a log line every frame. The cause of the reported full stall is not found. A watchdog now writes to the log what holds the world when it stops for 5 s (or to `<log file>.watchdog.txt` when the logger itself is stuck, for example by a paused console window), and the slow-tick warning names each system of the former "sessions and saves" part.
- Database schema v47 (`guild_islands`); the migration runs at start.
- None of this is checked in the client yet. Inferred, not captured: that the official server holds the finish exit back until the completion, the correction of a position deep in blocked ground, a dash with no room running its end effect on the spot, and the product timer of a grown animal.

Thanks to Gostavo2003 for the three pull requests and the reports behind them, and to JumpingY and seira10 for their reports.

## 2026-11-12 (later) — Guild account, avatar and look changes, treasures on the maps

- **Guild account** (issue #20, docs/REFERENCE.md "Guilds"): the guild window's Deposit button was answered with success while no silver moved. A deposit now takes the silver from the member and adds it to the guild account; both are saved at once, the member sees the new silver and every online member the new balance. The Withdraw button of the same window was not handled at all: it works now for the roles that have the right in the client (guild master, The Right Hand, Master of Coin). The account log stays empty, and there is no guild gold account.
- **Avatar and look** (issue #22, docs/REFERENCE.md "Portrait avatar and body"): changing the portrait avatar or its ring, and changing sex, face, hair, beard or colours in the vanity tab, was neither applied nor saved. Both are checked against the client's data, saved, shown to nearby players at once and sent again at login, in the character list and to players met later. Free avatars and rings can be chosen, and account-wide ones with their vanity unlock; the journal, gameplay and season ones stay locked because nothing unlocks them yet. A customization change costs nothing. Hair and beards marked Buyable need their vanity unlock.
- **Treasures on the maps** (issue #23, docs/REFERENCE.md "Open-world treasures"): coffers and treasure chests appeared on the minimap only from about 40 m. The server now sends the cluster's treasure list (LocalTreasuresUpdate 284) at every join and whenever it changes, so they show from anywhere in the cluster; an opened or removed one disappears. Veteran and elite chests are also sent for the world map, to players in clusters within their `worldmaprange` (1 exit, elite 2).
- Database schema v46 (`characters.avatar_ring`); the migration runs at start.
- The deposit follows a captured official exchange; the rest is built from the client's code and data. None of it is checked in the client yet. Open points: whether coffers get a minimap icon at all (their definition has none), the world-map markers' time and rarity fields, and the avatar ring numbering (file order of `avatars.xml`).

Thanks to JumpingY and Gostavo2003 for the reports and the research in them.

## 2026-11-12 — Mount skins stay on after mounting and joining

- **Mount skins** (PR #21): a selected mount skin showed only right after it was chosen in the vanity window. After mounting, logging in or changing cluster the mount had its plain look again, and so it had for a player who came into view of the rider. The server now sends ChangeMountSkin (161) after Mounted in each of these cases, for every mount category.

Thanks to JumpingY.

## 2026-11-11 (later) — City plots: claims, auctions and owners

- **City plots** (issue #18, `RealEstate:*`, on in both presets, docs/REFERENCE.md "City plots"): the plot signs in the cities are real-estate objects now (NewRealEstate), each with its owner. Clicking one opens the client's real-estate window. Royal cities have 80 plots each, Caerleon 120.
- **Claiming:** a free plot costs its price from `gamedata.xml`: m² × 12 500 silver × its location quality (A 40 … E 1). A 20 × 20 m plot costs 5 M to 200 M silver. `RealEstate:PriceFactor` scales the price.
- **Auctions:** every owned plot goes to auction once per cycle (every 28 days, 7 days long, from the game data). A bid holds its silver at once. The owner's bids count twice, and in the final 24 hours only the owner may bid. The highest bid wins; every other bid is refunded. If another player wins, the plot changes hands: its stations come down and the previous owner gets half of the winning bid. Bidders and owners get mails.
- **Selling, building, giving up:** an owner can list the plot at a price for another player to buy. On their own plot the owner can build crafting stations with the island build menu, which everyone can use. Giving a plot up frees it.
- The plots under the public crafting stations and stables of `content/spawns` stay with the city and are not for sale. Upkeep is 0 in the game data, so there is none. GMs: `.plot list`, `.plot auction start|end`, `.plot free`.
- Database schema v45 (`real_estates`, `real_estate_bids`, `real_estate_buildings`); the migration runs at start.
- Built from the client's code and data, not checked in the client yet. Assumed where the data says nothing: free plots can be claimed at any time, refusals are plain chat lines, and the mails are plain text. Not done: usage fees for station owners, construction sites, and access rights for plots.

Thanks to Gostavo2003 for the report.

## 2026-11-11 — Open-world treasure coffers and chests

- **Treasures** (issue #19, `World:TreasureCoffers`, on in both presets, docs/REFERENCE.md "Open-world treasures"): the contested coffers and treasure chests now appear in the open world. Coffers stand on the clusters' coffer tiles; treasure chests stand on the treasure spots that the client's resource placement puts on resource nodes. Which cluster gets which, how many at once and how often all come from `treasuredistribution.xml`. Royal yellow (T5-T6) and red (T6-T7) zones and the Outlands (T5-T8) get up to 5 coffers. The Outlands also get one treasure chest at a time: solo, veteran or elite.
- Each treasure counts down its protection first: coffer 90 s, solo 3 min, veteran 20 min, elite 40 min. Then it opens with the channelled cast and rolls loot for the cluster's tier. It disappears 5 minutes after opening, or after 24 h if nobody opens it, and its slot draws again.
- **PvP circle** (`Pvp:Mode` `Official` only, not in safe zones): within 30 m of a treasure (40 m for elite), two players fight each other whatever their flags, unless they are in one party. The Mists treasure chests have the same circle now.
- `TreasureCoffers:RespawnMinutes` (0 = the data's timing), `TreasureCoffers:Sizes` and `TreasureCoffers:TestAlways` (dev aid) in `config/world.jsonc`. GMs: `.coffer` lists the slots and spots, `.coffer spawn [coffer|solo|veteran|elite]` places one, `.chest unlock` ends the countdown.
- Built from the client's code and data, not checked in the client yet. Not done: the world-map marker of veteran and elite chests, the faction chests and the Red Zone Event.

Thanks to Gostavo2003 for the request and the research.

## 2026-11-10 (evening) — Host names in Network:PublicAddress; optional internal website API

- **`Network:PublicAddress`** (PR #12) takes a DNS host name as well as an IPv4 address, so a server can be advertised by name. The listeners still bind to `Network:BindAddress`. IPv6 is refused: the protocol carries `host:port` as text. Not checked in the client with a host name yet.
- **Internal website API** (PR #13, docs/INTERNAL_API.md): an optional JSON API for a website process on the same PC: status, players online, account login and registration, password change and reset, ending sessions, guilds, faction rankings. Off in both presets (`Web:ApiEnabled`); it listens on loopback only (`Web:ApiBindAddress`, `Web:ApiPort` 5059) and every request needs `Web:ApiToken` (32 characters or more). Registration through it is privileged and does not look at `Accounts:Registration`.

Thanks to JumpingY for both.

## 2026-11-10 (later) — City portals into the Outlands

- **Realmgates** (issue #14): the portal in a royal city's Conquerors' Hall and the portal of its Outlands portal town stood there but could not be clicked: the server sent neither object and answered none of the portal window's requests. Both are sent now (NewPortalEntrance 322, NewPortalExit 323). The Realmgate leads into the city's portal town (Thetford Portal and so on), the town's portal back into the hall.
- **Binding**, as the client's texts describe it: a pass binds the character to that city and the other cities' Realmgates stay shut until the binding is removed in the portal window, once per 7 days (`PortalSettings bindingresetdays`). Coming back through another city's portal moves the binding there. `Transfer:PortalBinding` (true) switches the rule off, `Transfer:PortalBindingResetDays` overrides the 7 days.
- Database schema v44 (`characters.portal_binding`); the migration runs at start.
- Built from the client's code and data, without a capture of the official exchange, and not checked in the client yet. The portal towns' S.A.F.E. portal is not done.

Thanks to Gostavo2003 for the report.

## 2026-11-10 — Fix: the mule of a fair start

- **Starter kit** (issue #15): with `Tutorial:Opening` false under the official preset (`Progression:NewCharacters` = `FairStart`) a new character had no mount. Such a character gets the kit of `content/starter-fair.json`, not `content/starter.json`, and that kit left the mule out, although `T2_MOUNT_MULE` needs no destiny board unlock. The fair kit now has the mule equipped. Existing characters are not changed; a server with its own `starter-fair.json` keeps that file's kit.

Thanks to Gostavo2003 for the report.

## 2026-11-08 — Faction warfare outposts; no mounts in dungeons and expeditions; smaller fixes

**Faction warfare outposts** (`FactionWarfare:*`, docs/REFERENCE.md "Faction warfare"; on in both presets)
- Every yellow and red zone shows its towers (1 or 3, from `world.xml`), at first owned by its duchy's faction. All 274 towers of the 100 zones resolve to their template position.
- Each tower has its owner's guards from `outpost.xml`: 1 boss and 7 guards, T5 in T4-T5 zones and T6 above. They attack players flagged for another faction, and only those players can hurt them.
- With all guards dead a tower on the front line can be taken: stand in its 12 m circle, flagged and on foot. Alone, your faction empties the owner's points in 8 s and fills its own in 16 s; another faction in the circle holds the claim. The new owner's guards come back 15 s (boss) and 30 s later.
- A faction that holds more than half of a zone's towers for `FactionWarfare:ControlSeconds` (560 s) controls the zone, which moves the front line. The minimap, the world map's tower flags and the capture circle follow it.
- `.outpost` lists the zone's towers; GMs have `.outpost owner <1-6>` and `.outpost clear`.
- Inferred, not captured: the front line rule (the official one follows the campaign's duchy conflicts), the guard respawn rule, the control time. The towers are not saved: a restart gives every tower back to its duchy's faction. Faction camps, supplies and fortresses are not done yet.

**Mounts** (issue #8 follow-up): a character that entered an expedition mounted could not dismount inside. The game data forbids mounts in 80 cluster types: every dungeon, the expeditions, the arenas, the corrupted, hell and mists dungeons, and the dragon areas. The server now reads that rule. A character that comes in mounted arrives on foot, and mounting there is refused.

**Smaller fixes**
- Bank "add to stacks": a full stack of 999 no longer keeps the rest of that item type out; it goes into free vault slots.
- Speed emblems: the cities' and the Roads of Avalon's speed zones give their buff (the Roads' one only on a mount, as the data says).
- Wardrobe skins: a worn skin's spells (the skull hood's laugh, say) take their vanity spell slots.
- PlayerCounts (event 276) every 10 s, as on the official server.

Thanks to JumpingY for the mount report.

## 2026-11-07 — Fix: the Bridgewatch fast-travel arrival

- **Fast travel** (issue #10): a journey to Bridgewatch put the character inside a shed next to the travel point, where it could not walk away. The client data places that travel point's arrival (its `spawnpos`, at (7.91, 20.98)) inside the shed's collision. An arrival that lies in a blocked cell is now moved to the nearest walkable cell of the cluster's walk grid, (4.5, 20.5) in Bridgewatch, for journeys, island returns and `.tele` alike. A check of all 161 travel points found no other arrival inside a wall. The official server's arrival there has not been captured.

Thanks to JumpingY for the report and the `.bot grid` output.

## 2026-11-06 (later) — Fixes: the 100 % global discount, the journey price; faster mobs and bots; tick profile

- **Global discount** (bug): every NPC service (repairs, crafting fees, enchanting, fast travel and the rest) showed a 100 % "Global discount" and cost nothing. The client weighs prices against a gold price index of 5000 and reads the index from Join key 83, which the server never sent. It now sends 5000, as every captured official Join does (no discount); `Economy:GoldPriceIndex` sets it (2500 = 50 % off). A price of 0 is no longer accepted.
- **Fast travel**: the server works out the journey price itself, the way the client does (route cost × the luggage value: count × weight × fasttravelfactor × 30 over the equipped and carried items), and refuses a client price more than 1 silver off it.
- **Mobs react as on the official server**: a mob's first swing starts 0.15 s after it enters a fight, not 1 s plus its windup (`MobReactionSeconds` in `content/combat.json`). In the captures a standing mob swung about 0.14 s after the first hit, and chasing mobs swung as soon as they reached their range.
- **Bots**: an idle patrol or drifter that a player sees decides at least every 0.25 s (`Bots:ScanSeconds`), so it attacks on sight; a bot's first swing after the first hit comes after 300 ms instead of 600 (`Bots:Combat:ReactionMs`).
- **Performance**: every mob's aggro scan walked all bots of its map to find hired companions. With 1000 bots on a map of 1090 mobs a tick now takes about 3 ms of CPU instead of 15 (2000 bots: about 5 ms).
- **Diagnostics**: `.tick` (GameMaster) shows the world tick's average and peak by section; a tick over 20 ms names its slowest sections in the log. `SelfTest --bench=<bots>` runs a stress test with that many bots (it needs the client data).

## 2026-11-06 — Fixes: the expedition Join channel, the way out of an island showroom

- **Expeditions** (issue #8): the Join channel at an expedition agent no longer breaks off at once. The client ends that channel on any answer to `EnteringExpeditionStart` (op 278) and then cancels it itself, so the server now sends no answer when it accepts; the player enters the expedition after the full 10 s.
- **Island showroom** (issue #7): Depart at the showroom's Travel Point takes the player back to the city's island merchant. There the client sends `TravelIslandShowroom` (op 533) with the travel point rather than `BuyJourney`, and the server now answers it.

Both checked in the game client. Thanks to JumpingY for the detailed reports.

## 2026-10-26 (evening) — PvP end-game (the parts the client code and data settle)

Everything below is on under `Preset: official`, where the official game has it; each system has its own switch.
Fields that are only inferred are sent as neutral values and marked `[H]` in the code and in REFERENCE.md; captures
of the official server will settle them. The database schema goes from v37 to v42 — back up your save first.

**PvP details**
- Death recap (op 492): mob and player hits, heals, crowd control and debuffs of the last 180 s (`DeathRecap:*`).
- Healing sickness (`Pvp:HealingSickness`): 2+ distinct healers within 10 s give `HEALINGSICKNESS_n`.
- Resilience / focus-fire protection (`Pvp:Resilience`): less damage from 2–30 attackers, with penetration.
- Zone entry (`Pvp:SpawnBuffs`, `Pvp:EnterSpellCooldowns`): the worldsettings spawn buffs (spawn shield, speed) and
  the 15 s spell cooldown on entering yellow, red and black zones.

**Arena**
- Official rules: item power caps (600 hard; 900 soft for 1v1 and the Crystal Arena), the double-healer penalty,
  `ARENA_*` entry buffs, camp turret and camp invulnerability, personal season points (`Arena:ItemPowerCap`,
  `DoubleHealerPenalty`, `EnterBuffs`, `WarcampDefense`, `Psp`).
- Runestones (`Arena:Orbs`): zone orbs in the unranked arena (active after 60 s, a claim costs the enemy 10 tickets),
  channel orbs in the Crystal Arena with the 120 s majority score.
- Crystal Arena as its own mode on CrystalRealm03 (`Arena:CrystalArena`), and rank points with the 17 ranks from Iron 1
  to Crystal and rank-up chests (`Arena:RankPoints`; the rank point formula is not in the client data, so it is a
  configurable Elo-like placeholder).
- The in-match HUD events stay off (`Arena:MatchHud` false) until captures confirm them.

**Alliances** (`Alliances:*`): create (5 M from the guild account), disband, leave, member and detail info, invitations
by mail, answer, cancel, kick, limits and cooldowns, the alliance chat channel; allies are friendly in PvP.

**Guild territories and castles** (`Territories:*`, `Castles:*`)
- The 268 watchtower territories, 23 castles and 95 castle outposts from the client data, with their monoliths and
  castles in the world; guild season history, participation and the full season update.
- Territory claims in the season's claimable window and prime time, giving up, access rights, monolith food, the
  guild's territory list, the season schedule with its Tower Guardian, and season points for holding territories.
- Castles and outposts: guards, elite guards and the lord in phases, the capture zone, ownership, and chests on the
  treasure schedule for the owner.
- The world-map territory info stays off (`Territories:WorldMapInfo` false): wrong array lengths crash the client's map.

**Guild hideouts** (`Hideouts:*`): placing the construction kit by the data's rules, construction, the hideout
instance with entry, exit and access rights, its own bank vault (separate from every city bank) and market, Make Home,
respawn and Journey Back, food upkeep, upgrades and tribute to the territory owner.

Not yet (they need captures): raids and conquest of territories, hideout sieges and destruction, power cores,
fortifications, the Crystal League.

Self-tests: 519 on `main`, 547 on `modifications`.

## 2026-10-26 (later) — bots travel and play support roles

Both features need `Bots:Enabled` (off under `official`, on under `pve`).

**Travel between clusters** (`Bots:Travel:*`, `Bots:Gatherer:TripMinutes`, `Bots:Gatherer:BankAtHome`)
- A world bot leaving through an exit appears 10-20 s later at the matching entrance next door, as the same character
  (name, gear, health, bag). It only travels to a map that has a player on it and a free bot slot of its role;
  otherwise it logs out at the exit as before. Bots never enter instances, islands, hellgates or the Roads.
- Gatherers have a home city with a bank. When the bag is full or the trip time (30 min) is up, a gatherer walks home
  cluster by cluster, goes to its city's bank door, pauses and banks its haul — per city, no global storage.

**Support roles in patrol groups** (`Bots:Support:*`, `Bots:Patrol:Makeups`)
- Patrol groups are drawn from weighted makeups per zone (`dps`, `healer`, `tank`); by default 9 in 10 stay all-dps
  (8 in 10 in red and black zones and on the Roads).
- Healers (holy or nature staff, cloth) heal and shield their own group, lowest health first, through the players'
  cast rules; they never target players or other groups' bots (area heals behave like a player's).
- Tanks (mace or hammer, shield, plate) open with taunts and turn on whoever hits their healer.
- A healer bot in a player's party heals the party.

Self-tests: 484 on `main`, 512 on `modifications`.

## 2026-10-26 — official by default, switchable player bots

The server now follows the course of emulators such as TrinityCore and AzerothCore: **`Preset: official` behaves like
the official game**, and everything the server adds on top is behind a config key. The `pve` preset keeps the
earlier PvE-friendly behaviour and is opt-in. All keys are documented in `config/world.jsonc` and in
[REFERENCE.md](REFERENCE.md).

### Official preset audit

Every config key and every server-made system was checked against the official game. 404 keys: 199 already official,
129 inert under official (their master switch is off), 30 deviating (now fixed), 46 whose official value is unknown
(left as they are and marked in their descriptions).

**Loading**
- A configuration without `Preset` now means `official` (it used to fall back to `pve`).
- A configuration without `Tutorial:Opening` now starts new characters in the opening tutorial.
- `Progression:NewCharacters` is `FairStart` under official: a new character's destiny board is empty and grows with
  fame. `pve` keeps `UnlockAll`.

**Server additions now off under official** (each has its own key; `pve` keeps them on):

| Key | Official | pve | What it controls |
|---|---|---|---|
| `Events:PlayerInvasions` | false | true | `.invasion`, invasion tickets in the shop and in drops |
| `Bounties:Enabled` | false | true | `.bounty` tasks |
| `PvpGoals:Enabled` | false | true | challenge points for PvP kills and duels |
| `Dungeons:DailyBonus` | 1 | content | the dungeon of the day multiplier |
| `Dungeons:GroupScaling` | false | true | random dungeons scaled to the party |
| `Guilds:BossSeasonPoints` | false | true | guild season points for boss kills |
| `Guilds:SeasonRewards` | Official | Content | bracket silver and items at season end, `.guild payout` |
| `Season:Rules` | Official | Content | the Adventurer's Challenge as in the client data vs `goals.json` overrides |
| `Expeditions:Rules` | Official | Content | solo group runs, auto-accept, hardcore carry, scaling, extra items |
| `WorldBosses:ExtraSpawns` | false | true | the server's own extra world bosses |
| `WorldBosses:Loot` | Killer | content | who gets a world boss's loot |
| `Loot:TierCap` | false | true | common loot at most one tier above the content |
| `Corrupted:LeaveCommand` | false | true | `.cd leave` |

**Defaults changed to the official values**

| Key | Official | pve |
|---|---|---|
| `Arena:CountdownSeconds` | 15 | 10 |
| `Arena:Tickets2v2` / `Tickets5v5` | 150 / 150 | 6 / 15 |
| `Arena:TicketsPerDeath` (new) | 2 | 1 |
| `Arena:MatchMinutes` | 25 | 15 |
| `Arena:Win/LossSilver`, `Win/LossFame` | 0 | 5000 / 1500, 30000 / 10000 |
| `Arena:Bots` | false | true |
| `Arena:DuelsRated` | false | true |
| `Loot:BlackMarketSoftCap` | 0 | 4 |
| `Roads:Rescue` | false | true |
| `Corrupted:MapsOpenDungeons` | true (maps open a corrupted dungeon) | false (maps are invasion tickets) |

Notes:
- An arena match no longer starts, or pays out, against empty slots when no bots are available.
- Orb ticket loss is not modelled yet, so official arena matches mostly run to the 25-minute limit. Arena season
  points are not modelled either.
- `Islands:BuyWithoutPremium` (new, true in both presets) is a temporary deviation: officially only premium players
  buy islands, and this server has no premium for gold yet.
- Cosmetics from content (`Vanity:*`) stay on in both presets by choice.

**Commands**: `.who` (every player's position) and `.save` are GameMaster-only now.

**Docs**: the commented examples in `config/world.jsonc` show official values with the `pve` value in the note; the
orphaned chat example moved to `config/chat.jsonc`; stale descriptions were fixed.

### Player bots — a switchable optional feature

Player bots are not an official feature. Like AzerothCore's playerbots module they stay in the server, are **off
under official** (master switch `Bots:Enabled` false) and on under `pve`.

**Switches**
- `Bots:Enabled` — master switch for every kind of bot.
- `Bots:World:Enabled` — the open-world population, with one switch per role: `Bots:City`, `Bots:Gatherer`,
  `Bots:Patrol`, `Bots:Drifter` (`…:Enabled`), and `Bots:Zones` (where world bots may spawn).
- `Bots:Arena:Enabled`, `Bots:Hellgate:Enabled`, `Bots:Invader:Enabled` — content bots, which now work without the
  world population.
- `Bots:Pvp:Enabled` — false: bots never start a fight, they only fight back.
- `Bots:Rewards:Enabled` — false: killing a bot gives no fame, silver, loot or goal credit.
- Former hard-coded behaviour is configurable: city wander share and radius, exit vs logout share, gatherer flee
  time and distance, patrol spacing, retarget and kite intervals.
- `.bot on|off` says that it lasts until the restart.

**Social presence and chat** (`Bots:Social:*`, `Bots:Chat:*`)
- World bots count as online players by name: whispers get a delayed canned reply, friend requests are declined
  after a delay, nothing is stored in the database.
- City bots chatter now and then, wave back at emotes, and sometimes say "gg" or a taunt after a fight, with a
  per-cluster rate limit. All lines are editable in `content/bots.json` (`Chat`).

**Bots in your party** (`Bots:Party:*`)
- A world bot near your tier can accept a party invite (`AcceptChance` 0.7, `TierRange` 1, `MaxPerParty` 2).
- It plays like a hired companion: follows you across clusters and into dungeons, expeditions, hellgates and the
  Mists, fights the party's mobs, takes its role (healer, tank, ranged, melee) from its gear.
- It never loots. It leaves and despawns when kicked, when the party disbands, when you are away too long, or after
  `MaxMinutes` (120).

**Roster, hours and gear** (`Bots:Roster:*`, `Bots:Schedule:*`, `Bots:Gear:*`)
- A stable roster built from a seed: the same names come back with the same look and gear across respawns and
  restarts, and never collide with real characters. Nothing is stored in the database.
- Population by hour of day: a 24-hour curve (or a few anchor points) scales each cluster's bot count; bots log in and
  out gradually. The default curve is flat, i.e. unchanged behaviour.
- More realistic gear: pieces of mixed tiers around the bot's tier, occasional .1–.3 enchantments by zone, artifacts
  more likely in red and black zones.

### Tests

The self-test suite grew from 460 to 475 tests (the modifications branch: 503), all passing.
