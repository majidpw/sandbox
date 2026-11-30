"""Package VaMPlugin/ as QuestSandbox.QuestExport.<version>.var (a zip that VaM loads from AddonPackages)."""
import pathlib, sys, zipfile
root = pathlib.Path(__file__).resolve().parents[1] / 'VaMPlugin'
out = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else 'build') / 'QuestSandbox.QuestExport.3.var'
out.parent.mkdir(parents=True, exist_ok=True)
with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
    for f in sorted(root.rglob('*')):
        if f.is_file():
            z.write(f, f.relative_to(root).as_posix())
print(out)
