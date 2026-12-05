# Integrating LLMs and Multi-Agent Reinforcement Learning for Adversarial Missile Defense and System Resilience
# 融合大語言模型與多智能體強化學習之飛彈防禦與系統韌性研究
</div>

<br>

## 🎥 飛彈防禦影片

<div align="center">
<table>
<tr>
<td align="center" width="50%">

**無鋪設機場圖，防禦成功**
[![飛彈防禦，無鋪設機場圖，防禦成功](https://img.youtube.com/vi/jftYuqhFGHw/hqdefault.jpg)](https://www.youtube.com/watch?v=jftYuqhFGHw)

</td>
<td align="center" width="50%">

**有鋪設機場圖，防禦成功**
[![飛彈防禦，有鋪設機場圖，防禦成功](https://img.youtube.com/vi/NjgICdF_Sy0/hqdefault.jpg)](https://www.youtube.com/watch?v=NjgICdF_Sy0)




</div>

**有鋪設機場圖，防禦失敗，仍在調整參數**
[![飛彈防禦，有鋪設機場圖，仍在調整參數](https://img.youtube.com/vi/G_V4sg_nWus/hqdefault.jpg)](https://www.youtube.com/watch?v=G_V4sg_nWus)

## 💻 程式碼 / Source Code

V15 程式分為玩具發射器控制、Arduino 雷達與電腦端顯示三個部分。各版本原始碼集中在 `versions/`，之後可依序新增 V16、V17，保留舊版內容。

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



