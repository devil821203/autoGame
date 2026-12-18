2026-11-04：R2有工期資源轉移接入共用帳本預留及裝備在途驗證，沒有新增或調整遊戲數值；沿用既有時間、AP與資產規則。最新秒制情境存檔格式23，見[R2轉移驗收](../docs/驗收/R2/R2_有工期資源轉移生命週期與預留.md)。

2026-11-04：R2宗門採藥接入共用藥園資源預留，未新增或調整任何遊戲數值；沿用既有採集工期、AP、體力、貢獻及任務資格。最新秒制情境存檔格式22，見[R2宗門採藥驗收](../docs/驗收/R2/R2_宗門採藥生命週期與預留.md)。

2026-11-04：R2六角建造接入共用資金預留，未新增或調整任何遊戲數值；繼續使用既有建造配置、工期及AP規則。最新秒制情境存檔格式21，見[R2建造驗收](../docs/驗收/R2/R2_六角建造生命週期與預留.md)。

2026-11-03：R2一般採集接入共用預留，沒有變更任何遊戲設定數值；最新秒制情境存檔格式20，原採集參數、載入與時間規則不變。見[R2採集驗收](../docs/驗收/R2/R2_一般採集生命週期與預留.md)。

2026-11-02：R1格式19世界週期設定讀取已驗證，剩餘週期專項9/9、完整回歸501/501；歷史情境仍用原模式。設定範圍與換算見下列2026-11-01說明及[R1測試紀錄](../docs/驗收/R1/R1_剩餘週期_測試紀錄.md)。

2026-11-01 R1格式19：剩餘週期改由秒事件讀取既有新局設定快照，沒有新增平衡數值。宗門採organizations/duty.json、payroll.json、hunts.json；邀請採combat/party.json；收購採economy/procurement.json及life/procurement.json原覆寫；聚落採settlements原設定。沿time/action-driven.json與calendar.json現有換算，正整數週期轉秒，不重複換算日數；購買頻率保持原一個時間步，價格檢查另循既有IntervalTicks。此批已接程式但未編譯、未測試；設定合法範圍沿原載入驗證。詳見[修改紀錄](../docs/驗收/R1/R1_剩餘週期與事件排序_修改紀錄.md)。

# 遊戲參數設定

2026-12-18 精元候選。cultivation/playable-demo-essence.json 設定上限、初始值、每段成本、修練換算係數、食物與料理效果，工期按遊戲秒。新局另設定各聚落開局糧食、每城鎮仙廚人數及每名仙廚的初始周轉金。舊存檔在正常入口加上精元規則，以 0 起算。舊檔不補發庫存、周轉金及職位。規則隨世界快照保存。

INT 證據與設定。`world/playable-demo-intelligence.json` 為正常遊戲探索情報預設。`FreshnessSeconds` 採 259200 世界秒，可設定 1–31536000。`ReportReward` 採 6，`DetailPrice` 採 3，皆為遊戲錢財且可設定 1–100000。`TownSurveyRadius` 採 7 格，可設定 1–8，僅用於任務中心地理勘查。正常開局由此載入，既有有情報的存檔沿用快照，無情報的舊存檔於正常入口依合法視野初始化。

life/playable-demo-herb-soup.json 設定青露草湯及青炊粥的物品、批次工期、品質、食材及商舖價目。青炊粥周轉使用收購／零售 6／7，DesiredStock 設為每座商舖 8 份，貨架不足才由仙廚接續採買及製作。料理速度與轉化效率分開，生活熟練沿用既有規則。候選值與運行證據見[正常遊戲流程](../開發方案/Demo/正常遊戲流程.md)。

2026-11-01最新R1格式18接社交邀約到期：沿`organizations/social.json`正整數OfferLifetimeTicks（30，新情境既有日制換算為30日）與共用時間倍率，從實際發出秒數起算完整有效期；冷卻、資格與費率未改。專項5/5，見[社交期限驗收](../docs/驗收/R1/R1_社交邀約到期秒事件_補完與驗收.md)。以下格式17及以前為歷史批次。

2026-11-01最新R1格式17接徵集任務到期事件：不新增數值。`organizations/duty.json` 的MissionLifetimeTicks沿既有日制載入換算；既有MissionOffer.DeadlineTick為絕對期限，乘共用秒倍率後排程。到期退款仍扣除已支付報酬；專項7/7已驗證。詳見[任務到期驗收](../docs/驗收/R1/R1_徵集任務到期秒事件_補完與驗收.md)。下列格式16及以前保留為歷史批次紀錄。

2026-11-01最新R1格式16接宗門發薪事件：`organizations/payroll.json` 的IntervalTicks沿新情境日制換算（10日=864000秒）、StonesPerMember為每位合格成員的錢財（10），須正值，OrganizationId須存在。正式數值與原整批支付規則未改；專項6/6已驗證。發薪暫依賴同秒相容步先完成考核，見[發薪驗收](../docs/驗收/R1/R1_宗門發薪秒事件_補完與驗收.md)。以下格式15為上一批紀錄，不再作最新格式。

2026-11-01最新R1格式15續接藥園再生秒事件：`world/regeneration.json` 的正整數IntervalTicks在此新情境沿既有日制載入流程換成相容步，再乘`SecondsPerStep`轉秒；預設10日=864000秒。Amount與Capacity均為正整數份數，仍為2／10000；滿庫不產出但下一週期仍排程。參數已接入程式且專項6/6通過，沒有新增或覆寫數值，舊存檔不遷移。見[驗收](../docs/驗收/R1/R1_資源再生秒事件_補完與驗收.md)。

## R2生命週期與預留（2026-10-31）

僅按「R2行動／預留測試」明確啟用的新局生效，舊情境不自動轉換；另存格式5保留狀態與原規則快照。此批不新增成本／倍率／機率／設施容量。AP、修練、生活服務與旅行仍引用原分類設定，詳見[R2實作](../docs/驗收/R2/R2_共用行動生命週期與資源預留.md)。正式設施槽位與進度損失未定，不寫入生效設定；容量1僅在測試fixture驗證互斥，不是正式設施規則。

## R1明確啟用的秒制事件模式（2026-10-30）

`time/discrete-events.json`僅供新建R1測試世界使用，不自動套用三個主要情境或舊存檔。

| 欄位 | 單位／範圍 | 狀態與生效方式 |
| --- | --- | --- |
| TimeUnit | 必須為Seconds | 使用者已確認整數秒；事件DueAt與WorldTime均為long秒，不接受Minutes混用 |
| MaximumEventsPerAdvance | 正整數，工程預設10000 | 每次推進最多處理的事件（含失效事件）；達限停在目前時間、不跳過剩餘事件；工程保護上限，不是AP／收益設定 |
| MaximumEventsAtSameTime | 正整數，工程預設1000 | 同一次推進在單一時間戳最多處理事件數，阻止零耗時連鎖；工程保護上限 |

由既有GameConfiguration讀取並驗證，保存在Time.DiscreteEvents.Rules快照。改設定後須重新按「R1秒制事件測試」建立；已存在的世界／存檔保留快照，未動態讀檔。實際活動仍由既有分鐘設定換算，1分鐘=60秒是單位轉換，不另複製AP或修練成本。600秒相容事件目前仍轉接其他舊系統；不宣稱這份設定已將全世界改為純DES。

這裡是新建世界使用的分類JSON。修改數值並儲存後，重新建立對應情境即可生效；正在運作的世界與舊存檔沿用建立時保存的設定。程式執行中不逐Tick讀檔，也不自動重套設定。

## 分類索引

| 分類 | 檔案 | 用途 |
|---|---|---|
| 獨立場景 | [scenes/sites.json](scenes/sites.json) | 六類場景ID、世界入口、主建築名稱／展示等級及建築格解鎖等級；首版每場景兩個可用／兩個鎖定格為展示配置，不是最終容量平衡 |
| 六角地圖 | [map/layout.json](map/layout.json) | 固定測試地圖大小、自然特徵、聚落／五據點與單層組織初始領地 |
| 六角旅行 | [map/movement.json](map/movement.json) | 平原／森林／沙漠每格Tick；山脈與湖泊首版不通行 |
| 六角組織 | [organizations/hex-world.json](organizations/hex-world.json) | 宗門／幫派／山寨三類組織與測試宗主；不修改舊世界 |
| 六角角色 | [characters/hex-world.json](characters/hex-world.json) | 新六角情境玩家宗主身分，便於建造測試 |
| 建築 | [buildings/definitions.json](buildings/definitions.json) | 宗門建築錢財成本、抽象工期與接入既有服務的ID |
| 雙陣地 | [combat/board.json](combat/board.json)、[combat/formation.json](combat/formation.json)、[characters/board-battle.json](characters/board-battle.json) | 階段7獨立測試的最大輪數、編制／速度／武器射程與角色攻防；不替換舊副本 |
| 心境 | [characters/mindset.json](characters/mindset.json) | 階段6新養成情境：0～100、初始50、0.5＋心境×0.01，與疲勞相乘；修改後重建世界生效，舊檔保留原模式 |
| 體力 | [characters/stamina.json](characters/stamina.json) | 階段6養成測試：上限、疲勞門檻／倍率、活動成本、各環境與昏厥回復，以及HealthRecoveryPerTick＝10的非戰鬥休息回血；舊檔缺回血欄位保留0 |
| 角色 | [characters/aspirations.json](characters/aspirations.json) | 五種志向的名稱與效用倍率 |
| 角色 | [characters/autonomous.json](characters/autonomous.json) | 玩家及50個NPC範本：志向、煉丹天賦／成功率、性格權重、能力、需求；30～50人世界取前N人 |
| 角色 | [characters/mission.json](characters/mission.json) | 回春丹任務情境的角色覆寫 |
| 角色 | [characters/advancement.json](characters/advancement.json) | 養成情境的角色覆寫 |
| 角色 | [characters/combat.json](characters/combat.json) | 戰鬥情境的角色覆寫／山賊；npc:00使用戰鬥志向 |
| 角色 | [characters/social.json](characters/social.json) | 社交情境的角色覆寫 |
| 角色 | [characters/demo.json](characters/demo.json) | 最初兩角色的帳本測試情境，不是階段4地圖Demo |
| 道具 | [items/catalog.json](items/catalog.json) | 既有道具ID、名稱與分類；遊玩庫存／交易選單使用名稱 |
| 生產／經濟 | [economy/production.json](economy/production.json) | 基礎價格、藥草配方用量、生產／修煉時間、療傷、熟練與決策排程參數 |
| 生產／經濟 | [economy/mission-production.json](economy/mission-production.json) | 任務及其後續情境的配方／價格／採藥時間覆寫 |
| 市場 | [economy/market.json](economy/market.json) | 商店基價、目標庫存、上下限與價差 |
| 庫存 | `economy/autonomous-stock.json`、`mission-stock.json` | 自主／任務世界的初始錢財及物品 |
| 庫存 | `economy/advancement-stock.json`、`combat-stock.json` | 養成／戰鬥情境額外發放的物品 |
| 庫存 | [economy/demo-start.json](economy/demo-start.json) | 最初帳本Demo的隨機初始資金 |
| 收購 | [economy/procurement.json](economy/procurement.json) | 測試需求、調價週期、初價與漲跌幅 |
| 養成 | [cultivation/advancement.json](cultivation/advancement.json) | 功法、境界、突破、武器能力與熟練規則 |
| 戰鬥 | [combat/combat.json](combat/combat.json) | 回合、傷害浮動、強擊、撤退、戰利品與經驗規則 |
| 副本 | [combat/dungeon.json](combat/dungeon.json) | 怪物／採藥分流、狼、山匪掉落與採藥成功機率 |
| 宗門 | [organizations/facilities.json](organizations/facilities.json) | 煉丹／採藥貢獻報酬、兌換價格及丹草保留量 |
| 宗門 | [organizations/payroll.json](organizations/payroll.json) | 發薪週期與每人俸祿 |
| 宗門 | [organizations/duty.json](organizations/duty.json) | 任務發布、數量、報酬、考核週期與逐出門檻 |
| 宗門 | [organizations/test-policy.json](organizations/test-policy.json) | 測試情境的招募與任務資格政策 |
| 社交 | [organizations/social.json](organizations/social.json) | 師徒／合作／聲望／社交期限與授課參數 |
| 任務 | [organizations/representative-mission.json](organizations/representative-mission.json) | 回春丹示範任務數量、單價、天數與預算；亦提供發布介面初值 |
| 世界 | [world/demo.json](world/demo.json) | 每Tick世界秒數與Demo旅行Tick，非畫面速度或正式地圖設計 |
| 世界 | [world/regeneration.json](world/regeneration.json) | 藥園再生週期、數量與容量 |
| 世界 | [world/organizations.json](world/organizations.json) | 基礎組織資料 |

## 志向與天賦怎麼改

角色的`Aspiration`可填`Balanced`（均衡）、`Wealth`（求財）、`Alchemy`（丹道）、`Cultivation`（修煉）、`Combat`（戰鬥）。種類仍是程式列舉，直接增加陌生ID不會新增玩法。

`aspirations.json`各欄位：

