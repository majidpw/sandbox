param([string]$Unity,[switch]$Release)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..").Path
if (!$Unity) {
  $preferred='6000.0.66f2'
  $hub=Join-Path $env:ProgramFiles 'Unity\Hub\Editor'
  $Unity=Join-Path $hub "$preferred\Editor\Unity.exe"
  if (!(Test-Path $Unity)) {
    $candidate=Get-ChildItem -Path $hub -Directory -ErrorAction SilentlyContinue | Where-Object {$_.Name -like '6000.0.*'} | Sort-Object Name -Descending | Select-Object -First 1
    if ($candidate) {$Unity=Join-Path $candidate.FullName 'Editor\Unity.exe'}
  }
}
if (!(Test-Path $Unity)) {throw 'Install Unity 6.0 with Android SDK/NDK and OpenJDK, or pass -Unity full path.'}
New-Item -ItemType Directory -Force "$root\Builds" | Out-Null
$log="$root\Builds\unity-build.log"
$apk="$root\Builds\QuestSandbox.apk"
if (Test-Path $apk) {Move-Item -Force $apk "$apk.previous"}
if ($Release) {$env:QUEST_RELEASE='1'} else {$env:QUEST_RELEASE='0'}
$arguments="-batchmode -nographics -projectPath `"$root`" -buildTarget Android -executeMethod QuestSandbox.Editor.QuestBuild.BuildCI -customBuildPath `"$apk`" -logFile `"$log`""
Write-Host "Building with $Unity"
$process=Start-Process -FilePath $Unity -ArgumentList $arguments -Wait -PassThru
if ($process.ExitCode -ne 0 -or !(Test-Path $apk)) {if(Test-Path $log){Get-Content $log -Tail 50};throw "Unity build failed. Read $log"}
Get-FileHash -Algorithm SHA256 $apk | Format-List
Write-Host "APK: $apk"
