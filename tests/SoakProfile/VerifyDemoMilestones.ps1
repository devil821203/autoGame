[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HeadlessDll,
    [Parameter(Mandatory)][string]$ConfigurationDirectory,
    [Parameter(Mandatory)][string]$RunDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][UInt64]$Seed,
    [ValidateRange(1,10)][int]$Years = 10,
    [ValidateRange(1,120)][int]$CheckpointDays = 30,
    [switch]$Uncompressed,
    [switch]$DetailedDecisions
)

$ErrorActionPreference = 'Stop'
$runner = (Resolve-Path -LiteralPath $HeadlessDll).Path
$configuration = (Resolve-Path -LiteralPath $ConfigurationDirectory).Path
$run = (Resolve-Path -LiteralPath $RunDirectory).Path
$evidence = (New-Item -ItemType Directory -Force -Path $EvidenceDirectory).FullName
$seedDirectory = Join-Path $run "seed-$Seed"
if (!(Test-Path -LiteralPath $seedDirectory -PathType Container)) { throw "Missing run for seed $Seed" }

$expectedFiles = @("identity-$Seed.log", "period-$Seed.json", "milestone-summary-$Seed.json")
$expectedFiles += 1..$Years | ForEach-Object { "year-$_-$Seed.json" }
foreach ($name in $expectedFiles) {
    if (Test-Path -LiteralPath (Join-Path $evidence $name)) { throw "Evidence already exists: $name" }
}

function Write-AuditEvidence([string]$FileName, [string]$Content) {
    $path = Join-Path $evidence $FileName
    $bytes = [Text.Encoding]::UTF8.GetBytes($Content)
    $file = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $file.Write($bytes, 0, $bytes.Length) } finally { $file.Dispose() }
}

function Invoke-HeadlessAudit([string]$EvidenceFile, [string[]]$Arguments) {
    $result = & dotnet $runner @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Headless audit failed: $($Arguments[0]) for seed $Seed" }
    $jsonOrLog = $result -join [Environment]::NewLine
    Write-AuditEvidence $EvidenceFile $jsonOrLog
    return $jsonOrLog
}

Push-Location -LiteralPath $configuration
try {
    $identityFlags = @('--demo-soak-resume-identity', $run, "$Seed", 'L3', '--checkpoint-days', "$CheckpointDays")
    if (!$DetailedDecisions) { $identityFlags += '--compact-decisions' }
    if (!$Uncompressed) { $identityFlags += '--compress-checkpoints' }
    $identity = Invoke-HeadlessAudit "identity-$Seed.log" $identityFlags
    if (!$identity.Contains("D11_RESUME_IDENTITY_PASS seed=$Seed level=L3")) { throw "Missing identity confirmation for seed $Seed" }

    $daysPerYear = 120
    $milestones = foreach ($year in 1..$Years) {
        $day = $year * $daysPerYear
        $snapshot = Join-Path $seedDirectory "year-$year.sqlite"
        $daily = Join-Path $seedDirectory ('day-{0:000000}.json' -f $day)
        $hash = (Get-FileHash -LiteralPath $snapshot -Algorithm SHA256).Hash
        $json = Invoke-HeadlessAudit "year-$year-$Seed.json" @('--demo-milestone-audit', $snapshot, $daily)
        $report = $json | ConvertFrom-Json
        if (!$report.CheckpointVerified -or $report.Seed -ne $Seed -or $report.Day -ne $day) {
            throw "Checkpoint verification failed for seed $Seed on day $day"
        }
        if ((Get-FileHash -LiteralPath $snapshot -Algorithm SHA256).Hash -ne $hash) {
            throw "Read-only audit changed $snapshot"
        }
        [PSCustomObject]@{ Year = $year; Day = $day; Bytes = (Get-Item -LiteralPath $snapshot).Length; Sha256 = $hash }
    }
    $null = Invoke-HeadlessAudit "period-$Seed.json" @('--demo-soak-periods', $run, "$Seed", "$($Years * $daysPerYear)", "$daysPerYear")
    $summary = [PSCustomObject]@{ Seed = $Seed; Years = $Years; Milestones = @($milestones) }
    Write-AuditEvidence "milestone-summary-$Seed.json" ($summary | ConvertTo-Json -Depth 4)
    Write-Output "D11_MILESTONES_PASS seed=$Seed verified=$($summary.Milestones.Count)"
} finally {
    Pop-Location
}
