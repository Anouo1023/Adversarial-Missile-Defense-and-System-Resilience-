using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace ThunderController
{
    /// <summary>
    /// 主程式：連接飛彈發射器 + 雷達模組，雷達偵測到物體進入後離開警戒範圍時，
    /// 自動把發射器轉向對應角度並開火。
    ///
    /// 整體流程：
    ///   1. 等待發射器 USB 裝置連線
    ///   2. 校正水平可動範圍（轉到左右底、量測全程時間）
    ///   3. 開啟雷達序列埠
    ///   4. 進入主迴圈：持續幫浦 Windows 訊息（USB 裝置需要），
    ///      同時輪詢是否有新的雷達偵測事件，有的話就瞄準＋開火
    /// </summary>
    internal static class Program
    {
        // ==== 可調整參數 ====

        /// <summary>雷達 Arduino 的序列埠名稱，請依「裝置管理員」實際看到的埠號調整。</summary>
        private const string RadarPortName = "COM4";
        private const int RadarBaudRate = 9600;

        /// <summary>
        /// 雷達伺服器安裝方向跟發射器左右轉向的對應關係。
        /// 如果實測發現發射器轉到跟雷達畫面上顯示的方向相反，把這個改成 true。
        /// （這個對應關係跟硬體實際怎麼擺放有關，沒辦法用程式自動判斷，
        /// 需要第一次接上實機時手動測試確認一次。）
        ///
        /// ★ 已依實機測試結果改為 true：發射器原本轉的方向跟雷達偵測到
        /// 物體的方向相反，代表雷達的伺服角度 0°/180° 跟發射器的左/右限位
        /// 剛好是反過來對應的，翻轉這個旗標後 RadarDetectionToNormalized()
        /// 換算出來的目標位置就會左右對調，兩邊的方向就會一致。
        /// </summary>
        private const bool InvertRadarMapping = true;

        /// <summary>
        /// 發射器水平方向左限到右限之間，實際的物理可動角度。用量角器實測
        /// 得出，MissileLauncherController 沒辦法自己量出這個數字（只有限位
        /// 開關、沒有角度感測器），一定要手動量測並填在這裡。
        /// 這個值直接影響 RadarDetectionToNormalized() 的換算是否正確：發射器
        /// 實際可動角度（270°）比雷達視野（180°）寬，如果不設定這個值、
        /// 誤用雷達的 180° 硬套用線性比例，算出來的轉動量會系統性地偏小。
        /// </summary>
        private const double LauncherHorizontalRangeDegrees = 270.0;

        /// <summary>
        /// 發射器相對於雷達的水平位移（公分），正值代表發射器在雷達的右邊。
        /// 用捲尺實測得出，MissileLauncherController 沒辦法自己量出這個
        /// 數字，只能用手動輸入。這個值連同角度一起決定 RadarDetectionToNormalized()
        /// 換算出來的目標方向是否準確——雷達位置跟發射器位置不同，物體距離
        /// 越近，這段位移造成的視差影響就越大。
        /// </summary>
        private const double RadarOffsetRightCm = 0.0;

        /// <summary>
        /// 發射器相對於雷達的前後位移（公分），正值代表發射器在雷達前方。
        /// 目前先設 0（假設兩者前後對齊），之後實際量測有落差的話直接改
        /// 這個數字即可，不需要改任何其他程式碼。
        /// </summary>
        private const double RadarOffsetForwardCm = -20.0;

        /// <summary>
        /// 偵測到物體後，多久內不再接受新的偵測事件並觸發開火。
        /// 避免同一個物體在警戒距離邊緣徘徊、被連續多次觸發（原版
        /// Form_Fidget.cs 用 Firing/Fired/nFire 這幾個旗標達到類似效果，
        /// 這裡用一個簡單的時間冷卻取代）。也對應到實體發射器本身連續
        /// 開火需要的機構重置時間。
        /// </summary>
        private static readonly TimeSpan FireCooldown = TimeSpan.FromSeconds(3);

        /// <summary>設為 false 可完全停用開火冷卻，每次偵測都會嘗試瞄準並發射。</summary>
        private static readonly bool EnableFireCooldown = false;

        /// <summary>
        /// 使用 Stopwatch.GetTimestamp() 的單調時鐘計數值做冷卻比較，避免系統時鐘
        /// 被手動調整或 NTP 校時導致冷卻判斷錯亂。
        /// </summary>
        private static readonly long FireCooldownTicks = (long)(FireCooldown.TotalSeconds * Stopwatch.Frequency);

        /// <summary>連線等待逾時秒數。</summary>
        private const int DeviceWaitTimeoutSeconds = 10;

        [STAThread]
        private static void Main()
        {
            // 讓 Ctrl+C 不要直接粗暴終止程式，而是設一個旗標讓主迴圈自己收尾，
            // 這樣 using 區塊的 Dispose()（會送 STOP、關閉序列埠、釋放 USB
            // 註冊）才保證會執行到，不會讓馬達停在通電狀態或序列埠沒關好。
            bool running = true;
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                Console.WriteLine();
                Console.WriteLine("收到 Ctrl+C，準備安全結束（請稍候）...");
                running = false;
            };

            using (var launcher = new MissileLauncherController())
            using (var radar = new RadarLink(RadarPortName, RadarBaudRate))
            {
                launcher.InvertRadarMapping = InvertRadarMapping;
                launcher.HorizontalRangeDegrees = LauncherHorizontalRangeDegrees;
                launcher.RadarOffsetRightCm = RadarOffsetRightCm;
                launcher.RadarOffsetForwardCm = RadarOffsetForwardCm;

                bool needsRecalibration = false;

                launcher.Connected += (s, e) =>
                {
                    Console.WriteLine("[裝置] 飛彈發射器已連線");
                    // OnDeviceArrived 內部已經清空了舊的校正狀態，這裡標記需要
                    // 重新校正，讓主迴圈在下一輪處理雷達事件前先確認校正完成，
                    // 而不是在校正完成前就冒然瞄準（那樣算出來的轉動角度會是錯的）。
                    needsRecalibration = true;
                };
                launcher.Disconnected += (s, e) =>
                {
                    Console.WriteLine("[裝置] 飛彈發射器已移除，等待重新連線...");
                };

                launcher.Connect();

                Console.WriteLine("等待飛彈發射器連線中...（請確認已插上 USB）");
                if (!WaitForDevice(launcher, DeviceWaitTimeoutSeconds))
                {
                    Console.WriteLine("等待逾時，找不到發射器裝置，程式結束。");
                    return;
                }

                if (!CalibrateOrExit(launcher))
                    return;
                needsRecalibration = false;

                launcher.AimHorizontalTo(0.5); // 校正完先回中間待命，作為預設瞄準原點

                Console.WriteLine($"正在開啟雷達序列埠 {RadarPortName}（{RadarBaudRate} baud）...");
                try
                {
                    radar.Open();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"開啟雷達序列埠失敗：{ex.Message}");
                    Console.WriteLine("請確認：1) Arduino 已插上並上傳好韌體 2) 埠號正確（可到裝置管理員確認）");
                    Console.WriteLine("       3) 沒有其他程式（例如 Arduino IDE 的序列埠監控視窗）正占用此埠。");
                    return;
                }
                Console.WriteLine("雷達序列埠已開啟。");

                Console.WriteLine();
                Console.WriteLine("=== 系統就緒，開始監控雷達訊號。按 Ctrl+C 安全結束程式。 ===");
                Console.WriteLine();

                long lastFireTimestamp = -1;
                DateTime lastHeartbeat = DateTime.MinValue;
                long lastReportedLinesReceived = -1;

                while (running)
                {
                    // 幫浦 Windows 訊息迴圈：USB HID 資料跟裝置插拔事件都要靠
                    // 這個才會被處理到（見 HiddenMessageWindow 的 WndProc）。
                    Application.DoEvents();

                    // 每秒印一次雷達連線心跳，方便排查「完全沒收到資料」跟
                    // 「有收到資料但一直沒觸發偵測事件」這兩種情況。等問題排除、
                    // 確認運作正常後，可以把這一段拿掉或加個開關關閉。
                    if (DateTime.Now - lastHeartbeat > TimeSpan.FromSeconds(1))
                    {
                        lastHeartbeat = DateTime.Now;
                        long received = radar.TotalLinesReceived;
                        long parsed = radar.TotalLinesParsed;
                        var last = radar.GetLastRawReading();

                        if (received == 0)
                        {
                            Console.WriteLine("[雷達心跳] 尚未收到任何序列埠資料。請確認：COM Port 是否正確、" +
                                "Arduino 是否已經在跑（LCD 有沒有正常顯示掃描畫面）、接線是否正常。");
                        }
                        else if (parsed == 0)
                        {
                            Console.WriteLine($"[雷達心跳] 已收到 {received} 行原始資料，但全部解析失敗，" +
                                "格式可能跟預期不符（往上翻看「收到但無法解析」的樣本行）。");
                        }
                        else if (received == lastReportedLinesReceived)
                        {
                            Console.WriteLine($"[雷達心跳] 已解析 {parsed} 行，但最近 1 秒沒有新資料進來" +
                                "（雷達可能停止掃描、或序列埠連線中斷）。");
                        }
                        else if (last.HasValue)
                        {
                            Console.WriteLine($"[雷達心跳] 正常運作中，已解析 {parsed} 行。" +
                                $"最新讀數：角度={last.Value.angle}° 距離={last.Value.distance}cm " +
                                $"偵測物品={last.Value.isobj} " +
                                $"掃描步進={last.Value.scanStep} " +
                                $"（{(DateTime.Now - last.Value.at).TotalMilliseconds:F0}ms 前）。");
                        }
                        lastReportedLinesReceived = received;
                    }

                    if (!launcher.DevicePresent)
                    {
                        // 裝置目前不在線（可能剛被拔掉），先不處理雷達事件，
                        // 但仍然把佇列裡的舊事件清掉，避免裝置重新插上的瞬間
                        // 拿一筆早已過時的偵測資料去瞄準/開火。
                        radar.TryTakeDetection(out _);
                        Thread.Sleep(50);
                        continue;
                    }

                    if (needsRecalibration || !launcher.IsHorizontalCalibrated)
                    {
                        Console.WriteLine("[主迴圈] 校正狀態失效（裝置重新連線或位置估算已不可信），重新校正水平行程...");
                        if (CalibrateOrExit(launcher, exitOnFailure: false))
                        {
                            needsRecalibration = false;
                            launcher.AimHorizontalTo(0.5);
                        }
                        else
                        {
                            // 校正失敗（限位開關可能故障），先跳過這輪、稍後再試，
                            // 不讓整個程式直接結束（跟啟動階段的校正失敗處理方式
                            // 不同——啟動失敗代表裝置可能有問題，直接結束比較安全；
                            // 執行中失敗則盡量繼續嘗試，給使用者機會排除問題）。
                            Thread.Sleep(1000);
                        }
                        continue;
                    }

                    if (radar.TryTakeDetection(out RadarDetection detection))
                    {
                        bool ranFullSequence = HandleDetection(launcher, detection, ref lastFireTimestamp);

                        // ★ 修正：AimHorizontalTo/FireSequence/ReturnToCenter 這一整套
                        //   動作跑完可能長達 10 秒以上，但雷達完全不會等，這段忙碌期間
                        //   持續在背景掃描，很可能累積了一筆（甚至更新過好幾次）新的
                        //   偵測資料——而且發射器自己轉動時的震動，如果雷達模組是裝在
                        //   同一個底座上，很容易讓超音波感測器讀到雜訊，觸發一次「假的」
                        //   偵測事件。如果不清掉，主迴圈忙完回來的下一輪會立刻拿這筆
                        //   可能是雜訊或早已過期的資料去瞄準，看起來就像「轉去莫名其妙
                        //   的方向」。這裡把它丟棄，讓下一輪迴圈用「當下最新」的資料
                        //   重新判斷，而不是用一筆忙碌期間留下來的舊資料。
                        //
                        //   ★ 這次額外修正：只有在真的執行完整套瞄準/開火/回正流程
                        //   （花了好幾秒）之後才做這個丟棄動作。如果這次偵測是被冷卻
                        //   時間擋掉、幾乎沒花時間就返回了，代表沒有經過任何「忙碌期間」，
                        //   這時候如果剛好又有新資料排隊，那是正常的下一次偵測，沒有理由
                        //   把它當成過期資料丟掉。
                        if (ranFullSequence && radar.TryTakeDetection(out RadarDetection stale))
                        {
                            Console.WriteLine(
                                $"[主迴圈] 開火/回正期間又收到一筆偵測資料（角度範圍={stale.MinAngle}°~{stale.MaxAngle}°），" +
                                "視為可能是動作期間的震動雜訊或已過期資料，本輪捨棄不處理。");
                        }
                    }

                    Thread.Sleep(20);
                }

                Console.WriteLine("正在安全收尾（停止動作、關閉連線）...");
                launcher.Stop();
            }

            Console.WriteLine("程式已結束。");
        }

        private static bool WaitForDevice(MissileLauncherController launcher, int timeoutSeconds)
        {
            var waitStart = DateTime.Now;
            while (!launcher.DevicePresent)
            {
                Application.DoEvents();
                Thread.Sleep(50);
                if ((DateTime.Now - waitStart).TotalSeconds > timeoutSeconds)
                    return false;
            }
            return true;
        }

        private static bool CalibrateOrExit(MissileLauncherController launcher, bool exitOnFailure = true)
        {
            Console.WriteLine("正在校正水平行程（會轉到左右底再回中間，請勿觸碰裝置）...");
            bool ok = launcher.CalibrateHorizontal();
            if (!ok)
            {
                string msg = "水平校正失敗，可能是限位開關故障或裝置卡住。";
                Console.WriteLine(exitOnFailure ? msg + " 程式將結束。" : msg + " 稍後會自動重試。");
            }
            return ok;
        }

        /// <returns>true 表示這次真的執行了完整的瞄準/開火/回正流程（花了數秒）；false 表示被冷卻時間擋掉，幾乎沒花時間。</returns>
        private static bool HandleDetection(
            MissileLauncherController launcher,
            RadarDetection detection,
            ref long lastFireTimestamp)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            if (EnableFireCooldown && lastFireTimestamp >= 0)
            {
                long elapsedTicks = nowTicks - lastFireTimestamp;
                if (elapsedTicks < FireCooldownTicks)
                {
                    double remainingSeconds = (FireCooldownTicks - elapsedTicks) / (double)Stopwatch.Frequency;
                    Console.WriteLine(
                        $"[主迴圈] 偵測到角度範圍={detection.MinAngle}°~{detection.MaxAngle}°，" +
                        $"仍在冷卻時間內（剩餘 {remainingSeconds:F1} 秒），忽略。");
                    return false;
                }
            }

            Console.WriteLine(
                $"[主迴圈] 偵測到目標！角度範圍={detection.MinAngle}°~{detection.MaxAngle}°，開始轉向並發射...");

            var sw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                double target = launcher.RadarDetectionToNormalized(detection);

                // 瞄準未確認到位就開火等於朝錯誤角度擊發，這裡必須擋下。
                if (launcher.AimHorizontalTo(target))
                {
                    launcher.FireSequence();
                }
                else
                {
                    Console.WriteLine("[主迴圈] 瞄準未到位（端點修正逾時），取消本次開火。");
                }
            }
            catch (Exception ex)
            {
                // 攔截所有例外（不只 InvalidOperationException），例如開火瞬間
                // 裝置因供電瞬間下降短暫斷線重連，導致 AimHorizontalTo 內部
                // 丟出「尚未校正」的例外。不管是什麼原因中斷，都要讓下面的
                // finally 有機會嘗試把發射器轉回中央，不能讓它就這樣卡在
                // 瞄準目標的角度上。
                Console.WriteLine($"[主迴圈] 執行瞄準/開火時發生問題，已中止本次動作：{ex.Message}");
            }
            finally
            {
                // ★ 修正：回正中央的動作原本跟瞄準/開火寫在同一個 try 裡，
                //   只要前面任何一步丟例外，回正這個步驟就會被整段跳過，
                //   導致「開火後沒有回歸初始位置」——發射器會卡在瞄準時
                //   的角度上不動。改用 finally，確保不管前面成不成功，
                //   都會嘗試回正一次。
                //
                //   同時改用 ReturnToCenter()（每次都重新歸位到左限錨定，
                //   再轉半程）取代原本的 AimHorizontalTo(0.5)（純估算）：
                //   後者長期多次呼叫下的估算誤差不會被修正，「中央」會
                //   慢慢跟真正的實體中心點脫節；前者每次都用硬體確認過
                //   的限位開關重新錨定，不會有這個問題。
                if (!TryReturnToCenter(launcher))
                {
                    Console.WriteLine("[主迴圈] 這次回正中央未成功，下次偵測到裝置重新連線時主迴圈會自動重新校正。");
                }
            }

            lastFireTimestamp = Stopwatch.GetTimestamp();

            // ★ 修正：原本這裡不管前面實際耗時多久都固定回傳 true，但如果
            //   裝置剛好在這次處理途中斷線，AimHorizontalTo/FireSequence 可能
            //   幾乎立刻丟例外中止，ReturnToCenter 也會因為裝置不在線瞬間
            //   失敗，整段 HandleDetection 實際上只花了幾毫秒——這種情況下
            //   回傳 true 會讓主迴圈誤以為「經過了一段可能讓雷達資料變得
            //   過期的忙碌期間」，白白丟掉下一筆本來是正常、即時的偵測資料。
            //   改用「實際耗時是否超過 500ms」這個直接的量測結果來判斷，
            //   不管是瞄準、開火、還是回正哪個步驟耗時，都能正確反映出來，
            //   比逐一追蹤每個步驟是否成功更準確、也更不容易漏掉邊界情況。
            return sw.ElapsedMilliseconds > 500;
        }

        private static bool TryReturnToCenter(MissileLauncherController launcher)
        {
            try
            {
                if (!launcher.DevicePresent)
                {
                    Console.WriteLine("[主迴圈] 裝置目前不在線，暫時無法回正中央。");
                    return false;
                }
                return launcher.ReturnToCenter();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[主迴圈] 回正中央時發生例外：{ex.Message}");
                return false;
            }
        }
    }
}
