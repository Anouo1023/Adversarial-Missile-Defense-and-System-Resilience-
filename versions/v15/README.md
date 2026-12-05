# V15 原始碼

本版本包含三個部分：C# 玩具發射器控制程式、Arduino 雷達韌體，以及 Processing 電腦端雷達顯示程式。依專案提供者說明，展示使用泡棉球。

## 目錄

- `launcher-controller/`：C# 控制程式與專案檔。目標為 .NET Framework 4.7.2，需以 x86 建置。
- `arduino-radar/`：Arduino 雷達程式。需安裝 Servo 與 Ucglib 函式庫；SPI 為 Arduino 函式庫。
- `computer-display/Arduino_Radar_Processing/`：Processing 顯示程式；`data/OCRAExtended-30.vlw` 是程式載入的字型資源。

## 本機設定

- C# 程式預設使用 `COM4`，Processing 程式也預設使用 `COM4`；請依本機序列埠設定調整。
- C# 專案參照 `launcher-controller/lib/USBLib.DLL`。因尚未確認該 DLL 的再散布授權，本版本未附該檔；請從有授權的來源取得後放到指定路徑。
- 本版本未包含 `.vs/`、`bin/`、`obj/` 等 IDE 或建置產物，也未包含備份檔及執行輸出。

## 安全與使用範圍

此專案是教育展示用的泡棉球玩具裝置，不應改裝成可造成傷害的發射器。操作時請勿朝向人或動物，並遵守場地及監督者的安全規範。