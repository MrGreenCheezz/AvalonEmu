# Changelog

## 2026-12-31 (later) — The exits of the Abyssal Depths open after 12 minutes

No schema change. Not checked with the real client yet: the rule comes from the client's code and data.

- **Exits up and down** stay closed until a floor's shutdown begins, 720 seconds after its start, and then open by themselves; every floor counts for itself. They used to be open from the first second. The client's tooltip shows the time left ("Opens in"). Before that a team leaves by a soul exit, or on floor 3 by the chest exit.
- **Downward exits that lead nowhere** (all but 5 to 8 of a floor) are shown as broken instead of closed, since the client would count down to an opening that never comes. That they are broken from the start is inferred.
- **New setting** `AbyssalDepths:ExitOpenDelaySeconds` (`world.jsonc`): -1 is the data's 720 seconds, the default of both presets; 0 opens the exits at once, as before; any other number is a time in seconds.
- **New GM command** `.abyss exits` opens the exits of the floor you are in now.

## 2026-12-31 — Guild vault, the guild's own access tags, Join and matchmaking in the Abyssal Depths

The database goes to **schema v57** (new tables only, upgraded at the first start; back it up first, an older server cannot open it afterwards). Not checked with the real client yet: the messages are read from the client's code and data, no recording of them exists. Reports are welcome.

- **Guild vault**: the bank of a guild island and of a hideout shows the guild's vault beside the player's own (city banks have none, as in the client). Up to 15 tabs of 500 slots, paid from the guild account: the first is free, the second 375,000 silver. Everybody who has a tab open sees the same items, and a change by one shows at once for the others. `Guilds:Vault` false switches it off.
- **Access per tab**: closed, private, public, or a list of players, guilds, alliances and tags as co-owner, user, supplier (puts in, takes nothing) or blacklisted.
- **Chest log and access log**: who put in or took out what, and who changed the rights, for 60 days. The windows were always empty before.
- **When a vault goes**: the tabs of a hideout that is gone wait for the guild at the nearest city bank as guild recovery vaults; a disbanded guild's items go to its last master's recovery vault. Both are our choice where the official behaviour is not known.
- **Access tags**: a guild makes its own tags beside the eight role tags (name, icon, colour, permissions, who may edit and give them, public or not), up to 20 in all. A member can hold several, and its rights are those of all of them together. Every guild right on the server is checked this way now, and a role tag's rights can be changed.
- **Abyssal Depths, Join**: when a party member has gone in, the others see "Join" with the time left (60 seconds) at the same entrance and arrive on the same floor, up to the mode's team size.
- **Abyssal Depths, matchmaking**: a team goes into an open floor that has room for all of it, and never against its own party, its last party or its guild mates. The client's own feature switches control that (`Client:FeatureSwitches`, for example `HellDungeonsMatchmakingGuildCheck`): on a server with one guild, switch the guild check off, else its teams never meet.
- **Self-test**: `--part=<i>/<n>` runs every n-th test, so several processes share the suite; three tests no longer depend on the ones before them.

## 2026-12-17 (night) — Community pull requests: attack range, arena registration, farm cancels, account administration

Ten pull requests by JumpingY. Five are merged, each with a change by the maintainers on top where its line says so. The other five met the spell check of the same day: the server already did what they ask for, and their test scenarios are in the self-test now. No schema change, no new configuration keys. Not checked in the game client.

