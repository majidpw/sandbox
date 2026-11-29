param([Parameter(Mandatory=$true)][string]$Model,[string]$Adb='adb')
$ErrorActionPreference='Stop'
$file=Get-Item -LiteralPath $Model
if ($file.Extension -ne '.glb') {throw 'Only self-contained GLB is supported.'}
$folder='/sdcard/Android/data/com.localsandbox.questcharacter/files/Models'
& $Adb shell mkdir -p $folder
if ($LASTEXITCODE -ne 0) {throw 'Could not access device model folder. Launch the app once and check USB debugging.'}
& $Adb push $file.FullName "$folder/"
if ($LASTEXITCODE -ne 0) {throw 'Transfer failed.'}
