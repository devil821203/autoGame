param(
    [Parameter(Mandatory)][string]$Git,
    [Parameter(Mandatory)][string]$OpenSsl,
    [string]$Cli = "$PSScriptRoot/bin/Release/net8.0/GitStages.dll",
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('git-stages-test-' + [guid]::NewGuid().ToString('N'))
$repo = (New-Item -ItemType Directory (Join-Path $root 'work') -Force).FullName
$remote = (New-Item -ItemType Directory (Join-Path $root 'remote') -Force).FullName
$artifacts = (New-Item -ItemType Directory (Join-Path $root 'artifacts') -Force).FullName
$utf8 = [Text.UTF8Encoding]::new($false)
function Put($path, $data) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, $data, $utf8)
}
function RepoGit {
    & $Git -C $repo @args
    if ($LASTEXITCODE) { throw "fixture git $($args[0]) failed" }
}
function Run($expected, [string[]]$arguments) {
    $stderr = Join-Path $root ('stderr-' + [guid]::NewGuid().ToString('N') + '.txt')
    $ErrorActionPreference = 'Continue'
    $out = & $DotNet $Cli @arguments --repo $repo --git $Git 2> $stderr
    $status = $LASTEXITCODE
    if ($status -ne $expected) { throw "unexpected exit $status ($expected expected) for $($arguments[0]): $(Get-Content $stderr -Raw)" }
    if ($out) { ($out -join "`n") | ConvertFrom-Json }
}
function Key($label) {
    $secretKey = Join-Path $root "$label-private.pem"
    $publicKey = Join-Path $root "$label.pem"
    $der = Join-Path $root "$label.der"
    & $OpenSsl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out $secretKey -quiet
    if ($LASTEXITCODE) { throw 'fixture key generation failed' }
    & $OpenSsl pkey -in $secretKey -pubout -out $publicKey
    if ($LASTEXITCODE) { throw 'fixture public key failed' }
    & $OpenSsl pkey -in $secretKey -pubout -outform DER -out $der
    if ($LASTEXITCODE) { throw 'fixture public key fingerprint failed' }
    [pscustomobject]@{ Private = $secretKey; Public = $publicKey; Hash = (Get-FileHash $der).Hash.ToLowerInvariant() }
}

& $Git -C $remote init --bare -q
if ($LASTEXITCODE) { throw 'fixture bare remote failed' }
RepoGit init -q -b dev
RepoGit config user.name 'Fixture only'
RepoGit config user.email 'fixture@example.invalid'
RepoGit remote add origin $remote
$machine = Key 'machine'
$owner = Key 'owner'
$outsider = Key 'outsider'
$policy = [ordered]@{
    version='fixture'; status='reviewed'; remote='origin'; maxBlobBytes=52428800; maxEvidenceBytes=10485760
    machineKeys=@($machine.Hash); ownerKeys=@($owner.Hash); legacyExclusions=@()
    profiles=@(@{id='fixture';dev=@('core');sit=@('core');preprod=@('package');fullRelease=$true})
    rules=@(
        @{kind='prefix';path='src/';class='runtime'}, @{kind='prefix';path='tests/';class='tests'},
        @{kind='exact';path='README.md';class='public'}, @{kind='exact';path='LICENSE';class='license'},
        @{kind='exact';path='AGENTS.md';class='dev_docs'}, @{kind='prefix';path='tools/git/';class='dev_tools'}
    )
}
Put (Join-Path $repo 'tools/git/branch-policy.json') ($policy | ConvertTo-Json -Depth 8)
Put (Join-Path $repo 'src/game.txt') 'game'
Put (Join-Path $repo 'tests/probe.txt') 'test'
Put (Join-Path $repo 'LICENSE') 'fixture license'
Put (Join-Path $repo 'AGENTS.md') 'development'
Put (Join-Path $repo 'README.md') 'manual'
RepoGit add -- src tests LICENSE AGENTS.md README.md tools
RepoGit commit -qm baseline
$sha = RepoGit rev-parse HEAD
RepoGit push -q origin HEAD:refs/heads/dev
Put (Join-Path $repo 'src/game.txt') 'staged'
RepoGit add -- src/game.txt
Put (Join-Path $repo 'src/game.txt') 'dirty'
Put (Join-Path $repo 'private.txt') 'private'
$before = (RepoGit status --porcelain=v1) -join "`n"
function Options($target, $expected = 'absent') {
    @('--source',$sha,'--target',$target,'--expected',$expected,'--profile','fixture')
}
function Apply($command, [string[]]$options, $code, [string[]]$extra = @()) {
    $plan = Run 0 (@('plan') + $options)
    Run $code (@($command) + $options + @('--apply',$plan.operation) + $extra)
}
$sitOpts = Options 'sit'
$plan = Run 0 (@('plan') + $sitOpts)
if ($plan.included.file.path -contains 'AGENTS.md' -or $plan.included.file.path -notcontains 'tests/probe.txt') { throw 'incorrect SIT tree' }
$uatPlan = Run 0 (@('plan') + (Options 'uat'))
if ($plan.commonHash -ne $uatPlan.commonHash -or $uatPlan.included.file.path -contains 'tests/probe.txt') { throw 'incorrect common tree' }
Run 0 (@('audit')) | Out-Null
Run 0 (@('initialize') + $sitOpts) | Out-Null
if (RepoGit ls-remote --heads origin refs/heads/sit) { throw 'dry-run changed remote' }
Write-Output 'PASS GT01/04 dry-run and common tree'

