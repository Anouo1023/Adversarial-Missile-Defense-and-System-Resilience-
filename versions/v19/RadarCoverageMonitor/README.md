# RadarCoverageMonitor

C# (.NET 8) 監控程式：訂閱 `radar.*.raw`，追蹤每台雷達的心跳，在雷達離線、恢復或新增時規劃新配置，並把每一輪記錄成 JSONL。

| 專案 | 內容 |
|---|---|
| `src/RadarCoverageMonitor.Core` | 不依賴網路的邏輯：訊息解析、心跳狀態機、覆蓋率、配置演算法、驗證、選擇、計畫流程、實驗紀錄 |
| `src/RadarCoverageMonitor.Runtime` | NATS 連線與規劃迴圈（視窗與主控台共用） |
| `src/RadarCoverageMonitor.Ui` | Windows Forms 視窗 |
| `src/RadarCoverageMonitor.App` | 主控台版 |
| `tests/RadarCoverageMonitor.Tests` | xUnit 測試 |

## 執行

```powershell
dotnet run --project src\RadarCoverageMonitor.Ui
```

視窗顯示雷達狀態與同步狀態、目前與建議座標、候選配置、操作員目標、新增雷達表單與紀錄。

## 設定（環境變數）

| 變數 | 預設 | 意義 |
|---|---|---|
| `NATS_URL` | `nats://192.168.50.138:4222` | NATS 伺服器 |
| `NATS_SUBJECT` | `radar.*.raw` | 訂閱的主題 |
| `NATS_TOKEN` | 讀取本機 `nats.conf` | 金鑰不寫進程式碼 |
| `LLM_TIMEOUT_SECONDS` | `30` | 等待 LLM 的上限；`coverage-llm` 的 `COVERAGE_LLM_TIMEOUT`（預設 25）要比它小 |
| `INCLUDE_BASELINE_FOR_LLM` | 開 | 設為 `0` 就不把演算法結果提示給 LLM（實驗變因） |
| `SELECT_BY_WEIGHTED_COVERAGE` | 關 | 設為 `1` 讓操作員目標的加權覆蓋率決定採用誰 |
| `COVERAGE_LOG_DIR` | `文件\RadarCoverageLogs` | 實驗紀錄資料夾，每天一個 `plans-yyyyMMdd.jsonl` |

## 選擇規則

所有有效候選（演算法加上最多 3 個 LLM 候選）中，覆蓋率最高者勝出；差距小於 0.5% 視為相同，改選總移動量較少的；再相同時選演算法。LLM 自報的覆蓋率不被採信，一律由 C# 重算。

## 測試

```powershell
dotnet test RadarCoverageMonitor.sln
```
