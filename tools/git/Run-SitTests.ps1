[CmdletBinding()]
param(
    [Parameter(Mandatory,ParameterSetName='Sit')][ValidatePattern('^[a-f0-9]{40}$')][string]$SitCommit,
    [Parameter(Mandatory,ParameterSetName='Dev')][ValidatePattern('^[a-f0-9]{40}$')][string]$DevCommit,
    [Parameter(Mandatory,ParameterSetName='Dev')][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedDev,
    [Parameter(ParameterSetName='Dev')][ValidateSet('demo-candidate','management-stage')][string]$Profile = 'demo-candidate',
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$Git,
    [Parameter(Mandatory)][string]$Godot,
    [string]$ExportAppData = $env:APPDATA,
    [string]$OpenSsl,
    [string]$Repo = '.',
    [string]$Cli = "$PSScriptRoot/bin/Release/net8.0/GitStages.dll",
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repoPath = (Resolve-Path -LiteralPath $Repo).Path
$Cli = (Resolve-Path -LiteralPath $Cli).Path
$dev = $PSCmdlet.ParameterSetName -eq 'Dev'
$testedCommit = if ($dev) { $DevCommit } else { $SitCommit }
$output = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
if ($dev) {
    $proof = & $DotNet $Cli plan --target dev --source $DevCommit --expected $ExpectedDev --profile $Profile --repo $repoPath --git $Git
    if ($LASTEXITCODE) { throw 'Dev candidate classification failed' }
    $candidate = ($proof -join [char]10) | ConvertFrom-Json
} else {
    $metadata = & $Git -C $repoPath show "$($SitCommit):release-info.json"
    if ($LASTEXITCODE) { throw 'SIT commit has no release manifest' }
    $releaseSource = (($metadata -join [char]10) | ConvertFrom-Json).source
    $proof = & $DotNet $Cli verify --target sit --commit $SitCommit --source $releaseSource --repo $repoPath --git $Git
    if ($LASTEXITCODE) { throw 'SIT candidate verification failed' }
    $candidate = ($proof -join [char]10) | ConvertFrom-Json
    $parents = & $Git -C $repoPath show -s --format=%P $SitCommit
    $expected = if ($candidate.expected) { $candidate.expected } else { $candidate.source }
    if ($LASTEXITCODE -or $parents -ne $expected) { throw 'Use the actual SIT candidate commit, before report commits' }
}
$temp = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('git-stages-sit-' + [guid]::NewGuid().ToString('N')))
$zip = Join-Path $temp.FullName 'source.zip'
$source = Join-Path $temp.FullName 'source'
& $Git -C $repoPath archive --format=zip "--output=$zip" $testedCommit
if ($LASTEXITCODE) { throw 'Cannot archive the exact tested commit' }
Expand-Archive -LiteralPath $zip -DestinationPath $source
$package = Join-Path $output 'Windows-x64.zip'
$records = [Collections.Generic.List[object]]::new()
function Execute($id, $program, [string[]]$arguments) {
    $log = Join-Path $output "$id.log"
    $exitCode = Invoke-Logged $program $arguments $log
    $outcome = if ($exitCode -eq 0) { 'passed' } else { 'failed' }
    $description = [IO.Path]::GetFileName($program) + ' ' + ($arguments -join ' ')
    $description = $description.Replace($output, '<evidence>').Replace($source, '<sit-source>').Replace($PSScriptRoot, '<tools>')
    Add-Result $id $description $outcome $exitCode
    return $exitCode
}
function Add-Result($id, $command, $outcome, $exitCode) {
    $log = Get-Item -LiteralPath (Join-Path $output "$id.log")
    $records.Add([ordered]@{id=$id;command=$command;outcome=$outcome;exitCode=$exitCode
        evidence=@{path=$log.Name;bytes=$log.Length;sha256=(Get-FileHash -LiteralPath $log.FullName).Hash.ToLowerInvariant()}})
}
function Mark-Blocked($id, $command, $reason) {
    Set-Content -LiteralPath (Join-Path $output "$id.log") -Encoding UTF8 -Value $reason
    Add-Result $id $command 'blocked' $null
}
function Invoke-Logged($program, [string[]]$arguments, $log) {
    $ErrorActionPreference = 'Continue'
    ('> ' + $program + ' ' + ($arguments -join ' ')) | Add-Content -LiteralPath $log -Encoding UTF8
    if (!(Get-Command -Name $program -CommandType Application -ErrorAction SilentlyContinue)) {
        'Executable unavailable.' | Add-Content -LiteralPath $log -Encoding UTF8
        return 127
    }
    & $program @arguments 2>&1 | Out-File -LiteralPath $log -Append -Encoding UTF8
    return $LASTEXITCODE
}
function Test-LongRun($seed, $headless) {
    $id = "l3-seed-$seed"
    $log = Join-Path $output "$id.log"
    $world = New-Item -ItemType Directory -Path (Join-Path $output "world-$seed")
    $baseArgs = @($headless,'--demo-soak-level',$world.FullName,$seed,'L3','--checkpoint-days','30','--compact-decisions','--compress-checkpoints')
    $code = Invoke-Logged $DotNet ($baseArgs + @('--stop-after-day','120')) $log
    if ($code -eq 0) {
        $code = Invoke-Logged $DotNet ($baseArgs + @('--stop-after-day','1200')) $log
    }
    if ($code -eq 0) {
        $code = Invoke-Logged 'powershell.exe' @('-NoProfile','-ExecutionPolicy','RemoteSigned','-File',
            'tests/SoakProfile/VerifyDemoMilestones.ps1','-HeadlessDll',$headless,'-ConfigurationDirectory',$source,
            '-RunDirectory',$world.FullName,'-EvidenceDirectory',(Join-Path $output "$id-audit"),'-Seed',$seed,
            '-Years','10','-RequireRunReceipt') $log
    }
    Add-Result $id "Headless L3 120/1200 and VerifyDemoMilestones -Years 10 -RequireRunReceipt ($seed)" $(if($code -eq 0){'passed'}else{'failed'}) $code
}
function Test-Render($id, $game, [string[]]$moreFlags) {
    $log = Join-Path $output "$id.log"
    $priorProfile=$env:APPDATA
    $env:APPDATA=(New-Item -ItemType Directory (Join-Path $temp.FullName "profile-$id")).FullName
    try {
        $flags = @('--log-file', ('"' + $log + '"'), '--resolution','1920x1080','--','--playable-demo','--demo-performance',
            '--demo-performance-real-time','--demo-performance-save') + $moreFlags
        $process = Start-Process -FilePath (Join-Path $game 'CultivationDemo.exe') -WorkingDirectory $game -ArgumentList $flags -PassThru -WindowStyle Hidden
        if (!$process.WaitForExit(120000)) {$process.Kill(); $code=124}
        else {$code=$process.ExitCode}
    } finally {$env:APPDATA=$priorProfile}
    if (!(Test-Path -LiteralPath $log)) {New-Item -ItemType File -Path $log | Out-Null}
    $measure = Get-Content -LiteralPath $log | Select-String '^D11_MEASURE ' | Select-Object -Last 1
    $saved = Get-Content -LiteralPath $log | Select-String '^D11_SAVE ' | Select-Object -Last 1
    $window = Get-Content -LiteralPath $log | Select-String '^D11_WINDOW ' | Select-Object -Last 1
    $map = Get-Content -LiteralPath $log | Select-String '^D11_MAP ' | Select-Object -Last 1
    if ($code -eq 0) {
        $focus = [regex]::Match([string]$window.Line, 'focused_frames=(\d+) sampled_frames=(\d+) drawn_frames=(\d+)')
        if (!$measure -or !$saved -or !$focus.Success -or [int]$focus.Groups[1].Value -eq 0 -or
            $focus.Groups[1].Value -ne $focus.Groups[2].Value -or $focus.Groups[2].Value -ne $focus.Groups[3].Value) {$code=1}
        elseif ($id -eq 'render-500'){
            $fps = [regex]::Match($measure.Line,'avg_fps=([\d.]+)')
            $ram = [regex]::Match($saved.Line,'peak_working_bytes=(\d+)')
            if (!$fps.Success -or !$ram.Success -or [double]::Parse($fps.Groups[1].Value,[Globalization.CultureInfo]::InvariantCulture) -lt 60 -or
                [long]$ram.Groups[1].Value -ge 4GB) {$code=1}
        } elseif ($map.Line -notmatch 'frontier_chunks=[1-9][0-9]*') {$code=1}
    }
    Add-Result $id (('CultivationDemo.exe ' + ($flags -join ' ')).Replace($output, '<evidence>')) $(if($code -eq 0){'passed'}else{'failed'}) $code
}
Push-Location $source
try {
    if ($candidate.profile -eq 'management-stage') {
        if ($OpenSsl) {
            Execute 'git-fixtures' 'powershell.exe' @('-NoProfile','-ExecutionPolicy','RemoteSigned','-File',
                "$PSScriptRoot/Test-GitStages.ps1",'-Git',$Git,'-OpenSsl',$OpenSsl,'-Cli',$Cli,'-DotNet',$DotNet) | Out-Null
        } else { Mark-Blocked 'git-fixtures' 'Test-GitStages.ps1' 'Git fixture signing tool unavailable.' }
        Execute 'clean-game-build' $DotNet @('build','src/Presentation/CultivationGame.csproj','-c','Release') | Out-Null
    }
    Execute 'core' $DotNet @('run','-c','Release','--project','tests/Acceptance') | Out-Null
    $exportLog = Join-Path $output 'windows-export.log'
    $exportCode = Invoke-Logged $DotNet @('restore','src/Presentation/CultivationGame.csproj','-r','win-x64') $exportLog
    if ($exportCode -eq 0) {
        $exportCode = Invoke-Logged 'powershell.exe' @('-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-File',
            'tests/WindowsDemo/ExportPackage.ps1','-Archive',$package,'-EvidenceDirectory',(Join-Path $output 'export'),
            '-GodotExecutable',$Godot,'-ExportAppData',$ExportAppData) $exportLog
    }
    if ($exportCode -eq 0) {
        Execute 'windows' 'powershell.exe' @('-NoProfile','-ExecutionPolicy','RemoteSigned','-File','tests/WindowsDemo/VerifyPackage.ps1',
            '-Archive',$package,'-EvidenceDirectory',(Join-Path $output 'windows-logs'),'-VerifyDisplayPreferences') | Out-Null
    } else {
        Copy-Item -LiteralPath $exportLog -Destination (Join-Path $output 'windows.log')
        Add-Result 'windows' 'ExportPackage.ps1' 'failed' $exportCode
    }
    if ($candidate.profile -eq 'demo-candidate') {
        Execute 'sqlite-compatibility' $DotNet @('run','-c','Release','--project','tests/Acceptance','--','--sqlite-only') | Out-Null
    }
    if (!$dev -and $candidate.profile -eq 'demo-candidate') {
        if ($exportCode -eq 0) {
            $game = Join-Path $temp.FullName 'performance'
            Expand-Archive -LiteralPath $package -DestinationPath $game
            Test-Render 'render-500' $game @()
            Test-Render 'stress-1000' $game @('--stress-1000','--demo-performance-4x')
        } else {
            foreach ($id in 'render-500','stress-1000') { Mark-Blocked $id 'Windows candidate render' 'Export failed.' }
        }
        $headless = Join-Path $source 'src/Headless/bin/Release/net8.0/Headless.dll'
        $headlessCode = Invoke-Logged $DotNet @('build','src/Headless/Headless.csproj','-c','Release') (Join-Path $output 'headless-build.log')
        foreach ($seed in 73419,73420) {
            if ($headlessCode -eq 0) { Test-LongRun $seed $headless }
            else { Mark-Blocked "l3-seed-$seed" 'Headless L3' 'Headless build failed.' }
        }
    }
} finally { Pop-Location }
$result = if ($records.outcome -contains 'failed') { 'failed' } elseif ($records.outcome -contains 'blocked') { 'blocked' } else { 'passed' }
$kind = if ($dev) { 'dev-result' } else { 'sit-result' }
$reference = if ($dev) { "range:$ExpectedDev..$DevCommit" } else { '實際受測 Git 提交及外部證據目錄' }
$unsigned = [ordered]@{kind=$kind;candidate=$candidate.candidate;testedCommit=$testedCommit;profile=$candidate.profile
    result=$result;recordedAt=[DateTimeOffset]::UtcNow.ToString('o');actor=$(if($dev){'Dev runner'}else{'SIT runner'})
    environment="Windows $([Environment]::OSVersion.Version); dotnet $(& $DotNet --version)"
    reference=$reference; tests=$records.ToArray(); version=$null;package=$null}
$report = Join-Path $output 'test-results.unsigned.json'
[IO.File]::WriteAllText($report, ($unsigned | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
Write-Output "$result $testedCommit $report"
if ($result -ne 'passed') { exit 2 }
