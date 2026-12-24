# Craaghelm maps against the Builder

**When this was written, about half of what the eight Craaghelm maps do could be built in our editor cleanly, and almost all the rest
awkwardly.** Counting every mechanic on every map: 43 of 85 are possible (51%), 40 need awkward
workarounds, and 2 are impossible (both are camera cutscenes). The logic engine is ahead of the DLC; what lags is
authoring: things that take one component in the DLC take three objects and a rule in ours.

The best additions for their effort are a schedule for any object, a real second currency, and docked moving platforms.

Checked at `4dfbb20` on game 2.17, December 2026. Three findings marked **Fixed since** were repaired in the same update.

## Built since

All eight primitives this study proposed now exist (`docs/builder-primitives.md`). The rest of the page is the study as it was
written, before them. Re-rating its 42 unclean rows by the example level that shows each one:

| Rows | Count | Now | Shown by |
|---|---|---|---|
| Look: scenery and colours | 8 | clean, for players who own the DLC | examples 60, 61 |
| Dwarven buildings with their own branches | 8 | clean, for players who own the DLC | example 61 |
| Energy cores | 6 | clean | examples 40 to 44 |
| Workshop | 5 | clean | example 56 |
| Rubble | 4 | clean | example 53 |
| Scheduled platforms (Brewerk, Tiefenlift) | 2 | clean | schedules and docks, examples 25 to 39 |
| Paired tunnels | 2 | clean | example 55 |
| Camera cuts | 2 | clean | example 46 |
| Leap Bots | 1 | clean | example 45 |
| Boss: Lava Golem | 1 | clean, without the original's animations | example 48 |
| Boss: Scrapper | 1 | clean, without the original's animations | the same pieces; not built |
| Bosses: Colossus and Dragon | 2 | still awkward: mounting parts and changing between flying and walking take rules by hand | not built |

By this count 83 of 85 are clean and 2 awkward. It says that the pieces exist and work, not that eight maps were rebuilt:
none was. The four original bosses can also be placed on any map as they are.

## What was added

- The new build has nine new scenes: `_LevelSelectCraaghelm` and `Craaghelm_map01` to `08`. All 41 old scenes remain.
- No old level was substantially changed. Build slots, costs, branches and waves are identical in all 41. Each level
  gained one wardrobe object; Durststein also had a handful of objects moved.

## How much could be made today

| Map | Possible | Awkward | Not possible | Clean share | With awkward at half |
|---|---|---|---|---|---|
| 1 Widerhall | 5 | 3 | 0 | 62% | 81% |
| 2 Myrkforst | 4 | 3 | 0 | 57% | 79% |
| 3 Brewerk | 8 | 5 | 0 | 62% | 81% |
| 4 Lichtspalt | 6 | 5 | 0 | 55% | 77% |
| 5 Grundsteg | 4 | 6 | 0 | 40% | 70% |
| 6 Schattengrund | 5 | 5 | 0 | 50% | 75% |
| 7 Tiefenlift | 4 | 7 | 1 | 33% | 62% |
| 8 Zentrum | 7 | 6 | 1 | 50% | 71% |

**Method.** Each map's list is its own mechanics plus the five that every map shares. "Clean share" is possible
divided by all; the last column counts an awkward one as half. Mechanics weigh the same, so read the numbers as
rough. They describe play, not looks: a rebuilt map would use base-game scenery and look different.

**Reusing a DLC map is a separate matter.** A library level hosted on maps 3, 5, 6, 7 and 8, with the map's own
nights, played as the original on every night I ran, including the four boss nights. That is hosting, not making, so it
isn't counted.

"Seen: game" means I ran the original, a prototype or the borrowed unit in the game. "Seen: code" means I read the scene data
and our code and didn't run our version.

## Every map

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Layout: lanes, chokes, heights, water | possible | Terrain ops, blocks, water, props, spawn lines on a `flat` base | game |
| Look: dwarven scenery, colours, ambient effects | awkward | Scenery library and colour schemes cover only the 9 base maps and Neuland; use base meshes or imported assets | code |
| Economy and defence slots, costs, caps, castle levels | possible | `add_slot`, `costs`, `requires`, `upgradeCap` | game |
| Dwarven buildings with their own upgrade branches | awkward | Off a DLC host only 16 base kinds exist, with fixed branches; on a DLC host `add_slot from` clones them | game |
| Night waves: lines, timing, elites, gold, flyers | possible | `waves` op, delay per group instead of "wait before next" | game |

## Map by map

Early runs of maps 1 to 4 had mostly level 1 buildings, so their late defeats say nothing about difficulty. On boss
nights, buildings were invulnerable and I damaged the boss by command to step through its phases.

