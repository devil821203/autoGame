# 職業自主循環與長時間效能

## 從 cbb5e4d 接續的專職補貨與返工

本輪沿 `dev cbb5e4d`、`origin/dev 0980d4e` 接續。保留原工作樹，沿用既有 `c31e2be` 長跑、封包與核心證據。`66212f1` 指定本地開發與正式發行各自推進，GitStages 與簽章規則依現行政策執行。`dcb3247` 接上正常自主排程的跨區補貨及返工。

| 環節 | 既有正常新局證據及此次接線 |
| --- | --- |
| 需求與庫存 | 醫師沿普通與嚴重治療耗材，藥師沿可用配方，鍛造師沿熔煉及可用產物目標。以實際庫存判定缺額，保留診療值勤。 |
| 情報與選址 | 沿用藥地及商舖礦料調查。增加已知市集的材料賣盤，依本人報價、時效、預算、已知地理及合法通行評估。現地買入重查當地報價。 |
| 跨區旅行與材料取得 | 既有藥材採集與市場交易繼續使用資格驗證及真實帳本。已知報價發出可行的首段路線後，每段重新評估時效、預算及威脅。 |
| 返回工作地 | 以本人最近成功的有償服務位置作返程目標。途中以及其他市集可以繼續返程，沿用個人地理與通行規則。三種專職均接上返程，工作收據沿用原有格式。 |
| 復工與結算 | 沿用診療、製藥、熔煉、製劍、交付、工作收入及成長。既有種子 73419 已有藥師與鍛造師付費補料後復工的端到端證據。 |

改動 `AutonomousDecisions.cs`、`ExplorationIntelligence.Decisions.cs` 及 `WorldSpatialIndex.cs`。一次自主決策批次共用最近付費工作位置索引。刻意避免每個有庫存的專職各掃一次全部收據。`tests/Acceptance/ExplorationIntelligenceTests.cs` 增加三種專職過關返回工作位置及報價合法性用例，採隔離場景定位決策條件，與正式新局證據分列。

有償工作位置、真正的異地缺貨、本人已知報價、跨區有效期、預算、通行、醫師值勤、當地是否已補料，均可決定是否自然啟程。尚待驗證正常新局的三種專職各自由異地成交直到返回及復工。已有正常新局、候選與執行紀錄依 `.tools/occupation-continuity/` 核對。人工、受信簽章及正式分支晉升獨立列管。

- `4794670` 找到原跨區期限只由買盤計算，純賣盤雖能實地觀察，仍無法作異地補貨線索。現在以本人觀察的時效及既有跨區查價時距規劃，在現場重驗交易。材料買單未成交到期後，可沿已知路線查訪另一個已知市集。回歸透過真正的 `MarketOrders.Observe` 取得純賣盤，在原掛單狀態改變後仍使用既有個人記憶，另驗過期、超預算及沒有該項個人情報。
- `92cff5e` 讓正常「自主策略」提高探索後能啟用專職的探索候選，低優先的預設與關閉探索的策略照實執行。種子 2 的醫師用正常介面等價的 `SavePlayerStrategy` 設定探索，第 7 日已跨到青石原、抵達 37 個不同地塊，並留下兩地的個人市況。第 7 日恢復醫師策略後實際採得一份藥材，第 30 日抵達最初在青雲鎮完成付費診療的位置。該旅程有野外補給和返程，未發生異地買入或第二筆診療收入。證據 `.tools/occupation-continuity/scout-physician-2.log`。
- 種子 2 的三個預設職業各跑到第 30 日，個人市況紀錄均只有本地市場。醫師工作收入 27 錢，藥師共 8 批止血散，鍛造師共 6 次熔煉、2 把鐵劍和 1 件皮甲。依該組實際供應與策略，持續在地工作。證據 `.tools/occupation-continuity/seed-2-{physician,pharmacist,smith}.log`。本輪尚需取得藥師、鍛造師的自然異地材料交割、返程及復工，以及醫師返工後有客戶的再次診療證據。
- 同樣在種子 2 用正常策略提高探索後再恢復原範本，藥師和鍛造師也都在第 7 日位於青石原，並在第 30 日回抵最初工作的青雲鎮。藥師第 7 日後有 5 筆採藥並再製作一批止血散。鍛造師第 7 日後實付購買 5 批礦料，完成 4 次熔煉。兩案例的有償工作收入都在探索前入帳，尚缺旅程後的新客戶付款證據。種子 12345 的新版仙廚 30 日實測，起點三名專職仍各製作兩批草湯，全局 36 次料理收款。證據 `.tools/occupation-continuity/scout-{pharmacist,smith}-2.log`、`cook-12345.log`。
- 同版 Windows 1920×1080、4× 的 500 NPC 測得 59.46 FPS、P99 22.96 ms、推進 19,200 世界秒，存讀摘要一致。舊 3.10 FPS 問題的直接前後對照仍以 `f38ab7f` 與 `c31e2be` 的同規格正常視窗十分鐘為準，後者為 59.35 FPS。證據 `.tools/ui-v1/92cff5e/performance-500-4x-worker-1080p.log` 及上一輪長跑記錄。此次 500 NPC 短測未用來推定十分鐘後的表現。
- 以同一份 `c31e2be` 第 3,737,400 世界秒、220,742 筆事件的 SQLite 先暖機三步，再依 A/B/B/A 各推進 24×600 秒。前後版平均每步 214.12 → 219.21 ms，各版自己的重播摘要可重現。職業行為修正後，兩版的世界摘要有差異。另隔離試作按收據列表維護增量索引，和本輪決策批次索引配對量得 213.91 → 223.12 ms，世界摘要相同。此試作已撤回。兩組原 SQLite 檔雜湊一致，證據 `.tools/occupation-continuity/late-replay.log`、`indexed-late.log`。
- `92cff5e` 完整核心 880／880、Windows 封包 62／62，包含 1280×720、1920×1080 正常開局與存讀檔。封包 SHA-256 `ED34404E9A87B9C76F7246B1F019F109897FD79D951C4991893A714E20EF989C`。`d190334` 擴充正常醫師 30 日回歸，情報專項 19／19，沿用 `92cff5e` 執行時程式。`c31e2be` 候選實體與既有量測保留。