| 欄位 | 效果 |
|---|---|
| `WealthMultiplier` | 原有一般經濟決策的財富效益倍率 |
| `GrowthMultiplier` | 原有修煉等決策的成長效益倍率，不是直接發放經驗 |
| `AlchemyExperienceMultiplier` | 一般煉丹決策中天賦／熟練效益的係數 |
| `CombatMultiplier` | 交戰收益與強擊評分，以及副本山匪掉落預期收益倍率；戰鬥志向初值1.5 |

戰鬥倍率不直接增加攻擊力、不改命中或掉落機率、不移除風險與資格檢查，也不提高純採藥事件收益。既有宗門工作評分沿用自身權重，未擴充套用其他志向。`CombatDrive`是角色自身戰鬥偏好，可與戰鬥志向共同調整。

角色天賦`AlchemyTalent`與基礎煉丹成功率`AlchemyChance`分開；實際成功率仍依原有熟練與規則計算。沒有新增採藥／戰鬥天賦種類。

例如在對應角色檔的物件加入或修改：

```json
{ "Id": "npc:00", "Aspiration": "Combat", "CombatDrive": 5 }
```

## 情境覆寫順序

`autonomous` → `mission` → `advancement` → `combat` → `social` → 玩家地圖Demo → 宗門經濟測試。

後續角色檔只列變動欄位，未列者繼承前一層。例如要修改宗門測試中的npc:00，須檢查`combat.json`及`social.json`是否會再次覆寫同一欄位。任務情境會用`mission-stock.json`取代基礎庫存，養成／戰鬥庫存檔則追加；每筆仍透過創世帳本建立，可稽核。

## 使用與限制

- UTF-8、標準JSON，欄位區分大小寫，不加註解或尾端逗號。錯誤欄位、未知列舉、缺檔與非法數值會拒絕建立世界，不會靜默忽略。
- 現有道具／角色／組織／功法ID是引用鍵，不要任意改名；道具展示名稱可以改。新增道具種類或配方仍須對應程式規則，本次沒有實作通用道具／多配方系統。
- 2026-10-17依使用者指示調整NPC志向配額：求財／丹道／修煉／戰鬥各3，其他NPC均衡；其他數值與志向倍率維持原值。舊存檔沒有分類資料時仍採原有相容預設；不自動替舊NPC換志向。
- 在此儲存庫啟動時讀根目錄`config/`；建置亦會將JSON複製至輸出目錄的`config/`。獨立執行時須將此目錄與程式一起帶走。Godot正式匯出封裝尚未驗證。
- 存檔保存設定快照；改JSON後需建立新世界才會採用。沒有加入熱更新、存檔改值工具或新玩法。
- C#的類別／列舉、行動演算法、未資料化的內部判斷常數仍在程式中；類別中的建構預設保留給舊存檔及直接建立模型使用。

驗收與實作紀錄：[參數設定分類與戰鬥志向驗收](../document/驗收/系統/參數設定分類與戰鬥志向驗收.md)。

新增操作：儲存JSON後，在遊戲按「開新存檔（重設初始值）」會重新讀設定，重建目前類型的情境並自動新增初始存檔；舊存檔保留，未儲存進度會重設。

## 目前NPC志向測試配額（2026-10-17）

玩家與敵對山賊／副本怪物不列入配額。30／40／50位NPC情境的非均衡志向各3，其餘分別18／28／38位均衡；玩家維持均衡。

| 志向 | NPC ID |
|---|---|
| 戰鬥 | npc:00、npc:10、npc:11 |
| 丹道 | npc:01、npc:04、npc:07 |
| 修煉 | npc:02、npc:05、npc:08 |
| 求財 | npc:03、npc:06、npc:09 |
| 均衡 | npc:12起的其餘NPC |

統一設定於characters/autonomous.json；mission／advancement／combat／social已移除志向覆寫，沿用基礎分布。最初僅兩角色的帳本Demo不具此NPC數量，維持原設定。角色天賦、成功率、身分與其他權重不變，志向倍率也未變動。儲存後按「開新存檔（重設初始值）」採用此配置，載入舊檔不會改變既有人物志向。

驗收：128/128；覆蓋九種人數／情境、存讀及開新存檔後的分布，PHASE2／SECT_ECONOMY／NEW_SAVE UI通過，建置0警告錯誤。長期平衡與人工視覺未驗證。
NPC命名已依志向統一：戰鬥者01～03、丹道者01～03、修煉者01～03、求財者01～03；其餘均衡者01起，採各類獨立編號。人物ID與能力不變，mission不再覆寫姓名；玩家與敵對怪物名稱保持原設定。開新存檔後生效。

## 最新：清剿、組隊及經濟測試設定（2026-10-17）

| 檔案 | 用途與本輪值 |
|---|---|
| combat/party.json | 同門同地點、最多3人、邀請20Tick、出發最低50血 |
| organizations/hunts.json | 狼／山匪各5隻、每隻10點、120Tick一期；組隊共享進度均分 |
| characters/sect-economy.json | 宗門測試最後一層角色覆寫；12位NPC成員、工作／戰鬥偏好與目標修為60；不覆寫姓名／志向配額 |
| economy/sect-stock.json | 額外初始藥草40／丹藥15，走創世帳本 |
| economy/sect-production.json | 僅宗門測試套用藥價4／丹價120、採藥2Tick、成長效用倍率60、自用丹保留；成長倍率影響決策，不直接增修為 |
| economy/sect-market.json | 宗門測試商店；藥價2～8、丹價80～180 |
| organizations/facilities.json | 煉丹報酬本輪30點、採藥4點；兌換丹120／草4，保留丹草各10 |
| organizations/payroll.json | 本輪每10Tick發10錢財，替代原30 |
| organizations/duty.json | 每20Tick檢查物品任務、各5份、期限120；考核120Tick，連續3期未成功逐出 |

前文原批次數值為歷史值，以目前JSON及此節為準。舊存檔不變，按「開新存檔（重設初始值）」套用。完整實測見[清剿組隊經濟驗收](../document/驗收/系統/宗門清剿_組隊與經濟運轉驗收.md)。134/134及三種子各400Tick通過，不代表長期封閉經濟平衡。
## 階段5效能設定

world/performance.json：附近／同區／遠方AI更新間隔1／4／16Tick、遠方單人戰鬥批次16Tick、診斷保留120Tick與候選詳列開關。只在階段5情境或明確啟用LOD的長測套用，設定與每角色更新游標可存讀。原有遊玩情境的更新頻率不強制改動；量測與UTF8複製／稽核索引改善共用。新效能情境額外NPC皆均衡，四類特殊志向仍各3。使用方式見[階段5驗收](../document/驗收/階段5/階段5_效能LOD與長期驗收.md)。





時間測試設定：time/calendar.json 與 time/action-costs.json。新建「時間與AP測試」才啟用，30Tick／日、30AP／角色；行動成本即工期，戰鬥預設5。原組織等週期設定數字於此新情境按天×30；舊情境及存檔保持原規則。詳見[時間驗收](../document/驗收/系統/時間與AP系統_實作與驗收.md)。

生活技能測試：life/skills.json（確認的等級與療效）、options.json（醫療工期／重傷／品質／熟練）、recipes.json（配方／工期／裝備加成）、test-stock.json（有限初始測試物資）。只有新建生活情境載入並保存快照，舊檔不強制套用。製作體力沿characters/stamina.json的ActivityCost；其餘測試值及限制見[驗收](../document/驗收/系統/生活技能首版_實作與驗收.md)。

新建停丹測試：life/procurement.json 指定藥草收購初價4；life/medicine-only.json 指定藥膏市場基準12、範圍8～24及草任務價4；life/availability.json 停用生活情境煉丹。所有實際新測試入口套MedicineOnlyProfile，原economy/procurement.json等丹藥欄位只保留舊規則樣本／存檔相容，不是新模式生效品項。詳見[驗收](../document/驗收/系統/藥草收購與停丹測試_實作與驗收.md)。

## 凡人修為參數（2026-10-18）

`cultivation/mortal-training.json`、`cultivation/qi-awakening.json` 與 `cultivation/mortal-actions.json` 已接入「階段8 凡人修為測試」新情境與世界設定快照。修改後須開新存檔／新情境生效，舊檔保留原快照，不取代舊耗丹修煉。既有 `cultivation/advancement.json` 屬舊境界／功法規則，不能直接視為新四階段。

| 檔案 | 參數 | 目前值 | 單位／約束 |
|---|---|---|---|
| mortal-training.json | StaminaCostPerAction | 1 | 體力／完成一次修練，正整數且不得超過體力上限 |
| 同上 | ExperiencePerAction | 1 | 經驗／完成一次修練，正數；乘心境／疲勞倍率後保留decimal小數 |
| 同上 | BaseExperiencePerLevel | 100 | 經驗／級，正整數，三功各自套用 |
| 同上 | LevelsPerLayer | 10 | 級／重，正整數，不計出生屬性 |
| 同上 | ExperienceMultiplierPerLayer | 1.2 | 每重需求倍率，有限且≥1；由基值計算後向上取整 |
| 同上 | AttributePointsPerLevel | 1 | 屬性點／級，正整數；性命加到訓練目標，炁功隨機屬性 |
| 同上 | FreePointsPerLevel | 0 | 自由點／級，當前規則固定0；不代表可自行開啟自由配點 |
| qi-awakening.json | SuccessProbabilityPerCompletedMeditation | 0.01 | 機率0～1；有資格後每完成一次打坐獨立判定 |
| 同上 | RollOnThresholdCompletion | false | 布林；滿入門經驗當次不抽，下一次完成打坐起抽 |
| 同上 | PityEnabled | false | 布林；無保底，未設定任何保底次數 |
| 同上 | AttributePointsOnAwakening | 0 | 屬性點／得炁成功，非負整數；當前不直接加點 |
| 同上 | LevelGainOnAwakening | 0 | 等級／得炁成功，非負整數；當前只解鎖 |
| 同上 | ExperienceAfterAwakening | 0 | 正式炁功初始經驗，非負整數 |

角色體力上限100沿用 `characters/stamina.json` 的Maximum，不在此另存一份。工期／AP、入門經驗需求、四屬性隨機權重、疲勞小數與資格已獲確認，見下方mortal-actions設定。後三階段仍待確認。不新增熱更新或舊存檔轉換。

### mortal-actions.json（階段8）

| 參數 | 值 | 單位／約束 |
|---|---|---|
| DurationTicks／ActionPoints | 1／1 | 正整數；1AP＝1Tick，兩者必須相等且不超過每日AP |
| InitialAttributeValue | 10 | 各項基礎屬性初始值，非負整數 |
| InitialAspectLevel | 0 | 初始功等級；目前只支援0，不能憑空補成長來源 |
| InitiationExperienceRequired | 100 | 入門經驗需求，正數 |
| QiAttributeWeights | 四項各1 | 感應／氣感／悟性／氣運正權重；目前確認等機率，須等權重 |
| ApplyGrowthModifiers | true | 已確認套用心境／疲勞並累積小數 |
| BlockSevereInjury | true | 重傷禁止修練 |
| AllowCancellation | false | 不允許主動取消未完成修練 |
| RefundActionPointsOnInterruption | false | 受襲中斷不退AP；未完成不扣體力、不給經驗 |
| AiTrainingUtility | 20 | 正有限效用基值，乘既有角色GrowthWeight並依已獲成長遞減，經共用可行性過濾；非保證NPC一定修練 |

規則旗標目前限定上述已確認玩法，變更會拒絕載入，不能藉改設定啟用尚未實作功能。詳見[階段8驗收](../document/驗收/階段8/階段8_凡人修為實作與驗收.md)。
## 六種專職與有償生活服務（2026-10-18）

`characters/specialists.json` 是新建藥物測試的最後角色覆寫，取代上方歷史「丹道各3」的現行適用性。六個ActorId不可重複，對應醫師／藥師／鍛造師／性功／命功／炁功各1；Name與LocationId為名稱及位置，InitialStock是正整數有限創世物資，不會定期補貨。WorkUtility=50（工作與專職訓練效用）、SupplyUtility=60（非醫療委託效用）皆為正有限數。無該ID的小型舊Demo不增加人口；新模式清除丹道志向與煉丹師身分，原始角色JSON保留歷史核心情境用途。

`life/service-prices.json`：RequestActionPoints=1為委託提交AP（正整數），MedicalUtility=200為就醫效用（正有限數）；LaborFees為medical5、severe-injury15、ointment3、bleeding-powder5、iron-sword10、leather-armor10（錢財／次或件，正整數）；MaterialPrices為herb4、ointment12、iron-material5、beast-hide4（錢財／份，正整數）。師傅供料總價＝手工費＋配方用量×基準材料價；客供料不加材料費。缺材料價、無效服務、非法數字或上溢拒絕載入。

兩份已接新建情境、AI與世界快照；修改後新建世界生效。預設啟動為階段8凡人專職情境；其他舊式新建測試沿自身世界規則，不強加時間／三功。舊存檔不新增職業或服務。詳見[操作與驗收](../document/驗收/系統/六種專職與有償服務_實作與驗收.md)。

## 六職十年量測工具

`testing/specialists-long-run.json`：Years（遊戲年，正整數）、Seed（非零亂數狀態）、ProgressEveryTicks（正整數進度間隔）、SamplesPerYear（正整數採樣數）、BatchSteps（正整數批次上限）、ValidateEveryTick（true逐Tick完整驗證；false每批次完整驗證）。Performance的Nearby／Regional／RemoteIntervalTicks固定1以保留原全頻率AI，DiagnosticRetentionTicks決定顯示事件在記憶體保留窗，LogCandidateDetails僅控制理由詳略；不修改價格、材料、成長或AP規則。

