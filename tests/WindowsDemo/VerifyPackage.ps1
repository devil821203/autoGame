param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
$zip = (Get-Item -LiteralPath $Archive).FullName
$logs = (New-Item -ItemType Directory -Force $EvidenceDirectory).FullName
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('CultivationDemo-' + [guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath $zip -DestinationPath $sandbox
$requiredFiles = @(
    'CultivationDemo.exe',
    'CultivationDemo.pck',
    'data_CultivationGame_windows_x86_64/CultivationGame.dll',
    'data_CultivationGame_windows_x86_64/config/characters/playable-demo-roles.json'
)
foreach ($file in $requiredFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $sandbox $file) -PathType Leaf)) {
        throw "Windows Demo 封裝缺少必要檔案：$file"
    }
}
$exe = (Get-Item -LiteralPath (Join-Path $sandbox 'CultivationDemo.exe')).FullName
$previousProfile = $env:APPDATA
$cases = [ordered]@{
    'journal-visibility-smoke' = 'JOURNAL_VISIBILITY_PASS playerView=True'
    'journey-journal-smoke' = 'JOURNEY_JOURNAL_PASS live_arrival=true known_map_focus=true foreign_arrival_hidden=true'
    'settlement-visibility-smoke' = 'SETTLEMENT_VISIBILITY_PASS'
    'equipment-repair-smoke' = 'EQUIPMENT_REPAIR_UI_SMOKE_PASS playerKnowledgeOnly=True'
    'display-settings-smoke' = 'DISPLAY_SETTINGS_PASS'
    'patrol-crowd-smoke' = 'PATROL_CROWD_PASS'
    'playable-demo-smoke' = 'PLAYABLE_DEMO_ENTRY_SMOKE_PASS'
    'demo-den-smoke' = 'DEMO_DEN_UI_PASS exploration, local target, battle board, SQLite, autonomous round'
    'demo-sound-smoke' = 'DEMO_SOUND_PASS'
    'player-panels-smoke' = 'PLAYER_PANELS_PASS'
    'save-preview-smoke' = 'SAVE_PREVIEW_PASS'
    'market-orders-smoke' = 'MARKET_EXCHANGE_RATE_UI_PASS'
    'settlement-smoke' = 'SETTLEMENT_MAP_INFLUENCE_VISIBILITY_PASS'
    'expedition-smoke' = 'EXPEDITION_PLAYER_VISIBILITY_PASS'
    'map-daylight-smoke' = 'MAP_DAYLIGHT_PASS'
    'mission-visibility-smoke' = 'MISSION_VISIBILITY_PASS'
    'regional-world-smoke' = 'REGIONAL_WORLD_UI_SMOKE_PASS'
    'method-smoke' = 'METHOD_SELECTION_PASS retained=true removed_requires_selection=true'
    'board-battle-smoke' = 'BOARD_BATTLE_UI_SMOKE_PASS'
    'phase2-smoke' = 'PHASE2_UI_SMOKE_PASS'
    'settlement-management-smoke' = 'SETTLEMENT_HISTORY_ORDER_PASS'
    'organization-labor-smoke' = 'ORGANIZATION_LABOR_UI_SMOKE_PASS'
    'w8-construction-smoke' = 'D09_SCAFFOLD_PASS'
}
try {
    foreach ($name in $cases.Keys) {
        $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox ('profile-' + $name))).FullName
        $log = Join-Path $logs ($name + '.log')
        if (Test-Path -LiteralPath $log) { throw "測試證據已存在，請指定新的輸出目錄：$log" }
        $developerCase = $name -in @('market-orders-smoke', 'settlement-smoke', 'regional-world-smoke', 'method-smoke', 'board-battle-smoke', 'phase2-smoke', 'settlement-management-smoke', 'organization-labor-smoke', 'w8-construction-smoke')
        $resolution = if ($developerCase) { '1920x1080' } else { '1280x720' }
        $arguments = @('--log-file', ('"' + $log + '"'), '--resolution', $resolution, '--quit-after', '1800', '--')
        if ($developerCase) { $arguments += '--developer-mode' }
        $arguments += '--' + $name
        $process = Start-Process -FilePath $exe -WorkingDirectory $sandbox -ArgumentList $arguments -PassThru -WindowStyle Hidden
        if (!$process.WaitForExit(300000)) {
            $process.Kill()
            throw "獨立版測試超過五分鐘：$name"
        }
        if ($process.ExitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch $cases[$name])) {
            throw "獨立版測試失敗：$name，結束碼 $($process.ExitCode)，請查看 $log"
        }
        Write-Output "PASS $name"
    }
    Get-FileHash -LiteralPath $zip -Algorithm SHA256
} finally {
    $env:APPDATA = $previousProfile
}