| 執行入口 | 本輪證據 |
| --- | --- |
| `dotnet build tests/Acceptance/Acceptance.csproj -c Release -o .tools/occupation-continuity/explore-bin` | `.tools/occupation-continuity/explore-build.log` |
| `dotnet .tools/occupation-continuity/explore-bin/Acceptance.dll --int-only` | `.tools/occupation-continuity/explore-int.log` |
| `dotnet .tools/occupation-continuity/explore-bin/Acceptance.dll` | `.tools/occupation-continuity/explore-core.log` |
| `dotnet .tools/occupation-continuity/verified-bin/Acceptance.dll --int-only` | `.tools/occupation-continuity/verified-int.log` |
| `dotnet .tools/occupation-continuity/scout-bin/RoleAudit.dll <config> 2 physician` | `.tools/occupation-continuity/scout-physician-2.log` |
| `VerifyPackage.ps1 -Archive <92cff5e ZIP> -EvidenceDirectory <隔離目錄> -VerifyDisplayPreferences` | `.tools/ui-v1/92cff5e/verify.log`、`verify/normal-game-1280x720.png`、`verify/normal-game-1920x1080.png` |

開發基準為本地 `dev 59e2d7d`、`origin/dev 0980d4e`。正常新局與長跑基準為 Windows `f38ab7f`。保留原工作樹的未提交變更，並用獨立工作樹核對及合併遠端五筆提交。

| 分類 | 實際缺口 | 現行處理 |
| --- | --- | --- |
| 尚未實作 | INT 仙廚只排一種商舖主食。已有食譜的草湯及品質成品沒有正常補貨與銷售決策。 | 將食譜、熟練度產物、商舖存量及自身精元接線。材料可由當地商舖、合法情報、實地採集及合法市場掛單取得。 |
| 已實作待整合 | 製藥與醫師的材料需求、野外藥材情報及市場備料流程各自運作。INT 旅行路徑未依既有跨區通行條件及讀到的威脅改選路線。 | 加入職業缺藥時的本人情報候選，沿用既有材料配方與市場；本人已知的近期威脅優先繞行，路線走既有合法連接。礦源專項情報及其他職業的來源仍待接線。 |
| 已整合待驗證 | 跨區採買及生產週轉仍需實際連續帳務；跨視圖仍有人工檢查範圍。 | 以正常種子追蹤配方、食用、出售及付款。人工操作與目標機獨立驗收。 |
| 已知效能問題 | f38ab7f 4× 末分鐘平均 3.10 FPS。原正常長跑的歷史事件及動作一併增長，驗證曾量得每個 600 秒步驟約 185–207 ms。 | 重用驗證期工作、物品及交易索引，消除循環內重掃。相鄰格可證明為唯一便宜路線時直接返回，保留原等成本路徑。用相同存檔對照時間、結果摘要、記憶體配置及存檔大小。 |

遠端合併 `edd155d` 保留 `59e2d7d`、`0980d4e` 兩個父提交。13 個衝突在隔離工作樹解決，並核對新版原子分段、舊檔、雜湊及品質測試。SQLite 專項為 21／21，日誌在 `.tools/occupation-v2/origin-sqlite.log`。

`d92800e` 與 `f38ab7f` 以同一批 f38ab7f 正常長跑存檔做早期及後期重播。每次先暖機三步，再推進 24 個 600 秒步驟，依基準、修正、修正、基準順序在同機跑。後期平均每步由 183.63 降至 172.63 ms，驗證由 108.43 降至 97.00 ms，每次重播執行緒配置量由約 672 MB 降至 653 MB。兩份存檔各自的所有結果摘要一致。這組比較是核心時間，真實視窗 FPS 由 Windows 候選版另測。證據在 `.tools/occupation-v2/bench-baseline/`、`.tools/occupation-v2/bench-perf/`。