執行：`dotnet run --project src/Headless --configuration Release --no-restore -- --specialist-years <新輸出目錄>`。輸出季度samples.jsonl、最後report.json及初始／最後快照；非必要成長／AP／休息顯示事件存archived-events.jsonl，經濟帳本／服務收據／去重ID／AP歷史仍保留。10年使用現年曆為36000世界Tick；玩家戰鬥以既有共用自動戰鬥推進，不把凍結的戰鬥輪數當世界Tick。

量測與正常逐步模式120步完全一致、240步歸檔重組後實質世界一致，另有批次失敗還原驗收。長測結果是否完成以report.json的Completed與CompletedTicks為準，不把預備試跑或部分樣本當10年；正式結果與限制見開發進度及最終報告。

### 聚落建築首批（2026-10-22）

settlements/buildings.json：八類建築的Kind、Terrain（Land／Plains／Forest／Mountain）及RequiresEmployees。無成本、產量、工資等未確認數值；Kind必須完整且不重複，非法列舉拒絕並回報設定路徑。已接SettlementIntegrity.ReadRules，讀取後由WorldState.SettlementBuildingRules保存快照；現有情境不自動載入，舊檔保留。農田限無森林與山地的平原，林場限森林，礦場限山區；湖泊不可建。一般建築Land是首批安全放置限制，後續特殊選址另訂。此檔本身只定義地形與僱員資格；2026-10-22另接下列runtime設定啟用新聚落情境營運，未確認功能仍不啟用。

### 聚落營運設定（2026-10-22確認並接入）

- `settlements/runtime.json`：InitialLevel正整數、InitialPopulation非負居民數、InitialHappiness介於MinimumHappiness／MaximumHappiness（0～100）；InitialStones為非負創世錢財。HallCapacity／HousingCapacity／HallCapacityPerLevel是居民容量，前者不得小於初始人口，後兩者為正整數。
- EmployeeLimit為每棟員工上限正整數；DailyWage為每員每遊戲日錢財、DailyOutputPerEmployee為每員每遊戲日資源份數，皆正整數且拒絕乘法上溢。每日由共用時間設定TicksPerDay決定，不複製30的有效來源。歷史存檔按配置滿一日結算、改配置重新計期；2026-10-23新聚落改為下述固定每日結算。無錢付薪當期停工。
- Outputs只對應Farm→food／Forestry→wood／Mine→mineral。Levels記錄升級目標Level、RequiredPopulation、Stones、Wood，成本非負，目標等級不重複。Prices記錄商鋪每份Buy收購價、Sell販售價，須為正且Sell大於Buy。報價固定，不啟用未確認的動態調價。
- MaterialInfluence為每份實際捐材點數、BuildingInfluence為每棟建造點數，皆非負。MaterialInfluence已接木材／礦物援助；捐錢財不給點。BuildingInfluence=10已接入完成建造的影響力收據；同一建造不再重複給捐材點。
- `settlements/demo.json`保存SiteId及Forest／Mountain測試位置，須不同且存在、不覆蓋其他據點入口；只覆寫聚落新情境的地形，不更改既有六角情境。
- `settlements/items.json`保存糧食／木材／礦物品項，加入共用Items目錄，初始未發放免費物資。

生效方式：建立「聚落營運測試」或在該模式開新存檔時讀入，驗證後存入世界快照；讀舊檔不重讀、不遷移。初始員工均未僱用、員工可用數暫等於抽象居民人口；幸福變化、人口成長、維護費、製造與影響力用途均未接入。詳細操作與驗收見 `document/驗收/系統/聚落營運_實作與驗收.md`。
### 聚落組織出資建造（2026-10-22確認並接入）

`settlements/construction.json`：Kind必須完整且不重複地列出Housing／Farm／Forestry／Mine／Shop；Stones（錢財／棟）、Wood（木材份／棟）均正整數，目前各20／10。立即完成不另設工期，沿用共用世界行動AP。每棟影響力取runtime.json的BuildingInfluence，不在建造檔複製點數；民居增加容量取HousingCapacity。

新聚落情境建立時讀入WorldState.SettlementConstructionRules；舊聚落存檔未保存該欄時不自動啟用，需開新情境。讀檔使用當時成本快照，改JSON後須新建世界才生效。ActionIntent攜帶獨立建造位置，核心驗證聚落領地、地形與管理／出資權限；錢財木材由出資組織帳戶轉至consumed，建築放入聚落Buildings，資源及營運費用仍走聚落帳戶。鐵匠鋪、藥局及大廳不在此新建清單，未藉建造啟用製造或維護費。
### 聚落所有權、據點、建築升級與稅務（2026-10-23已接入）

本節取代前述2026-10-22「新建築歸聚落／所有設施需僱員」的現行描述；舊存檔保留原模式。

- `settlements/organization-sites.json`：Status=Enabled；InitialLevel=1；ConstructionStones／Wood與UpgradeStones／Wood為每棟／每次升級成本，均正整數，現在20／10。Sites只允許Branch／Headquarters，各基礎容量3，每級增量1／2；公式BaseBuildingCapacity＋(Level－InitialLevel)×BuildingsPerLevel。每組織每聚落一座，不計據點及初始建築。重複Kind、非法等級、負配額或非正增量拒絕。
- `settlements/operations.json`：InitialBuildingLevel正整數1，EmployeesPerLevel正整數5（每升級新增員工上限），UpgradeStones／Wood正整數20／10。1級員工上限沿runtime.json的EmployeeLimit，不複製5。升級目前限Farm／Forestry／Mine，由建築主人付費。
- `settlements/taxes.json`：ProductionRate為0～1的小數稅率，2026-10-23依使用者更新為0.3（30%）；僅新建情境載入，已保存世界保留原稅率快照。僅組織資源生產課實物稅；公有不向自己課稅。每棟小數餘額保留到下期並存檔，無交易稅設定。不存在用未定稅率當生效值的情況。
- 生產基準及工資仍只取runtime.json的DailyOutputPerEmployee／DailyWage；有效人數為公有建築上限或組織建築實際僱員，產量不再乘等級。公有工資為0、不占實際居民僱員，組織由其帳戶付薪。建築定義RequiresEmployees在新模式表示營業設施，公有自動營運不另僱人，組織仍實際僱人。

新建「聚落營運測試」載入並驗證以上規則，再存入WorldState設定快照；缺少規則的舊檔不自動啟用、不重新指派所有權。升級／建造／產出與稅額皆有收據及帳本驗證。錯誤拒絕會指出operations.json、taxes.json或organization-sites.json與欄位類別。詳見`document/驗收/系統/聚落組織據點與建築營運_實作與驗收.md`。
## 貨幣分類（2026-10-23）

`items/currencies.json` 保存兩種分類：Money＝錢財，Enabled=true、ResourceId=spirit-stone；SpiritStone＝新版靈石，Enabled=false、ResourceId=null，僅保存待確認分類，尚未生效。Kind須完整且唯一、Name不可空白；Money須對應items/catalog.json的既有貨幣項目，名稱必須一致；新版靈石目前禁止設為啟用或分配資源ID。沒有新增價值、匯率或數量設定。

現行所有價格、工資、成本、初始資金與報酬的單位均改為錢財，數字維持不變。spirit-stone、Stones、InitialStones、StoneDelta等為相容舊檔保留的技術名稱，現在皆指錢財，不代表新版靈石。catalog.json的Name為物品顯示名稱，必須與分類名稱相符，載入時不一致會拒絕。

新建情境讀入並保存WorldState.Currencies設定快照；修改JSON需新建世界，讀檔不讀目前config。舊檔只將歷史spirit-stone項目的顯示名稱「靈石」改為「錢財」，不轉換數量、不改帳本及價格，也不補入新貨幣規則。歷史文件與驗收紀錄中的舊「靈石」均按現行錢財解讀。
## 怪物掉落與獸皮（2026-10-23，已接入）

`combat/dungeon.json` 的 `Loot` 保存掉落品項與數量，建立副本情境及其衍生新世界時讀入 `WorldState.Dungeon.Loot`，隨存檔保存；修改後需新建情境，目前運行世界及既有存檔不會重讀JSON。

| 欄位 | 用途與目前值 |
| --- | --- |
| Loot.Wolf | 狼必掉獸皮，ResourceId=beast-hide，MinimumQuantity=1、MaximumQuantity=1 |
| Loot.BanditMoney | 山匪的錢財掉落，ResourceId=spirit-stone，數量1～5；機率沿用BanditStoneChance=0.8 |
| Loot.BanditRecovery | 山匪恢復品，ResourceId=$recovery，數量1～1；機率沿用BanditPillChance=0.1 |

ResourceId須為當前世界已登記物品ID，或特殊符號`$recovery`（依世界模式解析成藥膏ointment／歷史丹藥pill）；不能填物品中文名稱。兩個山匪掉落欄位解析後不得同種物品，避免重複發放。更換品項沿用該欄位的機率，不自動新增任務或市場需求。

MinimumQuantity／MaximumQuantity單位為物品份數，均為正整數、最大值不可小於最小值；隨機區間的最大值減最小值須小於UInt32.MaxValue，超出拒絕載入。相同上下限為固定數量。各Chance為0～1有限數，非法值回報combat/dungeon.json與欄位。狼掉落固定保證取得，山匪兩項各自獨立抽取，沿用既有規則。

單人戰利品與組隊分配共用此掉落表，不再將非錢財一律截為1份；錢財仍受`combat/combat.json`的MaximumLootStones（目前25／場）限制。背包容量不足仍依原規則不領取該批戰利品。AI估算採設定平均數量與已知價格，不把期望值當實際掉落。

`items/catalog.json`已將beast-hide顯示名稱改為「獸皮」；任務、收購、鍛造配方、材料報價與庫存沿用同一ID和原數值。舊存檔載入只將歷史物品名「狼皮」改為「獸皮」，不改帳本／配方／數量；無Loot快照的舊世界沿用專供相容的原掉落規則，不套用新JSON。歷史文件、事件與驗收紀錄保留原文。
## 聚落固定日結算、居民消費與升級保留（2026-10-23，已接入）

`settlements/operations.json`新增FixedDailySettlement=true，新聚落在世界Tick為TicksPerDay整數倍（目前30、60、90…）統一結算；TicksPerDay僅取time/calendar.json，不複製數字。先計算當日生產／工資／生產稅，再處理聚落公有庫存的居民消費。按結算時在營運的建築等級及員工數計算完整當日產量與工資，未另設按小時比例；升級或調整人數不再重啟日界時間。商鋪不自動產生固定利潤，鐵匠鋪／藥局製造仍未啟用。

`settlements/daily-economy.json`保存Consumption兩項：food及wood，各自UnitsPerResident=1（份／居民／日）、MoneyPerUnit=1（錢財／份）。兩數為正整數，須保證int.MaxValue人口的消耗及所得錢財不溢出long。ResourceId不可重複，必須完整列出food及wood；無效值拒絕載入並指出設定檔欄位。

每日每項消耗＝min（人口×UnitsPerResident，max（實際庫存－下一級升級保留量，0））；所得錢財＝實際消耗×MoneyPerUnit。糧食、木材獨立結算，缺任一項不影響另一項；不足只消耗可用數量，不透支，不新增飢荒、人口死亡或幸福懲罰。

下一級升級保留量直接讀runtime.json的Levels：現行1級保留100錢財＋20木材，2級保留300錢財＋50木材，已達最高級保留0。人口尚未達標也先保留，不另設重複成本。公有商鋪交易與公有建築升級只能動用保留外資產；聚落升級本身可花保留款與材料，仍需人口達標並手動操作，升級後改保留再下一級需求。組織建築與組織庫存不參與公有居民消耗。

居民消耗是使用者確認的物資換錢規則：物資記入consumed，錢財由明確增發來源$settlement-residents入帳，並保存每格物資消耗／錢財收入收據；沒有從居民已領工資帳戶扣款。帳本驗證檢查實際消耗前庫存、保留量、人口上限、收益、日界及重複付款。

新情境讀入WorldState.SettlementDailyEconomy並保存規則與收據，修改設定需新建情境。舊存檔缺少這些欄位時不啟用居民消耗；缺少FixedDailySettlement時保留原相對週期。UI顯示固定下次結算日、升級保留、可動用庫存與居民消費收支。初始人口20但農田／林場各日產10份，糧食不足20時只消耗當日10份，木材先累積20保留量；這次沒有擅自調整初始產量。
## 農田與林場產量調整（2026-10-23）

`settlements/runtime.json`新增DailyOutputOverrides：Farm=5、Forestry=5，單位是每位有效員工／每日產出份數。礦場沒有覆寫，仍沿用DailyOutputPerEmployee=2。覆寫鍵僅可為Outputs中已有的生產建築，值須為正整數且最大員工數乘積不溢出long；非法值指出DailyOutputOverrides欄位。公有建築視為滿員，初始5人上限即農田25糧食／日、林場25木材／日；組織建築依實際員工數及原稅制計算。

新世界保存此設定快照，修改後需新建情境；舊存檔缺少DailyOutputOverrides時保留當時的DailyOutputPerEmployee，不套用目前JSON。這項產量調整已接入並通過專項驗證。

