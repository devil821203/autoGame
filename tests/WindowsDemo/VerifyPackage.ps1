param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [switch]$VerifyDisplayPreferences
)

$ErrorActionPreference = 'Stop'
$zip = (Get-Item -LiteralPath $Archive).FullName
$logs = (New-Item -ItemType Directory -Force $EvidenceDirectory).FullName
$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName
$sandboxName = 'CultivationDemo-' + [guid]::NewGuid().ToString('N')
$sandbox = (New-Item -ItemType Directory (Join-Path $tempRoot $sandboxName)).FullName
$retainSandbox = $false
$requiredFiles = @(
    'CultivationDemo.exe',
    'CultivationDemo.pck',
    'Windows_Demo_操作說明.md',
    'data_CultivationGame_windows_x86_64/CultivationGame.dll',
    'data_CultivationGame_windows_x86_64/CultivationGame.runtimeconfig.json',
    'data_CultivationGame_windows_x86_64/coreclr.dll',
    'data_CultivationGame_windows_x86_64/hostfxr.dll',
    'data_CultivationGame_windows_x86_64/hostpolicy.dll',
    'data_CultivationGame_windows_x86_64/System.Private.CoreLib.dll',
    'data_CultivationGame_windows_x86_64/config/characters/playable-demo-roles.json'
)
$previousProfile = $env:APPDATA
$cases = [ordered]@{
    'journal-visibility-smoke' = @('JOURNAL_VISIBILITY_PASS playerView=True', 'JOURNAL_EVENT_KIND_SCOPE_PASS')
    'event-decisions-smoke' = @('EVENT_DECISIONS_UI_SMOKE_PASS', 'NPC_DECISION_JOURNAL_PASS')
    'journey-journal-smoke' = @('JOURNEY_JOURNAL_PASS live_arrival=true known_map_focus=true foreign_arrival_hidden=true', 'CHARACTER_JOURNAL_PLAYER_SCOPE_PASS')
    'settlement-visibility-smoke' = 'SETTLEMENT_VISIBILITY_PASS'
    'equipment-repair-smoke' = @('EQUIPMENT_REPAIR_UI_SMOKE_PASS playerKnowledgeOnly=True', 'EQUIPMENT_REPAIR_SELECTION_PASS')
    'specialists-smoke' = @('SPECIALISTS_PAID_SERVICE_UI_SMOKE_PASS', 'PAID_SERVICE_SELECTION_PASS')
    'display-settings-smoke' = 'DISPLAY_SETTINGS_PASS'
    'patrol-crowd-smoke' = 'PATROL_CROWD_PASS'
    'playable-demo-smoke' = @('PLAYABLE_DEMO_ENTRY_SMOKE_PASS', 'PLAYABLE_DEMO_APPEARANCE_PASS', 'PLAYABLE_DEMO_NPC_PORTRAIT_PASS')
    'demo-den-smoke' = 'DEMO_DEN_UI_PASS exploration, local target, battle board, SQLite, autonomous round'
    'demo-sound-smoke' = @('DEMO_SOUND_PASS', 'shore-work')
    'player-panels-smoke' = @('PLAYER_PANELS_PASS', 'PLAYER_ECONOMY_SCOPE_PASS', 'PLAYER_SOCIAL_SCOPE_PASS', 'PLAYER_NON_AGGRESSION_PASS', 'PLAYER_GOVERNANCE_SCOPE_PASS', 'PLAYER_FACILITY_SCOPE_PASS', 'PLAYER_HISTORICAL_COMBAT_SCOPE_PASS', 'PLAYER_PERSONAL_FINANCE_PASS', 'PLAYER_AUTONOMY_PRIORITIES_PASS', 'PLAYER_EQUIPMENT_SLOTS_PASS', 'PLAYER_MEDICINE_SHORTCUT_PASS')
    'save-preview-smoke' = @('SAVE_PREVIEW_PASS', 'SAVE_PICKER_FAST_FORWARD_PASS')
    'market-orders-smoke' = @('MARKET_EXCHANGE_RATE_UI_PASS', 'MARKET_LOCAL_PRICE_TREND_UI_PASS', 'MARKET_ORDERS_UI_SMOKE_PASS')
    'external-market-smoke' = 'EXTERNAL_MARKET_UI_SMOKE_PASS'
    'social-smoke' = 'SOCIAL_UI_SMOKE_PASS'
    'governance-smoke' = @('GOVERNANCE_UI_SMOKE_PASS', 'DEMO_MEMBER_WELFARE_PASS')
    'sect-facility-smoke' = 'SECT_FACILITY_UI_SMOKE_PASS'
    'combat-smoke' = 'COMBAT_UI_SMOKE_PASS'
    'character-follow-smoke' = @('CHARACTER_FOLLOW_UI_SMOKE_PASS', 'CHARACTER_JOURNAL_HISTORY_REFRESH_PASS', 'CHARACTER_JOURNAL_PAGE_PASS')
    'character-attributes-smoke' = @('CHARACTER_ATTRIBUTES_UI_SMOKE_PASS', 'skipped=True')
    'life-skills-smoke' = @('LIFE_SKILLS_UI_SMOKE_PASS', 'LIFE_EQUIPMENT_PROTECTION_PASS', 'LIFE_EQUIPMENT_SWAP_PASS', 'LIFE_MEDICINE_GRADES_PASS', 'LIFE_RESOURCE_MEDICINES_PASS', 'LIFE_STORAGE_POUCH_PASS')
    'settlement-smoke' = 'SETTLEMENT_MAP_INFLUENCE_VISIBILITY_PASS'
    'expedition-smoke' = @('EXPEDITION_PLAYER_VISIBILITY_PASS', 'DEMO_HUNT_BOARD_PASS')
    'demo-board-channels-smoke' = @('DEMO_BOARD_CHANNELS_PASS', 'DEMO_BOARD_ACCURACY_PASS', 'DEMO_BOARD_CRITICAL_PASS', 'DEMO_BOARD_CONTROL_PASS', 'DEMO_BOARD_ELEMENTS_PASS', 'DEMO_BOARD_WEAKNESS_PASS', 'DEMO_BOARD_MEDICINE_PASS', 'DEMO_WANDERER_CAST_POSE_PASS')
    'demo-spirit-deposit-smoke' = 'DEMO_SPIRIT_DEPOSIT_PASS'
    'demo-village-recruitment-smoke' = @('DEMO_VILLAGE_RECRUITMENT_PASS', 'DEMO_VILLAGE_ASSESSMENT_PASS', 'DEMO_VILLAGE_LABOR_CONTROLS_PASS')
    'demo-board-retreat-smoke' = 'DEMO_BOARD_RETREAT_PASS'
    'demo-board-technique-smoke' = @('DEMO_BOARD_TECHNIQUE_PASS', 'DEMO_WANDERER_STRIKE_POSES_PASS', 'DEMO_WANDERER_NPC_POSE_PASS')
    'demo-earth-step-smoke' = @('DEMO_EARTH_STEP_PASS', 'DEMO_REINFORCEMENT_PASS', 'DEMO_WATER_GUIDANCE_PASS')
    'map-daylight-smoke' = @(
        'MAP_DAYLIGHT_PASS', 'MAP_WAIST_PART_PASS', 'MAP_ACCESSORY_LAYERS_PASS', 'MAP_OUTER_PART_PASS', 'MAP_WEATHER_PASS', 'MAP_AVATAR_CATCHUP_PASS', 'MAP_AVATAR_FALLBACK_PASS',
        'MAP_REST_PASS', 'MAP_ACTIVITY_POSES_PASS', 'MAP_MEAL_POSE_PASS', 'MAP_DELIVERY_POSE_PASS',
        'MAP_FEMALE_ACTIVITY_POSES_PASS slots=8', 'MAP_SPIRIT_FIELD_PASS', 'MAP_FRESHWATER_LAYER_PASS', 'MAP_TILE_INDEX_PASS',
        'MAP_WILD_HUNT_ENTRY_PASS', 'MAP_TRAVEL_WEIGHT_PASS', 'MAP_TRAVEL_RATIONS_PASS', 'MAP_TRAVEL_POLICY_PASS',
        'MAP_FORAGE_ENTRY_PASS', 'MAP_SHORE_FORAGE_PASS',
        'MAP_FIELD_WORK_PASS activity=gather appearance=wanderer_male frames=2 pause=true unchanged_world=true',
        'MAP_FIELD_WORK_PASS activity=gather appearance=wanderer_female frames=2 pause=true unchanged_world=true',
        'MAP_WORK_SETTLEMENT_PASS activity=gather feedback=true clock_unchanged=true duplicate_rejected=true reset_cleared=true',
        'MAP_CROP_FEEDBACK_PASS planted=true harvested=true duplicate_rejected=true readonly=true',
        'MAP_WORK_SETTLEMENT_PASS activity=pharmacy feedback=true clock_unchanged=true duplicate_rejected=true reset_cleared=true',
        'MAP_WORK_SETTLEMENT_PASS activity=smith feedback=true clock_unchanged=true duplicate_rejected=true reset_cleared=true',
        'MAP_CRAFT_POSE_PASS appearance=wanderer_male pose=activity_pharmacy restored=true idle_after=true frames=2 pause=true',
        'MAP_CRAFT_POSE_PASS appearance=wanderer_female pose=activity_pharmacy restored=true idle_after=true frames=2 pause=true',
        'MAP_CRAFT_POSE_PASS appearance=wanderer_male pose=activity_smith restored=true idle_after=true frames=2 pause=true',
        'MAP_CRAFT_POSE_PASS appearance=wanderer_female pose=activity_smith restored=true idle_after=true frames=2 pause=true'
    )
    'mission-visibility-smoke' = @('MISSION_VISIBILITY_PASS', 'MISSION_ELIGIBILITY_PASS')
    'regional-world-smoke' = 'REGIONAL_WORLD_UI_SMOKE_PASS'
    'player-control-smoke' = @('PLAYER_CONTROL_UI_SMOKE_PASS', 'PLAYER_CONTROL_MAP_KNOWLEDGE_PASS')
    'method-smoke' = @('METHOD_SELECTION_PASS retained=true removed_requires_selection=true', 'METHOD_PRIMARY_UI_PASS', 'METHOD_CANCEL_UI_PASS', 'DEMO_MANUAL_UI_PASS')
    'board-battle-smoke' = @('BOARD_BATTLE_UI_SMOKE_PASS', 'BOARD_CAMERA_PASS', 'BOARD_ATTACK_FEEDBACK_PASS', 'BOARD_WOLF_ATTACK_TRAIL_PASS', 'BOARD_WOLF_POSES_PASS')
    'sect-scene-smoke' = @('SECT_SCENE_UI_SMOKE_PASS', 'SECT_CAMERA_PASS')
    'hex-world-smoke' = @('HEX_WORLD_UI_SMOKE_PASS', 'HEX_FOUND_INDEPENDENT_PASS', 'HEX_FOUND_CLAN_PASS', 'HEX_FOUNDED_COURTYARD_PASS', 'HEX_CLAN_ROSTER_PASS', 'SITE_CAMERA_PASS', 'TRAVEL_RISK_UI_PASS')
    'phase2-smoke' = 'PHASE2_UI_SMOKE_PASS'
    'settlement-management-smoke' = @('SETTLEMENT_HISTORY_ORDER_PASS', 'SETTLEMENT_DEMOGRAPHICS_UI_PASS', 'DEMO_SETTLEMENT_BARTER_PASS', 'DEMO_SETTLEMENT_CARAVAN_SCOPE_PASS', 'DEMO_SETTLEMENT_QUOTE_PASS')
    'settlement-maintenance-smoke' = 'SETTLEMENT_MAINTENANCE_UI_PASS'
    'organization-labor-smoke' = 'ORGANIZATION_LABOR_UI_SMOKE_PASS'
    'w8-construction-smoke' = @(
        'D09_SCAFFOLD_PASS', 'D09_BUILDING_LAYERS_PASS', 'CONSTRUCTION_COUNTDOWN_PASS', 'DEMO_SHARED_SITE_VIEW_PASS',
        'MAP_FIELD_WORK_PASS activity=build appearance=wanderer_male frames=2 pause=true unchanged_world=true',
        'MAP_FIELD_WORK_PASS activity=build appearance=wanderer_female frames=2 pause=true unchanged_world=true',
        'MAP_WORK_SETTLEMENT_PASS activity=build feedback=true clock_unchanged=true duplicate_rejected=true reset_cleared=true',
        'D06_COURTYARD_UI_PASS', 'D06_BATCH_UI_PASS', 'D06_RESERVED_CELL_PIXEL_PASS', 'D06_SUPPLY_PASS', 'D06_WITHDRAW_UI_PASS'
    )
}
function Invoke-WindowCase {
    param(
        [string]$Name,
        [string]$Resolution,
        [string[]]$Marker,
        [string[]]$Options
    )
    $log = Join-Path $logs ($Name + '.log')
    if (Test-Path -LiteralPath $log) { throw "測試證據已存在，請指定新的輸出目錄：$log" }
    $arguments = @('--log-file', ('"' + $log + '"'), '--resolution', $Resolution)
    # Scripted normal play and daylight quit when their checks finish. The process timeout bounds each case.
    if ($Options -notcontains '--normal-game-smoke' -and $Name -ne 'map-daylight-smoke') {
        $arguments += @('--quit-after', '1800')
    }
    $arguments += @('--') + $Options
    $process = Start-Process -FilePath $exe -WorkingDirectory $sandbox -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (!$process.WaitForExit(300000)) {
        $process.Kill()
        throw "獨立版測試超過五分鐘：$Name"
    }
    if ($process.ExitCode -ne 0) {
        throw "獨立版測試失敗：$Name，結束碼 $($process.ExitCode)，請查看 $log"
    }
    foreach ($required in $Marker) {
        if (!(Select-String -LiteralPath $log -SimpleMatch $required -Quiet)) {
            throw "獨立版測試缺少 $required，請查看 $log"
        }
    }
    Write-Output "PASS $Name"
}

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $sandbox)
    foreach ($file in $requiredFiles) {
        $path = Join-Path $sandbox $file
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "Windows Demo 封裝缺少必要檔案或檔案為空：$file"
        }
    }
    $runtimeConfigPath = Join-Path $sandbox 'data_CultivationGame_windows_x86_64/CultivationGame.runtimeconfig.json'
    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($runtimeConfig.runtimeOptions.includedFrameworks.name -notcontains 'Microsoft.NETCore.App') {
        throw "Windows Demo 封裝的執行設定未宣告內含 .NET 執行階段"
    }
    $exe = (Get-Item -LiteralPath (Join-Path $sandbox 'CultivationDemo.exe')).FullName
    $retainSandbox = $true
    foreach ($resolution in @('1280x720', '1920x1080')) {
        $name = "normal-game-$resolution"
        $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox ("profile-" + $name))).FullName
        Invoke-WindowCase -Name $name -Resolution $resolution -Marker 'NORMAL_GAME_PASS' -Options @('--normal-game-smoke')
        $capture = Get-ChildItem -LiteralPath $env:APPDATA -Filter 'normal-game.png' -File -Recurse | Select-Object -First 1
        if (!$capture) { throw "無法取得正常遊戲畫面：$resolution" }
        Copy-Item -LiteralPath $capture.FullName -Destination (Join-Path $logs ($name + '.png'))
    }
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-ui-v1-scene')).FullName
    Invoke-WindowCase -Name 'ui-v1-scene' -Resolution '1280x720' -Marker 'UI_SCENE_PASS' -Options @('--normal-game-smoke', '--ui-v1-scene-check')
    $sceneCapture = Get-ChildItem -LiteralPath $env:APPDATA -Filter 'scene-ui.png' -File -Recurse | Select-Object -First 1
    if (!$sceneCapture) { throw '無法取得宗門場景畫面' }
    Copy-Item -LiteralPath $sceneCapture.FullName -Destination (Join-Path $logs 'ui-v1-scene.png')
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-ui-v1-rates')).FullName
    Invoke-WindowCase -Name 'ui-v1-rates' -Resolution '1920x1080' -Marker 'UI_RATE_PASS' -Options @('--normal-game-smoke', '--ui-v1-rates')
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-ui-essence')).FullName
    Invoke-WindowCase -Name 'ui-essence' -Resolution '1280x720' -Marker 'NORMAL_ESSENCE_PASS' -Options @('--normal-game-smoke', '--ui-essence-check')
    $essenceCapture = Get-ChildItem -LiteralPath $env:APPDATA -Recurse -Filter 'essence-ui.png' | Select-Object -First 1
    if (!$essenceCapture) { throw 'Missing normal cooking screenshot' }
    Copy-Item -LiteralPath $essenceCapture.FullName -Destination (Join-Path $logs 'ui-essence.png')
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-ui-essence-1080')).FullName
    Invoke-WindowCase -Name 'ui-essence-1920x1080' -Resolution '1920x1080' -Marker 'NORMAL_ESSENCE_PASS' -Options @('--normal-game-smoke', '--ui-essence-check')
    $wideEssenceCapture = Get-ChildItem -LiteralPath $env:APPDATA -Recurse -Filter 'essence-ui.png' | Select-Object -First 1
    if (!$wideEssenceCapture) { throw 'Missing 1080p cooking screenshot' }
    Copy-Item -LiteralPath $wideEssenceCapture.FullName -Destination (Join-Path $logs 'ui-essence-1920x1080.png')
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-ui-role-disciple')).FullName
    Invoke-WindowCase -Name 'ui-role-disciple' -Resolution '1280x720' -Marker 'NORMAL_DISCIPLE_PASS' -Options @('--normal-game-smoke', '--ui-role-disciple')
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-ui-natural-battle')).FullName
    Invoke-WindowCase -Name 'ui-natural-battle' -Resolution '1280x720' -Marker 'NORMAL_NATURAL_BATTLE_PASS' -Options @('--normal-game-smoke', '--ui-natural-battle')
    foreach ($resolution in @('1280x720', '1920x1080')) {
        $case = "ui-intelligence-$resolution"
        $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox "profile-$case")).FullName
        Invoke-WindowCase -Name $case -Resolution $resolution -Marker 'NORMAL_INTELLIGENCE_PASS' -Options @('--normal-game-smoke', '--ui-intelligence')
        $image = Get-ChildItem -LiteralPath $env:APPDATA -Filter 'intelligence.png' -File -Recurse | Select-Object -First 1
        if (!$image) { throw "未保存情報介面截圖 $case" }
        Copy-Item -LiteralPath $image.FullName -Destination (Join-Path $logs "$case.png")
    }
    foreach ($name in $cases.Keys) {
        $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox ('profile-' + $name))).FullName
        $developerCase = $name -in @('event-decisions-smoke', 'market-orders-smoke', 'external-market-smoke', 'settlement-smoke', 'regional-world-smoke', 'player-control-smoke', 'method-smoke', 'board-battle-smoke', 'phase2-smoke', 'settlement-management-smoke', 'organization-labor-smoke', 'w8-construction-smoke', 'specialists-smoke', 'social-smoke', 'governance-smoke', 'sect-facility-smoke', 'combat-smoke', 'character-follow-smoke', 'character-attributes-smoke', 'life-skills-smoke')
        $resolution = if ($developerCase) { '1920x1080' } else { '1280x720' }
        $options = @()
        if ($developerCase -or $name -in @('sect-scene-smoke', 'hex-world-smoke')) { $options += '--developer-mode' }
        $options += '--' + $name
        Invoke-WindowCase -Name $name -Resolution $resolution -Marker $cases[$name] -Options $options
    }
    foreach ($resolution in @('1280x720', '1366x768', '1600x900', '1920x1080')) {
        $name = 'world-toolbar-' + $resolution
        $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox ('profile-' + $name))).FullName
        Invoke-WindowCase -Name $name -Resolution $resolution -Marker @(
            'WORLD_TOOLBAR_LAYOUT_PASS', 'SAVE_PICKER_LAYOUT_PASS source=world',
            'SAVE_PICKER_LAYOUT_PASS source=startup', 'WORLD_POPUP_LAYOUT_PASS', 'MARKET_DIALOG_LAYOUT_PASS'
        ) -Options @('--playable-demo', '--world-toolbar-smoke')
    }
    $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-save-restart')).FullName
    Invoke-WindowCase -Name 'save-restart-write' -Resolution '1920x1080' -Marker 'SAVE_RESTART_WRITE_PASS' -Options @('--playable-demo', '--save-restart-write')
    Invoke-WindowCase -Name 'save-restart-read' -Resolution '1920x1080' -Marker 'SAVE_RESTART_READ_PASS' -Options @('--playable-demo', '--save-restart-read')
    if ($VerifyDisplayPreferences) {
        $env:APPDATA = (New-Item -ItemType Directory (Join-Path $sandbox 'profile-display-preferences')).FullName
        $displayOptions = @('--playable-demo', '--display-settings-smoke')
        Invoke-WindowCase -Name 'display-preferences-write' -Resolution '1366x768' -Marker 'DISPLAY_PREFERENCES_WRITE_PASS' -Options ($displayOptions + '--display-prefs-write')
        Invoke-WindowCase -Name 'display-preferences-read' -Resolution '1366x768' -Marker 'DISPLAY_PREFERENCES_RESTORE_PASS' -Options ($displayOptions + '--display-prefs-read')
        $preferences = Get-ChildItem -LiteralPath $env:APPDATA -Filter 'display.cfg' -Recurse -File | Select-Object -First 1
        if (!$preferences) { throw '找不到隔離的顯示設定檔' }
        @('[display]', '', 'scale=999', 'fullscreen="invalid"') | Set-Content -LiteralPath $preferences.FullName -Encoding ascii
        Invoke-WindowCase -Name 'display-preferences-invalid' -Resolution '1366x768' -Marker 'DISPLAY_SETTINGS_PASS' -Options $displayOptions
    }
    Get-FileHash -LiteralPath $zip -Algorithm SHA256
    $retainSandbox = $false
} finally {
    $env:APPDATA = $previousProfile
    if ($retainSandbox) {
        Write-Warning "已保留視窗測試環境：$sandbox"
    } else {
        try {
            $directory = Get-Item -LiteralPath $sandbox -Force
            $expected = [IO.Path]::GetFullPath((Join-Path $tempRoot $sandboxName))
            if (!$directory.PSIsContainer -or $directory.FullName -cne $expected -or
                ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "暫存目錄與本次建立的路徑不符：$sandbox"
            }
            # Godot shader cache paths under the isolated profiles can exceed MAX_PATH.
            $longPath = if ($directory.FullName.StartsWith('\\')) {
                '\\?\UNC\' + $directory.FullName.Substring(2)
            } else {
                '\\?\' + $directory.FullName
            }
            [IO.Directory]::Delete($longPath, $true)
        } catch {
            Write-Warning "無法清理本次獨立版驗收暫存目錄：$sandbox。$($_.Exception.Message)"
        }
    }
}