首輪商舖與情報程式調整後，種子 12345 有 9 名自然買家及 13 次狩獵嘗試，該次環境的 7 日內未捕獲。種子 73419、25756 分別有 1、2 次實際捕獲。回歸保留「買入玩家實地觀察、抵達、捕獲、糧食入帳」全部條件，以已實測的 73419 驗證有隨機性的狩獵，12345 仍保留正常委託及不洩漏案例。首輪失敗及重新選種的證據在 `.tools/occupation-v2/int.log`、`supply/run.log`。

## 2026-12-19 接線與量測

- `a96bf31` 改用不可變採集及狩獵收據與直接複製資源預留。以相同兩份 SQLite 及 24 步各跑 A/B/B/A。晚期 220,448 筆事件的存檔每步平均 181.71 → 157.52 ms，複製 42.10 → 16.15 ms，24 步執行緒配置量約 672 → 539 MB。早、晚各自的世界結果 SHA-256 均相同。指令與原輸出位於 `.tools/occupation-v2/bench-clone-26af74f/`、`bench-clone-a96bf31/`。這是核心重播量測。
- `6a0c716` 接上本人到店調查的礦料情報、藥地補給與正常地圖。該版本建置無錯誤，INT 專項 8／8，完整核心 869／869，Windows 封包 62／62，包含 1280×720、1920×1080 正常新局與情報 UI 自動化截圖。日誌位於 `.tools/occupation-v2/stage-build.log`、`stage-int.log`、`stage-core.log` 和 `.tools/ui-v1/6a0c716/verify.log`。封包 SHA-256 為 `4C4F6FC9DE62A3001F1B8F16A17D87E2DFB36B7D3C7234BD336BC8A10EDC8379`。
- 自然種子 12345、73419、25756 十二日有 30、30、31 次仙廚商舖收款，主要來自青炊粥。草湯測試以受控庫存確認兩次生產及收入，以上自然局尚無草湯。檢查實際帳簿後發現藥材買單可建立但無賣方成交，仙廚無法依合法情報發現藥地，原行為也會在取得藥材後繼續滯留野外。`cefba84` 讓現地居民保留自用藥材後回應公平買單、依法探索藥林地標，並讓帶藥仙廚返回已知市場接續生產。這屬程式整合及供需問題，現行仍測試中。原始現象見 `.tools/occupation-v2/supply/expanded.log`、`diagnose.log`、`forexplore.log`。
- 通用職業行程已接入個人地理與近期藥材觀察，接續沿用實際通行及危險規則。`c7c3be0` 保存稀有掉落的確定性驗證雜湊重用。兩者均由本地提交保存，須對新候選重跑必要測試。`6a0c716` 的結果適用於該候選。最新工作樹的首輪 INT 自然狩獵專項 7／8。現有測試一次推進後可能未真正到達該測試日，已接續改為多次推進直到目標日並處理自然戰鬥。保留全部捕獲、位置與帳務斷言，原始失敗見 `.tools/occupation-v2/lawful-int.log`。

## 2026-12-19 正常產銷及視窗效能