使用者後續已確認消耗區間採盡量消耗、滿100增1人口，現已接入下述人口成長規則；先前待確認紀錄保留在進度表歷史中。
## 消耗區間與人口增長（2026-10-23，已接入，取代先前固定上限）

`settlements/daily-economy.json`的Consumption仍有food／wood兩項。UnitsPerResident=1現在是最低需求（份／人口／日）；新增MaximumUnitsPerResident=2作每日消耗上限，MoneyPerUnit=1仍為錢財／實際消耗份數。每日消耗採min（人口×MaximumUnitsPerResident，扣除下級升級保留後的可用庫存），不是隨機，不強制達到最低需求。每項各自結算收入，完整組數取糧食／木材實際消耗較小者；未配對的單項物資也依原兌換規則給錢，但不算完整組數。最高值須不小於最低值，均為正整數；驗證人口×上限及收入不溢出long。未保存MaximumUnitsPerResident的舊快照仍以UnitsPerResident為固定上限。

同檔PopulationGrowth參數如下，建立新世界時保存快照：

| 欄位 | 目前值 | 單位與驗證 |
| --- | --- | --- |
| InitialValue | 0 | 初始增長點，須介於MinimumValue與Threshold之間，未滿門檻 |
| MinimumValue | 0 | 增長值下限，非負且小於Threshold |
| Threshold | 100 | 每次增加人口消耗的點數，正整數 |
| PointsPerGroup | 1 | 每多／少一完整組增減點數，正整數且驗證最大每日變化不溢出 |
| PopulationPerThreshold | 1 | 每次達門檻增加的居民數，正整數 |

兩種物資的UnitsPerResident必須相同，避免完整組最低需求不一致。每日增減＝（min（實際糧食消耗，實際木材消耗）－人口×最低需求）×PointsPerGroup。計算後不低於MinimumValue，然後每滿Threshold增加PopulationPerThreshold人口並扣對應點數；同日可結算多次門檻，超出保留。住房滿額時不增加人口、不扣無法兌換的點數；容量增加後，在下次日結算重新檢查。沒有新增人口減少或自動聚落／建築升級。新增居民依既有抽象人口模型一併增加可工作居民數。

20人口的例子：實際消耗21糧食＋21木材，增長+1；各有41份可用時最多各消耗40，增長+20並保留多餘庫存；兩者均消耗0時增長−20，但最低0；40糧食＋19木材只有19完整組，增長−1。

狀態保存在SettlementState.GrowthProgress，日結算收據保存於WorldState.SettlementPopulationGrowth，並驗證物資消耗、門檻、人口與成長點歷史連續性及重複結算。讀檔不讀現在config；舊快照未保存PopulationGrowth時不啟用人口增長。改JSON須新建情境，介面顯示消耗區間、增長值／門檻與每日變化。
## 國家功能移除（2026-10-23）

organizations/hex-world.json已移除青雲國，map/layout.json移除其國家管轄範圍及StateLayer欄位，scenes/sites.json移除國家治所。現行只有宗門／幫派／山寨三種組織與單層排他領地，搭配村莊／城鎮／城市，共六種獨立場景。國家場景StateSite.tscn已刪除，不再接受State類型或StateLayer設定。其他組織及聚落數值保持原設定。

非國家類型的序列化整數ID維持不變，舊國家編號0不重用。含國家組織／治所／非空StateId的舊存檔會明確拒絕載入，原檔不更動；無國家的舊存檔可繼續讀取，舊StateId=null欄位忽略。沒有進行資產自動刪除或隱藏轉移。

## 村內NPC組織觀察情境（2026-10-23）

`settlements/resident-organization.json`僅由「村內組織測試」情境讀取，原聚落營運情境不載入。Organization保存柳溪幫ID／名稱／Gang類型及NPC首領ID；LeaderTemplateId=npc:12沿用既有普通角色能力，LeaderName為顯示名稱，新增一名NPC，不更動玩家控制角色或原六種專職。SettlementId指定柳溪村，SceneTemplateId沿用既有幫派畫面資源，建立村內獨立入口；InitialSiteKind=Headquarters沿用organization-sites.json的初始等級與建築配額。

InitialStock為開局一次性有限物資，spirit-stone=1000（現行錢財）、wood=100份，已由使用者確認；僅允許這兩種資源，須足以支付現有總舵建造費。建立初始總舵按共用規則扣20錢財／10木材，因此剩980錢財／90木材，不無限補貨。沒有額外配發首領個人資金，也不複製角色範本持有物品。

初始總舵另存InitialPlacement創世收據，僅允許已保存此觀察情境設定的指定組織／聚落／總舵類型在Tick0使用，仍核對資金與材料扣款；一般執行中的建造仍走原資格及付款驗證，不因NPC身份放寬。此筆初始建造不算自主發展。

設定讀入WorldState.SettlementOrganizationDemo，隨世界快照保存；改JSON需新建該觀察情境。舊存檔與普通聚落不自動加入此組織。新開存檔會重建此專用情境。無效首領範本、組織ID、聚落／場景範本、類型或不夠支付的初始資源會拒絕載入並指出resident-organization.json欄位。

UI情境按鈕為「村內組織測試」，命令列入口--village-organization-demo。聚落管理的建造與援助頁顯示各組織總舵等級、配額、資金、木材及成員數，可由世界地塊進入柳溪幫場景；角色紀錄可選柳溪幫主觀察。沒有新增自主建造／總舵升級／招工策略，現有社交AI如有招募結果則依實測報告記錄，不能將開局配發當成AI自主成長。
## 組織自動發展（村內組織測試）

`settlements/organization-development.json` 僅於新建「村內組織測試」由 `SettlementOrganizationScenario` 載入，保存在 `WorldState.OrganizationDevelopment`。讀檔沿用快照；舊檔缺少快照時不啟用，普通聚落情境不啟用。以下均為2026-10-23使用者確認、已接入的首版測試規則。

| 欄位 | 用途／單位 | 合法範圍 |
| --- | --- | --- |
| BuildOrder | 各建一座的生產建築順序 | 非空、不重複、必須是已啟用且可建造的資源建築 |
| TargetBuildingLevel | 生產建築目標等級 | 整數，不低於初始建築等級 |
| MaximumSiteLevel | 配額不足時總舵升級上限；不是必須升到的目標 | 整數，不低於初始總舵等級 |
| ReserveMoney／ReserveWood | 自主建造、升級支出後最低保留錢財／木材 | 非負整數；不改寫既有每日工資規則 |
| AutoStaff | 優先依順序補聘可用居民至員工上限 | 布林；須足以保留錢財並支付該棟一日工資 |

建造、升級費用及員工上限仍分別讀取 `construction.json`、`organization-sites.json`、`operations.json` 與 `runtime.json`，不另複製。首領只管理自身測試組織所在聚落；返回聚落後透過共用指令執行，不能遠端施工。沒有自動買賣、補款或跨組織操控。

## 常駐額外市場（已接入，2026-10-23確認）

`economy/external-market.json` 僅在新建「村內組織測試」載入；世界快照為 `ExternalMarket.Rules`，舊存檔缺少此欄位時保留無市場模式。`SettlementId` 必須為該世界既有聚落；`PurchaseMultiplier` 是市場收購倍率（0～1、不含端點，確認0.8）；`SaleMultiplier` 為市場販售倍率（確認2）；`ActionPoints` 為每筆交易AP／Tick（1～30，沿用交易測試成本1）；`OrganizationAutoTrade` 控制柳溪幫自主交易。無資金／庫存上限為此測試市場特性，不代表玩家或組織有無限財產。

基準價不重複寫入另一份有效設定：材料沿用 `life/service-prices.json.MaterialPrices`；糧食、木材、礦物沿用 `settlements/runtime.json.Prices[].Buy`；其餘成品按 `life/recipes.json` 原料數量×材料基準價，加 `service-prices.json.LaborFees`。新建時解析結果存入 `ExternalMarket.Rules.BasePrices`，讀檔不重新套目前config。藥膏已有基準12，優先於配方估價；止血散17、鐵劍20、皮甲23為目前解析結果。所有價格單位為錢財。

玩家購買總價＝數量×基準價×販售倍率；出售總價＝向下取整（數量×基準價×收購倍率）。總價不足1不成交，並檢查數量、錢財、庫存及整數溢位。貨幣／貢獻點與禁用丹藥不列商品。裝備購買每次單件普通品質，販售獨立裝備依其種類基準價，不新增品質溢價；裝備須先卸下。

組織只由首領在市場所在聚落交易；保留木材＝原發展策略保留量＋既定建造與升級尚需木材，避免剛賣就買回。出售超過保留需求的物資，沒有可出售物資時，才用保留錢財外資金補建材。仍消耗AP／Tick，交易完成時重新檢查。玩家只能操作本人或本人擔任首領的組織帳戶。

## 聚落人口投入與組織人力（2026-10-23確認，已接入）

新建聚落情境載入以下設定並保存世界快照；新建村內組織測試再啟用柳溪幫自主目標。讀檔不查詢目前config，缺少對應快照的舊檔不自動啟用。新建聚落沿已確認藥物模式初始化生活物資及規則，招攬初始物資不含丹藥。組織招攬先檢查首領權限、所在地、據點、資金與容量，玩家與NPC共用規則。

| 設定路徑／欄位 | 用途與單位 | 合法範圍／目前確認值 |
| --- | --- | --- |
| `settlements/taxes.json.ProductionRate` | 組織資源生產實物稅率 | 0～1；目前0.3，歷史10%快照保留 |
| `settlements/population-investment.json.GroupsPerAttempt` | 每筆人口投入組數 | 正整數；10 |
| `ResourcesPerGroup` | 每組實際消耗的物資 | 正整數，目前food1／wood1；須有此兩種資源 |
| `SuccessProbability` | 每次投入獨立增加人口的機率 | 0～1；0.1，使用可存讀亂數狀態 |
| `PopulationPerSuccess`／`ActionPoints` | 成功增加居民／每筆AP與Tick | 正整數／1～30；目前各1 |
| `organizations/labor.json.RecruitmentCost` | 每名抽象雜役招攬錢財 | 正整數；100 |
| `DailySalary` | 每名雜役每日錢財，含未派工者 | 正整數；5 |
| `DormitoryBaseCapacity`／`DormitoryCapacityPerLevel` | 1級雜役宿舍容量及每升1級增加容量 | 正整數；20／10 |
| `BaseMemberCapacity`／`SeniorDormitoryCapacityPerLevel` | 每組織基礎成員上限及每級高級宿舍增加上限 | 正整數；10／5；含首領 |
| `ActionPoints` | 招攬／派工每筆AP與Tick | 1～30；1 |
| `organizations/recruitment.json.MemberTemplateId` | 固定普通成員屬性來源 | `characters/autonomous.json`的既有普通角色ID；npc:03，存入快照，並非複製執行中的角色 |
| `MemberName` | 新成員固定名稱前綴 | 非空；後接順序號，未啟用隨機姓名 |
| `MemberCost` | 組織實際轉給新成員的招募費 | 正整數；1000 |
| `MoneyMinimum`／`MoneyMaximum` | 額外初始錢財均勻抽取範圍（含端點） | 正整數最小值≤最大值；1～100，不是從組織免費再扣一次 |
| `Supplies` | 額外初始物資各自均勻抽取範圍 | 已知非貨幣物品，0≤Minimum≤Maximum；藥草0～5、藥膏0～2、獸皮0～3 |
| `organizations/labor-autonomy.json.TargetLaborers`／`TargetMembers` | 柳溪幫自主目標 | 非負／正整數；雜役5、成員總數3（含首領） |
| `SalaryReserveDays` | 招攬後至少保留的雜役薪資日數 | 正整數；10，另加既有100錢財保留量，木材仍保留20 |
| `DormitoryTargetLevel` | 自主建立兩類宿舍之目標等級 | 不低於初始建築等級；1 |

兩種宿舍新增在 `settlements/buildings.json` 與 `construction.json`，同樣占組織據點建築配額；各新建20錢財＋10木材，升級沿用 `operations.json` 的20錢財＋10木材。不複製升級成本；不增加聚落人口住房。每座雜役宿舍容量＝20＋（等級－初始等級）×10；組織成員容量＝10＋所有高級宿舍等級×5，主建築升級不額外加成。

抽象雜役不進具名NPC名冊或聚落人口，生產建築中「居民僱員＋派駐雜役」不得超過原員工上限。居民照原工資、雜役另在每日組織薪資帳領取5，不重複按居民工資扣款；缺錢無法支付整批雜役薪資則該日雜役停工、不負債、不擅自解僱。宿舍及招攬均沒有無限補款。

人口投入是實際消耗，成功或失敗都不退料；滿住房或材料不足則拒絕且不消耗。公有帳戶受原升級資源保留限制；組織供料依 `runtime.json.MaterialInfluence` 計每份材料影響力，目前每次20點，不另複製此數字。
# 功法方案數值（2026-10-24）

青雲拳法使用規格更新：UseStaminaCost=0、CooldownRounds=1；CooldownRounds為非負整數，單位戰鬥Round，不是世界Tick，null表示該技能冷卻尚未指定。模型／讀取驗證已支援，戰鬥招式尚未接入，所以冷卻尚未在戰鬥中生效。修練仍依TrainingRules扣1體力，不受本次使用成本變更影響；柳溪劍法保持原使用成本。