$created = Apply 'initialize' $sitOpts 0
$sit = $created.commit
$retry = Apply 'resume' $sitOpts 0
if ($retry.state -ne 'already-applied' -or $retry.commit -ne $sit) { throw 'repeat initialized a different SIT' }
if ((RepoGit rev-parse "$sit^") -ne $sha) { throw 'source ancestor unavailable' }
if (((RepoGit status --porcelain=v1) -join "`n") -ne $before -or (Get-Content (Join-Path $repo 'src/game.txt') -Raw) -ne 'dirty') { throw 'dirty workspace changed' }
Write-Output 'PASS GT03/16/17 initialization and idempotence'

function Artifact($relative, $text) {
    $file = Join-Path $artifacts $relative
    Put $file $text
    @{path=$relative;bytes=(Get-Item $file).Length;sha256=(Get-FileHash $file).Hash.ToLowerInvariant()}
}
function Proof($kind, $tested, $result, $key, $tests = $null, $version = $null, $package = $null, $reference = 'isolated test only') {
    $file = Join-Path $root ("proof-" + [guid]::NewGuid().ToString('N') + '.json')
    $record = [ordered]@{kind=$kind;candidate=$plan.candidate;testedCommit=$tested;profile='fixture';result=$result
        recordedAt=[DateTimeOffset]::UtcNow.ToString('o');actor='isolated fixture';environment='temporary bare remote'
        reference=$reference;tests=$tests;version=$version;package=$package}
    Put $file ($record | ConvertTo-Json -Depth 8)
    if ($kind -eq 'dev-result') { return @('--evidence',$file,'--artifacts',$artifacts) }
    & $OpenSsl dgst -sha256 -sign $key.Private -sigopt rsa_padding_mode:pss -out "$file.sig" $file
    if ($LASTEXITCODE) { throw 'fixture signing failed' }
    @('--kind',$kind,'--evidence',$file,'--signature',"$file.sig",'--machine-key',$machine.Public,
        '--owner-key',$owner.Public,'--artifacts',$artifacts)
}
function Record($expected, $code, $proof) { Apply 'record' (Options 'sit' $expected) $code $proof }
$common = @('--machine-key',$machine.Public,'--owner-key',$owner.Public,'--artifacts',$artifacts)
Apply 'promote' (Options 'preprod') 2 $common | Out-Null
$fail = Artifact 'core-fail.log' 'expected failure'
$failTests = @(@{id='core';command='git cat-file -e missing';outcome='failed';exitCode=1;evidence=$fail})
$first = Record $sit 0 (Proof 'sit-result' $sit 'failed' $machine $failTests)
if ($first.result -ne 'failed' -or $first.uat -or (RepoGit ls-remote --heads origin refs/heads/uat)) { throw 'failing SIT promoted UAT' }
Write-Output 'PASS GT09 failed SIT persisted'
$ok = Artifact 'core.log' (RepoGit cat-file -t $sit)
$tests = @(@{id='core';command='git cat-file -t <sit>';outcome='passed';exitCode=0;evidence=$ok})
$report = Proof 'sit-result' $sit 'passed' $machine $tests
Record $first.storedAt 2 (Proof 'sit-result' $sit 'passed' $outsider $tests) | Out-Null
$passed = Record $first.storedAt 0 $report
$uat = $passed.uat.commit
if (!$uat -or $passed.tested -ne $sit -or $passed.storedAt -eq $sit) { throw 'SIT pass did not publish UAT automatically' }
$files = RepoGit ls-tree -r --name-only $uat
if ($files -contains 'tests/probe.txt' -or $files -notcontains 'LICENSE' -or ($files -like 'reports/*')) { throw 'UAT leaks tests or lacks license' }
Record $first.storedAt 0 $report | Out-Null
Write-Output 'PASS GT10/17 automated UAT, trusted evidence and retry'

