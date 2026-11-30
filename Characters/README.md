# Ready-made characters for the Quest app

| File | Description |
|---|---|
| `American_Curvy.glb` (+ `.thumb.png`) | Woman, about 40, curvy figure; fitted tee, denim shorts, white sneakers, long brown hair. 41k triangles, 3.8 MB. |

Built with `Tools/make_human_glb.py` from `Tools/characters/american_curvy.json` using MakeHuman data
only (no VaM): body, shape targets and the official game-engine skeleton + skin weights from MPFB2, and
skin, eyes, brows, lashes, teeth, hair and clothes from the MakeHuman system assets. All of these
assets are released by the MakeHuman project as **CC0** (public domain). The GLB follows the
converter's rig contract and mesh naming, so posing, grabbing, gaze and idle motion work as for a
converted VaM character.

Install: copy both files to the Quest with ModelTransfer (character) or SideQuest into
`Android/data/com.localsandbox.questcharacter/files/Models/`, then pick the character in the app.