- `cefba84` 納入現地藥材供需後，種子 12345 在第 7 日前三名仙廚已各完成一批草湯並收入，種子 73419 在 30 日出現一名料理師完成兩批。此版本 Windows 封包 62／62。全核心 868／869，有一項七日自主演進狩獵在指定種子尚未成功捕獲，原始失敗保存於 `.tools/occupation-v2/supplier-core.log`。
- `1d6c2ff` 讓仙廚回市處理到期買單、以本人已觀察的藥林步道搜尋採集地，並將專業採購接入玩家自動策略。正式種子 12345 第 5 日有實際「居民成交藥材 → 仙廚烹調 → 交易付款」。12345、73419、8675309 均實際跑完 30 日，每組三名仙廚各做兩批草湯，每組合計 36 次料理收入。三組這些仙廚走市場買藥流程，未出現本人直接採藥。種子 99021 第 4 日普通 NPC 付費取得情報、自行抵達並捕獲入帳。INT 專項 9／9、全核心 870／870。指令為 `dotnet .tools/occupation-v2/trail-bin/Acceptance.dll --int-only` 與不加選項的同一命令。證據 `trail-int.log`、`trail-core.log`、`supply/trail.log` 位於 `.tools/occupation-v2/`。
- Windows `6a0c716` 實際 4× 跑 603.475 秒，世界前進 3,994,200 秒，241,532 筆事件，SQLite 79,941,632 bytes，儲存 1,057 ms、讀取 1,021 ms，摘要相同。尾段 60 筆 FPS 樣本平均 3.42，舊基準 `f38ab7f` 為 3.10。在相同牆鐘時間內世界推進約多 9.74%，累積事件與存檔同步上升，不能用實際長跑末段的檔案大小單獨判定每筆成本。證據位於兩版 `.tools/ui-v1/<SHA>/endurance-stdout.log`。
- Windows `cefba84` 500 NPC，種子 73419，1920×1080 實際 56.71 FPS、P99 38.82 ms、模擬平均 40.78 ms、峰值工作集 572,645,376 bytes（存讀含在內）。實際 SQLite 3,055,616 bytes，存檔 65.26 ms、讀檔 106.33 ms。此為短期視窗測試，證據 `.tools/ui-v1/cefba84/performance-500-1080p.log`。
- `d280a51` 將正常遊戲推進移出繪圖執行緒，一次只推進一個步驟，同一個 TickPump 仍依速率累計時間，主執行緒取得完整快照再更新畫面。人工暫停收完當前一步，載入其他世界時隔離舊的推進工作。建置 0 警告、0 錯誤，Windows 正常遊戲兩解析度及長跑重新執行。
- `0d86bac` 讓商人親到市集刷新掛單，以本人獲知的有效買盤、現有財貨及公開路線決定採購、運送與實際成交。正常種子 12345 首日以 12 錢出售藥膏；第 7 日已有情報付費取得。跨區兩地的買入與出售仍在跑各身分驗證。`.tools/occupation-v2/roles/RoleAudit.csproj` 為實際遊戲核心的盤點入口，使用 `dotnet RoleAudit.dll <config> <seed> [角色 ID]`。證據在 `roles/income-12345.log`、`roles/seed-12345.log`。
- `3771bdf` 接上凡人工作策略。種子 12345 的凡人第 2 日自主接受、調查及回報，從原任務中心取得 6 錢。INT 10／10，全核心 871／871，證據 `.tools/occupation-v2/income-int.log`、`income-core.log`。宗門工作下一步已接上弟子首日交付與掌門招募，初版 INT 11／11。身分稽核早期使用核心預設策略，完整對照現行 UI 的稽核另外透過 `SavePlayerStrategy` 套用角色預設，輸出 `.tools/occupation-v2/roles/preset-12345.log`。
- 套用正常介面策略的種子 12345，散修在 30 日內自主由青雲谷跨到青石原，抵達 72 個不同地塊。這組觀測使用普通角色建立、啟用情報、套用角色策略及時間推進。宗門弟子首日完成現有俸酬委託的測試同步加上正式預設策略，INT 為 11／11。
- Windows `d280a51` 的 4× 正常視窗連跑 603.735 秒，前進 3,648,000 秒，最後 60 筆 FPS 平均 59.43，範圍 56–61。相比 `f38ab7f` 的 3.10 FPS 及 3,639,600 秒。同機取樣的工作集峰值 870,674,432 → 847,962,112 bytes，CPU 累計約 625.88 → 718.19 秒，背景世界與繪圖使用並行的 CPU 時間。新候選共 238,757 筆事件及 8,698 筆帳本，儲存 1,007 ms、讀取 1,027 ms，存讀摘要相同。兩版本資料各自在 `endurance-stdout.log`、`endurance-process.csv`。
- 同版 500 NPC、Seed 73419，1920×1080、4×、INT 開啟的獨立背景效能探針，8 次更新前進 19,200 秒，平均 59.69 FPS，P99 27.93 ms，最大畫面間隔 37.07 ms。平均核心時間 59.05 ms。舊候選 `f38ab7f` 對應主執行緒探針為 54.46 FPS、P99 54.34 ms；兩者使用同一硬體及情境規模，軟體版本含職業修正，各自的存讀摘要通過。證據在候選目錄下 `performance-500-4x-worker-1080p.log` 與 `performance-500-4x-1080p.log`。
- `d280a51` 後期檔經既有 `--demo-storage-footprint` 解析，77,214,293 bytes 有效載荷中，事件約 50.36 MB（65.2%），動作狀態約 12.16 MB（15.7%），情報約 2.71 MB（3.5%），帳本約 1.89 MB（2.4%）。同一份快照的容器從 77,312,000 無損重封裝至 6,193,152 bytes（縮小約 92.0%），載荷 SHA-256 相同。原檔留存。三種格式另經 `--demo-storage-benchmark` 實測並比對相同世界摘要，證據 `.tools/occupation-v2/storage/footprint.log`、`roundtrip.log`、`repack.log`。SIT 長測腳本已使用既有 `--compress-checkpoints`。
- 額外嘗試將 R2 運行時驗證的事件種類再預過濾。同一晚期快照的摘要相同，但實測平均由 194.44 至 195.30 ms，未保留此異動。原始量測在 `.tools/occupation-v2/bench-clone-a96bf31/outcomes-before.log`、`outcomes-after.log`。

### 正常起始身分，種子 12345

下表由正式世界生成、比照介面套用角色策略後推進 1／7／30 日，總計 24 筆定點觀察。使用 `roles/preset-12345.log`，未替角色傳送、補發貨幣或補入商舖品項。