- **Auto-attack range** (PR #80): the distance is measured where attacker and target stood at the request's time, with half a metre more room, so a swing at a moving target at the edge of the range is no longer refused. Of 97 attacks in the official captures the farthest was 0.9 m beyond the weapon's range. Added by the maintainers: a swing that comes too early is answered with 922, as in the one official refusal recorded, instead of being dropped without a word, which left the client showing a swing that never happened.
- **Arena registration** (PR #81, with a change): a visit to a random dungeon left its way back on the character, and the arena took that for being inside an instance until the next dungeon of another kind. Changed by the maintainers: the way back goes when the character arrives outside every instance, so it can neither keep a queued player out of a match that starts nor send an invader of a corrupted dungeon to the wrong exit. Islands and hideouts do not count as instances, as before.
- **Planting** (PR #83): breaking off the planting bar, or walking away, plants nothing and costs no seed. Added by the maintainers: the same for watering, which the client cancels with its own request (op 291, key 2 = 2) and which used to take the focus all the same.
- **Internal API, account administration** (PR #82, with changes): staff can list and search accounts, ban, unban and look at a character through the token-protected local API. Changed by the maintainers: an Admin cannot manage another Admin, as the documentation says; the list reads names only instead of every character with its items; a ban keeps a password or level changed at the same moment; an audit entry stays one line whatever the request contains.
- **Internal API, portraits** (PR #84, with a change): avatar, ring, body type and the guild's banner. Changed by the maintainers: a guild's roster is read in one narrow query instead of one whole character per member.
- **Already in**: rotating mob areas (PR #79), dashes through the target (PR #86), shapeshifter forms and the bear's W (PR #87), follow-ups of applied spells (PR #88), the Ghoststrike cooldown (PR #89).

Thanks to JumpingY.

## 2026-12-17 (evening) — Seven missing rules of the game data, and every item and mob spell checked against it

The maintainers compared the server with what the client's own data and code say, and closed what was found. Seven mechanics were missing altogether; after that all 691 spells of weapons, off-hands, armour, shoes and capes and all 1825 spells mobs cast were read field by field. No schema change. New configuration keys: `Combat:ZoneItemPowerCap`, `Combat:FightWear`, `Pvp:Disarray`; `World:LogoutSeconds` takes `"zone"`. None of it has been checked in the game client yet, so reports are welcome, best with the spell's name and what the client showed.

What was missing:

- **Logout**: takes the zone's own time, as the client counts it down: 10 seconds in cities and blue zones (30 with a faction flag), 60 in red and black zones, 300 in their dungeons. A number in `World:LogoutSeconds` still sets one time for every zone; the `pve` preset keeps 10.
- **Item power caps**: each worn item's power above the zone's cap counts only in part, in fights with mobs and players and for the health and energy bars: 1200 and a fifth of the rest in blue and yellow zones, 900 to 1300 in corrupted dungeons and hellgates, 600 to 1000 and half of the rest in expeditions, none in red and black zones (`Combat:ZoneItemPowerCap`, off under `pve`).
- **Fights wear the equipment**: on average 0.1 durability per auto-attack off the weapon, 1 per spell off its item, 1 per hit received off everything else worn and the ridden mount (`Combat:FightWear`, a factor; 0 under `pve`).
- **Auto-attack series**: 300 kinds of weapons and the mobs have their own damage, speed and hit time per swing, for example 80 %, 80 % and 180 % for a fire staff. Worn damage bonuses now count for auto-attacks too, and projectiles fly at their own speed.
- **Area spells** grow with the units they hit, from the third on up to the eighth, by the spells' own factors, mostly 8 % a unit (`AoeEscalation` in `content/combat.json`; which unit the growth starts with is inferred).
- **Disarray**: in the black zones, their dungeons and on the Avalonian roads, groups of more than 20 members of one alliance or guild do less damage and crowd control to smaller groups (`Pvp:Disarray`).
- **Crafting**: special capes keep the quality of their base cape, and an enchanted recipe takes the enchanted resource.

Item spells, the changes most likely to be noticed:

- Charges are counted apart from stacks, and every effect of a hit sees what the ones before it put on or took off: a dagger slash with three charges no longer strikes for three, two and one.
- A condition asks the unit it names; passives and reactions get the events they wait for (a stun received, a shield broken).
- Damage areas that grow, turn or move hit where the client draws them. Knockback and pull distances, hit delays and flights follow the data.
- Casts marked as uninterruptible cannot be interrupted. Cooldown and cast speed work as rates, with off-hands included.
- Shapeshifter forms have their own attributes, spells and cooldowns. A changed maximum keeps the share of health.

Mob spells:

- Mobs heal, shield and hurt other mobs where the data says so, and their death spells keep their conditions, delay and place.
- A stun, a silence or a hit ends a mob's cast or channel where the spell allows it.
- What a mob leaves behind (areas, summons, effects) goes with it or stays, by its own flags. Mobs blink, leap back, reflect damage and say their lines, and a mob's shield shows as soon as it goes up.
- A pulse that comes once and late was lost on players and now lands. A blow's own damage no longer breaks the stun it brings, nor is it raised by the armour the same blow takes away (up to twice the damage before).

Not done yet for mobs: `disruptionfactor`, `usecombatgroup`, `returnhomebehavior`, executions, and the energy a mob's channel uses per tick.

The self-test can cast every one of these spells in a sweep and write what each did to a file: `--sweep=<file>` for the item spells, `--sweep-mobs --sweep=<file>` for the mobs'.

## 2026-12-17 — Dungeon entrances drawn as a cyan square, stack merging, log file ownership

One issue and two pull requests. Both pull requests are merged as they came, after a review and a full self-test run; the two other changes are the maintainers'. No schema change, no new configuration keys. Checked in the game client only where a line says so.

- **Random dungeon entrances** (issue #76): most group dungeon entrances in T4 to T8 zones, and all elite Avalonian ones, showed as a flat cyan square. 23 exit names (`T4_HERETIC` to `T8_MORGANA`, `T6_AVALON_ELITE` to `T8_AVALON_ELITE`) stand in both exit lists of randomdungeons.xml, and the server sent the fixed exit, with the marker tile as its model, where the random one belongs. They now go out as random exits with their own entrance, as in the official captures.
- **Stack merging** (PR #73): an item dragged or shift-clicked onto a matching stack joins it, in the bag and in the bank, instead of swapping places with it. What does not fit stays in the source stack, and a full stack refuses the move; the client's own container code does the same. A refused attempt to equip a stack no longer makes the worn weapon and off-hand vanish until the next login. Checked in the client by the contributor.
- **Potion and food slots**: both slots take a stack of up to 10 again, the limit of the game data. Since equipment stacks came in on 2026-11-17 every stack was refused there. From a larger stack 10 go into the slot and the rest stays in the bag.
- **Log file** (PR #77): a separate lock file (`data/server.log.lock`) decides which server owns the log. On Linux a second server could open and rotate the log of a running one.

Thanks to JumpingY for the report and to ConPon-C for the pull requests.

## 2026-12-12 — Community pull requests: blinks, duels, party and friend portraits, friendly NPC targets

Eight pull requests. Six are merged as they came, after a review, a check against the client's code or the captures where a change rests on them, and a full self-test run. Two went in with a maintainers' change on top; their lines say what was changed. No schema change. Checked in the game client only where a line says so.

- **Friendly NPC targets** (PR #62, with a change): a mob the game data marks `npchostility="Friendly"` (the healing dummy) can be the target of a support spell without being attackable. Checked in the client by the contributor. Changed by the maintainers: a Friendly mob that fights the caster (a faction camp's guard) is its foe only, so it cannot be healed by the player it fights.
- **Hit visuals of buffs** (PR #63): a spell applied without a health or energy change, whose visual plays on `OnSpellHit`, now gets its `CastHit` (the light of the Morgana shoes after `DMG_BLINK`). The official captures show a `CastHit` for buffs as well.
- **Blinks** (PR #64, with a change): a spell blink goes out as a Teleport instead of a zero-length ForcedMovement, so a walking character keeps its pose and speed through it. Changed by the maintainers: the movement lock after a blink ends with the client's echo of the Teleport's stamp (the client keeps it as it keeps a dash's), or with a Move that starts at the landing. The pull request released it by the time a Move carries, which let a Move still on its way from the old spot put the caster back for a moment on a connection with latency.
- **Mimic** (PR #64): a spell copied into a slot has its cooldown in that slot, apart from the same spell in its own slot.
- **Island owner labels** (PR #65): the character list and the loading screen name an island's owner (the character or the guild) instead of "Unknown" and the raw island id.
- **Gallop** (PR #66): short movement samples no longer restart a mount's time to gallop.
- **Invitations** (PR #67): a friend request shows the requester's guild where it carried the character description; a party invitation carries the inviter's avatar, ring, faction, body, guild and item power. Both match the client's dialog code.
- **Party portraits** (PR #68): the party events carry each member's avatar, ring and faction, and the body type where the avatar id was sent before.
- **Duels** (PR #69): both duelists are in combat for the whole fight, so health does not regenerate as out of combat and out-of-combat-only spells are refused; a change of regeneration reaches the observers too, as in the official captures, so both clients show the same health.

Thanks to JumpingY for the pull requests.

## 2026-12-11 — Community pull requests: attack range, weapon spells, soul shrines, Journey Back, SOUL_LINK, character profiles

Twenty-three pull requests. Eighteen are merged as they came, after a review and a full self-test run. Five went in with the maintainers' changes on top, or were rebuilt from the pull request; their lines say what was changed. The world server now handles 353 operations (352 before), and 122 of the 125 spell effect kinds of the game data run (114 before). The database schema goes from v54 to v56; the upgrade runs at the first start, so back up `data/` before it. Unless a line says otherwise, the changes are built from the client's game data and are **not checked in the game client** by the maintainers.

- **Attack range against large mobs** (PR #38): the client draws a mob's target circle from `attackcollisionradius`, the server measured to the smaller physical `collisionradius`, so an attack the client showed in range was refused (the fire drake: 0.75 m against 7 m). Auto-attacks and direct spells now use the target circle.
- **Auto-aimed skillshots** (PR #61): an area with the client's skillshot indicator (67 item abilities) is placed from the caster's position at the end of the cast, waits for its projectile's impact delay and measures to the mob's target circle, so it no longer misses when the client clamps the aim to the cast range. `MULTISHOT2` was checked in the client by the contributor.
- **Weapon and armour spells**: `ENIGMA_BLADE` unlocks its blink after a hit that took health (PR #40); `BLOODTHIRSTYBLADE` and `DYNAMIC_CURSE_LEATHER` heal by the health actually lost (PR #41, #42); damage nodes honour `ignorearmor` (PR #43); `ARCANE_CHAIN_MISSILE` sends its chain events (PR #45); auras carried by another unit than the caster, as `ARCANE_METEOR_EFFECT` and `DYNAMIC_CURSE_PLATE` (PR #47, #48); `DUALAXE_CRAWLER_LIFESTEAL` is capped per interval (PR #49); `KNUCKLE_COUNTER` keeps its stored target for the follow-up (PR #50); `TRIPLE_KICK` hits three times at the aimed point and drags at the end (PR #51); a knockback stopped by terrain runs its collision effect, as `BACKHAND_KNOCKBACK` (PR #52); target conditions are read per target, as `ARMORCHAIN` needs (PR #53); `BURNINGARROWS` explodes when the arrow lands, not when it is shot (PR #59).
- **Abyssal Depths** (PR #46): the three-slot soul shrines stand on the floors, take souls once their guards are gone and place their reward chests; the key vault opens only after its keys are delivered; souls drop by the client data's chances.
- **Mounts** (PR #56): damage resets or ends a gallop only where the mount's data says so (the fire drake keeps its gallop).
- **Islands and labourers** (PR #60): materials used to build or upgrade a house, a labourer's contract and a filled journal no longer come back after a zone change. Found in play by the contributor.
- **Character profiles** (PR #39, with changes): a character can set its description (500 characters; schema v55); the guild roster shows each member's avatar, ring and body; the stats window of another character is filled (name, guild, description, silver, fame, reputation, standings, the kill and fame counters), and a change of avatar or look reaches online friends. Changed by the maintainers: the roster no longer loads every offline member's whole character with its inventory and bank. It reads a profile cache and, for members not seen since the start, one narrow query for all of them; the friends list does the same. A log line with a client-supplied name on every stats request is gone, and ten older self-tests follow the new column and handler.
- **Health costs of one's own spells** (PR #44, with a change): a spell that costs its caster health takes it (`SACRIFICE_HEAL` 15 % before it heals the ally; the blood blade and burn aura costs), and the Abyssal Depths' shutdown damage, which the server applies as the player's own spell, now hurts. A cost that takes the last health knocks the caster down as a mob's hit would, in every zone: the official patch notes of 19 June 2023 speak of "downing yourself with Bloodthirsty Blade". Changed by the maintainers: it is never a death by one's own hand, which would have named the caster as its own killer, with the kill fame for its own gear, a kill history row and the PvP goals. A player down in a lethal zone can be executed, and the die button is a death without a killer. This line first said that such a cost stops at 1 health; that limit was dropped the same day, after the contributor pointed to the patch notes.
- **More spell effects** (PR #57, with fixes): the premium items give their days (a character with bought days is premium until they end; the end is kept with the character); `IMMUNEAREA_SEA` makes its caster attackable only by units inside its area; `LEAVE_ISLAND` leads to the island's home point; the cluster queue spell only tells the player that this server has no queue. Fixed by the maintainers: the area rule ran a search over the effect list for every player a spell looked at, and its result was not used for players; it is now one cheap test in the PvP rule and holds for auto-attacks too. Bought days no longer shorten what `Premium:Mode` Free gives (a 3-day item cut the year to 3 days) or the island days (which blocked buying an island), the premium event is no longer re-sent every minute, and it is sent once when the days run out. Bought days do not count while the character is offline (a sale's tax).
- **Journey Back on a mount** (rebuilt from PR #55; schema v56): the mounted ability's state is sent to the client, the 15-second channel ends in a teleport to the home city for its silver cost by distance, and a trade, a bank withdrawal or a market fetch blocks it until the next arrival in a city or hideout. Rebuilt by the maintainers because the pull request made 15 older self-tests fail: the state event is now sent only when it differs from the client's default (it went out after every zone change), the checks are made again when the channel ends (items could be taken from a bank during it), every way off the mount ends the channel, shift-click out of a vault counts as a withdrawal, and a failed database upgrade closes the file again. Not covered: the recovery vault and loot bags do not set the block.
- **`SOUL_LINK`** (rebuilt from PR #54): the Avalonian nature staff's link shares damage and healing between its two ends by the game data's factors, with the beam's events. Rebuilt by the maintainers for cost and rules: with no link in the world a hit or a heal pays one comparison (the pull request allocated on every hit and created an effect list on every mob hit); a share follows the caster's PvP rules, cannot bounce between the ends, is credited to the player who struck, and stops at 1 health when there is nobody to credit.

Thanks to JumpingY and ConPon-C for the pull requests.

## 2026-12-09 — Abyssal Depths loot, item recovery, more spell effects, a faster world tick

The world server now handles 352 operations (348 before). The database schema goes from v53 to v54, and SQLite now runs with a write-ahead log: the upgrade runs at the first start, so back up `data/` before it (the database gets `-wal` and `-shm` files beside it). **None of this is checked in the game client yet.** Much of it is built from the client's code and game data without a capture of the official server; each system's part of [REFERENCE.md](REFERENCE.md) says what is inferred and what is not done.

- **Abyssal Depths**: mobs on the floors drop their loot. The boss and miniboss chests open once no boss or miniboss stands near them (`AbyssalDepths:BossChestRadius`). Each floor's coffers and chests appear a few minutes after its start. Killed mobs drop souls: carried to a resurrection shrine, a soul raises the carrier's fallen team members (`AbyssalDepths:ResurrectHealthShare`); carried to a closed soul exit, it opens the exit for 30 seconds. On the third floor three keys appear; delivered, they unlock the key chest, whose first opening places the chest exit. From minute 15 the shutdown damage and its stacks hit everyone still inside. The floors also get the mob camps of the client's resource layout. Not done: the soul and room shrines (no floor places one), the party binding of the entrance, real matchmaking.
- **Item recovery**: when a hideout goes (destroyed, removed, its guild disbanded), every character's vault in its bank moves into a recovery tab at the bank of the nearest city, where the client shows it as "(Recovered)". The items can be taken out after the client data's wait (7 days) for a fee by weight, one at a time or all at once (`AssetOverview:RecoveryCharge`, `AssetOverview:RecoveryWaitHours`). Vaults stranded by a hideout removed before this version are picked up at the next bank visit. Not done: the recovery mail and guild recovery vaults.
- **Spell effects**: 114 of the 125 effect kinds of the game data run (95 before), among them carried objects, standing and PvP challenge rewards, the noble robes' "Make it Rain" (its silver cost is now taken; `Spells:SilverSpawnDecaySeconds`), the hideout spawn buffs with their exit and entrance limits (`Hideouts:SpawnBuffs`), a move order for your summons, and the fire dragon's own effects. Not done: soul link, drag, premium days, the marker kinds, developer cheats and three kinds nothing casts.
- **Performance**: under a realistic load (200 bots, 100 humans fighting, 4 busy clusters, about 3700 mobs) the world tick needs less than half the CPU it did (about 8.7 to about 4 ms per 50 ms tick) and allocates about 80 % less. The main changes: cheaper mob AI scans with a kept observer count per object, a grid for the gatherer bots, a write-ahead log and a separate connection for the character saves (a world write no longer waits up to about 0.1 s behind a save batch; a backup takes 23 ms instead of 5.5 s), each broadcast event serialized once for all its recipients, and narrow queries for the faction rankings, the internal API and the web panel's account pages (150 ms to 1 ms). The console is now written by its own thread, so a paused console window (a text selection in a Windows console) can no longer stop the world (the suspected cause of #28); the log file stays complete. The self-test bench gained `--bench-humans`, `--bench-clusters`, `--bench-fight` and `--bench-db`.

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
