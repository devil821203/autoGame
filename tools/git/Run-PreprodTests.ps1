[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$PreprodCommit,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$Git,
    [Parameter(Mandatory)][string]$Godot,
    [string]$ExportAppData = $env:APPDATA,
    [string]$Repo = '.',
    [string]$Cli = "$PSScriptRoot/bin/Release/net8.0/GitStages.dll",
    [string]$DotNet = 'dotnet',
    [string]$TargetMachineEvidence
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Repo).Path
$output = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$info = & $Git -C $root show "$($PreprodCommit):release-info.json"
if ($LASTEXITCODE) { throw 'Preprod commit has no release manifest' }
$fixed = ($info -join [char]10) | ConvertFrom-Json
$verified = & $DotNet $Cli verify --target preprod --commit $PreprodCommit --source $fixed.source --repo $root --git $Git
if ($LASTEXITCODE -or !$verified) { throw 'Preprod projection verification failed' }
$directory = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('git-stages-preprod-' + [guid]::NewGuid().ToString('N')))).FullName
$source = Join-Path $directory 'source'
$archive = Join-Path $output 'Windows-x64.zip'
$project = Join-Path $source 'src/Presentation/CultivationGame.csproj'
$evidence = [Collections.Generic.List[object]]::new()

function Export-Tree($sha, $zip, $directory, [string[]]$files = @()) {
    if ($files.Count -eq 0) { & $Git -C $root archive --format=zip "--output=$zip" $sha }
    else { & $Git -C $root archive --format=zip "--output=$zip" $sha -- @files }
    if ($LASTEXITCODE) { throw 'Could not export exact source tree' }
    Expand-Archive -LiteralPath $zip -DestinationPath $directory
}
function Get-Artifact($file) {
    $item=Get-Item -LiteralPath $file
    @{path=$item.Name;bytes=$item.Length;sha256=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()}
}
function Invoke-Test($id, $command, [string[]]$arguments, $description) {
    $log = Join-Path $output "$id.log"
    $ErrorActionPreference='Continue'
    if (Get-Command -Name $command -CommandType Application -ErrorAction SilentlyContinue) {
        & $command @arguments *> $log
        $code=$LASTEXITCODE
    } else {
        'Executable unavailable.' | Set-Content -LiteralPath $log -Encoding UTF8
        $code=127
    }
    $evidence.Add(@{id=$id;command=$description;outcome=$(if($code -eq 0){'passed'}else{'failed'});exitCode=$code
        evidence=(Get-Artifact $log)})
    return $code
}
function Block($id, $reason) {
    $log=Join-Path $output "$id.log"
    Set-Content -LiteralPath $log -Encoding UTF8 -Value $reason
    $evidence.Add(@{id=$id;command=$id;outcome='blocked';exitCode=$null;evidence=(Get-Artifact $log)})
}