| 身分 | 第 30 日實際結果 | 尚需驗證 |
| --- | --- | --- |
| 普通凡人 | 有償調查 6 錢、移動、食用／修練成長及一次草湯。 | 跨聚落的後續工作。 |
| 散修 | 自主跨至青石原，抵達 72 格。 | 新接線的獨立調查回報與後續跨區收益。 |
| 宗門弟子 | 實際任務收款 34 錢、成長及移動。 | 其他種子及進階差事。 |
| 小型宗門掌門 | 所屬宗門仍由玩家管理，紀錄兩筆宗門任務及實際收入。該宗門已經有 14 名成員，超過現有自動招募目標 4 人。 | 實際有缺額的招募與建設。 |
| 商人 | 實際市場售出藥膏收款 12 錢，並自主跨至青石原。 | 在不同市場完成買進、運送及成交。 |
| 醫師 | 實際服務收款 27 錢、醫術經驗 30。 | 本地藥耗盡後的採購與回診。 |
| 藥師 | 兩批止血散、服務收款 34 錢、藥業經驗 20。 | 跨區差價及自然補貨長循環。 |
| 鍛造師 | 四柄鐵劍、八次熔煉、兩件皮甲、服務收款 126 錢、鍛造經驗 130。 | 本地缺礦時實際跨區採買。 |

商人種子 73419 的 30 日早期結果是 167 次實際移動、29 不重複地塊。新增角色決策追蹤後重現交換 `hex:15:10` 與 `hex:16:10`。青雲谷一側評估探索，跨入青石原後舊的區域分支略過探索，改以曾見的獸皮買盤折返。本次續作修正跨區後評估的候選、依真實可達路徑選擇前沿，以及將運貨路線保留在玩家選定的交易策略內。待比對輸出在 `.tools/occupation-v2/roles/route-fix-73419.log`、`cross-region-73419.log`。

正式種子 73419 的商人以第 7 日 SQLite 原存檔做同檔續跑，兩版起始摘要 `43F81A1DA08063A70756E28C42D7B8A7C8EF841886B016C58F7569B591ADFFDB` 相同。各前進 2 日、各 10 次旅行。舊版往返兩個關口格，新版依先前觀察的市況沿路返回商鎮，實際抵達 10 格。完整日誌 `.tools/occupation-v2/gate/before/replay.log`、`after/replay.log`。同一種子獨立新局完成 30 日後，商人由舊的 29 格提升至 136 格，成交從 1 筆增至 4 筆，收款合計 24 錢。成交仍集中在本區已到訪的市場。散修以同組種子跨至落霞境，30 日抵達 165 格。

Windows `1c6fc35` 已完成封包自動化 62／62、核心 872／872，其中正常雙解析度、策略、情報和存讀檔均通過。包體 SHA-256 為 `D756DD118745CFB485DB5E41EA9D808BD15D54751D70BACDA832EBC964C9D9FA`。證據 `.tools/ui-v1/1c6fc35/verify.log`、`.tools/occupation-v2/rc-core.log`。

`2325d18` 的完整核心為 873／873，含正式商人跨區防往返回歸。`4ac8b58` 補足散修對附近已見林地主動調查與返回已知聚落的行為。種子 12345 套正常散修預設，7 日有一份親見情報及 6 錢回報收入；30 日抵達 157 個不同地塊。對應專項增加該正常情境後為 13／13。證據 `.tools/occupation-v2/roles/cycle-final-wanderer.log`、`delivery-int.log`。

正常模式改用既有精簡記錄路徑，留下真正選中的決策理由、事件與帳務。`ca5bb45` 以前期正常遊戲 SQLite 同檔各前進 2 日。新增事件兩組均為 14,481 筆，新增決策文字 749,095 → 96,083 bytes，SQLite 11,792,384 → 10,698,752 bytes。兩組各自存讀摘要一致，去除決策理由文字後的事件順序、角色、帳本及隨機狀態一致。`.tools/occupation-v2/gate/diagnostic-comparison.log` 保存實測。

`4ac8b58` Windows 正常 4× 視窗跑了 602.864 秒、前進 3,714,600 世界秒，最後 60 筆平均 58.98 FPS。期末 SQLite 為 67,633,152 bytes，包含 242,741 筆事件及 8,479 筆帳本，存讀各為 957 ms，摘要相同。該版封包 62／62，ZIP SHA-256 為 `DAB6BE016DD40823307AE9BC99CDB05EF85F0D4B6856264590D335A67071C0F7`。證據 `.tools/ui-v1/4ac8b58/endurance-stdout.log`、`verify.log`。

