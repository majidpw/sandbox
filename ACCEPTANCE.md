# Release checklist (not a claim that tests passed)

| Check | Evidence required | Current status |
|---|---|---|
| Python converter tests | `python -m unittest discover -s Tests -v` | 5 passed in authoring environment |
| GLB sample validation | `python Converter/convert.py validate Samples/Robot.glb` | Passed; 144 triangles, 1 skin |
| Unity package restore and compile | Actual Unity log | Not run |
| APK build/signature/ARM64 | Actual APK, build log, apksigner/aapt evidence | Not run |
| Passthrough and opaque mode | Quest stereo display, head pose, toggle | Not run |
| Hand/controller input | Both hands, pinch/grip, release on lost tracking | Not run |
| Contact physics | Test props and rig; no runaway joints, tunneling or stuck grabs | Not run |
| Pose spring/static/ragdoll | Reload each mode; reset safely | Not run |
| Morph adjustment | Authorized GLB with shape keys; visible changes | Not run |
| Converter GUI and Blender export | Export rigged test asset, verify skin/texture/shape keys | Not run |
| Embedded GLB extraction | Automated synthetic VAR test | Passed |
| Native VaM appearance conversion | Reference authorized base mesh and preset, visual comparison | Not implemented |
| IK, soft-body, hair/cloth | Actual implementation and measured device test | Not implemented |
| Sustained performance | 10 minute Quest run, frame time and thermal notes; target 72 FPS | Not run |
| Offline runtime | Start without PC/network after installation | Not run |

Use `Builds/VERIFICATION.md` to record PASS / FAIL / NOT RUN / BLOCKED and evidence.
Do not classify successful compilation as a successful headset test.

## v0.4 — pending Unity and device tests
- [ ] Character controls page opens and returns to the main menu.
- [ ] Static model: face viewer, away and sideways (verify rig forward axis).
- [ ] Head follows or averts with a bounded rotation; neutral restores initial head orientation.
- [ ] T calibration and original pose reset work on supported arms; missing bones show a clear message.
- [ ] Dynamic physics models reject transform editing and remain stable.
- [ ] Existing clothed outfit GLB selection and ordinary prop interactions continue to work.
