# Integrating LLMs and Multi-Agent Reinforcement Learning for Adversarial Missile Defense and System Resilience
# 融合大語言模型與多智能體強化學習之飛彈防禦與系統韌性研究

<br>

<h2 align="center">🎥 飛彈防禦影片</h2>

<div align="center">

**無鋪設機場圖，防禦成功**

[![飛彈防禦，無鋪設機場圖，防禦成功](https://img.youtube.com/vi/jftYuqhFGHw/hqdefault.jpg)](https://www.youtube.com/watch?v=jftYuqhFGHw)

<br>

**有鋪設機場圖，防禦成功**

[![飛彈防禦，有鋪設機場圖，防禦成功](https://img.youtube.com/vi/NjgICdF_Sy0/hqdefault.jpg)](https://www.youtube.com/watch?v=NjgICdF_Sy0)

<br>

**有鋪設機場圖，防禦失敗，仍在調整參數**

[![飛彈防禦，有鋪設機場圖，仍在調整參數](https://img.youtube.com/vi/G_V4sg_nWus/hqdefault.jpg)](https://www.youtube.com/watch?v=G_V4sg_nWus)


<br>

**NATS傳輸 Demo**

[![NATS傳輸Demo](https://img.youtube.com/vi/olChd3wO7Gg/hqdefault.jpg)](https://www.youtube.com/watch?v=olChd3wO7Gg)
<br>

**NATS螢幕顯示傳輸 Demo**

[![NATS螢幕顯示傳輸Demo](https://img.youtube.com/vi/XMOolC1eCdo/hqdefault.jpg)](https://www.youtube.com/watch?v=XMOolC1eCdo)


<br>

**螢幕顯示世界地圖 Demo**

[![螢幕顯示世界地圖Demo](https://img.youtube.com/vi/A7LHXy84nFE/hqdefault.jpg)](https://www.youtube.com/watch?v=A7LHXy84nFE)

<br>

**實體配置世界地圖 Demo**

[![實體配置世界地圖Demo](https://img.youtube.com/vi/tZ8WBeI-cwQ/hqdefault.jpg)](https://www.youtube.com/watch?v=tZ8WBeI-cwQ)

<br>

**減少雷達後使用LLM調整座標**

[![減少雷達後使用LLM調整座標](https://img.youtube.com/vi/ibXFlop0Dmw/hqdefault.jpg)](https://www.youtube.com/watch?v=ibXFlop0Dmw)

<br>

**增加雷達後使用LLM調整座標**

[![增加雷達後使用LLM調整座標](https://img.youtube.com/vi/upyx3wjwCiQ/hqdefault.jpg)](https://www.youtube.com/watch?v=upyx3wjwCiQ)

</div>
<hr>

## 💻 程式碼 / Source Code

V19 程式分為 Arduino 雷達、樹莓派轉送程式、NATS 雷達資料檢視器、電腦端雷達顯示，以及新增的覆蓋監控（C#）與 LLM 服務（Python）。樹莓派把 Arduino 的雷達資料加上雷達位置後，經 NATS 傳到筆電。覆蓋監控追蹤每台雷達的連線狀態，在雷達離線、恢復或新增時重新規劃雷達位置，讓場地覆蓋率盡可能提高；LLM 也會提出候選配置，與一般演算法比較並記錄成實驗數據。電腦端顯示程式把雷達畫在世界座標雷達圖上，並依計畫移動雷達。程式只提供位置建議，不控制馬達，也不控制發射器。

```text
versions/v19/
├── arduino-radar/
│   ├── mini_radar_FINAL_v19/mini_radar_FINAL_v19.ino
│   └── mini_radar_FINAL_v19_newkit/mini_radar_FINAL_v19_newkit.ino
├── raspberry-pi-forwarder/
│   ├── radar_forwarder.py
│   ├── radar-nats-forwarder.service
│   ├── radar-nats-forwarder-pi2.service
│   ├── radar-nats-forwarder-pi3.service
│   ├── radar-nats-forwarder-pi4.service
│   └── README.md
├── radar-nats-viewer/
│   ├── Program.cs
│   ├── RadarNatsViewer.csproj
│   └── README.md
├── computer-display/
│   └── radar_display_v19/
│       ├── radar_display_v19.pde
│       ├── README.md
│       ├── code/jnats-2.27.0.jar
│       └── data/OCRAExtended-30.vlw
├── RadarCoverageMonitor/      覆蓋監控（C#）：監控視窗、心跳、覆蓋率、演算法、實驗紀錄
├── coverage-llm/              LLM 服務（Python）：向 OpenAI 要候選配置
├── shared-test-data/          C# 與 Python 共用的測試資料
├── docs/                      規格文件
└── README.md
```

### V19 相對 V18 的修改

- 樹莓派轉送程式：NATS 主題與連線名稱由環境變數 `RADAR_ID` 決定，四台各有自己的 service 檔；Pi3 的座標改為 (150, 95, 180°)。
- 新增覆蓋監控 `RadarCoverageMonitor`：5 秒沒有有效資料判定離線，恢復後穩定 10 秒才算在線；以 5 cm 網格估算覆蓋率（估算值）；同一軌道的雷達至少相距 30 cm；最多 5 台。
- 新增 LLM 服務 `coverage-llm`：用 LangGraph 向 OpenAI 要候選配置。LLM 的結果一律由 C# 重新驗證並重算覆蓋率；逾時或無效時採用演算法方案。
- 電腦端顯示程式：不再保留殘影，開啟時沒有雷達；雷達 5 秒沒資料就從畫面移除；依監控的計畫座標顯示雷達並滑過去。
- 新增 Arduino 新版套件版本（Adafruit ST7735）；舊版韌體與 V18 完全相同。

### 資料格式

樹莓派發布到 NATS 主題 `radar.<名稱>.raw`（例如 `radar.pi1.raw`），每則訊息一行：

`X,Y,Theta,角度,距離,是否有物體,掃描步進`（例如 `0,0,90,97,68,1,8`）

- `X`、`Y`：雷達位置，單位公分，可為負值。
- `Theta`：雷達面向的方向，0–180 度，從 +X 軸逆時針計算。
- 其餘四欄為 Arduino 原本輸出的資料。

### Arduino 雷達

[舊版套件韌體](versions/v19/arduino-radar/mini_radar_FINAL_v19/mini_radar_FINAL_v19.ino) · [新版套件韌體](versions/v19/arduino-radar/mini_radar_FINAL_v19_newkit/mini_radar_FINAL_v19_newkit.ino)

### 樹莓派轉送程式

[轉送程式與設定說明](versions/v19/raspberry-pi-forwarder/README.md) · [Python 程式](versions/v19/raspberry-pi-forwarder/radar_forwarder.py)

### NATS 雷達資料檢視器

[檢視器與使用說明](versions/v19/radar-nats-viewer/README.md) · [C# 程式](versions/v19/radar-nats-viewer/Program.cs)

### 覆蓋監控與 LLM 服務

[V19 總說明](versions/v19/README.md) · [覆蓋監控（C#）](versions/v19/RadarCoverageMonitor/README.md) · [LLM 服務（Python）](versions/v19/coverage-llm/README.md) · [規格](versions/v19/docs/v19-radar-coverage-spec.md)

**LLM 思考強度實測**（`gpt-6-luna`，同一份請求，每種強度各跑一次）：

![LLM 思考強度比較：耗時與候選覆蓋率](versions/v19/docs/images/reasoning-effort-comparison.png)

每種強度只測了一次，結果有隨機性，不能當作統計結論；請求帶有「優先保護左上角」的操作員目標，會讓候選偏向左上而壓低純覆蓋率。覆蓋率皆為 5 cm 網格估算值，由 C# 重新計算。在 30 秒限制內建議使用 `low`。

### 電腦端雷達顯示

Processing 程式，接收 NATS 資料並顯示世界座標雷達圖（X −150～+150 cm、Y 0～150 cm），最多可同時顯示四台雷達。不保留殘影：開啟時沒有雷達，雷達 5 秒沒資料就從畫面移除；也會訂閱覆蓋監控的計畫，讓雷達滑到建議座標。

[使用說明](versions/v19/computer-display/radar_display_v19/README.md) · [Processing 程式](versions/v19/computer-display/radar_display_v19/radar_display_v19.pde)