`cf3b085` 將商人自有餘貨掛入本人到訪市場，完整核心 874／874、Windows 封包 62／62。正常種子 2、14 選用自然生成且跨區口與城鎮較近的地形。兩組 30 日都實地造訪、在青石原市場貼出武器及藥品售單，多筆售單到期。市場需要相對應且具預算的買家。`f0ed7a5` 接入實際武器需求的買單、裝備以及資金不足時接正常城鎮調查的路徑。種子 2 的 45 日對照已有新的實際武器成交，該筆在青雲鎮入帳。第二市場成交仍須用最新接線觀察。證據在 `.tools/occupation-v2/sale-core.log`、`roles/catalog-merchant-2.log`、`roles/catalog-merchant-14.log`、`roles/demand-merchant-2.log`、`.tools/ui-v1/cf3b085/verify.log`。

### 第二市場成交及各身分續作

- `b09c659` 讓符合現有武器需求的在地 NPC 參與掛單，並依原裝備資格裝備。正常種子 2 的商人在第 27 日抵達青石原交易區後，以 20 錢售出自有鐵劍。`3243cc0` 由正式商人新局重現，驗證 `region:greenland:market` 真實成交、賣家收款、買家 `demo-resident:17` 收貨後裝備。本期 INT 專項 14／14，程式基準核心 874／874。證據 `.tools/occupation-v2/roles/buyer-merchant-2.log`、`buyer-core.log`、`cross-sale-int.log`。
- 種子 73419 已用同一正式角色策略完成八身分各 1／7／30 日，共 24 筆紀錄。凡人有 6 錢調查收入，散修跨至青石原並有 6 錢回報收入，弟子收到 49 錢差事及 30 錢俸祿，掌門收到 15 錢差事，商人收到 28 錢成交貨款，醫師與藥師分別有 27 錢及 34 錢服務收入，鍛造師生產 14 次並收到 126 錢。醫師、藥師、鍛造師分別累計 30、20、130 職業經驗。該組三個專業身分尚未取得藥材或礦料情報。證據 `.tools/occupation-v2/roles/buyer-all-73419.log`。
- `4ae1907` 讓專職補給的旅行和現地調查採醫師與鍛造師的工作策略、藥師的採集策略。實際買賣及採集仍使用既有分類。待核對新局在本地缺料時取得情報、到訪、補貨，再回到工作或生產的完整軌跡。
- Windows `b09c659` 封包 62／62，含 1280×720、1920×1080 正常開局、情報、視圖、倍率及存讀檔。ZIP SHA-256 `CCFF6897C2CFE63B43980D0EEEA218D91E9A8C3AF4C5EC13878210ED5DAED961`。相同 500 NPC、1920×1080、4×、種子 73419 短測實得 59.70 FPS、P99 21.63 ms、模擬平均 70.34 ms，推進 19,200 世界秒，存讀摘要一致。視窗記錄與截圖在 `.tools/ui-v1/b09c659/verify/`，效能見 `performance-500-4x-worker-1080p.log`。
- Windows `b09c659` 同期另完成 4× 正常長跑。牆鐘 603.780 秒，實際推進 3,678,600 世界秒，末 60 筆平均 59.10 FPS（41–60），41 次取樣中的工作集峰值 820,355,072 bytes。230,549 筆事件、8,366 筆帳目、6,873 份觀察、12,633 份個人參照。SQLite 64,356,352 bytes，存檔 1,018 ms、讀檔 992 ms，存讀摘要一致。證據同版 `endurance-stdout.log`、`endurance-process.csv`。
- `4ae1907` 在種子 73419 讓醫師及藥師受正值藥材觀察吸引，在 `hex:5:3` 與 `hex:4:4` 反覆走 37 次。現場依原有規則需要宗門差事，所以無法採藥。`e5bb57c` 共用相同採集資格，讓專職優先利用在地商舖、合法的已知藥地或情報，並保留醫師的現場值勤。修正後同種子醫師第 1 日恢復 27 錢服務收入。藥師正常買入藥材，7 日製作 11 批止血散、收入 187 錢及 110 經驗，10 批在首筆補貨後收費。實際交割與收款由 `NaturalPharmacistRefill` 核對。證據 `roles/specialist-73419.log`、`roles/lawful-supply-physician.log`、`roles/lawful-supply-pharmacist.log` 及 `refill-int.log`。
- 補貨修正版改變正常供需軌跡。相同 30 日，種子 2 仍跨區行走、在本地實際成交四筆，第二市場還未成交。種子 14 在正常新局第 25 日於青石原實際成交一把鐵劍，收款 20 錢。`roles/lawful-supply-merchant-2.log`、`roles/lawful-supply-merchant-14.log` 保存兩種子。同版單種子測試的原始失敗保留在 `lawful-supply-int.log`。回歸兩組都要實際跨區，完整付款、交割及買家裝備仍逐一驗證。新版套件待重跑。
- `47d12f3` 修正情報動作的自動排程。前一版有正常決策記錄顯示已選中查礦，但通用排程參數在執行驗證時被拒。修正後種子 73419 自主查見商舖當時礦料為 0，之後以實際貨幣購買補貨的礦料。第 7 日有 5 次熔煉、3 把鐵劍、1 件皮甲、83 錢工作收入及 90 鍛造經驗。第 30 日有 4 份礦料觀察、8 次熔煉及 120 鍛造經驗。首版測試預期查詢時有庫存，實際連續快照確認是已知零庫存，測試改為驗證零、後續付費補貨、熔煉及有償製劍。證據 `roles/ore-trace-smith.log`、`roles/ore-facts-smith.log`、`roles/valid-schedule-smith.log`、`smith-cycle-int.log`。
- `c31e2be` 的 500 NPC、1920×1080、4×、種子 73419 視窗量得 59.71 FPS、P99 22.03 ms、平均核心 68.47 ms，推進 19,200 世界秒。SQLite 4,435,968 bytes、存檔 104.82 ms、讀檔 151.89 ms、存讀摘要一致。證據 `.tools/ui-v1/c31e2be/performance-500-4x-worker-1080p.log`。同版 SQLite 相容專項 21／21，證據 `.tools/occupation-v2/valid-schedule-sqlite.log`。
- `c31e2be` Windows x64 封包 62／62，含 1280×720、1920×1080 正常新局、策略、地圖情報、倍率及存讀檔。ZIP SHA-256 `5AB4225CE4797439050908335A71E53AF32B16CB679B40CA7F42493DF632C4F5`。同版 1,000 NPC 探針在 1920×1080、4× 下為 59.71 FPS、P99 25.27 ms，模擬平均 103.35 ms，推進 19,200 世界秒，存讀摘要一致。證據 `.tools/ui-v1/c31e2be/verify.log`、`performance-1000-4x-worker-1080p.log`。
- `e742d0b` 的情報專項 16／16。種子 2、14 都有青石原由自然到訪開始的售劍、20 錢入帳及買家裝備，種子 73419 含藥師及鍛造師真實補貨後復工。證據 `.tools/occupation-v2/smith-confirm-int.log`。
- `c31e2be` 的正常 1280×720 Windows 視窗以 4× 運行 603.355 秒，前進 3,648,000 世界秒。最後 60 筆取樣平均 59.35 FPS（58–61），對照舊候選 `f38ab7f` 的 3.10 FPS 及 3,639,600 世界秒。取樣工作集峰值 812,040,192 bytes，世界有 220,742 筆事件、8,746 筆帳本列、6,849 份觀察、12,424 份個人參照。SQLite 為 62,275,584 bytes，存檔 992 ms、讀檔 899 ms，校驗同一世界摘要。證據 `.tools/ui-v1/c31e2be/endurance-stdout.log`、`endurance-process.csv`。本機為 Windows、Godot 4.7.2 .NET、.NET SDK 8.0.428、RTX 3070 Ti。`valid-schedule-core.log` 的同版程式完整回歸 876／876。

