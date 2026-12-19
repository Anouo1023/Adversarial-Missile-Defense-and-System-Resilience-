# v19 多雷達覆蓋最佳化：合併規格

> 版本：2026-12-16 合併版
> 來源：①與 Copilot 的討論（v19-design-handoff.md）②另一份施作規格（radar-coverage-spec.md）
> Repo：https://github.com/Anouo1023/Adversarial-Missile-Defense-and-System-Resilience-
> 本文件取代 v19-design-handoff.md，作為後續研發的依據。

---

## 0. 已確定的決策

| # | 議題 | 決定 |
|---|---|---|
| 1 | 場地範圍 | 和 v19 相同：X −150～150 cm、Y 0～150 cm |
| 2 | 馬達控制 | 第一階段**不控制馬達**，只提供建議，由人移動雷達並修改 Pi 設定；程式送指令控制馬達放到第三階段 |
| 3 | LLM 的角色 | 研究重點是「LLM 決策」：**由 LLM 產生候選配置**，一般演算法同時算出基準方案，兼作備案；兩者並排比較，結果記錄成實驗數據 |
| 4 | 語言分工 | **UI 和監控用 C#**；**LLM 寫成小型 Python 服務**（LangChain/LangGraph）；兩邊用 NATS 溝通 |

---

## 1. 目標與範圍

以 v19 雷達資料架構為基礎，在筆電上監控雷達連線狀態。設備離線、恢復或新增時，重新規劃在線雷達的位置，讓場地覆蓋率盡可能提高。

- 本階段只提供位置建議，**不控制馬達**；人照建議移動雷達、修改 Pi 設定後，假設雷達已經在指定位置。
- 研究重點：比較 LLM 決策和一般演算法的覆蓋率、有效率與回應時間。
- v15 的玩具發射器不納入本階段，留到後續階段（見第 11 節）。
- 安全範圍：專案是教育展示，發射器只用泡棉球，不改裝成可傷人的裝置，也不朝向人或動物。

---

## 2. 場地與雷達限制

| 項目 | 規格 |
|---|---|
| 場地 | X：−150～150 cm；Y：0～150 cm（面積 45,000 cm²） |
| 雷達視野 | 半徑 100 cm、視角 180° 的理想半圓，中心線朝 Theta |
| 障礙物 | 暫不考慮 |
| Pi1、Pi2 | 下邊界 y = 0，x ∈ [−150, 150]，朝向固定 90° |
| Pi3 | 右邊界 x = 150，y ∈ [0, 150]，朝向固定 180° |
| Pi4 | 左邊界 x = −150，y ∈ [0, 150]，朝向固定 0° |
| 新增雷達 | 和 Pi1、Pi2 相同：下邊界，朝向 90° |
| 同軌間距 | 下邊界上的所有雷達兩兩至少相距 **30 cm**（暫定），避免碰撞 |

- 覆蓋率 = **所有在線雷達視野的聯集**占場地面積的比例；重疊區域不重複計算。
- 覆蓋率以 **5 cm 網格**估算，畫面要標示為估算值。
- 演算法只求盡量提高覆蓋率，**不宣稱一定找到全域最佳解**。

---

## 3. 系統架構

```
樹莓派 ×N：Arduino ─serial→ radar_forwarder.py ─→ NATS radar.<id>.raw
                                                         │
                     ┌───────────────────────────────────┼──────────────────────┐
                     ▼                                   ▼                      ▼
   C# 覆蓋監控 UI（RadarCoverageMonitor）         v19 Processing 顯示      C# 文字檢視器
   ・心跳監控、狀態機                             （照用，Y 範圍相同）     （照用）
   ・覆蓋率計算（權威實作）
   ・演算法基準方案（同時兼作備案）
   ・驗證 LLM 結果、選出建議
   ・同步確認、實驗紀錄
                     │  ▲
   coverage.plan.request │  │ coverage.plan.reply（NATS request/reply，逾時 30 秒）
                     ▼  │
   Python LLM 服務（coverage-llm）
   ・LangGraph：組 prompt → LLM 產生候選 → 用工具自評 → 結構化輸出
```