升層資格更新：`methods-proposal.json.UseCurrentAttributesForUpgrade=true`（布林，已確認且接入）使新功法世界依目前總屬性檢查升層，而非僅永久值。總值由CurrentAttributeCalculator統一合計基礎、永久成長、Character.CurrentAttributeModifiers各來源修正；攻擊／防禦加成不冒充力量／體質。舊世界快照缺少此欄位為false，保留舊判定，不自動改檔。入門開始修練資格未改。使用者已確認加成消失時重新計算可用層級，熟練不減；加成恢復且資格符合時重新取得對應可用層級，不記錄永久升層。未啟用功法被動。

`cultivation/method-test-npc.json`：新建功法情境額外NPC，TemplateActorId必須為該情境既有角色、ActorId不可重複、Name非空、InitialMoney為非負整數錢財（預設有限300）。範本沿用既有基礎屬性／體力／性格設定，職位改普通成員，初始技能熟練仍沿用method-scenario.json。其功法訓練目標保存於World.Methods.TrainingFocusActors，只篩選該NPC訓練候選，不新增經驗／體力優惠；休息及其他共用規則保持。設定已接入，只影響重新建立功法情境，不向舊檔補人或補款。

**後續接入更新（取代下文較早的僅保存狀態）**：`cultivation/methods-proposal.json`現由新建「功法修練測試」情境載入並保存在World.Methods快照；TrainingRules的Tick／AP／體力／技能熟練／三功經驗已生效，資格採永久基礎屬性＋永久成長、累計門檻與自動層級查詢已接入。心境／疲勞沿用共用設定。`cultivation/method-scenario.json`保存初始熟練（非負decimal）、玩家及各組織功法ID分配（必須存在於目錄）。只影響該新情境，原凡人情境／舊檔不自動啟用。Status為TrainingEnabled_EffectsPending：被動屬性、主動招式傷害／戰鬥熟練尚未接入，對應效果欄位仍僅保存規格，修改不會改變戰鬥。現有AI成長權重沿用mortal-actions.json，不新增隱藏功法偏好倍率。

`cultivation/methods-proposal.json`：**僅保存已確認規格，尚未生效**，已提供CultivationMethodConfiguration.Read明確讀取／驗證入口，尚未由情境呼叫，未接世界快照。層數／熟練需求為正整數，屬性加值與傷害加值非負，體力使用成本為非負整數；傷害倍率採倍率（1.2即120%），屬性係數為非負數。已確認技能獨立熟練、累計門檻100／200／300；青雲入門10／10，升2／3層20／20。柳溪劍法倍率1.1。TrainingRules保存每次1Tick／1AP／1體力／1基礎技能熟練及1基礎三功經驗，均為正值；倍率沿用既有共用設定。力大飛磚獨立修練。以上仍僅保存，尚未接入程式。詳見[功法方案](../document/方案/功法系統_技能標籤與熟練方案.md)。

# 目前主要測試情境（2026-10-25）

`testing/scenarios.json`已接入TestScenarioCatalog與Godot主要情境選單：DefaultId必須對應Scenarios中的ID；每筆Id只能為methods／settlement／battle且唯一，Name／Description不可空。這是情境選擇與顯示設定，不新增平衡參數或覆寫其他系統數值。啟動及重新建立時讀取，世界規則仍由既有各工廠載入並保存快照；歷史情境保留，新局不覆蓋存檔。詳見[功能總覽與情境](../document/操作/目前功能總覽與測試情境.md)。

# 獸皮資源ID（2026-10-27）

現行獸皮唯一ID為`beast-hide`，已同步物品目錄、掉落、配方、價格、任務、AI與招募配置；`wolf-hide`不再作現行ID。修改後重新建立情境載入；依使用者要求不處理舊存檔，不提供舊ID別名或自動轉換。較早保留wolf-hide的敘述為歷史，現以本規則為準；歷史實測JSON不改寫。

# 玩家行動驅動時間（2026-10-29）

`time/action-driven.json`已接目前兩個主要世界時間情境與新局重建，保存到World.Time.ActionDriven：IdleRetryTicks（正整數Tick，預設5）是無可行行動NPC的重試間隔；受傷／移動／新可見通知可提前喚醒。MaximumAdvanceSteps（正整數步數，預設10000）是單次玩家活動執行安全上限，超限還原活動前狀態。`time/action-costs.json.Wait`為等待AP／Tick成本（預設1、合法1～30），其餘行動仍讀原成本。新模式預設主角自主排程關閉，GUI可選開啟；非法指令不推時、查詢免費、合法活動完成後停下。舊檔缺少ActionDriven保留原模式，不自動遷移。詳見[操作與驗收](../document/驗收/系統/玩家行動驅動時間與NPC決策_實作與驗收.md)。

# 分鐘制AP（2026-10-29最新確認）

`time/action-driven.json`已接新主要情境：MinutesPerActionPoint=10（正整數分鐘，也是內部排程步長）、MinutesPerDay=1440（正整數分鐘，須整除步長）、RestActionPointsPerStep=1（正整數AP，合法1～30）、WaitActionPoints=0（AP，合法0～30）、WaitDurationTicks=1（正整數內部步數，現為10分鐘）。等待只經過時間，休息不扣AP並每10分鐘回1AP，其他活動每10分鐘扣1AP；上限及跨日補滿維持30。新情境由MinuteTimeProfile換算日長及日制週期後保存規則快照；修改設定須重建。舊快照缺欄位保持舊規則，無自動遷移。較早「等待扣AP／休息付AP」文字僅保留為歷史，最新規則以本段為準。

# 批次修練（2026-10-29）

`time/action-driven.json.TrainingBatchLimit=30`（正整數次數）已接入新模式屬性修練／打坐／功法修練，UI可選次數並預覽總時間與AP。開始扣總AP、每段套用當下疲勞／心境並結算體力與經驗；受襲或體力不足停止剩餘段數，AP不退。缺少設定的歷史快照維持單次。原單段成本仍各由cultivation設定供應，沒有另建批次收益值。詳見[操作與驗收](../document/驗收/系統/批次修練_操作與驗收.md)。

# R3事件決策（2026-10-31）

僅明確新建的R3測試模式接入。沒有新增玩法數值：閒置重試沿用`time/action-driven.json.IdleRetryTicks`（正整數相容步數，按世界分鐘步長換算秒），LOD模式沿用原區域間隔作重試下限；決策預算沿用世界Rules.DecisionBudget（正整數，每相容步長窗口），公開市場觀察有效期沿用Rules.MemoryTicks（正整數步數，按世界步長換算秒）。均從已載入設定快照讀取，不載入最新config覆寫舊檔。可信度1為直接觀察的來源分類，未新增可信度評分玩法。知識邊界目前只轉接本地公開市場，不代表所有AI來源已完成；見[實作範圍](../docs/驗收/R3/R3_事件決策與市場知識邊界.md)。

# R4內容識別（2026-10-31）

`content/manifest.json`已接明確新建的R4情境：SchemaVersion僅支援整數1，ContentVersion僅支援字串`r4-1`，無時間／貨幣單位，屬工程相容性標記而非玩法平衡值。非法／未知值拒絕，不作自動遷移。新局保存版本及全部config JSON原始位元組SHA-256，版本與雜湊合併才是完整內容識別；修改config須重建才生效，讀舊世界不載入目前config。沒有複製第二套遊戲設定或改任何已確認成本。格式7的JSON與SQLite保留同一快照；SQLite僅本機Windows系統provider已驗證。詳見[R4紀錄](../docs/驗收/R4/R4_內容版本與SQLite快照.md)。

# R5訂單簿核心檢查點（2026-10-31）

`economy/order-book.json`三組規則已由使用者確認，已接純C#的MarketOrders.EnableFresh，只有明確建立的R5新世界生效；目前尚無R5玩家介面／完整NPC驗收，未預設啟用於原情境。Priority僅支援PriceTime、ExecutionPrice僅支援RestingOrder、AllowSelfTrade僅支援false；ReferenceTradeWindow為正整數成交筆數（20），TransactionFeeRate目前僅支援0（尚無非零收費實作，不可填任意費率）。OperationMinutes為正整數分鐘（10），須整除世界AP時間單位；OperationActionPoints為正整數AP（1），須對應上述分鐘且不超過每日上限；DefaultExpiryDays為正整數日（1），從掛單生效時計算。Venues保存市場Id／RegionId／LocationId，首批為market／valley／town。

參考價的無成交基準共用原有服務材料價、聚落原料價及配方材料＋手工費來源，沒有第二份商品價格。世界保存規則快照，重建才載入變更；訂單資產使用權威帳本，不連接無限測試市場發行資產。R5外部格式8防止舊讀取器丟失訂單。內容標記現升為`r5-1`，讀取仍接受舊`r4-1`，前段R4的版本文字是當時紀錄；不改舊世界或自動遷移。

R5核心8/8專項通過，整階段仍測試中；R6候選地區數／尺寸未確認，尚未新增生效生成設定。

# R6a多地區Demo（2026-10-31最新確認）

`world/regions-demo.json`已接「R6a多地區測試」新局：Seed為UInt64非負整數（預設12345，可由UI指定）；Width／Height為每區格數（7／7），Regions有序列表目前3區（valley、greenland、sunset），ID唯一／無冒號，第一區須為valley以保留既有據點；HomeSiteOverrides為首區內座標，讓新7×7場景容納既有城鎮場景。數量由列表決定、不另存第二個Count。生成值已確認，不再待定。工程限制沿用六角驗證的高度／總寬128與總格數16384，並檢查據點容納與可達性。

地形種類／數量沿用`map/layout.json`範本，旅行沿用`map/movement.json`及世界AP快照；新區初始資產沿用原grove／market的設定範本，保存來源並記Genesis，沒有另寫隱藏產量或無限補貨。改config須重建；讀檔不讀目前config。`content/manifest.json`目前r6a-1，讀取仍接受r4-1／r5-1，低版區域存檔會明確拒絕。R6a已通過9/9專項、418/418回歸與6次UI退出；R6b未啟用。詳見[R6a紀錄](../docs/驗收/R6/R6a_多地區生成與跨區旅行.md)。

## R1生活秒事件補完（2026-10-31，已接入）

2026-11-01最新：`LifeEventScenario` 加入IndependentRecoveryEvents，入口「R1工作／旅行／恢復秒事件（重建）」、格式14，不處理舊格式相容／遷移。RestDueSeconds及MedicineEffect.NextAtSeconds為整數世界秒；每次恢復間隔由既有MinutesPerActionPoint換算SecondsPerStep，無新增平衡數值。體力／環境／生命回復沿 `characters/stamina.json`，AP沿 `time/action-driven.json`，藥效量／次數沿 `life/skills.json`，各合法範圍與世界設定快照不變。戰鬥輪末效果不改，戰後剩餘次數才改世界秒事件。已接入且驗收10/10、完整469/469、Godot exit0；下文格式12／13為歷史紀錄。

最新續作：`LifeEventScenario` 已同時啟用IndependentScheduledEvents，旅行、Scheduled與Deferred採用DueAtSeconds及既有config工期，不新增遊戲數值。入口「R1工作／旅行秒事件（重建）」、最新外部格式13；使用者指定不處理舊存檔相容／遷移，格式12不做轉換。專項9/9、完整459/459、Godot旅行退出0。下段格式12為前批歷史，當前請開新局。

新建 `LifeEventScenario` 明確啟用世界快照的 `Time.IndependentLifeEvents`，外部格式12。不是新增平衡設定；工期／AP仍沿用 `life/recipes.json`、`life/options.json` 及既有分鐘設定，材料試用庫存沿用 `life/test-stock.json`，各值的合法範圍不變。世界秒為整數，DueAtSeconds為唯一完成期限，DueTick為相容向上投影。只新情境啟用，舊檔不重讀config或自動轉換；專項7/7、Godot退出0，完整回歸450/450通過。見docs/驗收/R1/R1_生活工作秒事件_補完與驗收.md。

## R8 裝備修理（2026-10-31，已接入）

`items/repair.json` 僅由新建 `EquipmentRepairScenario` 啟用並保存設定快照；舊存檔不重新讀取本檔。玩家與NPC、自修與委託使用同一規則物件。使用者已確認30分鐘／3AP、恢復20、武器1鐵料、防具1獸皮、委託手工費5錢財、100%成功、中斷退材料費用且AP不退。格式11保存工作、鎖、事件及修理收據；內容版本r8-1，舊版本仍保留原模式。

| 參數 | 單位／合法值／用途 |
| --- | --- |
| DurationMinutes | 正整數分鐘，首版須10分鐘倍數；修理完成時間 |
| ActionPoints | 1～30整數，開始由發起者一次支付；不隨存讀重扣 |
| RestoredDurability | 正整數點；完成上限由既有 `items/durability.json` 的Maximum控制 |
| SuccessChance | 機率0～1，首版只接受已確認的1，不啟用失敗玩法 |
| ServiceFee | 正整數錢財，同地鍛造師完成才取得；自修不收 |
| WeaponMaterial／ArmorMaterial | 首版對應iron-material／beast-hide |
| MaterialQuantity | 正整數份，材料由物主提供並預留，完成才消耗 |
| DemoActors | 不重複且必須存在的角色ID；僅新建測試世界供有限材料與一件武器 |
| DemoMaterialQuantity | 正整數份，開局有限材料；不自動補貨 |
| DemoWearBattles | 非負整數次；測試歷史磨損fixture，非實際完成戰鬥數。示範值80是工程情境配置，非遊戲平衡定案 |