### 實際執行指令

| 實際入口 | 證據位置 |
| --- | --- |
| `dotnet build tests/Acceptance/Acceptance.csproj -c Release -o .tools/occupation-v2/valid-schedule-bin` | `.tools/occupation-v2/valid-schedule-build.log` |
| `dotnet .tools/occupation-v2/valid-schedule-bin/Acceptance.dll` | `.tools/occupation-v2/valid-schedule-core.log` |
| `dotnet .tools/occupation-v2/valid-schedule-bin/Acceptance.dll --sqlite-only` | `.tools/occupation-v2/valid-schedule-sqlite.log` |
| `dotnet .tools/occupation-v2/smith-confirm-bin/Acceptance.dll --int-only` | `.tools/occupation-v2/smith-confirm-int.log` |
| `dotnet .tools/occupation-v2/roles/valid-schedule-bin/RoleAudit.dll <config路徑> 73419 smith` | `.tools/occupation-v2/roles/valid-schedule-smith.log` |
| `tests/WindowsDemo/ExportPackage.ps1 -Archive <ZIP> -EvidenceDirectory <export目錄> -ProjectDirectory <乾淨來源/src/Presentation> -ExportAppData <隔離資料目錄>` 與 `VerifyPackage.ps1 -Archive <ZIP> -EvidenceDirectory <verify目錄> -VerifyDisplayPreferences` | `.tools/ui-v1/c31e2be/export/`、`verify.log`、`verify/normal-game-1280x720.png`、`verify/normal-game-1920x1080.png` |
| `CultivationDemo.exe --resolution 1280x720 --print-fps -- --normal-game-smoke --ui-v1-endurance` | `.tools/ui-v1/<候選SHA>/endurance-stdout.log`、`endurance-process.csv` |

### 異動範圍

完整路徑以 `git -c core.quotePath=false diff --name-status 59e2d7d..HEAD` 核對。上游合併的獨立差異以 `git diff --name-status 59e2d7d edd155d` 查核，職業、介面、效能與管理的本期實作以 `git diff --name-status edd155d..HEAD` 查核。

