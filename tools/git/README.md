# 五階段 Git 工具

GitStages 使用現有 .NET 8 SDK 和 Git。Windows 真實候選使用專案既有 Godot 匯出、原生測試及 Headless 長跑入口。

```powershell
dotnet build tools/git/GitStages.csproj -c Release
$cli = 'tools/git/bin/Release/net8.0/GitStages.dll'
dotnet $cli audit --repo . --git $git
dotnet $cli plan --repo . --git $git --source $devSha --target sit --expected absent --profile management-stage
```

以完整 SHA 固定來源。既有目標用其完整舊 SHA 取代 `absent`。輸出包含納入、排除、阻塞、共同內容摘要及操作 ID。預設只產生計畫。將同一組參數與 `--apply <operation>` 傳入 `initialize` 或 `promote` 才會寫入；原工作樹與暫存區保持原狀。不同來源、政策、分支、舊 SHA 或驗收範圍會改變計畫。目標正在檢出、分歧、含額外檔案或競爭時停下。既有分支保持快轉，Prod 與 Tag 同批原子推送。

dev 階段使用 `plan --target dev` 取得固定來源與操作識別碼。`check-dev` 可唯讀預檢相同範圍。階段必要測試通過後，以相同參數執行 `push-dev --apply <operation> --evidence <JSON> --artifacts <證據目錄>`，由既有 Git 遠端身分正常快轉推送。測試報告的 `kind` 為 `dev-result`，`reference` 是 `range:<遠端舊SHA>..<本地dev完整SHA>`。dev 報告使用原始測試輸出、結束碼及證據雜湊；下游的受信簽章另依驗收流程處理。程序檢查全段新增 blob，包含後續已移除的中間內容。

`verify --target <分支> --commit <SHA>` 校驗實際目標投影。失敗先用 `audit` 核對實際 refs，`resume` 可用同操作參數重試，已成功的候選不重複提交。若推送發生於本地 ref 更新前，工具先核對遠端實際成功 SHA。對先前發布內容回退時使用新的正常晉升提交與版本，依正式候選重新測試及取得核准，永遠保留原 Tag。

## 測試與證據

- `Test-GitStages.ps1 -Git <git.exe> -OpenSsl <openssl.exe>` 在臨時工作樹及本地 bare remote 執行，合成金鑰僅用於臨時 repo。
- `Run-SitTests.ps1 -DevCommit <SHA> -ExpectedDev <遠端舊SHA> -Profile demo-candidate -EvidenceDirectory <新目錄> -Git <git.exe> -Godot <Godot.exe>` 可在推送前從固定開發提交乾淨建置並執行核心、SQLite 及 Windows 驗證，產出 dev 測試報告。
- `Run-SitTests.ps1 -SitCommit <SHA> -EvidenceDirectory <全新外部目錄> -Git <git.exe> -Godot <Godot.exe>` 由固定 SIT 程式提交解包。執行指定驗收矩陣、保留外部原始證據及產生待簽署結果。Windows 匯出範本可指定 `-ExportAppData`。
- `Run-PreprodTests.ps1 -PreprodCommit <SHA> -EvidenceDirectory <全新外部目錄> -Git <git.exe> -Godot <Godot.exe>` 由正式候選的精確樹重新建置與封裝。若要完成目標機項，提供實體驗收結果，包含同一候選提交、封包 SHA-256、環境與實測內容，再交由可信執行者簽署結果。
- `record` 以 `--target sit --expected <台帳舊SHA> --kind <類型> --evidence <JSON> --signature <二進位RSA-PSS簽章> --artifacts <證據根目錄>` 保存已簽署證據。機器公鑰使用 `--machine-key`，人工公鑰使用 `--owner-key`。政策的已追蹤 SHA 固定可信公鑰指紋，預設為空，須以已核對的 CI 與人工審核身分接線。私鑰不進倉庫。
- 報告類型是 `sit-result`、`uat-approval`、`preprod-result`、`prod-approval`。SIT 報告綁實際受測提交，報告本身使用後續提交。最新可信 SIT 報告通過時自動投影 UAT。簽署的人工文章須包含實際候選、提交、核准或拒絕、來源參考及時間。正式核准另須同一封包大小、外部檔名、SHA-256 與版本，撤銷後須重新核准。
- 大型證據留外部可讀目錄。每筆必要測試附命令、結束碼、原始輸出 SHA-256 及大小。候選型別 `management-stage` 結果不授權正式發行，完整 Demo 使用 `demo-candidate`。

## 現有測試移轉

| 類別 | 對應 SIT |
| --- | --- |
| 仍必要 | 核心全回歸、SQLite／舊檔、Windows 原生、500 人實景與 1000 人擴區壓測 |
| 規格已調整 | 以兩個固定 500 人種子，驗證同一世界 120／1200 日日報與年度憑據 |
| 已取消或取代 | 原紀錄留 dev 歷史，按調整02覆寫清單判定 |
| 正式版預留 | 50／100 年長測留正式版 |
| 觀察 | NPC-O01 記錄具名自然死亡與抽象人口，依現行機制實測 |
| 人工及環境受阻 | 3～5 小時真人遊玩、實體目標機、正式美術及授權先保留現有客觀證據 |

工作中只處理影響當前候選的前置問題。詳見[五階段規格](../../document/開發管理/Git五階段分支管理-20261216/01_Git分支管理規格.md)及[原驗收矩陣](../../document/規格/Demo/需求調整/調整02-20261216/14_測試及驗收規格.md)。
