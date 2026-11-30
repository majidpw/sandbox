# One-click local build on Windows, no GitHub needed.
#   Converter EXEs -> dist\ModelConverter.exe (+ CLI, ModelTransfer)
#   Quest APK      -> Builds\QuestSandbox.apk (needs Unity 6000.0.66f2 with Android Build Support)
# Usage (PowerShell, in the project folder):
#   powershell -ExecutionPolicy Bypass -File Tools\build-local.ps1               # both
#   powershell -ExecutionPolicy Bypass -File Tools\build-local.ps1 -ConverterOnly
#   powershell -ExecutionPolicy Bypass -File Tools\build-local.ps1 -ApkOnly
param([switch]$ConverterOnly, [switch]$ApkOnly, [string]$Unity)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
Set-Location $root

if (!$ApkOnly) {
  if (!(Get-Command python -ErrorAction SilentlyContinue)) {
    throw 'Python not found. Install Python 3.12 from python.org (tick "Add python.exe to PATH"), open a new PowerShell and run this again.'
  }
  python -m pip install --upgrade pip
  python -m pip install -r Converter\requirements-build.txt
  if ($LASTEXITCODE -ne 0) { throw 'pip install failed (see above).' }
  Push-Location Converter
  try {
    python ..\Tools\package_vam_plugin.py ..\build | Out-Null      # bundled so automatic mode can install it
    New-Item -ItemType Directory -Force models | Out-Null
    foreach ($m in @('face_landmarker/face_landmarker/float16/1/face_landmarker.task', 'pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task')) {
      $out = 'models\' + (Split-Path $m -Leaf)
      if (!(Test-Path $out)) { Invoke-WebRequest -Uri ('https://storage.googleapis.com/mediapipe-models/' + $m) -OutFile $out }
    }
    $d4 = (Resolve-Path 'models').Path + ';models'
    $d3 = (Resolve-Path '..\build\QuestSandbox.QuestExport.5.var').Path + ';.'
    $d1 = (Resolve-Path 'blender_export.py').Path + ';.'
    $d2 = (Resolve-Path 'blender_weights.py').Path + ';.'
    $common = @('--noconfirm', '--clean', '--onefile', '--add-data', $d1, '--add-data', $d2, '--add-data', $d3, '--add-data', $d4, '--distpath', '..\dist', '--workpath', '..\build\pyi', '--specpath', '..\build\pyi')
    $vam = @('--collect-submodules', 'vam', '--hidden-import', 'vam_gui', '--hidden-import', 'ai_gui', '--collect-submodules', 'anthropic', '--collect-all', 'mediapipe', '--hidden-import', 'PIL.ImageTk', '--collect-all', 'tkinterdnd2')
    foreach ($spec in @(@('--windowed','ModelConverter','modelconverter.py'), @('--console','ModelConverterCLI','modelconverter.py'),
                        @('--windowed','ModelTransfer','transfer.py'), @('--console','ModelTransferCLI','transfer.py'))) {
      $extra = if ($spec[2] -eq 'modelconverter.py') { $vam } else { @() }
      python -m PyInstaller @common @extra $spec[0] --name $spec[1] $spec[2]
      if ($LASTEXITCODE -ne 0) { throw "PyInstaller failed for $($spec[1])" }
    }
  } finally { Pop-Location }
  python Tools\package_vam_plugin.py dist | Out-Null
  & .\dist\ModelConverterCLI.exe --version
  Write-Host "Converter ready: $root\dist\ModelConverter.exe" -ForegroundColor Green
}

if (!$ConverterOnly) {
  & "$PSScriptRoot\build.ps1" -Unity $Unity
  Write-Host 'Install with SideQuest. If it refuses to install over the old app (different signature), copy your photos off the Quest first, then uninstall the old app.' -ForegroundColor Yellow
}
