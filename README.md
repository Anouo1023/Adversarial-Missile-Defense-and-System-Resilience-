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
</div>
<hr>

## 💻 程式碼 / Source Code

V15 程式分為玩具發射器控制、Arduino 雷達與電腦端顯示三個部分。

```text
versions/
└── v15/
	├── launcher-controller/
	│   ├── Program.cs
	│   ├── MissileLauncherController.cs
	│   ├── RadarLink.cs
	│   └── ThunderController.csproj
	├── arduino-radar/
	│   └── mini_radar_FINAL_v15.ino
	├── computer-display/
	│   └── Arduino_Radar_Processing/
	│       ├── Arduino_Radar_Processing.pde
	│       └── data/OCRAExtended-30.vlw
	└── README.md
```

### 玩具發射器控制程式

[V15 原始碼與環境說明](versions/v15/README.md) · [C# 程式檔案](versions/v15/launcher-controller/)

### Arduino 雷達

[雷達韌體](versions/v15/arduino-radar/mini_radar_FINAL_v15.ino)

### 電腦端雷達顯示

[Processing 程式](versions/v15/computer-display/Arduino_Radar_Processing/Arduino_Radar_Processing.pde)

### V16 程式碼

V16 包含唯讀 NATS 雷達資料檢視器、Arduino 雷達程式及 Processing 電腦端顯示程式。檢視器不控制發射器。

```text
versions/v16/
├── radar-nats-viewer/
│   ├── Program.cs
│   ├── RadarNatsViewer.csproj
│   └── README.md
├── arduino-radar/
│   └── mini_radar_FINAL_v15/
│       └── mini_radar_FINAL_v15.ino
└── computer-display/
	└── Arduino_Radar_Processing/
		├── Arduino_Radar_Processing.pde
		└── data/OCRAExtended-30.vlw
```

- [NATS 雷達資料檢視器及使用說明](versions/v16/radar-nats-viewer/README.md)
- [Arduino 雷達程式](versions/v16/arduino-radar/mini_radar_FINAL_v15/mini_radar_FINAL_v15.ino)
- [Processing 電腦端顯示程式](versions/v16/computer-display/Arduino_Radar_Processing/Arduino_Radar_Processing.pde)



