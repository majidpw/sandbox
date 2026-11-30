# Quest Character Sandbox v0.5: installation guide

This guide covers four things: building with GitHub Actions, installing the APK on a Quest 3/3S, converting and transferring models, and running locally. Anything not marked as tested in `VERIFICATION.md` is not verified. Desktop tests and successful compilation are **not** headset tests.

---

## 1. GitHub secrets (needed to compile the APK)

Set these under GitHub → repository → **Settings → Secrets and variables → Actions → New repository secret**.

### Unity Personal (free) license: three secrets

| Secret | Value |
|---|---|
| `UNITY_LICENSE` | The **entire contents** of your `Unity_lic.ulf` file (starts with `<?xml`). |
| `UNITY_EMAIL` | The email address of the Unity account that owns the license. |
| `UNITY_PASSWORD` | The password of that Unity account. |

How to get `Unity_lic.ulf`:
1. Install Unity Hub on your PC and sign in with the same Unity account.
2. In Unity Hub, open **Preferences → Licenses → Add → Get a free personal license**.
3. Open the activated license file in a text editor, copy all of it, and paste it into `UNITY_LICENSE`:
   - Windows: `C:\ProgramData\Unity\Unity_lic.ulf`
   - macOS: `/Library/Application Support/Unity/Unity_lic.ulf`
   - Linux: `~/.local/share/unity3d/Unity/Unity_lic.ulf`

### Unity Pro / Plus (serial) license: use these instead

| Secret | Value |
|---|---|
| `UNITY_SERIAL` | Your serial key (e.g. `XX-XXXX-XXXX-XXXX-XXXX-XXXX`). |
| `UNITY_EMAIL` | Unity account email. |
| `UNITY_PASSWORD` | Unity account password. |

`UNITY_LICENSE` is not needed with a serial. GameCI returns the seat at the end of each job.

### Optional: release signing

If you skip these, Unity signs the APK with an Android debug key. That is fine for sideloading.

| Secret | Value |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | `base64` of your `.keystore` file (`certutil -encode` on Windows, `base64 -w0` on Linux). |
| `ANDROID_KEYSTORE_PASS` | Keystore password. |
| `ANDROID_KEYALIAS_NAME` | Key alias. |
| `ANDROID_KEYALIAS_PASS` | Key alias password. |

Notes:
- Without the Unity secrets, the **Unity tests** and **APK** jobs are skipped and the report marks them **BLOCKED**. The type-check, Python tests and Windows EXEs still build.
- Unity's license terms (e.g. the Personal revenue limit) are your responsibility.
- GameCI documentation: https://game.ci/docs/github/activation

## 2. Running the pipeline and downloading artifacts

Every push runs **Actions → Quest build & verify**. You can also start it with **Run workflow**; tick *release* for a non-development APK.

Artifacts on the run page:

| Artifact | Contents |
|---|---|
| `QuestSandbox.apk` | `QuestSandbox.apk`, `apk-inspection.txt` (SHA-256, package, signature, ABIs, permissions), `unity-build-summary.txt` |
| `ModelConverter` | `ModelConverter.exe` (GUI), `ModelConverterCLI.exe`, `Robot.glb` sample, this guide |
| `ModelTransfer` | `ModelTransfer.exe` (GUI), `ModelTransferCLI.exe`, `push-model.ps1`, this guide |
| `Installation-Guide` | this file |
| `Verification-Report` | `VERIFICATION.md`, generated from that run's real results |
| `evidence-*` | raw logs (type-check, Python tests, Unity NUnit XML, EXE smoke test) |

The Windows tools can also be built alone: **Actions → Converter (Windows) → Run workflow**.

## 3. Install on Quest 3 / 3S

1. Enable **Developer Mode** for the headset in the Meta Horizon phone app (this requires a Meta developer account/organization).
2. Connect the headset to the PC by USB-C. Put it on and accept **Allow USB debugging** (tick *Always allow*).
3. Install Android platform-tools (`adb`) or SideQuest.
4. Install the APK with either:
   - `ModelTransfer.exe` → **Install APK…**, or
   - this command:
     ```bash
     adb install -r QuestSandbox.apk
     ```
5. On the headset, open **Library → Unknown Sources → Quest Character Sandbox**. Grant the spatial/hand-tracking permissions if asked.
6. Start in a clear play area with the Guardian boundary active. After installation the app runs standalone: no PC and no network needed.

## 4. Using the sandbox

