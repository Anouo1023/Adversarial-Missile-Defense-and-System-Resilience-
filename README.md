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


</div>
<hr>

## 💻 程式碼 / Source Code

V18 程式分為 Arduino 雷達、樹莓派轉送程式、NATS 雷達資料檢視器與電腦端雷達顯示四個部分。樹莓派把 Arduino 的雷達資料加上雷達位置後，經 NATS 傳到筆電，由電腦端顯示程式畫在世界座標雷達圖上。程式只接收與顯示資料，不控制發射器。

```text
versions/v18/
├── arduino-radar/
│   └── mini_radar_FINAL_v18.ino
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
└── computer-display/
    └── radar_display_v18/
        ├── radar_display_v18.pde
        ├── README.md
        ├── code/jnats-2.27.0.jar
        └── data/OCRAExtended-30.vlw
```

### V18 相對 V17 的修改

- 世界地圖範圍縮小為 X −150～+150 cm、Y 0～150 cm。
- 雷達座標對應調整：Pi1 (0, 0, 90°)、Pi2 (100, 0, 90°)、Pi4 (−150, 95, 0°)；以約 100 cm 偵測半徑估算，三台覆蓋地圖約 75%。Pi3 不在 V18 配置中。
- 電腦端顯示程式：雷達回報的位置或朝向改變時，自動清除該雷達舊座標下的殘影回波。

### 資料格式

樹莓派發布到 NATS 主題 `radar.<名稱>.raw`（例如 `radar.pi1.raw`），每則訊息一行：

`X,Y,Theta,角度,距離,是否有物體,掃描步進`（例如 `0,0,90,97,68,1,8`）

- `X`、`Y`：雷達位置，單位公分，可為負值。
- `Theta`：雷達面向的方向，0–180 度，從 +X 軸逆時針計算。
- 其餘四欄為 Arduino 原本輸出的資料。

### Arduino 雷達

[雷達韌體](versions/v18/arduino-radar/mini_radar_FINAL_v18.ino)

### 樹莓派轉送程式

[轉送程式與設定說明](versions/v18/raspberry-pi-forwarder/README.md) · [Python 程式](versions/v18/raspberry-pi-forwarder/radar_forwarder.py)

### NATS 雷達資料檢視器

[檢視器與使用說明](versions/v18/radar-nats-viewer/README.md) · [C# 程式](versions/v18/radar-nats-viewer/Program.cs)

### 電腦端雷達顯示

Processing 程式，接收 NATS 資料並顯示世界座標雷達圖（X −150～+150 cm、Y 0～150 cm），最多可同時顯示四台雷達。雷達離線後，最後的回波殘影會存檔（`radar_echo_cache.csv`），下次開啟時自動載入，並標示 `NO SIGNAL`。

[使用說明](versions/v18/computer-display/radar_display_v18/README.md) · [Processing 程式](versions/v18/computer-display/radar_display_v18/radar_display_v18.pde)



