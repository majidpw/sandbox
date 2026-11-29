"""Build Builds/VERIFICATION.md from real CI evidence (job results + downloaded artifacts).

Usage: python Tools/make_verification.py <evidence_dir> <output.md>
Never reports a headset result: on-device rows are always NOT RUN unless a human edits the report
after testing on a Quest (see ACCEPTANCE.md).
"""
import hashlib, os, pathlib, re, sys, xml.etree.ElementTree as ET
from datetime import datetime, timezone

ev = pathlib.Path(sys.argv[1]); out = pathlib.Path(sys.argv[2]); out.parent.mkdir(parents=True, exist_ok=True)
env = os.environ.get


def read(*parts):
    p = ev.joinpath(*parts)
    return p.read_text(errors='replace') if p.is_file() else ''


def status(result):
    return {'success': 'PASS', 'failure': 'FAIL', 'cancelled': 'CANCELLED', 'skipped': 'BLOCKED'}.get(result or '', 'NOT RUN')


def py_summary(text):
    m = re.search(r'Ran (\d+) tests?', text); skipped = len(re.findall(r'\.\.\. skipped', text))
    ok = re.search(r'^OK', text, re.M) is not None
    return f"{m.group(1) if m else '?'} tests, {'OK' if ok else 'FAILED'}{f', {skipped} skipped' if skipped else ''}" if text else 'no log'


# Unity NUnit XML results
unity_cases = {}
unity_totals = []
for x in ev.rglob('*.xml'):
    try:
        root = ET.parse(x).getroot()
    except ET.ParseError:
        continue
    if root.tag != 'test-run':
        continue
    unity_totals.append(f"{x.name}: total {root.get('total')}, passed {root.get('passed')}, failed {root.get('failed')}, skipped {root.get('skipped')}")
    for case in root.iter('test-case'):
        unity_cases[case.get('name').split('(')[0]] = case.get('result')


def ut(*names):
    results = [unity_cases.get(n) for n in names]
    if not unity_cases:
        return 'NOT RUN'
    if all(r == 'Passed' for r in results):
        return 'PASS'
    if any(r == 'Failed' for r in results):
        return 'FAIL'
    return 'NOT RUN'


apk_ok = env('RESULT_APK') == 'success'
typecheck = status(env('RESULT_TYPECHECK'))
apk_info = read('QuestSandbox.apk', 'apk-inspection.txt')
summary = read('QuestSandbox.apk', 'unity-build-summary.txt')
compiled = 'PASS (APK)' if apk_ok else ('type-checked only' if typecheck == 'PASS' else 'NOT RUN')

features = [
    ('XR setup: OpenXR loader, Meta Quest, Session, Camera (passthrough), Hand Tracking, Touch profile', ut('QuestProjectConfigurationIsValid')),
    ('Passthrough / opaque toggle (ARCameraManager + transparent clear)', 'n/a (device only)'),
    ('Head tracking (Input System TrackedPoseDriver)', 'n/a (device only)'),
    ('26-joint optical hands -> 15 phalanx capsules + tips + palm collision proxies', 'n/a (device only)'),
    ('Pinch and whole-hand grip grabbing, throw on release, tracking-loss release', 'n/a (device only)'),
    ('Controller fallback (grip grab, trigger ray buttons)', 'n/a (device only)'),
    ('Humanoid bone mapping (Mixamo/Blender/DAZ-style names)', ut('HumanoidMapRecognizesMannequin')),
    ('Per-rig collider fitting from skin weights', ut('CollidersAreFittedToSkin')),
    ('Anatomical joint axes; knee/elbow hinge limits', ut('KneeFlexesBackwardOnly')),
    ('Active ragdoll: muscle drives, balance assist', ut('ActiveRagdollStaysUpright')),
    ('Active ragdoll: impact weakening + recovery', ut('ActiveRagdollRecoversAfterFall')),
    ('Passive ragdoll stability (no explosion/tunneling)', ut('PassiveRagdollSettlesWithoutExploding')),
    ('Pose library (T, A, arms forward, wave, rest) static + joint-drive targets', ut('TPoseAlignsArmsWithBodyRight')),
    ('Skeleton-derived facing; orientation controls', ut('BodyFrameIsDerivedFromSkeleton')),
    ('Two-bone IK reach (prop / viewer hand), static models', ut('TwoBoneIKReachesTarget')),
    ('Bounded head + eye gaze (static transforms / driven joint target)', 'n/a (device only)'),
    ('Hair/cloth secondary motion (spring bones, capsule collision)', ut('SecondaryMotionFindsHairChain', 'HairChainStaysBounded', 'SecondaryBoneNameFilter')),
    ('Runtime GLB safety check (header, external URI)', ut('BundledRobotPassesGlbCheck', 'GlbCheckRejectsExternalUriAndBadHeader')),
]

