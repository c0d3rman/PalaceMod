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
needs. `LevelDef.Maps` and the fixed kind tables go away as the source of truth.

## 8. Camera cue

Action `camera`: `{ "do": "camera", "at": <position or entity>, "zoom": 1.4, "seconds": 3, "in": 0.6, "out": 0.6,
"freeze": true }`. The player can skip it with the interact or back key. Cues queue.