代修者全程忙碌；修理裝備以共用容量租約保留，不能穿戴／轉移／重複修理。遊戲參數不在UI另寫一份。非法值拒絕並指出檔名與欄位類別。專項10/10、完整443/443及Godot實際按鈕操作退出0；已完成本輪確認範圍。

## R6b 控制資格與R7量測（2026-10-31）

`characters/player-control.json` 僅套用新建R6b情境，初始角色ID須存在且不可重複。ScenarioOnly／PauseAndSelect、切換AP與分鐘均0、RequirePaused=true、AllowDuringCombat=false、ResetAutonomyOnSwitch=true 為本次已確認首版規則；非法組合拒絕載入。設定快照、資格及變更歷史隨格式10存檔保存，舊檔不覆寫。已接入核心及UI，聚焦驗收13/13，整體回歸待驗證；正式資格來源未實作。

`testing/r7-benchmark.json` 為工程量測設定，已接入Headless的 `--r7-benchmark 輸出資料夾 [NPC數]`，不改遊戲玩法或驗收門檻：

| 欄位 | 單位、合法值與用途 |
| --- | --- |
| NpcCounts | 不重複正整數陣列，最多20000；實際不得低於保留的情境NPC數；預設100／1000／5000 |
| TemplateActorId | 必須為情境中存在的角色；深複製角色資料及有限初始庫存，非無限補資金 |
| MinimumSteps／MaximumSteps | 正整數步數，最大不得小於最小；至少取樣與安全上限 |
| MaximumWallSeconds／SoakMaximumWallSeconds | 有限正數秒；各級及多年探針的牆鐘預算，步與步之間檢查，單步可能超出預算 |
| MaximumWorkingSetMiB | 正整數MiB，程序工作集安全限制，不代表容量門檻 |
| DecisionCoverage | (0,1]，至少做過決策的NPC比例；不是效能達標率 |
| ImportantStopSeconds | 正整數世界秒，插入一次重要事件驗證精確停止 |
| SoakNpcCount／SoakYears | 正整數，NPC至多20000；年長沿世界年曆，不硬編天數 |

每次輸出保存完整測試設定、種子、內容版本、硬體及實際推進範圍。工程預算為可調量測細節，未作遊戲平衡值。部分覆蓋、限時結束與不足多年必須明示未通過；Headless不產生畫面FPS證據。
# 礦山獨立驗收設定

`buildings/mine-test.json` 由 Acceptance 礦山案例載入。Cost 為組織靈石，須為正整數，測試值 100。Ticks 為相容模擬步，允許 1～100000，測試值 8。兩個測試值沿用藥園基準，正式礦山數值待確認。Service 為 `mine`，獨立情境用於施工與採掘。

`buildings/mine-test-stock.json` 的 InitialMineral 為礦物份數。最後一份礦藏的驗收固定為 1，情境建立時入區域資源帳戶，採掘沿用既有預留及結算。一般開局仍載入 `buildings/definitions.json`，正式礦山與逐礦場儲量待確認。

W3 獨立藥圃再生測試在世界快照指定同區的栽培格，沿用 `world/regeneration.json` 載入的再生量、容量及現行排程流程。測試為縮短時間覆寫快照週期。正式情境尚未配置栽培格。

`buildings/w8-construction-test.json` 僅由 W8 Acceptance 載入。Cost 為正整數靈石，測試值 100；Ticks 為 1～100000 模擬步，測試值 8。Materials 的鍵須為已載入的材料 ItemId，數量為正整數份，測試使用木材及礦物各一份。已接入使用 R2 預留的施工、消耗和取消。一般開局的建築配方維持原配置。

## W9 最終視窗驗收人口

`testing/w9-acceptance.json` 的 `RenderNpcCounts` 是 Headless 匯出視窗測試快照允許的人口數，單位 NPC，須是基準產生器支援的正整數。使用者指定 1,000、3,000、5,000。一般新局人口及 R7 原有量測設定沿用各自來源。


Demo 各區新居民初始戶使用 characters/playable-demo-population.json 的 TownHouseholds。每區每筆一戶，身分引用 playable-demo-roles.json 的 RoleId，Stock 以正整數列創世資產。候選藥師 15 錢、散修 6 藥草、鍛造師 2 鐵材、醫師 3 藥草及 12 錢（以一件藥膏的開局參考價校準）。醫師玩家已擔任其開局市鎮的醫席。僅於新局建立，讀檔沿用原有居民及帳本。

調整01-20261213 S02 使用 characters/playable-demo-attributes.json。每系 13 項，BaseValue 為起始點數，各 PerLevel 為每級根基點數，非負。候選基值為 0／10／100，主根基係數 1，其他係數 0，指定 LegacyAttribute 時沿用原起始與同項成長。正常可玩 Demo 新局保存規則快照，舊世界缺欄時繼續使用既有屬性。此輪接入屬性查詢及 UI，後續資源上限與戰鬥公式待校準。

調整01-20261213 S02 的 characters/playable-demo-mindset.json 是可玩 Demo 候選快照，沿用 0–100。完成工作及屬性修練扣 1，休息每恢復段加 2，新局 `MeditationRecovery` 每完成一段打坐加 2，均以 `RestTarget` 50 為恢復上限。設定為每段的正整數心境點數 1–100，缺欄的舊 Demo 快照仍使用原 `TrainingCost`。從門檻以上降到低於 10 時發出一次臨界事件，具體崩潰行為等待確認期間使用 0.7 候選倍率。其他舊情境維持其既有公式。

調整01-20261213 S03 的 cultivation/playable-demo-life.json 只載入可玩新局，年齡與壽元單位為遊戲年。初始年齡 18–30、嘗試 2 AP、最低氣血 50、候選失敗扣氣血 10。候選基本成功率 25%，每根基等級增加 0.5 個百分點，最高 95%。固定 50–100／200 年依批次，當前真元使用候選的炁系容量。規則與隨機化結果保存於既有世界快照，舊檔缺欄時沿用原玩法。

調整01-20261213 S04：world/playable-demo-frontier.json 的 Rivers.CrossingStamina 為每次實際渡河額外體力，候選 1，允許 0–100。橋梁免額外體力，舊快照缺欄延用原規則。

調整01-20261213 S07 的 world/playable-demo-wildlife.json 為可玩新局危險度候選，保存於六角世界。基值、巢穴強度為 0–100 量級，每格減低 10、封閉後鄰格每世界日降低 5。舊檔未配置時不顯示候選。無新怪物或資源生成規則。

`economy/playable-demo-surplus-bid-ratio.json` 是正常可玩 Demo 的職人自有餘料最低買單價／區域成交參考價，候選值 1.0、單位為倍率、有效範圍大於 0 至 10。新局保存於訂單簿設定，讀檔以快照優先，舊檔缺值時使用原存錢規則。只在本地實際出價且保留一批配方投入時接線。

`characters/playable-demo-attributes.json` 的 `InnateComprehension` 為布林規則，Demo 新局為 true，讀檔使用規則快照；缺值相容舊版為 false。啟用時悟性讀取角色起始欄位，炁功升級從既有加權表略過此項，保留舊快照的權重與已持有資料。

`world/playable-demo-frontier.json` 的可選 `NorthCoast` 管理 Demo 初始地圖北側後續探索。`LandRows` 及 `VariationRows` 單位為六角列數，候選為 12 與 3。前者至少 1、後者至少 0，合計小於 `ChunkSize`。新局快照優先，舊檔缺值保持原地貌生成。已接 `RegionalFrontierGeneration`。

`combat/playable-demo-physical-defense.json` 為新 Demo 的物理防禦半傷常數 K，正整數 1 至 1,000，候選值 100。原始物理量乘以 K／（K＋有效防禦），向下取整，沿用現行傷害的 1 至 100 範圍。設定只用於新局並保存在 `CombatRules`，讀檔以快照優先，缺值保持原規則。戰棋、一般及撤遠、隊伍和 AI 估算共用 `CombatMath`。

`economy/playable-demo-market-survey-batches.json` 是 Demo 職人自主到場詢價最低餘料批數，單位為配方批，候選 2，允許 1 至 10。原先須附保留一批投入，體力與 AP 驗證沿用正常旅行。再訪冷卻沿用訂單簿到期日數；到場才可觀察實價。新局快照保存，缺欄位的舊局保留只用有效親見訂單資訊的規則。

`cultivation/playable-demo-experience-curve.json` 是正常 Demo 新局的候選曲線名稱，取自 `cultivation/playable-demo-experience-candidates.json` 的唯一名稱。現選 A（基數 100、每級 1.3 倍、跨重額外 2 倍），B 留作平衡比較。分數序列向上取整，選中參數保存於 `MortalTrainingRules`，缺值的原快照保留每重規則。長期平衡仍需較新世界重驗。

`life/playable-demo-refine-iron.json` 為 Demo 鎮內鐵材配方。每批投入 1 礦料、產出 1 鐵材、耗時 3 Tick，原有製作技能、位置及材料門檻生效，NPC 保留 2 鐵材目標庫存。配方隨新局保存，缺少配方的舊檔沿用原規則。

`life/playable-demo-exceptional-ointment.json` 是調整02 D07、D31 極品藥物候選，獨立品項、配方及存檔資料。新 Demo 鎮內耗 5 藥草、3 Tick、製藥 Lv.1，產出 1 份；非戰鬥可回復 80 氣血並受上限限制。製藥門檻可配置 1～1000，恢復量 1～100。依既有工作取得經驗，舊檔缺欄保留原配方與藥效。

`world/playable-demo-frontier.json` 的可選 `Biomes` 提供調整02 候選雨林、沙漠及沼澤。森林、荒地、小湖各為0～100百分比，總和最多100。五元素各0～100且合計100，供地貌資料查詢。小湖只在區塊內部生成。由存檔 Seed、生成版本和區塊座標選擇，舊檔缺欄沿原共同地形比例。

`settlements/playable-demo-farm-water.json` 為正常 Demo 農田的缺水／普通／充足乘數。候選 0.75／1.00／1.25 為產量比例，需依序非遞減且大於 0、最多 2。新存檔規則快照優先，缺欄位維持原產量。結算依當時地塊淡水分級，記入歷史收據供驗證。

`world/playable-demo-wild-hunting.json` 是 Demo 新局野地小型獵物候選。平地 40、荒地 12、森林 +25、淡水 +8，最後限制 0–100。成功探獵降低 20、落空降低 5、每世界日回復 8。前兩個基值、回復及扣減各 1–100，兩種加成 0–100，落空扣減不高於成功。固定 AP 與體力沿用共用執行規則。快照優先，舊檔無欄位時不開啟該候選。

`settlements/playable-demo-population-water.json` 為正常 Demo 聚落日結正成長的淡水倍率。候選缺水 0.75、普通 1.00、充足 1.25，正值遞增且最多 2。既有生活消耗流程先結算，正盈餘依地點淡水向下取整；缺額維持原扣分。新局規則隨快照保存，舊檔缺值沿用原規則。

`world/playable-demo-frontier.json` 的 `Rivers.MountainHeadwaters` 設定最大山源數，候選 12，單位為山源地格數，可選 1–64。新局以固定湖海及下降的代理地勢產生固定河道，保存入快照，舊檔缺值繼續採用 Spacing 河帶規則。CrossingTicks、CrossingStamina、橋及淡水效果仍用共用入口。

`settlements/playable-demo-mines.json` 保存正常 Demo 礦藏原料與開局用工候選。`OrePerDeposit` 為每礦上限 120 單位，可為 1–1000000。`InitialWorkers` 為主鎮初始礦工和該礦班額 1，須在聚落僱用上限內並保留既有農林及商店人力。市場礦料開局參考價沿用 settlements/runtime.json 店家賣價，成交後由市場機制更新。新局讀取快照；舊檔缺設定保留原礦及交易可用品項。

`world/playable-demo-travel-load.json` 是 Demo 旅行負重候選。`MaximumWeight` 上限 240，`BurdenWeight` 重載線 120，重載每格增加 1 Tick／AP 與 1 體力。列出的食物、木材、礦物、鐵材、藥材、獸皮分別是 1、2、4、3、1、2 重量單位，未列品項不計。新局保存規則及出發時負擔，舊檔缺值沿原旅程。

`world/playable-demo-wild-hunting.json` 新增可選 `HideYield`，Demo 候選 1 份，可設 1–3。平原與森林地表成功狩獵才發放獸皮，荒漠仍只供食物。NPC 依親見有效買單、可見鄰格及原有行動資源決策。舊檔無欄位沿用原食物收據。

`world/playable-demo-travel-rations.json` 是 Demo 逐步口糧規則，快照優先於後續設定更改。每 `StepsPerRation` 12 格消耗 `food` 一件，合法 1–100 格。缺糧 `HungryStamina` 2（1–20）、`HungryMindset` 2（1–100）、`HungryHealth` 1（1–20）。各角色走格進度跨命令保存，預覽與執行共用計數。舊檔缺此設定沿用原旅行。

