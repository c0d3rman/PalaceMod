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

## 2. Level resources

`logic.resources`:

    [ { "id": "cores", "name": "Energy core", "plural": "Energy cores", "icon": "energyCore", "color": "#7fd6ff",
        "start": 0, "cap": 20 } ]

- A resource IS the level variable `$cores`, so `pay`, conditions, expressions, `addVar` and savestates work unchanged.
- It adds: a counter in the HUD, its name and icon in prompts, the cap, drops, slot income and prices.
- Drops: `drops: [{ "resource": "cores", "amount": 1, "chance": 0.25 }]` on a unit, or on a wave group.
- Income and prices per slot level, on a slot edit or add: `upgrades[i].income: { "cores": 1 }` and
  `upgrades[i].pay: { "cores": 2 }`.
- Boosts: `boosts` on an attached slot: `[{ "id", "label", "pay", "for": "night" | seconds, "status" }]`.

## 3. Docked movers

`mover.docks`:

    "mover": { "docks": { "north": { "pos": [10, 0, 40], "rotY": 0 }, "sunk": { "offset": [0, -9, 0] } },
               "at": "north", "speed": 4, "riders": "carry" | "ashore", "barriers": true }

- A signal or schedule entry of a dock's name glides the deck there. Enemies path over it only while it is docked;
  `barriers` closes the edge at each empty dock. Events: `depart` and `dock` (event.name = the dock).
- `mover.pose` keeps its behaviour.

## 4. Leap

Action `leap`: `{ "do": "leap", "to": <position>, "height": 6, "seconds": 1.2, "then": [actions on landing] }`,
targeted. It carries a unit (or the king) over walls and returns it to its path or orders. Event: `land`.

## 5. Phases

`phases` on a unit:

    [ { "id": "shell", "below": 0.5, "statuses": ["armoured"], "attacks": [...], "movement": {...}, "visual": {...},
        "until": { "seconds": 8 } | { "hp": 0.25 } | { "signal": "x" }, "next": "rage", "do": [entry actions],
        "exit": [actions] } ]

- One phase is active at a time; a phase starts at its health mark, by a signal of its id, or as another's `next`.
- `bossBar: true | { "name": "..." }` on the unit shows a boss bar with a mark at each `below`. Event: `phase`.

## 6. Slot templates

`slotTemplates` in the pack (a library item like entities), used by `buildSlots.add[].template`:

    { "id": "rubble", "name": "Rubble", "visual": {...}, "levels": [ { "name": "Clear it", "cost": 3, "pay": {...},
        "income": 1, "days": 2, "visual": {...}, "show": [part names], "hide": [part names], "do": [actions],
        "choices": [ { "id", "label", "description", ...level fields } ] } ],
      "parts": [ ...PartDef, moved, copied and saved with the slot ], "pair": { ...a second door } }

- Built with the game's own build prompt, scaffolding, upgrade popup and save.
- `buildSlots.add[].base: "scene:..."` also copies what the host slot needs beside it (a geyser trap's geysers).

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