Apply 'promote' (Options 'preprod') 2 $common | Out-Null
Record $passed.storedAt 2 (Proof 'uat-approval' $uat 'accepted' $outsider) | Out-Null
Record $passed.storedAt 2 (Proof 'uat-approval' $sit 'accepted' $owner) | Out-Null
$approved = Record $passed.storedAt 0 (Proof 'uat-approval' $uat 'accepted' $owner)
$revoked = Record $approved.storedAt 0 (Proof 'uat-approval' $uat 'revoked' $owner)
Apply 'promote' (Options 'preprod') 2 $common | Out-Null
$approved = Record $revoked.storedAt 0 (Proof 'uat-approval' $uat 'accepted' $owner)
$preprod = (Apply 'promote' (Options 'preprod') 0 $common).commit
if (!$preprod) { throw 'approved candidate did not enter preprod' }
Apply 'promote' (Options 'prod') 2 ($common + @('--version','v0.2.0-demo')) | Out-Null
Write-Output 'PASS GT11/12/13 manual approval, revocation and preprod gate'

$archive = Artifact 'package.bin' 'fixture package'
$preTests = @(@{id='package';command='fixture package';outcome='passed';exitCode=0;evidence=$archive})
$result = Record $approved.storedAt 0 (Proof 'preprod-result' $preprod 'passed' $machine $preTests $null $archive)
Record $result.storedAt 2 (Proof 'prod-approval' $uat 'accepted' $owner $null 'v0.2.0-demo' $archive) | Out-Null
$wrong = Artifact 'different.bin' 'different fixture package'
$decision = Record $result.storedAt 0 (Proof 'prod-approval' $preprod 'accepted' $owner $null 'v0.2.0-demo' $wrong)
Apply 'promote' (Options 'prod') 2 ($common + @('--version','v0.2.0-demo')) | Out-Null
$decision = Record $decision.storedAt 0 (Proof 'prod-approval' $preprod 'accepted' $owner $null 'v0.2.0-demo' $archive)
RepoGit tag v0.2.0-demo $sha
Apply 'promote' (Options 'prod') 2 ($common + @('--version','v0.2.0-demo')) | Out-Null
RepoGit tag v0.2.1-demo-conflict-saved $sha
$decision = Record $decision.storedAt 0 (Proof 'prod-approval' $preprod 'accepted' $owner $null 'v0.2.1-demo' $archive)
$prod = (Apply 'promote' (Options 'prod') 0 ($common + @('--version','v0.2.1-demo'))).commit
if ((RepoGit rev-parse refs/tags/v0.2.1-demo) -ne $prod -or (RepoGit rev-parse refs/tags/v0.2.0-demo) -ne $sha) { throw 'production tag mismatch' }
Write-Output 'PASS GT14/15 version, package, tag conflict and atomic release'
Put (Join-Path $artifacts $archive.path) 'changed'
Apply 'resume' (Options 'prod') 2 ($common + @('--version','v0.2.1-demo')) | Out-Null
Write-Output 'PASS GT18 artifact tamper fails closed'
RepoGit commit -qm '[fixture][dev][CHECKPOINT][未測試] staged progress'
$nextDev = RepoGit rev-parse HEAD
$devOptions = @('--source',$nextDev,'--target','dev','--expected',$sha,'--profile','fixture')
$plan = Run 0 (@('plan') + $devOptions)
if ((Run 0 (@('check-dev') + $devOptions)).result -ne 'passed' -or
    (RepoGit ls-remote --heads origin refs/heads/dev) -notlike "$sha*") {throw 'dev preflight changed remote or failed'}
$devProof = Proof 'dev-result' $nextDev 'failed' $machine $failTests $null $null "range:$sha..$nextDev"
Apply 'push-dev' $devOptions 2 $devProof | Out-Null
Apply 'push-dev' $devOptions 2 (Proof 'dev-result' $nextDev 'passed' $machine $tests $null $null "range:$nextDev..$nextDev") | Out-Null
if ((RepoGit ls-remote --heads origin refs/heads/dev) -notlike "$sha*") {throw 'failed stage escaped to dev'}
$devProof = Proof 'dev-result' $nextDev 'passed' $machine $tests $null $null "range:$sha..$nextDev"
if ((Apply 'push-dev' $devOptions 0 $devProof).commit -ne $nextDev) {throw 'verified dev could not advance'}
Write-Output 'PASS GT07/08 unsigned exact-range dev check succeeds and failed or wrong-range evidence stays local'

