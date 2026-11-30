# Quest Sandbox v0.6 features: user guide

All of these features are implemented in source and type-checked. **None of them have been tested on a Quest yet.** Report what you see on the headset so the remaining issues can be fixed.

## Menu map

| Page | Buttons |
|---|---|
| **Main** | Previous / Next / Load GLB / Refresh, Passthrough, Physics mode, Remove, Reset demo, Recenter menu, Reset character. Navigation: **Appearance**, **Props & lights**, **Character controls**, **Physics & lighting**, **Room & scene** |
| **Character controls** | Face me / away / turn, gaze, poses, T calibration, IK reach (unchanged) |
| **Physics & lighting** | Physics mode, muscles, recover, hair/cloth motion, hand proxies, poses. Lighting preset (Studio, Warm room, Daylight, Dim), Shadows, Light − / +, Light follows me |
| **Appearance** | Next outfit, Next hair, Next accessory, Show/hide accessory, Skin tone, Hair colour, Older / Less aged, Height − / +, Prev / Next morph, Morph −10% / +10%, Next overlay, Overlay on/off |
| **Props & lights** | Flashlight, Stick, Prop gun, Rope, Ball, Clear props, Props stay/fall, Select flashlight, Flashlight on/off / colour / − / +, Beam narrower / wider |
| **Room & scene** | Auto calibrate room, Touch floor, Save scene / Load scene / Scene slot (1–3), Photo, Foveation, Auto resolution, Idle life, Room status |

## Headset folders

The folders live under `/sdcard/Android/data/com.localsandbox.questcharacter/files/Models/`. ModelTransfer's **Send character / outfit / hair / overlay** buttons copy files to the right place.

| Folder | Contents |
|---|---|
| `Models/` | Characters (`.glb`) |
| `Models/Outfits/` | Outfit GLBs, converted with **Export: outfit** from the *same* character |
| `Models/Hair/` | Hair GLBs, converted with **Export: hair** from the same character |
| `Models/Overlays/` | PNG overlays: tattoos, wrinkles, veins, freckles |

## Clothing, hair and accessories

1. In VaM, dress the character in another outfit and export it again with QuestExport.
2. In ModelConverter, set **Export** to `outfit` (or `hair`) and convert it.
3. Send the result with **Send outfit…** (or **Send hair…**).
4. In the headset, open **Appearance** and press **Next outfit**.

How it behaves:
- Outfits bind to the character's skeleton by bone name. A garment from a different character is rejected with "skeleton mismatch".
- The character always wears an outfit: either the built-in one or a file.
- **Show/hide accessory** affects only items named like a hat, jacket, coat, glasses, scarf, gloves, shoes, boots, belt, bag or jewellery.

## Height and age

- **Height** ranges from 0.85× to 1.15×. Static characters change immediately; physics characters change on reload, because their colliders and masses are rebuilt.
- **Older** adds grey hair, a slightly desaturated skin tone and any wrinkle overlays (files containing `wrinkle` or `age` in the name) by degrees. **Less aged** only returns towards the original. There is deliberately no control that makes a character look younger than it was converted.

## Face, body, skin and overlays

- **Face and body shape:** blend shapes. Bake the VaM morphs you want to adjust as expression morphs in the converter; they then appear under Prev / Next morph.
- **Skin tone:** Original, Lighter, Warmer, Tan, Deeper, Cool (a multiplier on the original skin texture).
- **Hair colour:** Original, Black, Brown, Auburn, Blonde, Grey, White.
- **Overlays:** PNGs with transparency, laid out on the same UV map as the skin texture.
  - Name them `<Material>__<label>.png`, for example `Torso__Dragon tattoo.png` or `Face__Freckles.png`. Use `Body__<label>.png` to apply to every skin material.
  - Overlays are composited once when you toggle them, so they cost no frame time, only texture memory.
  - They are colour overlays only; they don't add bumps to the surface.

## Hand-held props and lights

- Spawned props appear in front of you, floating. Pinch or grip a prop to take it.
- Tools snap into your hand at their grip: the flashlight by its handle, the prop gun by its grip.
- **Released props stay exactly where you let go**, and you can pick them up again. Toggle **Props stay/fall** to make them fall and be throwable instead.
- **Flashlights** are per-pixel spot lights you can aim at the character. You can use two at once alongside the key light. A third one spawns switched off, to protect the 72 Hz frame rate. Flashlights cast no shadows.
- **Rope:** a 12-segment physics rope with its top pinned. Every segment can be grabbed, and the grabbed segment stays where released. It's a free prop and can't be attached to characters.
- The prop gun is a non-functional prop: no firing and no effects.

## Room calibration

**Auto calibrate room** uses your Quest **Space Setup** room scan:
- the floor height, so characters stand on your real floor;
- walls become invisible colliders, so props stay in the room;
- tables become surfaces that props can rest on.

On first start the app asks for the "spatial data" permission; allow it.

If there's no room scan, the Guardian boundary is used instead. In both cases, characters spawn inside the boundary, at least 0.4 m from its edge.

**Touch floor:** put a fingertip or controller on the floor for 3 seconds. Use it if the floor looks too high or too low.

The calibration is saved. Static characters re-ground immediately; reload physics characters after calibrating.

## Scenes, photo, idle life and performance

- **Save scene / Load scene** (3 slots) stores the whole setup:
  - the character, physics mode, height and placement;
  - pose and gaze;
  - outfit, hair, skin tone, hair colour, age, overlays and morphs;
  - lighting and props.
- **Photo** saves the virtual content only to `Photos/`. To capture passthrough as well, use the Quest's own capture (Meta button + trigger).
- **Grab-to-move:** static characters get a blue ring at their feet. Grab it and walk to move or rotate the character.
- **Idle life:** blinking (if the model has a blink or eyes-closed morph), breathing, and small eye movements while gaze is neutral.
- **Foveation:** fixed foveated rendering at 0, 25, 50, 75 or 100%.
- **Auto resolution:** drops the render scale in 5% steps (down to 70%) when frames run long, and restores it when there is headroom.

## Performance budget (Quest 3)

| Feature | Cost |
|---|---|
| Key light | Normal; one pass per object |
| Each switched-on flashlight that hits the character | One extra draw of the character |
| Shadows | Moderate; off by default |
| Overlays | None per frame (≈20 MB of texture memory per composited 2K material) |
| Props | A few physics bodies each; the rope has 12 |
| Room colliders, idle life, move handle | Negligible |

## Controls (v0.6)
No menu is shown at start; a hint card explains the buttons for a few seconds.

| Controller | Button | Action |
|---|---|---|
| Left | Menu (three lines) | Full menu (all tabs); press again to close |
| Left | X | Look menu (outfits, hair, skin, morphs) |
| Left | Y | Scene menu (lighting, passthrough, photo, display) |
| Right | A | Poses menu (presets, eye contact, turn, edit pose, saved poses) |
| Right | B | Physics menu |
| Right | Trigger (tap) | Press the menu button under the beam |
| Right | Trigger (hold on the character) | Move the body part nearest the beam (head, hips, hands, elbows, knees, feet); release to let go |
| Right | Grip (hold on the character) | Lift and carry the whole character; release to put it down on the floor |
| Left/right | Sticks | Move the character / up-down and turn |

Only one menu is open at a time; galleries replace the menu while open. Menus are ~60% of the earlier size
with a see-through background. With hand tracking only, a small quick bar follows the left hand.
At start the last character is loaded standing on the floor with eye contact.