lines = [
    '# Quest Sandbox - Verification report',
    '',
    f"Generated {datetime.now(timezone.utc):%Y-%m-%d %H:%M UTC} by CI run {env('RUN_URL', 'local')} for commit `{env('COMMIT', '?')}`.",
    '',
    'Status vocabulary: PASS / FAIL / NOT RUN / BLOCKED. **Compiled** and **desktop-tested** are not headset results.',
    'No Quest headset is attached to CI, so every on-device check is **NOT RUN** until a person tests and records it.',
    '',
    '## Pipeline results',
    '',
    '| Check | Result | Evidence |',
    '|---|---|---|',
    f"| Unity license secrets configured | {'yes' if env('RESULT_LICENSE') == 'true' else 'NO - Unity jobs BLOCKED'} | see docs/INSTALL.md |",
    f"| C# type-check vs Unity {os.environ.get('UNITY_VERSION', '6000.0.66f2')} assemblies (no license) | {typecheck} | evidence-typecheck/typecheck.txt |",
    f"| Unity EditMode + PlayMode tests | {status(env('RESULT_UNITY_TESTS'))} | {'; '.join(unity_totals) or 'no results'} |",
    f"| Android ARM64 IL2CPP APK build | {status(env('RESULT_APK'))} | QuestSandbox.apk artifact, unity-build-summary.txt |",
    f"| Python tests, Linux (real Blender) | {status(env('RESULT_PYTHON'))} | {py_summary(read('evidence-python-linux', 'python-tests-linux.txt'))} |",
    f"| Windows tools: tests + EXE packaging + smoke | {status(env('RESULT_WINDOWS'))} | {py_summary(read('evidence-windows', 'python-tests.txt'))} |",
    '',
    '## Feature matrix',
    '',
    '| Feature | Implemented (source) | Compiled | Desktop automated test | Quest hardware |',
    '|---|---|---|---|---|',
]
for name, test in features:
    lines.append(f'| {name} | yes | {compiled} | {test} | NOT RUN |')
lines += [
    '| Model converter CLI/GUI (Blender export, morph-safe optimization, validate, inspect, resolve, extract) | yes | EXE: '
    + status(env('RESULT_WINDOWS')) + f" | {status(env('RESULT_PYTHON'))} (Python suite) | n/a |",
    '| Model transfer utility (adb push/list/delete/install with validation) | yes | EXE: ' + status(env('RESULT_WINDOWS'))
    + ' | PASS only if Python suite passed (fake adb) | NOT RUN (needs headset) |',
    '| Native VaM appearance-preset reconstruction | **not implemented** (blocked: needs licensed base mesh, exact morph topology, rig and material references) | - | - | - |',
    '| Mesh-level soft body / cloth simulation | **not implemented** (bone-level secondary motion only) | - | - | - |',
    '',
    '## APK inspection',
    '',
    '```', apk_info.strip() or 'No APK produced in this run.', '```',
    '',
    '## Unity build summary',
    '',
    '```', summary.strip() or 'Not available.', '```',
    '',
    '## Windows EXE smoke test',
    '',
    '```', (read('evidence-windows', 'blender-version.txt') + read('evidence-windows', 'exe-smoke.txt')).strip()[-4000:] or 'Not available.', '```',
    '',
    '## Type-check log (tail)',
    '',
    '```', '\n'.join(read('evidence-typecheck', 'typecheck.txt').strip().splitlines()[-15:]) or 'Not available.', '```',
    '',
    '## Headset acceptance checklist (fill in after testing on Quest 3/3S)',
    '',
    '| Check | Result | Notes |',
    '|---|---|---|',
]
for check in ['Install APK, launch from Unknown Sources, no black screen', 'Stereo passthrough; MR/opaque toggle', 'Head tracking correct; floor height plausible',
              'Optical hands: both hands, joint proxies follow fingers', 'Finger contact pushes props; no tunneling at rapid motion', 'Pinch + grip grab, hold, release, throw',
              'Tracking loss releases grabbed objects', 'Controllers: grip grab, trigger ray buttons, menu button recenters', 'Robot.glb loads in OFF / POSE / ACTIVE / RAGDOLL',
              'Active ragdoll: push, limp on hit, auto recovery', 'Pose library and gaze on static and driven rigs', 'IK reach prop / my hand on static model',
              'Hair/cloth secondary motion on an authorized rig with hair/skirt bones', 'Corrupt / externally linked GLB rejected', 'Sustained 72 FPS for 10 min; thermal notes',
              'Restart headset without PC; app works offline']:
    lines.append(f'| {check} | NOT RUN | |')
out.write_text('\n'.join(lines) + '\n')
print(out.read_text())