function Fixture-Release($source, $version) {
    $priorSource=$script:sha
    $priorPlan=$script:plan
    $script:sha=$source
    try {
        $sitBase=RepoGit rev-parse refs/heads/sit
        $sitOptions=Options 'sit' $sitBase
        $script:plan=Run 0 (@('plan') + $sitOptions)
        $freshSit=(Apply 'promote' $sitOptions 0).commit
        $artifact=Artifact "core-$version.log" (RepoGit cat-file -t $freshSit)
        $scope=@(@{id='core';command='git cat-file -t <new-sit>';outcome='passed';exitCode=0;evidence=$artifact})
        $freshReport=Record $freshSit 0 (Proof 'sit-result' $freshSit 'passed' $machine $scope)
        $freshUat=$freshReport.uat.commit
        if (!$freshUat) {throw 'fixture release reused an old UAT'}
        $approval=Record $freshReport.storedAt 0 (Proof 'uat-approval' $freshUat 'accepted' $owner)
        $previous=RepoGit rev-parse refs/heads/preprod
        $freshPreprod=(Apply 'promote' (Options 'preprod' $previous) 0 $common).commit
        $binary=Artifact "$version.bin" "approved fixture package $source $version"
        $packageTest=@(@{id='package';command='fixture archive';outcome='passed';exitCode=0;evidence=$binary})
        $packageResult=Record $approval.storedAt 0 (Proof 'preprod-result' $freshPreprod 'passed' $machine $packageTest $null $binary)
        Record $packageResult.storedAt 0 (Proof 'prod-approval' $freshPreprod 'accepted' $owner $null $version $binary) | Out-Null
        $previousProd=RepoGit rev-parse refs/heads/prod
        (Apply 'promote' (Options 'prod' $previousProd) 0 ($common + @('--version',$version))).commit
    } finally {
        $script:sha=$priorSource
        $script:plan=$priorPlan
    }
}
$secondRelease=Fixture-Release $nextDev 'v0.2.2-demo'
$rollback=Fixture-Release $sha 'v0.2.3-demo'
if ((RepoGit rev-parse "$rollback^") -ne $secondRelease -or
    (RepoGit rev-parse 'refs/tags/v0.2.1-demo') -ne $prod -or
    (RepoGit rev-parse "$($rollback):src/game.txt") -ne (RepoGit rev-parse "$($prod):src/game.txt") -or
    (RepoGit rev-parse "$($rollback):src/game.txt") -eq (RepoGit rev-parse "$($secondRelease):src/game.txt")) {
    throw 'rollback did not restore previous content with new ancestry and version'
}
Write-Output 'PASS GT20 approved rollback adds history and leaves prior release tags intact'

$sitCurrent = RepoGit rev-parse refs/heads/sit
$foreign = RepoGit commit-tree "$($nextDev)^{tree}" -p $sitCurrent -m 'fixture actor outside promotion'
RepoGit push -q origin "$($foreign):refs/heads/sit"
$foreignArgs = @('--source',$nextDev,'--target','sit','--expected',$foreign,'--profile','fixture')
Apply 'promote' $foreignArgs 2 | Out-Null
if ((RepoGit ls-remote --heads origin refs/heads/sit) -notlike "$foreign*") {throw 'unknown remote changes were overwritten'}
Write-Output 'PASS GT06 preserves foreign target changes'

Put (Join-Path $repo 'src/race.txt') 'validated candidate'
RepoGit add -- src/race.txt
RepoGit commit -qm 'prepare independent race test'
$racer = RepoGit rev-parse HEAD
$raceOptions = @('--source',$racer,'--target','dev','--expected',$nextDev,'--profile','fixture')
$plan = Run 0 (@('plan') + $raceOptions)
$proof = Proof 'dev-result' $racer 'passed' $machine $tests $null $null "range:$nextDev..$racer"
$simultaneous = RepoGit commit-tree "$($nextDev)^{tree}" -p $nextDev -m 'independent writer wins the race'
RepoGit push -q origin "$($simultaneous):refs/heads/race-fixture-object"
$hook = Join-Path $repo '.git/hooks/pre-push'
$portableGit = $Git.Replace('\','/')
$portableBare = $remote.Replace('\','/')
$hookScript = '#!/bin/sh' + [char]10 +
    "'$portableGit' -C '$portableBare' update-ref refs/heads/dev '$simultaneous' '$nextDev'" + [char]10
Put $hook $hookScript
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { & chmod +x $hook }
Apply 'push-dev' $raceOptions 2 $proof | Out-Null
if ((RepoGit ls-remote --heads origin refs/heads/dev) -notlike "$simultaneous*") {throw 'receive-pack did not preserve the concurrent ref'}
Write-Output 'PASS GT16 real competing ordinary push preserves both commits'

Put (Join-Path $repo 'unclassified.dat') 'unknown'
Put (Join-Path $repo 'src/.env') 'example placeholder'
RepoGit add -- unclassified.dat src/.env
RepoGit commit -qm 'untrusted fixture paths'
$unsafe = RepoGit rev-parse HEAD
$bad = Run 2 @('plan','--source',$unsafe,'--target','sit','--expected','absent','--profile','fixture')
if ($bad.problems.path -notcontains 'unclassified.dat' -or $bad.problems.path -notcontains 'src/.env') {throw 'unsafe fixture path passed'}
Write-Output 'PASS GT05 unknown and secret path fail closed'
Write-Output "查核路徑 $root"