設計原則：
- **C# 是權威**：覆蓋率計算、限制驗證、最終選擇都在 C# 完成。Python 服務掛掉或逾時時，C# 自己的演算法照樣能給出建議（系統韌性）。
- **Python 只負責 LLM**：它回傳的結果一律視為「未驗證的候選」。
- Python 也有一份覆蓋率計算，當作 LLM 的工具（讓 LLM 自評、修正）。兩邊用同一組測試資料核對結果（見第 9 節）。

### 為何用 Python 串 LLM，而不是 C#

| 比較項目 | Python | C# |
|---|---|---|
| LangChain／LangGraph | 官方版本（另有 JS/TS 版） | 沒有官方版本，只有社群移植的 LangChain；可改用 Microsoft Agent Framework |
| LLM 服務整合 | 官方文件列出 1000+ 項整合，涵蓋 OpenAI、Azure、Anthropic、Ollama | Microsoft Agent Framework 同樣支援 OpenAI、Azure OpenAI、Anthropic、Ollama |
| 結構化輸出與工具 | Pydantic + `with_structured_output`、`@tool` | Agent Framework 有 `RunAsync<T>`、`AIFunctionFactory`，但不是 LangChain 的寫法 |
| 實驗迭代 | 改 prompt、換模型不必重新編譯；可用 notebook 分析 JSONL 紀錄 | 若寫在 UI 程式裡，每次修改都要重新編譯、重新啟動 UI |
| 既有程式 | 樹莓派 forwarder 已經是 Python（nats-py） | v15 控制程式、v19 檢視器是 C# |

