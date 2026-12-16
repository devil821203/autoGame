# Git 版本管理

Git 管理依 [2026-12-16 五階段規格](../../document/開發管理/Git五階段分支管理-20261216/01_Git分支管理規格.md) 接續。dev 階段驗證後普通 Push；SIT 通過候選必要自動化後自動晉升 UAT；指定 UAT 驗收與正式 Prod 發行分別取得使用者核准。遊戲需求及原驗收門檻沿原規格。

## 現行階段式流程

2026-12-13 起依[根目錄 AGENTS.md](../../AGENTS.md)執行。開工前核對 `git status --short --branch`、`git rev-parse HEAD`、`git branch -vv` 及遠端對應。以 `dev`／`origin/dev` 為預設，分批暫存相關變更並用 `git diff --cached` 及 `git diff --cached --check` 核對。未測試、部分通過或失敗亦可本地保存。以繁體中文提交，格式為 `[需求調整批次][工作包][修改類型][測試狀態] 修改摘要`，Body 交代範圍、相容性、實測結果與缺口。

階段或獨立驗收工作包完成必要自動化驗收後，建立 `RELEASE` 驗收提交。推送前核對最新遠端 SHA，檢查 `git log <遠端SHA>..<候選SHA>`、該範圍差異與快轉關係。確認每一筆待推提交均符合門檻，以一般推送送至 `origin/dev` 並查詢遠端實際 SHA。若待推歷史混入未驗收項目，先在隔離分支或工作樹整理可獨立驗證的範圍。保護本地與遠端歷史。發生無法安全整合的分歧時記錄阻塞，繼續其他工作。進度表與更新紀錄分別記開發狀態、Git 狀態、Commit SHA、測試和實際推送結果。

## 2026-10 重構紀錄

2026-10-29使用者授權建立`rebuild_Codex`管理重建內容。沿用既有Git倉庫，由`feature/rebuild20261029`的目前HEAD建立分支；未重建倉庫、不覆寫歷史、不推送遠端。

Git實際路徑：`%LOCALAPPDATA%/Atlassian/SourceTree/git_local/cmd/git.exe`，本輪版本2.51.0.windows.1；PATH尚未配置不代表未安裝。代理寫入.git需提高權限，未更改系統權限。

本次基線收錄正常檔名來源歸位、編譯設定、規格整合與R0文件、設定／測試的既有已追蹤版本，以及可供稽核的測試證據。私人存檔、工具、編譯快取、暫存日誌與大型ZIP／checkpoint／archived-events產物留本機，不移除。Git不包含私人存檔的回退，存檔仍須另行備份。

該次重構以獨立分支保存，先檢查 `git status`、`git diff` 及暫存內容，再依當時的驗收節點提交。保留測試失敗紀錄，未追蹤的使用者修改保留在原工作樹。

回復先在隔離目錄使用指定commit／tag檢出與驗證；不得直接覆蓋目前工作目錄。需要還原共享歷史時優先新增revert提交，實際回復動作另行確認。R1仍未授權；本次沒有修改遊戲規則。

## 本輪結果

- 分支rebuild_Codex，基線commit為31b803f，tag為r0-codex-baseline-20261029；提交前為4dbf74f。未推送origin。
- 隔離worktree位於.tools/r0-git-restore-check，detached檢出基線；git status為乾淨。原工作目錄未被還原。
- 隔離建置首次因NuGet線上弱點資料NU1900失敗，保留[失敗紀錄](../../document/evidence/git-r0-restore-build-20261029.log)；以命令列-p:NuGetAudit=false和--ignore-failed-sources使用本機套件重試，[建置通過](../../document/evidence/git-r0-restore-offline-build-20261029.log)，0警告0錯誤。不將離線驗證稱為已完成線上弱點檢查。
- 未新增遊戲邏輯，沿用歸位時353/353結果；本輪沒有重跑完整測試或Godot。R0的Git／受控來源還原缺口已解除，但Godot退出崩潰仍未解決。
- git diff --cached --check曾提示既有來源及證據檔尾端空白行；為保留副本寫回與證據原貌，未清理備份內容。這不影響編譯。
- 版本庫排除的存檔／工具／大型產物沒有被備份到Git；本機Git也不等於異機備援。

2026-10-30：使用者已授權R1並選整數秒，本輪核心／修練切片在rebuild_Codex分次提交；R1仍測試中，R0標籤保留，不新增R1完成標籤，不推送遠端。19/19、372/372、Godot建置及5次UI通過，詳見R1文件。

2026-10-31：使用者明確指定R2，首批15/15、387/387及6次UI通過；仍在rebuild_Codex分次保存，不將R1／R2整體標為完成，不推送遠端。
