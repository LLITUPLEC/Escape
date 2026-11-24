param([string]$EditorData)
$ErrorActionPreference = 'Stop'
$projectPath = Resolve-Path (Join-Path $PSScriptRoot '../..')
Push-Location $projectPath
$oldMonoPath = $env:MONO_PATH
try {
    if (-not $EditorData) {
        $version = ((Select-String 'm_EditorVersion: (.+)$' ProjectSettings/ProjectVersion.txt).Matches[0].Groups[1].Value).Trim()
        $EditorData = Join-Path $env:ProgramFiles "Unity/Hub/Editor/$version/Editor/Data"
    }
    $runtimeRefs = Join-Path $EditorData 'MonoBleedingEdge/lib/mono/unityjit-win32'
    $nakama = Get-ChildItem 'Library/PackageCache/com.heroiclabs.nakama-unity*/Runtime/Plugins/Nakama.dll' | Select-Object -First 1
    if (!$nakama) { throw 'Import the pinned Nakama Unity package before running this test.' }
    $outputDir = New-Item -ItemType Directory -Force '.cache/qa/admission-client'
    $executable = Join-Path $outputDir.FullName 'BattleCapacityClientQa.exe'
    & "$EditorData/NetCoreRuntime/dotnet.exe" "$EditorData/DotNetSdkRoslyn/csc.dll" -nologo -nostdlib -target:exe "-out:$executable" `
        "-r:$runtimeRefs/mscorlib.dll" "-r:$runtimeRefs/System.dll" "-r:$runtimeRefs/System.Core.dll" `
        "-r:$runtimeRefs/Facades/netstandard.dll" "-r:$($nakama.FullName)" `
        Assets/_Project/Scripts/Nakama/BattleCapacityQueue.cs Assets/_Project/Scripts/Nakama/ServerConnectionLease.cs `
        Assets/_Project/Scripts/Character/PlayerResourcesRpcModels.cs `
        Tools/QA/BattleCapacityClientQa.cs
    if ($LASTEXITCODE -ne 0) { throw "QA compiler exited with $LASTEXITCODE" }
    $env:MONO_PATH = $nakama.DirectoryName
    & "$EditorData/MonoBleedingEdge/bin/mono.exe" $executable | Tee-Object (Join-Path $outputDir.FullName 'queue-and-wallet.log')
    if ($LASTEXITCODE -ne 0) { throw "QA exited with $LASTEXITCODE" }
} finally {
    $env:MONO_PATH = $oldMonoPath
    Pop-Location
}