Export-Tree $PreprodCommit (Join-Path $directory 'preprod.zip') $source
$tools = Join-Path $directory 'verified-tools'
Export-Tree $fixed.source (Join-Path $directory 'pinned-tools.zip') $tools @('tests/WindowsDemo/VerifyPackage.ps1')
Invoke-Test 'clean-game-build' $DotNet @('build',$project,'-c','Release') 'Clean preprod Godot C# release build' | Out-Null
$windowsCli = @('-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-File')
$ErrorActionPreference='Continue'
& $DotNet restore $project -r win-x64 *> (Join-Path $output 'win-x64-restore.log')
$exportCode=$LASTEXITCODE
$ErrorActionPreference='Stop'
if ($exportCode -eq 0) {
    $exportCode = Invoke-Test 'windows-package' 'powershell.exe' ($windowsCli + @(
        (Join-Path $source 'tests/WindowsDemo/ExportPackage.ps1'),'-Archive',$archive,
        '-EvidenceDirectory',(Join-Path $output 'export'),'-GodotExecutable',$Godot,'-ExportAppData',$ExportAppData)) 'Windows-x64 export from exact preprod commit'
} else {
    $evidence.Add(@{id='windows-package';command='dotnet restore -r win-x64';outcome='failed';exitCode=$exportCode
        evidence=(Get-Artifact (Join-Path $output 'win-x64-restore.log'))})
}
if ($exportCode -eq 0) {
    $verify = Join-Path $tools 'tests/WindowsDemo/VerifyPackage.ps1'
    $checked = Invoke-Test 'windows-package-verify' 'powershell.exe' ($windowsCli + @($verify,'-Archive',$archive,
        '-EvidenceDirectory',(Join-Path $output 'windows-validation'),'-VerifyDisplayPreferences')) 'Native tests of exact preprod archive'
    # The test matrix uses one windows-package gate. Retain both original logs.
    $evidence.RemoveAt($evidence.Count - 1)
    $combined=(Join-Path $output 'windows-package.log')
    Get-Content -LiteralPath (Join-Path $output 'windows-package-verify.log') | Add-Content -LiteralPath $combined
    $entry=$evidence | Where-Object id -eq 'windows-package'
    $entry.evidence = Get-Artifact $combined
    if ($checked -ne 0) {$entry.exitCode=$checked; $entry.outcome='failed'}
}

# Retrieve test code from the pinned dev commit, separately from the releasable preprod checkout.
$testSource=Join-Path $directory 'compatibility'
Export-Tree $fixed.source (Join-Path $directory 'compatibility.zip') $testSource @(
    'Directory.Build.props','config','src/AI','src/Domain','src/Simulation','src/Persistence','src/Headless','tests/Acceptance')
Push-Location $testSource
try {
    Invoke-Test 'save-compatibility' $DotNet @('run','-c','Release','--project','tests/Acceptance','--','--sqlite-only') 'Pinned save compatibility tests over the preprod runtime blobs' | Out-Null
} finally { Pop-Location }
if ($TargetMachineEvidence -and $exportCode -eq 0) {
    $target = Get-Content -LiteralPath $TargetMachineEvidence -Raw -Encoding UTF8 | ConvertFrom-Json
    $package = Get-Artifact $archive
    if ($target.commit -ne $PreprodCommit -or $target.artifactSha256 -ne $package.sha256 -or
        $target.result -ne 'passed' -or [string]::IsNullOrWhiteSpace($target.environment) -or
        [string]::IsNullOrWhiteSpace($target.measurements)) {
        Block 'target-windows' 'Target result fails commit, package, environment or measurement checks.'
    } else {
        $log=Join-Path $output 'target-windows.log'
        Copy-Item -LiteralPath $TargetMachineEvidence -Destination $log
        $evidence.Add(@{id='target-windows';command='Target machine verification carried by the trusted attestation'
            outcome='passed';exitCode=0;evidence=(Get-Artifact $log)})
    }
} else { Block 'target-windows' 'No target machine evidence for the exact package.' }
$result = if ($evidence.outcome -contains 'failed') {'failed'} elseif ($evidence.outcome -contains 'blocked') {'blocked'} else {'passed'}
$record = [ordered]@{kind='preprod-result';candidate=$fixed.candidate;testedCommit=$PreprodCommit;profile=$fixed.profile
    result=$result;recordedAt=[DateTimeOffset]::UtcNow.ToString('o');actor='Preprod runner'
    environment="Windows $([Environment]::OSVersion.Version); dotnet $(& $DotNet --version)"
    reference='Preprod commit and package checksum';tests=$evidence.ToArray();version=$null
    package=$(if (Test-Path -LiteralPath $archive) {Get-Artifact $archive})}
$report=Join-Path $output 'test-results.unsigned.json'
[IO.File]::WriteAllText($report,($record|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
Write-Output "$result $PreprodCommit $report"
if ($result -ne 'passed') {exit 2}