### 1 Widerhall

12 nights. A snowy valley with three crossings; the king can shut one with a lever. First look at enemies that jump walls. Played nights 1, 5, 8 and 12.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Lever drawbridge: 3 coins, day only, once a day, reroutes enemies | possible | Walkable deck + `interact` + `enable`/`disable` (prototype 1) | game |
| Bridge that must be built first | possible | A first paid `interact`, or `built` on an attached slot, enables it | code |
| Leap Bots jumping walls | awkward | The catalog unit walks and fights on any host (jumping a wall not tested). A leap of our own needs an invisible projectile that carries the unit | game |

### 2 Myrkforst

13 nights. A red mushroom forest with four lines and four rubble plugs the player can clear to open lanes. Played nights 1, 6 and 13.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Rubble cleared over several days, opening a lane | awkward | Solid body + paid `interact` + day counter. Lost: the slot's own build state, upgrade prompt and scaffolding | code |
| Stationary enemy turrets and pylons, insects | possible | Catalog units, or `movement: hold` with `attacks` | code |

### 3 Brewerk

13 nights. A keep in a lava lake; five bridge spans sink and rise on a fixed calendar, so the open lanes change. Played nights 2 to 5, 7 and 13 with the boss.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Bridge spans that sink and rise after set nights | awkward | Three places and a rule per span (prototype 2). Lost: one timeline to edit, dock barriers, warning lights, a preview of the next state | game |
| Lava rivers the player buys, burning at night | possible | Area + paid `interact` + damage tick (same shape as prototype 3's trap) | game |
| Boss steps on a trigger, lava erupts | possible | `enter` rule filtered on `Boss` | code |
| Energy cores: drops, daily income, one-night boosts | awkward | Level variable + pickup + `pay` (prototype 3). Lost: icon, wallet UI, per-upgrade income on the slot | game |
| Loot Goblin steals and runs home | possible | The catalog unit works on Nordfels: gold 21 to 16, then it left | game |
| Oliphaunt with passengers | possible | `parts` on a walkable back, `onParentDeath: drop` | code |
| Boss: Lava Golem jumps between points, shells up, regenerates, calls waves | awkward | Prototype 4. Lost: animations, boss bar, one place to edit phases | game |
| Foreshadowing: the boss swims past on days 3, 6 and 10 | possible | `day` rule + mover path | code |

### 4 Lichtspalt

14 nights. Crystal cave maze; bridges, tunnels and spike traps let the player choose where to fight. Played nights 2, 6 and 14.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Two lever drawbridges | possible | As on Widerhall | game |
| Delayed spike traps | possible | Area, delay, cooldown (prototype 3) | game |
| Paired tunnels for the king | awkward | Two props with `teleport`. Lost: the pair as one purchase, the travel effect | code |
| Ancestral Workshop: pick a branch, then buy repeats with cores | awkward | `interact` with `choices` and `pay`. Lost: it isn't a building with levels | code |
| Energy cores | awkward | As on Brewerk | game |
| Shielded Aegis Sentinel, exploding boiler | possible | Catalog units, or statuses and `explode-near` | code |

### 5 Grundsteg

14 nights. A factory floor with rails, five lines and long walls; the Scrapper lands on night 14. Played nights 2, 7 and 14 with the boss.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Rubble | awkward | As on Myrkforst | code |
| Geyser traps | possible | Prototype 3 | game |
| Workshop | awkward | As on Lichtspalt | code |
| Energy cores | awkward | As on Brewerk | game |
| Boss: Scrapper jumps, calls waves at 7 health marks, grows from nearby deaths | awkward | Prototype 4; growth is `death` + `setVisual` + `setStat`. Same losses as the Golem | game |

### 6 Schattengrund

13 nights. A dwarven city with six lines and four rubble plugs; no boss, just density. Played nights 2, 7 and 13 (won).

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Rubble | awkward | As on Myrkforst | code |
| Tar traps that slow | possible | Area + status with `moveSpeed` | code |
| Workshop | awkward | As on Lichtspalt | code |
| Energy cores | awkward | As on Brewerk | game |
| Gear Grinder, Quarry Drone | possible | Catalog units | code |

### 7 Tiefenlift

13 nights. A keep on a ring of 20 platforms that change after most nights, so walls move with the lanes. Played nights 1, 2, 3, 7 and 13 with the boss.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| 20 scheduled platforms | awkward | Works, at about 60 places and 20 tables to keep in step | game |
| Paired tunnels | awkward | As on Lichtspalt | code |
| Spike traps | possible | Prototype 3 | game |
| Workshop | awkward | As on Lichtspalt | code |
| Energy cores (4 poles) | awkward | As on Brewerk | game |
| Boss: Colossus walks to three parts and mounts each, gaining an attack | awkward | `moveTo`, `arrive`, `link`, `setWeapon`. Lost: animation, boss bar, phase list | code |
| Camera cuts to the pickup | not possible | No action moves or zooms the camera | code |

### 8 Zentrum

13 nights. The finale: lava moat, two bridges, traps, a cannon and a dragon. Played nights 1, 2, 3, 7 and 13 with the boss.

| Mechanic | Verdict | How, or what is lost | Seen |
|---|---|---|---|
| Two lever drawbridges | possible | As on Widerhall | game |
| Rubble | awkward | As on Myrkforst | code |
| Spike and tar traps | possible | Prototype 3 | game |
| Energy cores | awkward | As on Brewerk | game |
| Workshop | awkward | As on Lichtspalt | code |
| Ancient Cannon, armed with 2 cores on set days | possible | Turret `attacks` + `pay` + a day list (prototype 3) | game |
| Boss: Dragon flies, lands, takes extra damage in one phase | awkward | `replace` between a flying and a ground template, carrying health across | code |
| Foreshadowing shakes on days 2, 7 and 11 | possible | `day` rule + `shake` | code |
| Camera cut to the crystal gate | not possible | As on Tiefenlift | code |

Hidden wave information is a DLC mutator (`MutatorHideEnemiesInfo`), not a map feature, so it isn't counted. We have no
setting for it.

## Prototypes

Library levels on Nordfels with a `flat` base, built with `palace.py new`, `apply` and `play`, on pool instance 5. The
drawbridge was also rerun without the DLC and behaved the same.

| Prototype | Expected | Result |
|---|---|---|
| 1. Lever drawbridge | possible | **Works.** Gold 30 to 27, and a second pull that day or at night is refused. Raised, enemies detour through x = 46; lowered, they cross at x = -1. |
| 2. Two spans on a night calendar | borderline | **Works after two fixes.** At dawn the span slid from y -1 to -9, the king was moved to the bank, and the next night's enemies used the other span. It rose again on schedule. |
| 3. Cores, cannon, overcharge, geyser | possible | **Works.** Four couriers dropped four cores and a pole paid one. Two cores armed the cannon; it was locked on day 2. One core cut a tower's cooldown from 2 to 1.4 for the night. |
| 4. Phased boss | awkward | **Works.** At 75, 50 and 25% it leapt to a set point, turned invulnerable, healed, called a wave and came back faster. |

What they taught:

- **A switched-off object can't switch itself back on**, because its rules stop too. The calendar has to live on a
  second object. This is the main reason prototype 2 needs three places per span.
- **Bug: a list variable of two numbers becomes a position.** `{"type": "list", "value": [1, 3]}` reads as `(1, 0, 3)`,
  so `.has(1)` is false, with no warning. The string `"[1, 3]"` works. The cause is `StartValue` in
  `Logic/Runtime/LogicWorld.cs`, which ignores the declared type. **Fixed since.**
- **The boss's leap is a trick**: an invisible projectile is launched and the boss is linked to it.

### Borrowing DLC content

| Test | Result |
|---|---|
| Loot Goblin, Leap Bot on Nordfels | Both work. The goblin also robs a prop tagged as an economy building. |
| Scrapper on Nordfels | Works: jumps at half health, grows, calls its seven waves. |
| Lava Golem on Nordfels | Works: three recoveries, landing on a new side each time. |
| Construct Colossus on Nordfels | Works: fetches its three parts, calls its five waves. |
| Crystal Dragon on Nordfels | Works: circles in, sheds its crystal, flies three times. |
| DLC slots on a `flat` Grundsteg | Barracks, Energy Pole, Workshop, Blockade and Geyser Trap clone and build. **The trap never fired**: its geysers are siblings of the slot, and only the slot is copied. |
| `flat` or `cleared` Zentrum, `cleared` Lichtspalt | Every route was blocked, though Zentrum is fine as shipped. **Fixed since**: Craaghelm floors were hidden as scenery or lay below our height limit. All eight maps now have routes on both bases. |

## Primitives worth building, by value for effort

Sizes: S is days, M about a week, L several weeks of one developer's work. They are judgements, not estimates from a
plan.

### 1. Schedules on any object (S to M)

- **What:** a `schedule` list on a place, slot, spawn line or area: `[{"afterNight": 3, "do": "down"}, ...]`. An entry
  sends an existing input (`enable`, `disable`, a pose name, `lock`). It keeps running while the object is off.
- **Unlocks:** platforms on Brewerk and Tiefenlift, the cannon's days on Zentrum, foreshadowing on Brewerk and Zentrum.
- **Fit:** it compiles to the `dawn` and `day` rules we have. The Studio shows one timeline, objects by nights, and the
  path check can run for any night. That last part matters most: today nobody can see that night 7 has no route.
- **Beyond the DLC:** seasons, tides, markets on set days, a lane that opens for one night.

### 2. Level resources (M)

- **What:** declare a resource once: name, icon, start, cap. It gets a HUD counter, drops from units, income per slot
  level, and prices on slots and interacts. "Boost for one night" is a paid action on a building.
- **Unlocks:** energy cores on six maps (3 to 8), Workshop repeats, the cannon.
- **Fit:** `pay` and level variables already do the arithmetic. This adds the declaration, icon, drops and income.
- **Beyond the DLC:** wood and stone, mana, food upkeep, prisoners.

### 3. Docked movers (M)

- **What:** a walkable deck with named docks that glides between them, moves its riders off or carries them, closes a
  barrier at each empty dock, and re-paths on arrival.
- **Unlocks:** all scheduled platforms and the drawbridges, on Widerhall, Brewerk, Lichtspalt, Tiefenlift and Zentrum.
- **Fit:** extends `mover.pose`. Walkable poses snap today, so prototype 2 used a separate visible model.
- **Beyond the DLC:** ferries, lifts, siege towers that dock on a wall, rotating bridges.

### 4. A `leap` action (S)

- **What:** move a unit along an arc to a point, over walls, with landing actions, then return it to its path.
- **Unlocks:** Leap Bots and the Golem's and Scrapper's jumps; replaces the projectile trick.
- **Fit:** one action beside `moveTo` and `push`.
- **Beyond the DLC:** cavalry charges, thrown units, a jumping king.

### 5. Phases (M)

- **What:** a `phases` list on a unit: enter at a health mark or signal, then set statuses, attacks, movement and look,
  with actions on entry and an optional boss bar.
- **Unlocks:** all four bosses.
- **Fit:** compiles to `hpBelow` rules and statuses, as prototype 4 wrote by hand. The Enemy Studio gets a phase strip.
- **Beyond the DLC:** transforming heroes, a castle with a last stand, buildings that change when damaged.

### 6. Composite slots (M to L)

- **What:** a slot definition of our own: levels, branches, days to build, and a group of objects that appear, move and
  are copied together. A pair is a group with two doors.
- **Unlocks:** rubble (4 maps), traps, tunnels (2), Workshop (5), lava rivers, dwarven buildings off a DLC host.
- **Fit:** today a slot is always a clone with the source's fixed tree. A `slotTemplates` list would sit beside
  `entities`, with `parts` reused for the group. Cloning a host slot should also copy its siblings.
- **Beyond the DLC:** tech trees, wonders built over several days, player-built gates and mines.

### 7. Catalogues from the game's own data (M)

- **What:** build the lists of building kinds, scenery maps and colour schemes from the game instead of our fixed
  tables, and mark each entry with the DLC it needs.
- **Unlocks:** the look of all eight maps, and any later DLC without new code. Enemies already work this way.
- **Needed anyway:** without the DLC, our catalog still offered all eight maps and every DLC enemy, and a Craaghelm-hosted
  level loaded. **Fixed since**: ownership gates both.

### 8. Camera cue (S)

- **What:** `camera` with a target, zoom, seconds and a skip.
- **Unlocks:** the only two mechanics we can't do at all, on Tiefenlift and Zentrum.
- **Beyond the DLC:** intros, objective reveals.

**Do first:** 1, schedules. It is the cheapest of the top three and unlocks the DLC's central idea.

## Where our design was already right

- **Events, conditions, actions.** Every DLC script I read reduces to them; no new event type was needed.
- **Changing paths live.** The DLC's central idea, lanes that open and close, already works through walkable decks.
- **`pay`, `choices` and refusal** match how cores and the Workshop charge the player.
- **Tags in filters.** The cannon's preference for bosses is one targeting line.
- **Enemies from the game's data.** All the new ones appeared in our palette with no work.

## What ours can do that these maps don't

- Terrain that changes during a night: chasms, tides, freezing water.
- Custom win and loss rules, a hidden or moving castle, fighting by day.
- Custom enemies, statuses, projectiles and weapon swaps, instead of one script per boss.
- Units that change sides, player abilities on keys, darkness and light as rules.
- A boss that runs on any map. (The DLC's four now do in Palace: it gives them landing places, parts and waves from the level.)

## Not covered

- No map was played by hand from first night to last, and most nights in between were skipped.
- Rows marked "code" weren't prototyped: rubble, tunnels, Workshop, passengers, the Colossus and Dragon patterns.
- Screen-space UI, such as prompts and HUD, was checked by command output, not by eye.