- 結論：需求指定 LangChain／LangGraph，而官方只有 Python 和 JS/TS 版；LLM 部分著重實驗，需要常改 prompt、換模型。UI、監控和權威計算留在 C#，沿用既有經驗、保持穩定；兩邊用 v19 已有的 NATS 溝通。
- LLM 服務整合、結構化輸出與工具這兩項，兩邊都做得到，不是選 Python 的理由。
- 替代方案：若需求放寬為任何圖形式 LLM 框架，可全用 C# + Microsoft Agent Framework，省去跨語言的代價。
- 查證來源（2026-12-17）：[LangGraph repo](https://github.com/langchain-ai/langgraph)、[LangChain Python 整合](https://docs.langchain.com/oss/python/integrations/providers/overview)、[tryAGI/LangChain](https://github.com/tryAGI/LangChain)、[Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/overview/)、[結構化輸出](https://learn.microsoft.com/en-us/agent-framework/agents/structured-outputs)。
- 代價與對策：
  - 覆蓋率計算有兩份實作 → 用同一組一致性測試資料核對。
  - 多一個要啟動的行程 → Python 沒回應時，C# 改用演算法備案。
  - 跨語言訊息 → 用 JSON 定義 request/reply，並帶 `state_version` 防止採用過期結果。

---

## 4. NATS 主題與訊息格式

| 主題 | 方向 | 內容 |
|---|---|---|
| `radar.<id>.raw` | Pi → 全部 | 沿用 v19：`X,Y,Theta,angle,distance,isObj,scanStep` |
| `coverage.plan.request` | C# → Python（request） | JSON，見下方 |
| （request 的 reply） | Python → C# | JSON，見下方 |
| `coverage.plan.result` | C# → 全部 | 最終建議（JSON），讓其他程式（例如後續的顯示程式）也能取得 |

### 有效雷達資料
一筆 raw 訊息符合以下全部條件才算有效，也才能當作心跳：
- 正好 7 個整數欄位。
- Theta 0～180、angle 0～180、distance > 0（和 v19 顯示程式相同）。
- 主題中的 `<id>` 是已登記的雷達編號。

### `coverage.plan.request`
```json
{
  "request_id": "2026-12-16T13:30:05.123Z-0007",
  "state_version": 7,
  "trigger": "offline | recovered | added | operator | startup",
  "field": {"x_min": -150, "x_max": 150, "y_min": 0, "y_max": 150, "grid_cm": 5},
  "min_gap_cm": 30,
  "radars": [
    {"id": "pi1", "online": true, "rail": {"axis": "x", "fixed": 0, "min": -150, "max": 150},
     "theta": 90, "radius": 100, "current": {"x": -100, "y": 0}},
    {"id": "pi3", "online": false, "rail": {"axis": "y", "fixed": 150, "min": 0, "max": 150},
     "theta": 180, "radius": 100, "current": {"x": 150, "y": 75}}
  ],
  "operator_goal": "優先保護左上角（可為 null）",
  "baseline": {"layout": {"pi1": -90, "pi2": 60, "pi4": 80}, "coverage": 0.0}
}
```
- `baseline` 是 C# 演算法的結果，可以提供給 LLM 參考（實驗時可以設定要不要提供，用來比較 LLM 自己規劃的能力）。

### reply
```json
{
  "request_id": "…",
  "state_version": 7,
  "model": "模型名稱",
  "candidates": [
    {"layout": {"pi1": -100, "pi2": 50, "pi4": 75},
     "zones": [{"x": [-150, 0], "y": [75, 150], "w": 3}],
     "reason": "說明文字"}
  ],
  "latency_ms": 8200,
  "error": null
}
```
- `layout`：雷達編號 → 軌道上的位置（cm）。朝向是固定的，不讓 LLM 輸出。
- `zones`：只有在有 `operator_goal` 時才使用，是 LLM 把自然語言轉成的加權區域。
- 最多回傳 3 個候選。

---

## 5. 心跳與狀態機（C#）

每台雷達的狀態：

| 狀態 | 進入條件 |
|---|---|
| 在線 | 有效資料持續抵達 |
| 離線 | 超過 **5 秒**沒收到有效資料 → 重新計算配置 |
| 恢復確認中 | 離線後又收到有效資料；要**連續穩定 10 秒**才回到在線並重新計算（避免斷斷續續時一直重算） |
| 不穩定 | 1 分鐘內離線 3 次以上；畫面加註警告，並在 request 中標示，交給 LLM 判斷要不要當作在線 |
| 等待設定同步 | 已經發出建議，但 Pi 回報的座標還和建議不一致 |
| 已同步 | Pi 回報的座標和建議一致 |

- 離線的雷達不納入覆蓋率；全部離線時顯示「無可用雷達」，覆蓋率 0%。
- 心跳只能確認資料有沒有持續抵達，不能保證感測結果正確。
- 顯示程式的 NO SIGNAL（2 秒）只是畫面用途，和這裡的 5 秒判定是分開的。

---

## 6. 配置計算流程

1. 觸發（離線、恢復、新增、操作員指令、啟動）→ `state_version` 加 1。
2. C# **立刻**用演算法算出基準方案並顯示，標示為「演算法（暫定）」。
3. 同時對 Python 服務送 `coverage.plan.request`。
4. 收到 reply 後：
   - `state_version` 不是最新的 → **捨棄過期結果**。
   - 逐一驗證每個候選：雷達編號存在且在線、位置在軌道範圍內、下邊界的雷達兩兩相距 ≥ 30 cm。
   - 用 C# 重新計算每個有效候選的覆蓋率（不採信 LLM 自己報的數字）。
5. 選出最終建議：所有有效候選（LLM 的加上演算法的）中**覆蓋率最高者**；覆蓋率相同（差距 < 0.5%）時，選**總移動量 Σ|Δ|** 較小的。
6. **30 秒內沒有回應**，或全部候選都無效時，採用演算法方案，並標示原因（逾時、格式錯誤、違反限制……）。
7. 計算期間狀態又改變時，以最新狀態重來。

### 演算法（C#，基準方案兼備案）
- 每台雷達的變數只有軌道上的一個位置；以 5 cm 網格估算覆蓋率。
- 用座標下降法加上多次隨機起點（例如 20 次）；下邊界多台雷達依 x 排序，並保持間距限制。
- 雷達數量可以變動（支援新增），所以不事先查表，每次都即時計算。4～6 台、5 cm 網格的計算量很小。

### Python LLM 服務（LangGraph）
```
receive → build_prompt → llm_propose（with_structured_output）
        → self_check（工具：evaluate_layout，算覆蓋率並檢查限制）
        → 不合格或覆蓋率太差時重提（最多 2 次）→ reply
```
- 用 Pydantic 定義輸出格式；整體要在 30 秒內完成，超時就回傳 `error`。
- 有 `operator_goal` 時，LLM 同時輸出 `zones`；C# 會顯示一般覆蓋率和加權覆蓋率兩個數字。
- LLM 服務（OpenAI、Azure、本機 Ollama…）尚未指定，設計成可以替換。

---

## 7. 建議與套用流程（人工）

1. C# UI 顯示各雷達的狀態、目前座標和朝向。
2. 顯示建議座標、調整前後的估算覆蓋率、結果來源（LLM 或演算法），以及 LLM 的說明。
3. 人照建議移動雷達，並修改該 Pi 的位置設定（service 檔的 `RADAR_X`、`RADAR_Y`），再重新啟動轉送程式。
4. Pi 重新開始傳送後，檢查 raw 前三欄是否和建議一致。
5. 一致就標示「已同步」，視為雷達已抵達；v19 畫面繼續使用 **Pi 傳來的座標**。
6. 還不一致時顯示「等待設定同步」，不得誤標為已完成。

---

## 8. 新增雷達

在 C# UI 輸入：
- 不重複的雷達編號（同時決定 NATS 主題 `radar.<id>.raw`）。
- 視野半徑：本階段固定 100 cm。
- 初始座標：必須在下邊界（y = 0，x 在 −150～150），且和其他下邊界雷達相距 ≥ 30 cm。
- 朝向：固定 90°。

新增後開始監控；收到有效資料後才納入覆蓋計算。

---

## 9. 實驗紀錄（著重 LLM 決策）

每次規劃寫一筆 JSONL 紀錄：
- 時間、觸發原因、`state_version`、在線雷達集合、操作員指令。
- 演算法方案：配置、覆蓋率、計算時間。
- LLM 結果：模型、每個候選的配置、自報覆蓋率、C# 驗證結果（有效或無效及原因）、C# 重算的覆蓋率、回應時間、是否逾時。
- 最終採用的來源和覆蓋率、總移動量。
- 是否提供 baseline 給 LLM（實驗變因）。

分析指標：LLM 的有效率、覆蓋率和演算法的差距、回應時間分布、逾時比例。

**一致性測試**：準備一組固定的配置和預期覆蓋率（JSON 測試資料），C# 和 Python 的覆蓋率計算都要通過，確保兩邊算出的數字相同。

---

## 10. 需要修改或新增的程式

### A. `raspberry-pi-forwarder/radar_forwarder.py`（小改，必要）
- v19 把 `SUBJECT="radar.pi1.raw"` 和連線名稱寫死，Pi2～Pi4 直接複製就會全部用 pi1 的主題發布。
- 改成從環境變數 `RADAR_ID` 組出主題和連線名稱；位置仍然從 `RADAR_X/Y/THETA` 讀（人工修改 service 檔）。

### B. systemd service 檔（改設定）
| Pi | RADAR_ID | 位置變數 | 固定值 |
|---|---|---|---|
| 1 | pi1 | RADAR_X（−150～150） | Y=0, Theta=90 |
| 2 | pi2 | RADAR_X（−150～150） | Y=0, Theta=90 |
| 3 | pi3 | RADAR_Y（0～150） | X=150, Theta=180 |
| 4 | pi4 | RADAR_Y（0～150） | X=−150, Theta=0 |

Pi3 的 v17 舊座標（250, 150, 180）要改成 x=150、Theta=180。

### C. `RadarCoverageMonitor/`（新增，C#）
- NATS 訂閱 `radar.*.raw`、心跳與狀態機、覆蓋率計算、演算法、驗證、選擇、同步確認、新增雷達、實驗紀錄、UI。
- NATS 用 `NATS.Client.Core`（和 v19 檢視器同一套件）。

### D. `coverage-llm/`（新增，Python）
- 訂閱 `coverage.plan.request` 並回覆；LangGraph 流程、Pydantic 輸出格式、`evaluate_layout` 工具、LLM 服務設定。

### E. 先不改
- Arduino 程式、v19 Processing 顯示程式（場地範圍相同）、C# 文字檢視器。

---

## 11. 後續階段

### 第二階段：加回玩具發射器
- 沿用 v15 的 C# 控制邏輯，**不經過 LLM**，並加上需要人手動按的解鎖開關。
- 待決：發射器在世界座標中的位置和朝向，以及怎麼使用多台雷達的資料。

### 第三階段：程式控制馬達（開環）
- 新主題 `radar.<id>.cmd.move`（request/reply），請求 `X,Y,Theta`，回覆 `OK` 或 `ERR,<原因>`（OK 只代表 Pi 收到）。
- Pi 端：檢查目標在軌道上 → `motor.move_to()`（不等回報）→ 更新位置並寫入 `~/radar-nats-forwarder/pose` 檔 → 回覆 OK；預計移動期間暫停發布 raw。
- 馬達不回報座標，「目前位置」以最後一次指令為準。
- 同軌雷達依序移動避免相撞：都往右時先移最右邊那台，都往左時先移最左邊那台。
- 風險：少走步或卡住時無法得知；之後可以加限位開關歸零，改成閉環。

---

## 12. 驗收條件

1. 雷達超過 5 秒沒送有效資料時顯示離線，並重新計算；恢復時，經過 10 秒穩定確認後重新計算。
2. 所有建議位置都符合各雷達的軌道限制，朝向固定朝場地內側，下邊界雷達兩兩相距 ≥ 30 cm。
3. 覆蓋率以在線雷達視野的聯集計算，重疊區不重複計算，畫面標示為 5 cm 網格估算值。
4. LLM 超過 30 秒沒回應、格式錯誤，或 Python 服務沒有啟動時，演算法方案仍能產生符合限制的建議。
5. LLM 的每個候選都經過 C# 驗證並重算覆蓋率；無效候選不會被採用，並記錄原因。
6. 覆蓋率相同時，採用總移動量較少的配置。
7. 計算期間狀態改變時，過期結果會被捨棄。
8. Pi 傳送的座標尚未更新時，畫面明確顯示「等待設定同步」。
9. 新增雷達後，可以辨識其編號、監控心跳並納入計算。
10. 4 台 Pi 各自用自己的 `radar.<id>.raw` 主題發布。
11. 每次規劃都寫入實驗紀錄；C# 和 Python 的覆蓋率計算都通過同一組一致性測試。

---

## 13. 待決事項

1. LLM 服務和模型的選擇。
2. 同軌最小間距（暫定 30 cm）。
3. 實際偵測半徑：Arduino 顯示範圍是 120 cm、紅點門檻是 100 cm，本規格先用 100 cm。
4. 多台 HC-SR04 頻率相同，視野重疊時可能互相干擾，需要實測。
5. 新增雷達的數量上限。

---

## 附錄 A：v19 已知問題（研發時順便留意）
1. `SUBJECT` 寫死成 pi1（第 10 節 A 會修）。
2. 假回波：Arduino 一輪結束、`is_obj==1` 時，會送出角度 0 或 180 的結束訊號，距離沿用上一次的值；顯示程式不看 isObj，會畫出假的紅點。
3. 聲速係數 `dur*0.036/2` 比實際聲速（約 0.0343 cm/µs）大 5%，距離被高估。
4. 每 60 ms 才測一次，馬達轉到新角度後也沒等待，角度和距離可能對不上。
5. 顯示程式：NATS 執行緒和繪圖執行緒同時讀寫回波陣列；用 `size()%4` 配色可能重複；遠距黃點會蓋到其他雷達的區域。

## 附錄 B：v15 重點（第二階段參考）
- C# .NET Framework 4.7.2 x86，需要自行取得 USBLib.DLL；Arduino 程式和 v19 完全相同。
- 流程：
  1. 水平校正：先到左限位定為 0，再到右限位計時全程時間。
  2. RadarLink 只把 `isobj==1 && scanStep==2` 的讀值當成偵測，取角度第二小和第二大當物體邊界。
  3. 換算：邊界各外擴 7.5°，查實機打靶校出的權重表做加權，扣掉發射器相對雷達的偏移（−20 cm），用 atan2 算角度，再依 270° 行程換成 0～1。
  4. 用時間推算位置轉動，發射約 2.5 秒，最後在 finally 裡回正。
- 已知問題：
  1. `WeightMinValues` 裡的 `0.15s` 無法編譯，應為 `0.15`。
  2. C# 和 Processing 都開 COM4。
  3. 舊版 Processing 只切第一個逗號，`68,1,8` 會解析成 6818。
  4. RadarLink 邊界判斷用開區間，0 和 180 的結束訊號被丟掉。
  5. `OnDataReceived` 每次只讀一行，可能逐漸落後。
  6. 有幾處註解和程式不一致。
