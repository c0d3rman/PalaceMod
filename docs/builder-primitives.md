# Builder: the primitives Craaghelm taught us

Eight additions from `craaghelm-editor-gap.md` ("Primitives worth building"), and the shapes they share. This is the
contract the parts are built against; each section's owner refines its details here as it is built.

Common rules:

- Everything is optional and additive: an existing level loads, validates and plays exactly as before.
- Each piece exists in all of these, or it isn't done: the C# model and validator, the runtime, savestates, the Studio
  (a person can author it without JSON), `palace.py` (ops and offline checks), `level-building.md`, a logic example in
  `tests/logic-examples`, and unit tests for the pure parts.
- A new block compiles to the existing rules engine where that can express it, so there's one way things run.
- Nothing requires owning the DLC. Content that comes from it says so and is refused with the existing message.

## 1. Schedules

`schedule` on a place, an entity, an attached object (`logic.attach`, so slots and spawn lines too) and an area:

    "schedule": [ { "afterNight": 3, "do": "sunk" },
                  { "beforeNight": 7, "do": "enable" },
                  { "every": 2, "from": 4, "until": 10, "do": "disable" } ]

- `do` is a name the object already understands: `enable`, `disable`, `toggle`, one of its mover's pose names, one of
  its docks' names (section 3), a phase name (section 5), or any other text, which is sent as a signal.
- `afterNight: n` runs at the dawn after night n; `beforeNight: n` runs at the start of the day before night n (day 1 is
  `beforeNight: 1`); `every`/`from`/`until` repeats after nights. `if` (a bool expression) is optional.
- It runs while the object is switched off.
- The state on any given night can be computed without playing: `ScheduleTimeline.StateAt(object, night)`. The Studio's
  timeline and the per-night path check use it.

As built:

- An entry has exactly one of `afterNight`, `beforeNight` and `every`; `from` defaults to `every`. `destroy` is a `do`
  too (nothing brings the object back). Between two nights the dawn entries run first, then the `beforeNight` ones, in
  list order. A name that is both a pose and a dock means the dock.
- Entries compile to rules (`<owner>.schedule[i]` in the trace) that run before the object's other rules. A signal to an
  object that is off reaches nobody: its own rules sleep. Switch it on first.
- On things the level already has, a schedule opens and closes the thing itself: a closed spawn line sends nobody (the
  night still ends, and its markers and preview go), a closed slot can't be built or upgraded, a prop is gone and its
  ground open. Without a schedule `enable`/`disable` on them still only stop their rules.
- The king and units on a deck that goes are put on the nearest ground on the castle's side.
- Savestates keep each object's state, its pose and the last night whose entries ran, so a restore in mid-night neither
  repeats nor skips an entry.
- **Routes per night** (`NightRoutes`): the graphs hold every deck at every pose already, so a night only switches
  navmesh cuts, with no rescan (5 nights in about 25 ms). Asked at level start (log and a message to the player), by
  `schedule routes`, `agent paths night <n|all>` and `palace.py paths --night <n|all>`, and in the Studio, where
  `NightProbe` puts invisible stand-ins for the placed decks and solid bodies on the graphs. `palace.py check` and
  `schedule` estimate the same offline.