| 路徑 | 異動 | 影響 |
| --- | --- | --- |
| `src/Simulation/AutonomousDecisions.cs`、`ExplorationIntelligence.Decisions.cs`、`DemoSettlementExploration.cs`、`TravelActions.cs`、`ActionValidator.cs` | 修改 | 情報排程、專職策略、探索、通行與合法採集 |
| `src/Simulation/DemoEssenceActions.cs`、`MarketOrderDecisions.cs`、`DemoMarketTransport.cs`、`OrganizationLaborDecisions.cs`、`LifeActions.cs` | 修改 | 仙廚、採購、以實際市場運送售貨、裝備及工作收入 |
| `src/Presentation/Main.NormalGameTime.cs`、`Main.NormalGame.cs`、`Main.NormalGameSmoke.cs` | 新增背景推進檔並修改接線 | 主視窗、速度、快取與驗收入口 |
| `src/Presentation/EventJournalPanel.cs`、`HexMapPanel.cs`、`IntelligenceCenterPanel.cs`、`KnownWorldOverview.cs` | 修改 | 真實決策訊息、個人情報與已知視圖 |
| `src/Domain/ExplorationIntelligence.cs`、`HexMap.cs`、`RegionalWorld.cs`、`src/Simulation/ExplorationIntelligence.cs`、`ExplorationIntelligence.Actions.cs`、`DemoForageActions.cs`、`src/Presentation/Main.cs`、`Main.PlayableDemo.cs` | 修改 | 地形及見聞資料、現場觀察、合法資源來源及正常入口 |
| `src/Simulation/WorldCodec.cs`、`ActionRuntimeIntegrity.cs`、`HexIntegrity.cs`、`DemoWildHuntingActions.cs` | 修改 | 複製、稀有收據驗證與路徑驗證成本 |
| `tests/Acceptance/ExplorationIntelligenceTests.cs`、`tools/git/branch-policy.json` | 修改 | 正常新局回歸、分支投影分類 |
| `開發方案/Demo/Windows_Demo_操作說明.md`、`開發方案/Demo/正常遊戲流程.md`、`開發進度/` 中本期記錄 | 修改 | 實際遊玩流程、驗收證據與續作位置 |

### 人工與目標機驗收

| 驗收項目 | 步驟 | 預期 | 既有自動證據 |
| --- | --- | --- | --- |
| 正常啟動及存讀 | 在目標 Windows 解壓候選版，直接啟動，選凡人或散修。以兩種解析度開局，暫停切視圖、調策略、另存後重啟讀取。 | 版面和按鈕可操作，世界狀態保留，載入後可恢復原倍率。 | 原生兩解析度截圖、正常新局、暫停倍率與進程重啟存讀檔。 |
| 職業循環及遊玩感受 | 散修調查後回鎮查看紀事，在任務中心對照本人情報與待售目錄。商人及鍛造師另外開局，觀察實際賣貨或查礦、訂單、熔煉及收入。 | 隱藏資料依個人知識揭露，可從事件追到實際行動與帳務，無須手動補發資源。 | 正式種子的跨區貨款與裝備、散修回報、仙廚及藥師多輪生產、鍛造查礦與付款。 |
| 目標機長時間運行 | 1920×1080 正常新局選 4×，持續運行並在後期儲存、讀回。 | 世界持續推進，視圖及控制可操作，重讀同一世界；回報 FPS、暫停回應及硬體差異。 | 本機原生 4× 十分鐘與同機 500 NPC 探針，含各版本證據。 |

### Git 及續作檢查點

- `31639eb` 補齊 19 個既有路徑的發行分類。`GitStages plan --target dev` 由 19 個未分類降至零，隔離的 `Test-GitStages.ps1` 共 12 組通過。待推歷史的獨立檔名與容量檢查共 3,059 個新增或修改路徑，限制檔名及超過 50 MiB 的 blob 均為零。完整內容與簽章仍由既有推送程序檢查。證據 `.tools/occupation-v2/git-stage-policy-plan.log`、`git-stage-fixtures.log`、`git-range-metadata.log`。
- `origin/dev` 基準 `0980d4e` 仍為本地祖先。政策沒有已核准的機器金鑰指紋，缺綁定本次待推範圍的 `dev-result` RSA-PSS 簽章。遠端推送及 SIT／UAT 晉升保持待辦，需取得經確認的 CI 公鑰及其簽署產物。目標 Windows 實機及人工遊玩結果各自待驗。
- 續作先以 `c31e2be` ZIP 與 `e742d0b` 情報驗收重新核對目前 `origin/dev` 與受信機器公鑰。取得核准的公鑰指紋與綁定實際待推範圍的 CI 簽章後，用 `GitStages plan`、`push-dev` 接續，再從已推送固定來源建立 SIT 候選。正式雙種子 L3、SIT 與人工 UAT 履行原晉升驗收。專職跨區補貨可從 `src/Simulation/ExplorationIntelligence.Decisions.cs` 與 `roles/valid-schedule-{physician,pharmacist,smith}.log` 接續，依實際耗盡再續進貨及復工的證據。這組正式種子的醫師、藥師與鍛造師在地完成職業目標，長途補給的實際觸發仍待驗。