There are three menu pages. **Recenter menu** (or the left controller's menu button) moves the panel in front of you.

- **Main**: model library (Previous / Next / Load GLB / Refresh), Passthrough toggle, Physics mode, Remove, Reset demo, Reset character, morphs (visual only), and buttons for the other two pages.
- **Character controls**: Face me / away / turn (static models), follow / avert / neutral gaze (head plus eyes when the rig has eye bones), Original pose, T calibration, Next pose, IK reach (nearest prop or your right hand), Stop reach.
- **Physics & pose**: physics mode, Reload, muscle strength −/+, Recover / get up, auto recover, hair/cloth motion on/off, hand proxy visibility, Next pose, Rest pose.

Physics modes (they take effect on **reload**):
- **OFF**: static display; all direction, IK and pose controls work.
- **POSE**: limbs spring toward the pose; the pelvis is anchored.
- **ACTIVE**: muscle drives, balance assist, goes limp on strong hits, auto recovery.
- **RAGDOLL**: passive.

Hands: coloured capsules and spheres show the collision proxies. **Pinch** (thumb + index) or **close the whole hand** near an object to grab it; open to release or throw. With controllers: grip grabs, trigger selects buttons.

Limits are listed in README.md and VERIFICATION.md.

## 5. Convert models (Windows)

Use only assets you are licensed to use.

1. Install **Blender 4.x** from blender.org. The converter finds `C:\Program Files\Blender Foundation\Blender *\blender.exe` automatically.
2. Run `ModelConverter.exe`, choose an **exported** FBX / OBJ / glTF / GLB, and click **Convert exported model**. You get a self-contained `.glb` that keeps skin, shape keys, textures and animations.
   - *Max texture size* downscales oversized textures.
   - *Decimate* only touches meshes **without** shape keys, so morphs are never destroyed.
3. **Validate GLB** checks the container, blocks external URIs, and reports triangles, skins and morphs. The Quest budget is 300k triangles; above that, physics stays off.
4. **Inspect VAR** lists metadata, dependencies, presets, morphs, textures, embedded meshes and plugin scripts. It never executes scripts.
5. **Resolve dependencies…** matches a VAR's dependencies to `.var` files in a local folder.
6. **Extract embedded GLB** copies a complete GLB that is stored inside a VAR.
7. **Not supported:** converting VaM appearance presets (`.vap`/`.json` + morph deltas) into a character. That needs the licensed base mesh, exact morph topology, rig and material references. Export a rigged mesh from a lawful source instead.

CLI examples:
```bash
ModelConverterCLI.exe convert exported.fbx character.glb --max-texture 2048
```
```bash
ModelConverterCLI.exe validate character.glb
```
```bash
ModelConverterCLI.exe inspect package.var
```
```bash
ModelConverterCLI.exe resolve package.var "D:\VaM\AddonPackages"
```

## 6. Transfer models to the headset

1. Launch the app once, so it creates its model folder.
2. Connect the headset by USB (USB debugging allowed).
3. In `ModelTransfer.exe`, click **Check headset**, then **Send GLB…**. Each file is validated, copied, and size-checked. Or use the CLI:
   ```bash
   ModelTransferCLI.exe push character.glb
   ```
4. In the headset, press **Refresh**, then **Next / Previous** and **Load GLB**.

The files go to `/sdcard/Android/data/com.localsandbox.questcharacter/files/Models/`.

## 7. Local build (optional, Windows)

1. Install Unity 6000.0.66f2 with Android Build Support (SDK/NDK/OpenJDK).
2. Run the build script:
   ```bash
   powershell -ExecutionPolicy Bypass -File Tools/build.ps1
   ```
   The build configures XR automatically (`Quest Sandbox → Configure Project for Quest`) and writes `Builds/QuestSandbox.apk` plus `Builds/unity-build.log`.

From source, without EXEs:
```bash
python Converter/modelconverter.py
```
```bash
python Converter/transfer.py
```
```bash
python -m unittest discover -s Tests -v
```

## APK signing and keeping your models
Without the `ANDROID_KEYSTORE_*` secrets, each CI build is signed with a new random debug key. Android
refuses to update an app signed with a different key, so installing such a build requires an
uninstall, and uninstalling deletes `Android/data/com.localsandbox.questcharacter/files/Models`
(your GLBs) and saved scenes. Set the four secrets `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASS`,
`ANDROID_KEYALIAS_NAME`, `ANDROID_KEYALIAS_PASS` once; from then on every build has the same
signature and installs over the previous one, keeping your models. The status line shows the library
path and any read error, and the folder is rescanned every 3 s.