- **Studio**: the night timeline (View, a thing's right-click menu, or the Behaviour tab): objects as rows, nights as
  columns. A cell opens a small menu (on, off, each pose, dock and phase, a signal, only this night, no change); a
  night's number shows the level as it is then, with its routes; the Routes row marks nights with a line cut off, which
  are also in Problems. The Behaviour tab's Schedule section edits the entries one by one, repeats and `if` included.
- **Docks**: on each night the dock the schedule has the deck at is on the graphs and the others are cut
  (`DockedMover.Preview`), for a deck without a schedule the dock it starts at. A sunk dock meets no ground, so it is no route.
- **Phases**: `do` with a phase's name starts it, if the unit is alive and on. One with `until` shows on the timeline only on
  the night it starts.
- A line that can send large enemies is checked on their graph, and the small ones' own way is given with it.
- A pack building that closes the way until it's cleared (rubble) counts as uncleared on every night.
- Limits: a condition can't be worked out in advance, so a night with an `if` is shown as if it holds (marked `?`);
  buildings the player puts up aren't part of the check.

## 2. Level resources

`logic.resources`:

    [ { "id": "cores", "name": "Energy core", "plural": "Energy cores", "icon": "bolt", "color": "#7fd6ff",
        "start": 0, "cap": 20 } ]

- A resource IS the level variable `$cores`, so `pay`, conditions, expressions, `addVar` and savestates work unchanged.
  It must not also be in `logic.vars`, and it stays between 0 and its cap whatever changes it.
- It adds: a counter in the HUD, its name and icon in prompts, the cap, drops, slot income and prices.
- Icons: base-game sprites by name (`ResourceIcons`) or `asset:<key>`. `energyCore` and `mithril` show the DLC's sprite
  only where the game itself hands it out (DLC owned), else `bolt` and `ore`; the Studio offers them only then.
- Drops: `drops: [{ "resource": "cores", "amount": 1, "chance": 0.25 }]` on a unit, or on a wave group; each enemy
  rolls. They lie where it died until the king is near, or until dawn.
- Income and prices per slot level, on a slot edit or add: `upgrades[i].income: { "cores": 1 }` and
  `upgrades[i].pay: { "cores": 2 }`. Income is the change that level makes, as the game's `goldIncomeChange` is, so the
  levels add up. It arrives at dawn with the gold; a building knocked out that night pays none.
- Boosts: `boosts` on an attached slot: `[{ "id", "label", "description", "cost", "pay", "for": "night" | seconds,
  "status", "icon" }]` (`cost`: gold; `icon`: its picture when there are several). On offer by day while nothing more can be built on the slot, as with the game's own, and
  while the building doesn't have the status.
- Code for other features: `Logic/Bodies/World/SlotResources` (`Apply`, `SetBranchIncome`, `IncomeOf`, `NextIncome`,
  `NextPay`).

## 3. Docked movers

`mover.docks`:

    "mover": { "docks": { "north": { "pos": [10, 0, 40], "rotY": 0 }, "sunk": { "offset": [0, -9, 0] } },
               "at": "north", "speed": 4, "riders": "carry" | "ashore", "barriers": true }

- A signal or schedule entry of a dock's name glides the deck there. Enemies path over it only while it is docked;
  `barriers` closes the edge at each empty dock. Events: `depart` and `dock` (event.name = the dock).
- A dock's `pos` may be `[x, z]` (it rests on the ground there). `turnSpeed` (deg/s, 60) paces a turn; `running: false`
  starts it paused. `docks` excludes `path`, `spin`, `swing` and `pose`, and needs `body.walkable`.
- Other inputs: `reverse` (back to the dock it came from), `goto` (value = index), `start`, `stop`, `toggle`. The
  expression `@ferry.dock` is the dock's name, or none while it glides.
- The latest order wins, also in mid-glide. A dock another deck is at or bound for is taken: the deck waits, and goes
  when it is free; decks waiting for each other's docks go together.
- Riders: `carry` takes along who stands on it; `ashore` sets them down at the dock it leaves. A deck about to sink
  (its next dock is lower and meets no ground) always sets them down. Buildings and things on it move with it.
- `mover.pose` keeps its behaviour.

## 4. Leap

Action `leap`: `{ "do": "leap", "to": <position>, "height": 6, "seconds": 1.2, "then": [actions on landing] }`,
targeted. It carries a unit (or the king) over walls and returns it to its path or orders. Event: `land`.

- It lands on the nearest free walkable ground to `to`, checked again on landing. A flyer keeps its height.
- In the air it doesn't attack and isn't pushed or steered, but it can be hit (a status with `invulnerable` or
  `untargetable` changes that). Dying in the air: no `land`, no `then`. A leap during a knockback waits for its end.
- Its own parts ride along; a part that leaps comes off its parent first.

## 5. Phases

`phases` on a unit:

    [ { "id": "shell", "below": 0.5, "statuses": ["armoured"], "attacks": [...], "movement": {...}, "visual": {...},
        "until": { "seconds": 8 } | { "hp": 0.25 } | { "signal": "x" }, "next": "rage", "do": [entry actions],
        "exit": [actions] } ]

- One phase is active at a time; a phase starts at its health mark, by a signal of its id, or as another's `next`.
- `bossBar: true | { "name": "..." }` on the unit shows a boss bar with a mark at each `below`. Event: `phase`
  (`event.name` the phase's id, `'none'` back to normal). Property: `self.phase`.
- A mark works once in the unit's life, also after it's healed back above it; `"repeat": true` makes it work each time.
  `below: 1` is from the start.
- A hit that crosses several marks goes through each phase in order (its `do`, then its `exit`), and the last one stays.
  A hit that kills starts none.
- A phase that starts takes over from the one running, whose `exit` runs first. When `until` is met (whichever of its
  ends comes first) `next` follows, or its normal self. Without `until` it lasts until another starts.
- `until.hp` is met from either side: falling to it, or healing up to it if the phase began below it.
- Statuses, attacks (`replace` rests all the others), movement and look last exactly as long as the phase.
- Dying ends it with no `exit`, and drops actions of the phase that were still waiting (`wait`, `repeat`, a leap's `then`).
- Each unit has its own phases, and savestates keep them. Bars stack: up to three, then "+N more".
- `name` is optional and shown on the bar. An id can't be `none` or a built-in input (`enable`, `open`...).
- Studio: the Enemy Studio's Phases tab. Click the health bar to add a phase, drag its mark, click a mark to edit it.

## 6. Slot templates

`slotTemplates` in the pack (a library item like entities), used by `buildSlots.add[].template`:

    { "id": "rubble", "name": "Rubble", "visual": {...}, "levels": [ { "name": "Clear it", "cost": 3, "pay": {...},
        "income": 1, "days": 2, "visual": {...}, "show": [part names], "hide": [part names], "do": [actions],
        "choices": [ { "id", "label", "description", ...level fields } ] } ],
      "parts": [ ...PartDef, moved, copied and saved with the slot ], "pair": { ...a second door } }

- Built with the game's own build prompt, scaffolding, upgrade popup and save.
- `buildSlots.add[].base: "scene:..."` also copies what the host slot needs beside it (a geyser trap's geysers).

As built (every field: agent-kit/level-building.md, "Slot templates"; the editor: docs/builder-ux.md, "Building editor"):

- A template slot is a real `BuildSlot`, copied from the game's house and given upgrades made at runtime
  (`Level/Templates/SlotChassis.cs`), so the game's prompt, popup, save and undo act on it. `TemplateSlot` adds what the
  game has no notion of: work in days, looks per level, parts, `do`/`undo`. Its state is saved with savestates and in
  the match save, which retry day reads.
- More fields than the sketch: `empty`, `body`, `hp`, `gone`, `repeat` (last level), `undo`, `vars`, `labels`, `rules`.
  `cost`, `pay`, `days` and `repeat` belong to the level, never to a choice: the game takes the coins before its popup.
- A pair is two `add` entries; the one with `pair` is the free second half.
- Copying a host slot (`Level/SlotCopy.cs`) brings the objects beside it that it refers to. Moving or removing a host
  slot in place (`edit.pos`, `remove`) still acts on the slot alone.
- The level-4 feature leaves template slots alone. The economy planner reads their costs, income and days.

## 7. Catalogues from the game's data

Building kinds, scenery and colour schemes are read from the installed game for every map, each entry with the DLC it
needs (`Features/Builder/Library/`: `GameScan` reads the files, `SceneryCatalog` names what it found, `GameContent` holds
it for the running game). No content is listed by hand, so a game update or a later DLC needs no new code (the one
table is which of Craaghelm's materials stand for what, below; an unknown map's are worked out).

- **The scan** runs on a background thread when the mod starts (about a second) and is cached in
  `BepInEx/PalaceBuilder/cache/game-content.json`, keyed by the game's files and the DLC maps; an editor only waits if it's
  opened before the first scan is done. It holds references (file, object id, fingerprint), never meshes or colours.
- **Refs.** Everything the base game has keeps its plain name: `mesh:Rock A`, `building:mill`, colours `Totend`. A mesh
  only a DLC's maps have is `mesh:<name>@Craaghelm_map03`, with `#<fingerprint>` when that map has several of the name.
  A DLC's buildings are named by their prefab: `building:dwarf-brewery`. Its colours are the scene name.
- **Ids that move.** The cache key changes with the files, so object ids are always from the installed version. A mesh is
  only used if its name and fingerprint (a hash of its geometry) are what the scan saw. A ref with a fingerprint that no
  longer exists is an unknown mesh, never another one.
- **DLC.** `IContentContext` (Model/PackDlc.cs) answers what a ref needs. Without the DLC its content is in no list, and a
  level that uses it is refused with the usual message. Sharing stamps `requires.dlc` on the pack, and the import notice
  and the Thunderstore read-me name it.
- **Materials.** Base scenery is drawn with the loaded level's own materials. A material only its own map has is rebuilt
  from the player's files (`FileMaterials`: values and keywords, on the game's shader; no textures).
- **Colour schemes of DLC maps** (`MapLook`, `MapColors`). The base maps' ground, rock, water and roads use the shared
  materials `ColorAndLightManager` recolours, so their `Colorscheme` is their look. Craaghelm's landscape uses its own
  materials ("\_Fungal\_Ground", "Foundry\_platform"), which the scheme never touches, and its scheme's ground and rock
  colours are leftovers. Light, ambient, fog and post-processing are the same as on the base maps apart from the sunset,
  night and bonfire colours, which the scheme has. So a DLC map's scheme entry also has a `look`: role (ground, low, earth, sand,
  road, rock, tree, water) → the map's material, as file and object id. When a level wears it, the host's shared
  materials take those materials' colours and shading, are given them again after every change the game makes
  (`OnColorChange`), and get their own back when the scheme changes or the level is left. The scheme's own environment
  colours are replaced too (minimap, splashes). Flat roles keep the host's shading by facing: a floor tuned for its own
  map's sun turns dark under a lower one. On a DLC host its own landscape materials are recoloured as well. The roles
  of the eight maps are a table of material names; for a map it doesn't know, or whose materials were renamed, the
  widest material on the ground layer, the obstacle layer and of water or lava are taken. Base maps have no look and
  their schemes work as before.
- **Not covered:** the host's sun direction (its shadows fall as on the host), and base-map schemes on a DLC host, which
  don't reach that map's own materials.
- **Not covered:** things that exist only as objects in a map's scene and not as prefabs (geysers, spike and tar traps,
  blockades): there's nothing to load on another map. They can be copied on their own map (section 6).

## 8. Camera cue

Action `camera`: `{ "do": "camera", "at": <position or entity>, "zoom": 1.4, "seconds": 3, "in": 0.6, "out": 0.6,
"freeze": true }`. The player can skip it with the interact or back key. Cues queue.

- `zoom` is how close: 1 is the normal view, 2 twice as close. An entity is followed while it lives; default `self`.
- A queued cue follows straight on, and only the last one returns. A skip drops the cues waiting behind it too.
- `freeze` holds the king still and unhurt until the camera is back; everything else goes on. A pause holds the cue,
  the end of the level ends it, and savestates keep it.
- It lies over the game's own camera, so zoom keys, the minigun's zoom and shakes go on underneath.
