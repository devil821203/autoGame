param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$GodotExecutable = $env:GODOT_EXE,
    [string]$ProjectDirectory,
    [string]$ExportAppData = $env:APPDATA
)

$ErrorActionPreference = 'Stop'
if (!$ProjectDirectory) {
    $ProjectDirectory = Join-Path $PSScriptRoot '../../src/Presentation'
}
if ([IO.Path]::GetExtension($Archive) -ne '.zip' -or (Test-Path -LiteralPath $Archive)) {
    throw "指定尚未存在的 ZIP 路徑：$Archive"
}
if ([string]::IsNullOrWhiteSpace($GodotExecutable)) {
    throw '請指定 Godot .NET 執行檔，或設定 GODOT_EXE。'
}
$godot = (Get-Item -LiteralPath ($GodotExecutable -replace '_console\.exe$', '.exe')).FullName
$project = (Get-Item -LiteralPath $ProjectDirectory).FullName
$guide = Join-Path $PSScriptRoot '../../開發方案/Demo/Windows_Demo_操作說明.md'
if (!(Test-Path -LiteralPath $guide -PathType Leaf) -or (Get-Item -LiteralPath $guide).Length -eq 0) {
    throw "缺少 Windows Demo 操作說明或文件為空：$guide"
}
$archivePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Archive)
$null = New-Item -ItemType Directory -Force (Split-Path -Parent $archivePath)
$evidence = (New-Item -ItemType Directory -Force $EvidenceDirectory).FullName
$run = (New-Item -ItemType Directory (Join-Path $evidence ('export-' + [guid]::NewGuid().ToString('N')))).FullName
$product = (New-Item -ItemType Directory (Join-Path $run 'product')).FullName
$log = Join-Path $run 'export.log'
$errorLog = Join-Path $run 'export-error.log'
$executable = Join-Path $product 'CultivationDemo.exe'
$previousProfile = $env:APPDATA
try {
    $env:APPDATA = (Get-Item -LiteralPath $ExportAppData).FullName
    $arguments = @('--headless', '--path', ('"' + $project + '"'), '--log-file', ('"' + $log + '"'),
        '--export-release', '"Windows Demo"', ('"' + $executable + '"'))
    $launch = @{
        FilePath = $godot
        ArgumentList = $arguments
        WindowStyle = 'Hidden'
        RedirectStandardOutput = (Join-Path $run 'export-stdout.log')
        RedirectStandardError = $errorLog
        PassThru = $true
    }
    $process = Start-Process @launch
    $null = $process.Handle
    if (!$process.WaitForExit(300000)) {
        $process.Kill()
        throw "匯出未在五分鐘內結束，請檢查 $log 與 $errorLog"
    }
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $log) -or
        !(Select-String -LiteralPath $log -Pattern '\[ DONE \].*savepack' -Quiet)) {
        throw "匯出失敗，結束碼 $($process.ExitCode)，請檢查 $log 與 $errorLog"
    }
} finally {
    $env:APPDATA = $previousProfile
}

$requiredFiles = @(
    'CultivationDemo.exe',
    'CultivationDemo.pck',
    'data_CultivationGame_windows_x86_64/CultivationGame.dll',
    'data_CultivationGame_windows_x86_64/config/characters/playable-demo-roles.json'
)
foreach ($file in $requiredFiles) {
    $outputFile = Join-Path $product $file
    if (!(Test-Path -LiteralPath $outputFile -PathType Leaf) -or (Get-Item -LiteralPath $outputFile).Length -eq 0) {
        throw "匯出缺少必要檔案：$outputFile"
    }
}
Copy-Item -LiteralPath $guide -Destination $product
$archiveDirectory = Split-Path -Parent $archivePath
$stagedArchive = Join-Path $archiveDirectory ('CultivationDemo-' + [guid]::NewGuid().ToString('N') + '.partial.zip')
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($product, $stagedArchive, [IO.Compression.CompressionLevel]::Fastest, $false)
    [IO.File]::Move($stagedArchive, $archivePath)
} finally {
    if (Test-Path -LiteralPath $stagedArchive -PathType Leaf) {
        Remove-Item -LiteralPath $stagedArchive
    }
}
Get-FileHash -LiteralPath $archivePath -Algorithm SHA256