`world/playable-demo-wildlife.json` 的 `HuntEncounter` 僅供 Demo 狩獵失手後的野狼。`MinimumDanger` 50（1–99），超過門檻按當地危險線性增加至 `MaximumChancePercent` 20（1–100）。狼的健康 30（1–100）、攻擊 4、防禦 1（皆 0–1000）。現有可選規則快照優先，舊檔無欄位沿原狩獵。

`combat/playable-demo-channels.json` 提供靈魂與術法各自的防禦曲線尺度 100（1–1000），`SpiritCost` 和 `TrueQiCost` 均為 8（1–1000）。既有 39 屬性提供神元、真炁、神障與炁障，候選只在新 Demo 戰棋生效並保存於設定快照，舊檔缺值沿既有普攻。

`combat/playable-demo-channels.json` 的 `AutomaticReserveCasts` 只影響自主戰棋出手，範圍 0–10，Demo 預設保留最後 1 次。相容快照缺欄位時沿用 1，手動以實際可用值驗證。

`world/playable-demo-wildlife.json` 的 `HuntEncounter.DefeatedWolfDangerReduction` 新局候選 8（0–100），僅在該格真實狼群已清除時生效。舊快照缺欄位等同 0，遵守原危險值。

`settlements/playable-demo-maintenance.json` 候選間隔 30 日（1–120），當日實際營運設施耗損 5（1–100）、修繕 10（1–100）、最低營運耐久 60（1–100）。每次支付 2 木材、3 錢財並使用一個實有閒置居民班次。生產在日結完成前檢查，低耐久修復當日維持停工，次日才恢復。舊存檔缺設定沿原設施。

`world/playable-demo-forage.json` 提供森林每格每日 2 份（1–10），淡水充沛加 1 份（0–10），採集耗 1 AP（1–10）及同類活動體力。每日依共用日曆重置可採量，保留已採收據；舊檔無配置沿原旅行與狩獵。

`combat/playable-demo-channels.json` 的 `Hit` 為 Demo 候選。基礎命中 100%（1–100），最低 10%（0–基礎），各系精度減感知每點 2 個百分點（1–20）。真實施展落空仍支付代價。舊快照無欄位時沿既有必中。

`combat/playable-demo-channels.json` 的 `Critical` 為 Demo 候選，會心機率 10%（0–100），傷害 150%（101–300），命中後才擲骰，增幅再經對應防禦與護盾。舊快照缺欄位時沿原傷害。

`world/playable-demo-wild-hunting.json` 的 `MarketMinimumAbundance` 新 Demo 候選 30（1–100），只影響持有親見獸皮買單的商業狩獵者，於獵場看到低豐富度後折返。舊快照無欄位時最低為原 1。

`combat/playable-demo-channels.json` 的 `Penetration` 候選分為物理、靈魂、術法，各預設 10%（0–100），只取對應防禦百分比，整數向下取整並沿原護盾。舊快照缺欄位等同 0%。

`combat/playable-demo-channels.json` 的 `Control` 使用靈魂控制減對手靈魂抗性，差值至少 5（1–100），下一輪只跳過移動及攻擊，受控後短抗 1 輪（1–10）。未配置之舊快照沿原戰棋。

`characters/playable-demo-attributes.json` 的 `RestRecoveryReference` 為 Demo 候選 10（1–100），有效回力及復元相對該值改變原恢復速率，正值最少 1、最高 100。未設定沿原恢復規則。

`characters/playable-demo-attributes.json` 的 `TrueQiRestMultiplier` 為 Demo 候選 0.2（0.01–1），以有效聚炁乘候選係數得到每次休息復原，限制在有效真元上限內。只有真元已開啟的角色適用，舊快照缺欄位沿既有規則。

`world/playable-demo-wildlife.json` 的 `HuntEncounter.TravelMaximumChancePercent` 是新 Demo 目的地遇狼候選，預設 4%（1–100）；同一地格危險門檻以上線性上升。舊快照缺欄位未啟用旅行觸發。

`economy/playable-demo-cross-region-surplus.json` 新 Demo 候選 120 ticks（1–1440）。本人在外區市集親見的實際買單可供跨區運貨，期限受當時原單剩餘時間與此上限共同限制。舊快照缺欄位時只沿原本地運輸。

`characters/playable-demo-attributes.json` 的 `PhysicalEffortReference` 為候選 10（1–100），既有一般活動基礎體力耗費依基準與有效耐力反比調整。正成本向上整數化並受既有體力上限限制，額外環境與負重成本照既有規則。未配置維持原成本。

`world/playable-demo-spirit-field.json` 新 Demo 四品靈脈、常態容量 100、每級容量 100、每日恢復 20；打坐消耗 1，依有效級別每級增加 20% 練習。已保存世界沿自身規則，無選用欄位的舊檔沿原流程。

`world/playable-demo-spirit-generator.json` 新 Demo 每日取用上限 15、每顆耗 5、保留最低 20。建造 `buildings/playable-demo-spirit-generator.json` 候選需 40 錢財、木材 4、礦物 2、8 ticks。舊快照缺欄位沿既有系統。

Demo config/world/playable-demo-spirit-deposits.json 於新底圖產生時使用，最低品級（1–4）決定可成立礦藏，基礎儲量為最低品級單位數，品級倍率套用到更高一品。候選值 2、500、3，規則隨 Demo 地圖資料持久化，舊檔不補礦。

Demo combat/playable-demo-channels.json 的 EfficiencyReference 為有效消耗效率參考值（1–1000，候選 10）。有效凝神調整神元，斂炁調整真元。實際每次消耗至少 1，最多基礎值兩倍；合法舊存檔缺省或設 0 沿固定消耗。

Demo world/playable-demo-wildlife.json 的 DangerPerSpiritLevel 為地格每有效靈氣品級增加的危險點數（0–100，候選 4），由共用靈氣存量與曆日恢復決定。舊快照缺省等同 0。

Demo world/playable-demo-wildlife.json 的 DenGrowth.MinimumDanger（1–100，候選 48）與 MaximumActiveDensPerRegion（1–10，候選 2）控制每日鄰近活巢新建。只支援已有狼的選址與正常戰鬥。舊快照缺欄位沿原規則。

Demo combat/playable-demo-channels.json 的 ChannelInitiative 開啟有效的三系先攻。合法靈魂攻擊使用神速，合法術法攻擊使用運炁，其他動作用迅捷。缺省或 false 沿原保存速度。

Demo world/playable-demo-wildlife.json 的 HuntEncounter.SpiritWolf 用於旅途及新巢守衛首次生成，MaximumRank 1–30 候選4、每階 HealthPerRank 候選4、AttackPerRank 與 DefensePerRank 均1。配置驗證總生命不超過100、攻防不超過1000；老存檔缺節點沿原狼。

Demo DenGrowth.Ambient 的 MinimumDanger 為地形與有效靈氣危險總門檻（1–100，候選17），CheckEveryDays 是週期日數（1–120，候選30）。缺節點時只用既有活巢擴散。

Demo organizations/playable-demo-village-recruitment.json 控制共用招募：DaysPerWindow候選30、IdleWorkersPerSlot候選8、MaximumSlots候選5、BaseConsentPercent候選65、ActionPoints候選2、MemberCost候選30靈石。費用只在同意後以組織資產支付；舊場景使用既有設定。

Demo combat/playable-demo-channels.json 的 Retreat 調整單人撤退。基礎40%、雙方速度差每點2%、額外格每格5%、林地10%，下限5%上限95%。舊存檔缺節點維持原戰棋規則。

Demo 村莊招募 NpcPlanning.TargetMembers 候選4，TreasuryReserve 候選60靈石。僅已到場且開啟招募的NPC組織依此選擇邀請。缺配置時沿原規則。

Demo Retreat.AutomaticHealthThreshold（1–99，候選35）控制單人戰自動退出閾值。預設不替玩家開啟，並使用同一設定的撤退判定。缺欄無自動授權選項。

Demo combat/playable-demo-channels.json 的 PhysicalTechniques 選用既有目錄物理招式，先啟用 LiuxiSword。倍率、迅捷係數、體力及冷卻沿用目錄資料，未配置的舊快照維持原攻擊。

`PhysicalTechniqueSlotsByRealm` 為調整02 C13～C15、C17 的 Demo 候選，陣列依序對應凡人、第一境，分別為 1、2 格，整數範圍 0～100，第一境不得低於凡人。新主角從空配置開始，僅已習得且在原物理招式清單內的招式可以配置。舊檔角色缺少配置欄位時沿用原本已習得即可出招的行為，舊規則缺容量表示沿用該世界的物理招式清單大小。

Demo characters/playable-demo-attributes.json 的 SpiritRestMultiplier（0.01–1，候選0.1）使正常靈魂施法結算可保存神元，實際休息以養神乘倍率恢復。舊快照缺配置沿原戰鬥內消耗。

`combat/playable-demo-channels.json` 的首階土遁以真氣耗用、格距和隱蔽回合表示，套用既有真氣效率，僅在新 Demo 的已啟用戰棋通道可用。

`economy/playable-demo-medicine-offer-reserve.json` 設定藥師主動掛售時保留的自用膏藥份數，Demo 候選為 1，允許 1–100。既有存檔缺少欄位不啟用新掛售行為。買賣仍使用現有託管及付款。

`combat/playable-demo-channels.json` 的 `Reinforcement` 為第一境護體 Demo 候選。真炁 6（套既有真炁效率），鄰近 1 格，物防 +12，含施術當輪共 2 回合。只保留同一上限與期限，不疊加。

`economy/playable-demo-medicine-offer-interval.json` 設定 Demo 主動掛售起算的同人同市集最短間隔，候選為七曆日，允許 1–120。臨床有資金買單走原即時回應，缺欄的舊存檔沿用原主動掛售頻率。

`combat/playable-demo-channels.json` 的 `Elements` 設定單一五行附著候選。另耗真炁 4（套真炁效率）、單一相剋傷害增幅 20%、有階妖狼候選木屬性。重用三系傷害與神障炁障，缺欄舊檔不啟用附著。

`combat/playable-demo-channels.json` 的妖狼弱點候選為物理。由本人兩次實際造成傷害後辨識，後續相符攻擊增加減傷後基礎傷害的 15%。候選相剋和已知弱點各以該基礎加算，缺欄存檔不啟用。

`organizations/playable-demo-village-recruitment.json` 的 `NpcPlanning.VisitKnownSettlements` 允許符合政策與現金保留的首領前往當區已知原始聚落、或鄰近可見聚落。舊存檔缺欄維持在地招募。

`organizations/playable-demo-village-recruitment.json` 的 `Assessment` 僅適用新 Demo。在地首領看到 10 歲年齡區間，有效五感 15 或醫術至少一級時可估到單歲。維持原邀請擲骰和雙方同意，缺欄舊檔不顯示。

`combat/playable-demo-channels.json` 的 `Medicine` 為 Demo 戰鬥止血散增幅。得炁後凝神高於 10 時，每點增加總藥效 5%，最高 50%。使用一份真實道具，當輪由藥品取代攻擊。非戰鬥及缺設定的既有藥效沿用。

`economy/playable-demo-patient-purchase-health.json` 控制新 Demo 輕傷一般居民可在本地為自用購藥的健康門檻，候選 70，範圍 1–99。只能在持錢且目擊可負擔實際賣單時購一份。舊檔缺欄沿用原行為。

`combat/playable-demo-channels.json` 的妖狼弱點 `PerceptionThreshold` 為 Demo 候選 15。按攻擊型別對應感知，須能在棋盤實際看見目標。缺欄仍沿用命中學習。

`economy/playable-demo-medicine-reprice.json` 啟用新 Demo 的藥膏過期掛售逐次降一枚，受當地材料重置成本下限限制。開局讀取並存入市場規則快照；舊存檔缺欄維持固定公定報價。

`combat/playable-demo-channels.json` 的 `WaterGuidance` 只啟用新 Demo 在河段或湖岸使用術法＋水屬性；重用兩者原本真炁消耗，命中受傷且存活的敵人只在後方空格時退一格。活動指令及規則為可選欄，舊快照缺值視為停用。

`world/playable-demo-travel-rations.json` 的 `MaximumDetourSteps` 允許額外 0–4 格，新 Demo 候選 2。只有本地取不到口糧且可支付至少一份時，才按本人已知格選一個附近聚落，一次改道。舊快照缺欄視為 0，未抵達不讀取該店庫存。

`world/playable-demo-wildlife.json` 的 `SpiritWolf.GrowthIntervalDays` 設新 Demo 候選 7 日，0 停用，範圍 0–120。活著的非戰鬥有階狼在固定棲地靈氣可支持時，於日結升一階。`DemoWolfGrowthDay` 由同一個體保存，舊檔缺欄位維持原規則。

`economy/playable-demo-ordinary-herb-haul.json` 在新 Demo 啟用非專職求財 NPC 運交自有藥草。需有兌現時限內的本人跨區買單與全段已知路，抵達後沿有限訂單撮合；舊快照缺值停用。

`world/playable-demo-wildlife.json` 的 `SpiritWolf.RetreatHealthPercent` 啟用二階以上妖狼於單對單時嘗試既有撤退，候選 25% 最大氣血，範圍 0–50，0 停用。成功率仍依既有速度、站位與地形計算。

