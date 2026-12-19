# v19：多雷達覆蓋最佳化

四台樹莓派各接一個 Arduino 超音波雷達，經 NATS 把資料傳到筆電。筆電上的程式監控每台雷達的連線狀態，並在雷達離線、恢復或新增時，重新規劃在線雷達的位置，讓場地覆蓋率盡可能提高。LLM 也會提出候選配置，與一般演算法並排比較，並記錄成實驗數據。

> 本版**只提供位置建議，不控制馬達**。人照建議移動雷達，再修改該台 Pi 的座標設定。
> 專案為教育展示，發射器只用泡棉球，不朝向人或動物。

## 資料夾

| 資料夾 | 內容 | 語言 |
|---|---|---|
| [arduino-radar](arduino-radar) | 雷達韌體：舊版套件（Ucglib）與新版套件（Adafruit ST7735）兩種 | Arduino |
| [raspberry-pi-forwarder](raspberry-pi-forwarder) | 樹莓派轉送程式與四台的 systemd 設定，每台用 `RADAR_ID` 決定 NATS 主題 | Python |
| [computer-display](computer-display) | 雷達座標顯示（`radar_display_v19`），也依監控的計畫移動雷達 | Processing 3 |
| [RadarCoverageMonitor](RadarCoverageMonitor) | 監控視窗、心跳狀態機、覆蓋率與演算法、計畫選擇、實驗紀錄 | C# (.NET 8) |
| [coverage-llm](coverage-llm) | 向 OpenAI 要候選配置的小型服務（LangGraph） | Python |
| [radar-nats-viewer](radar-nats-viewer) | 唯讀的 NATS 文字檢視器 | C# (.NET 8) |
| [shared-test-data](shared-test-data) | C# 與 Python 共用的測試資料 | JSON |
| [docs](docs) | 規格文件 | Markdown |

## 資料流

```
Arduino ─序列埠→ radar_forwarder.py ─→ NATS  radar.<id>.raw   （X,Y,Theta,angle,distance,isObj,scanStep）
                                         │
            ┌────────────────────────────┼───────────────────────────┐
            ▼                            ▼                           ▼
   RadarCoverageMonitor            Processing 顯示             C# 文字檢視器
   · 心跳：5 秒無資料＝離線，
     恢復後穩定 10 秒才算在線
   · 演算法算出基準方案
   · 問 LLM ──coverage.plan.request──→ coverage-llm ──→ OpenAI
   · C# 驗證並重算每個候選，選覆蓋率最高者
   · 發布 coverage.plan.result ──────────→ Processing 顯示（雷達滑到新座標）
   · 每一輪寫入 JSONL 實驗紀錄
```

C# 是權威：LLM 的結果一律視為未驗證的候選，由 C# 檢查軌道範圍與間距並重新計算覆蓋率。LLM 逾時、失敗或結果無效時，直接採用演算法方案。

## 場地與限制

- 場地：X −150～150 cm、Y 0～150 cm；覆蓋率以 5 cm 網格估算，**是估算值**。
- 雷達視野：半徑 100 cm 的理想半圓，朝向固定。
- 軌道：Pi1、Pi2 在下邊界（朝 90°），Pi3 在右邊界（朝 180°），Pi4 在左邊界（朝 0°）。
- 同一條軌道上的雷達至少相距 30 cm；雷達最多 5 台，可再新增一台下邊界雷達。

## 快速開始

1. 在筆電啟動 NATS 伺服器；樹莓派開機後轉送服務會自動啟動（見 [raspberry-pi-forwarder/README.md](raspberry-pi-forwarder/README.md)）。
2. 啟動 LLM 服務（可省略，沒有它時只用演算法）：

   ```powershell
   cd coverage-llm
   python -m venv .venv
   .\.venv\Scripts\python.exe -m pip install -e ".[dev]"
   $env:OPENAI_API_KEY = "<你的金鑰>"        # 只放環境變數，不寫進檔案
   $env:OPENAI_REASONING_EFFORT = "low"      # 實測 low 約 8 秒，預設強度約 35 秒會逾時
   .\.venv\Scripts\python.exe -m coverage_llm
   ```

3. 啟動監控視窗：

   ```powershell
   dotnet run --project RadarCoverageMonitor\src\RadarCoverageMonitor.Ui
   ```

   主控台版：`dotnet run --project RadarCoverageMonitor\src\RadarCoverageMonitor.App`。
4. 用 Processing 3.3.7 開啟 `computer-display\radar_display_v19\radar_display_v19.pde` 並執行。

## 測試

```powershell
dotnet test RadarCoverageMonitor\RadarCoverageMonitor.sln
cd coverage-llm; .\.venv\Scripts\python.exe -m pytest
```

C# 與 Python 各有一份覆蓋率計算，兩邊都必須通過 `shared-test-data/coverage-vectors.json`。真正呼叫 OpenAI 的部分不在自動測試內（需要金鑰且會產生費用）。

## 機密資料

- **不要提交**：OpenAI 金鑰、NATS token、Pi 的密碼、`nats.conf`。這些都只放在環境變數或各機器上，`.gitignore` 已排除常見檔名。
- 曾經在對話中貼出過的金鑰或密碼，請視為外洩並更換。
- Processing 本體（約 245 MB）不在版本控制內，請另外安裝 Processing 3.3.7。

## LLM 思考強度實測

`gpt-6-luna`，同一份請求（pi1、pi2、pi4 在線，帶「優先保護左上角」的操作員目標並附演算法基準），每種強度各跑一次：

![LLM 思考強度比較：耗時與候選覆蓋率](docs/images/reasoning-effort-comparison.png)

- 預設強度約 35 秒，超過 C# 的 30 秒上限，實際使用會逾時；`low` 約 8.7 秒，`medium` 約 20 秒。
- 沒有任何強度的最佳候選勝過演算法基準（75.3%）；想得越久並不代表覆蓋率越高。
- 每種強度只測了一次，結果有隨機性；操作員目標會讓候選偏向左上而壓低純覆蓋率。要認真比較，需用實驗紀錄（JSONL）重複多次，並分有目標與無目標兩種情況。
- 覆蓋率皆為 5 cm 網格估算值，由 C# 重新計算。

## 已知限制

- 實測中 LLM 的候選覆蓋率沒有勝過演算法基準，原因之一是尚未把「加權覆蓋率」作為選擇依據（預設只顯示；`SELECT_BY_WEIGHTED_COVERAGE=1` 可啟用）。
- 雷達離線後，畫面要等偵測（5 秒）加上 LLM 回覆（約 8～16 秒）才會移到新座標。
- Processing 畫面上的雷達「移動」只是顯示，Pi 仍依 service 檔回報座標。
- 規格第 13 節的待決事項中，多台 HC-SR04 的互相干擾尚未實測。