Demo `organizations/playable-demo-member-welfare.json` 控制組織治理可實際移轉的福利品項。有效值為已定義的食物、藥膏穩定 ID，清單非空且不重複，預設 `food`、`ointment`。新局載入至規則快照，舊快照缺欄時只提供既有錢財獎勵。

`settlements/playable-demo-barter.json` 啟用新 Demo 聚落商鋪易物。布林值，預設 true，寫入聚落規則快照，舊快照缺欄預設 false。沿用品項的商鋪收購／販售價格及現有行動點，兩方均必須可交付實際非貨幣庫存。

`economy/playable-demo-pharmacist-surplus-listings.json` 為 H09 新 Demo 的餘藥掛售開關。預設 Demo 開啟；舊規則快照缺欄時停用。啟用需有既有保留劑量與掛單間隔。只有到場的專職藥師，資金已達自行設定目標、實貨高於保留且當地報價涵蓋材料補貨成本時，才以原市場流程掛售一份。沿用原來資金不足的流程與原配方，未加入指定買方或發貨來源。

`world/playable-demo-forage.json` 的可選 `Shore` 定義河岸、湖岸、海岸每陸地格每日候選 1、2、1 份，各欄接受 0–10，0 關閉該棲地。只能在當前可步行的野外地格採集。同格森林及多種沿岸條件取最大值，共用食物物品、每日收據、負重、原 AP 和體力。建立 Demo 時從設定寫入規則快照；舊檔未存 `Shore` 時維持森林採集。此候選不影響其他情境。

`economy/playable-demo-pharmacist-surplus-listings.json` 為新建 Demo 的布林開關。`false` 為目前預設，只停用現金足夠時的被動一份餘藥掛單。原本短缺、臨床買方及資產保留條件仍由市場核心檢查。真值候選在兩種子第 360 日皆使期末空窗延長，未增加主城藥膏總成交。設定寫入新局快照，讀檔沿用存檔保存的值，舊欄缺省為關閉。

`organizations/playable-demo-village-recruitment.json` 的 `AllocateByInfluence` 僅為新 Demo 開啟。第一次邀請鎖定當期總名額及村內影響力，按整數比例與最大餘數分配。村落自主份額供所有合法到場組織共用。未啟用或缺欄時沿用原共用名額。

`characters/playable-demo-npc-appearances.json` 保存 Demo 普通具名 NPC 可使用的既有外觀 ID，選擇取初始 Seed、角色 ID 與獨立的外觀通道。對應 `src/Presentation/ArtDemo/appearances.json`。新存檔保存有效池及個人選擇，舊檔缺欄維持原顯示，怪物保留物種素材。

`economy/playable-demo-continue-trade-after-savings.json` 僅為新 Demo 啟用。普通藥草行商即使已達存款目標，若有扣除自療保留後的餘量，可依既有有效報價寄售或攜貨到場。外區路徑必須本人已知且路糧充足。缺欄的舊存檔仍使用原規則。

`life/playable-demo-graded-ointment.json` 控制粗製、精製與上品藥膏的材料、工期、製藥門檻、藥物 ID 及對普通藥膏的療效倍率。現行 Demo 候選倍率為 0.5／1.25／1.5。獨立的極品設定及普通藥膏保持原來源。新建世界保存計算後的效果，舊檔缺欄沿用既有藥物；階級只改本款回復量。

`life/playable-demo-heavy-sword.json` 是 Demo 重鐵雙手劍的品項與配方。配置候選為4份鐵料、5刻、攻9防1、筋骨12、凡人可用且須習得柳溪劍法。經現有城鎮製作、庫存、格位與負重規則。新存檔保存選用條件，舊裝備配方缺欄仍適用舊規則。

`settlements/playable-demo-shop-tax.json` 定義新 Demo 的獨立聚落商鋪購買稅。候選稅率10%與最高影響力減免50%，計算以萬分比、向下取整。買家付貨款與實際稅額，稅入村落財務帳戶。缺欄的舊存檔維持原行為。

`world/playable-demo-wild-hunting.json` 的 `RareForestHide` 適用於會出獸皮的林地狩獵。Demo 候選為命中後獨立5%追加1份，同一行動一次入帳，不改原小獵物成功率、耗損或未命中遭遇；舊檔缺欄沒有這個額外結果。

Demo 新局設定 life/playable-demo-qi-tonic.json 指定候選回炁飲，材料三份藥草、三刻、製藥一級及回復六點。首次突破、非戰鬥及有效上限由核心驗證。舊存檔缺欄維持原行為。

organizations/playable-demo-nonaggression-days.json 設定組織首領雙方同意的期限，候選10日，合法1～120日。舊世界缺欄維持未啟用。

settlements/playable-demo-shop-tax.json 的候選交易稅率與減免上限為1000及5000基點。TaxSales 開啟商鋪出售稅，由賣方實收款支付至村落帳戶。舊快照缺欄延續既有購買稅。

life/playable-demo-spirit-tonic.json 設定候選養神飲，兩份藥草、三刻、製藥一級及回復四點神元。僅現有神元缺額可飲用，沿用真的物品帳本與有效上限。舊快照缺養神飲欄位維持原行為。

settlements/playable-demo-happiness.json 的糧食、住房、安全、薪資、醫療、淡水權重合計100。候選每日最多變動5分、住房目標占用0.8、淡水不足及普通依序為0.25、0.75。正向出生進度額外候選最大增減25%，零或缺欄沿用原出生公式；不改實際消費、年齡及死亡規則。

settlements/playable-demo-rank.json 的新 Demo 候選是升級條件連續三日且幸福度至少60，衰退條件連續十五日且幸福度不高於45。使用原有等級、公共住房與升級成本、既有村域淡水及鄰近合法用地。降級保留資產、居民及憑證。舊快照缺規則仍沿用原流程。

world/playable-demo-wild-hunting.json 的 AuditRegionalCoverage 啟用獨立日報中的小型獵物分區覆蓋、巢穴、靈狼數及最高階；是新局診斷快照，不改原獵物資源或獵獲機率。

economy/playable-demo-frontier-commerce.json 以分區群系配置開局幣60、庫存及十日產需，已公開時停止抽象產出並保留原帳戶。Caravans 候選運量最多8、每名聚落居民預備2份、至少一日、入貨溢價25%、出貨折扣20%、途中退回機率8%。資產雙方先預留，規則寫入新局，舊快照缺欄時仍沒有這些商隊。

### 調整02 Demo 分級醫療、聚落招募及關係值
- `life/playable-demo-injuries.json` 新列三級以上療程工時候選 5／6／7 刻，沿用各級醫術最低等級及藥材，完成後依該級休養時間；舊資料缺工時採原療程時數。
- `organizations/playable-demo-village-recruitment.json` 的 `ExtraSlotsPerSettlementLevel` 為每級在第一級以上增量候選 2，仍受合格人口及影響力配額限制；已開視窗保留開設額度，降級限制新增。
- `organizations/playable-demo-relationships.json` 的選填 `Decay` 設定每 15 日的五維向零變化，好感／信任／敬畏／仇恨各 1、熟悉 2，現有師徒的間隔為兩倍。缺配置或無日曆的快照維持既有分數。

- `life/playable-demo-crops.json` 是 Demo 藥草田候選。平地、普通以上淡水、靈氣存量至少1，備種實耗藥草，播種耗1份種苗與3行動點，3日後收成3份藥草與耗2行動點。施工也須支付木材及錢財。設定快照保留至後續播種，既有存檔缺藥田規則時沿原行為。

- `life/playable-demo-clinic.json` 調整組織醫館付費施工、候選2個並行療程床位及每次實耗1木材的營運料。現地合格醫師與原有付費服務共用契約；舊世界無配置沿原服務。
- `organizations/playable-demo-regional-reputation.json` 本地聲望候選上限100，真實掛單成交、完成專職服務及委託交付各增加1。各地區與本人、組織實際交易方分開，缺配置不另計。
- `economy/playable-demo-frontier-commerce.json` 中 `TransitLossPercent` 路途事故貨損候選15%，向上取整至整件，耗用實際在途預留，剩餘貨物與貨款照既有退回。舊世界預設0。
- `life/playable-demo-exceptional-ointment.json` 的選用 `Outcome` 設定極品藥膏基礎成功候選90%，每級技能增加2百分點，上限100%；自行製作失敗耗用候選50%材料。受託製作依既有承諾退還材料及費用。

### 2026-12-16 調整02 候選設定索引

- `life/playable-demo-clinic.json`。選用公共、私人與組織診療來源仍共用既有付費醫療。公共診所受現地獨立聚落控制權限及公共資產約束，私人診所由具資格的承租醫者支付既有施工貨幣及材料，服務停用時保留資產與退款流程。舊快照缺少新增選項沿用原行為。
- `organizations/playable-demo-relationships.json` 的 `LearnFromPaidServices`。布林值，新候選啟用。直接參與者在一次成功結算後，沿同檔 `FamiliarityPerInteraction` 的單次增量及衰減規則更新熟悉度。過往已建立世界保留原快照，缺欄位時停用。

### 2026-12-16 調整02 藥物、狩獵與村落人力

- `life/playable-demo-medicine-shortcuts.json` 設定可玩 Demo 的藥物快捷格數量。候選為 3，接受 1～8；舊快照沒有欄位時不啟用。快捷格只保存已持有的合法藥品參照，使用沿正常用藥並扣除實持庫存。
- `world/playable-demo-wild-hunting.json` 的 `Senses` 使用有效五感，相對參考 10，每多 2 點提高成功機率 1 個百分點，上限 10 個百分點，總機率最多 100%。此為 Demo 試驗值。缺省舊快照保留原棲地豐度機率。
- `organizations/labor.json` 原有招募費、薪資、宿舍容量及 AP 為共用來源。新可玩 Demo 設定用既有聚落人口與閒置成人供組織僱用，沿已知的至少 10 日薪資門檻。同版快照內的 `RecruitFromDemographics` 選項缺省時保留舊來源。

### 2026-12-16 第二批組織待遇與組織交易

- `organizations/playable-demo-member-treatment.json` 分開計算成員的滿意度及忠誠，起始各 50。實際領薪提高滿意度 2。實際未領薪降低滿意度 8、忠誠 2。實際福利提高滿意度 5、忠誠 1。共同上下限 0～100，已有世界缺欄時沿用原規則。更新的最近來源由實際帳本或各人成員欠薪事件核對。
- `economy/playable-demo-sect-herb-sales.json` 為 Demo 布林開關。宗門首領在實際市集可出售自有且未保留的藥材，成交需另一方有實際擔保買單，價格沿既有有效買價比例。舊世界缺少選項維持原下單規則。
- `settlements/taxes.json` 的既有實物生產稅率 30% 接到可玩 Demo 的有權組織自有設施，保存小數餘額，工人只有實付薪資後才可貢獻產出。原公共建築的居民、工班、淡水、維護及礦量仍走原流程，舊快照缺少稅率時保持原產出行為。

- `settlements/playable-demo-attached-village.json` 的 `HouseHiredWorkers` 是布林設定，新 Demo 啟用，舊快照缺欄時停用。合格成人受僱且宿舍沒有空位時，可入住同組織已完成附屬村落，床位依原 `PopulationCapacity` 與具名住戶共用。以實際招募來源、薪資帳及居住收據保存，沿原僱用費及至少 10 日薪資門檻。

- `economy/playable-demo-sect-herb-market-visits.json` 為 Demo 布林設定，新世界啟用。持有未保留餘料的宗門首領可在既有掛單到期天數後，再訪已知同區市集詢價，實際抵達才讀有效買盤。既有掛單、工作責任與正常旅途條件仍有效，舊快照缺開關時保留原行為。

- `economy/playable-demo-sect-herb-replenishment-batch.json`。Demo 候選 3 份，允許 1～10。宗門有親自取得且仍有效的合理買盤時，宗主可按原宗門工作、權限和體力從實地補足可售餘量。既有保留庫存、一般資源來源及成交通過原驗證，舊快照缺參數時不另補貨。

- `organizations/playable-demo-regional-reputation.json` 的 `PerWitnessedHostileAttack` 為 Demo 候選 1 分，允許 0～100，缺欄或 0 沿用舊局。實際敵對人類向非敵對人類開戰，同格有獨立活人目擊時才記入事件所在區惡名。怪物、無目擊、全局名聲與村落控制權分開。

### 調整02 世家信條候選

`organizations/playable-demo-creeds.json` 定義 Demo 可選信條、適用模板、容量成本、資格、互斥與效果上限。初始放入世家「血脈傳承」候選，提升幅度重用當前社交設定的單次互動好感量，僅用於同族關係的有效值，原始關係記錄可供核對。新 Demo 在開局快照固定字典和參數。舊檔缺少規則時沿既有社交計算。正式商會議價倍率、其他職業信條及認同／忠誠數值另待確認與校準。

### 調整02 Demo 行旅儲物袋

[items/playable-demo-storage-pouch.json](items/playable-demo-storage-pouch.json) 是新 Demo 的候選設定，儲物容量為單一角色 12 單位，袋體重 1，存取 1 AP。生活技能配方手動選擇，在城鎮支付一張獸皮並等 3 個原有模擬步。規則以新開局快照生效，已有的同一存檔沿用原設定。允許配置保有原物品負重，容量範圍 1–1,000，重量及 AP 1–100，物品必須存在且排除容器與貢獻。普通袋候選可另做平衡試驗，超凡寶物資格未在此檔定義。
