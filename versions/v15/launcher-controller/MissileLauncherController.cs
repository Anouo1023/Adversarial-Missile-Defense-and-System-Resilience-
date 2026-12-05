using System;
using System.Threading;
using System.Windows.Forms;
using UsbLibrary;

namespace ThunderController
{
    /// <summary>
    /// 底層馬達控制器。
    /// 只負責「跟裝置溝通、送出移動指令」，完全不含任何 UI 邏輯
    /// （沒有 PictureBox、沒有音效、沒有滑鼠/鍵盤事件）。
    /// 對照原本 Form_Fidget.cs：這裡等於是把 SendUSBData / CMDHandle /
    /// SetCMDProfile / USB_OnSpecifiedDeviceArrived 這幾個函式抽出來重組。
    ///
    /// ============================================================
    /// 本次修改（雷达整合）异动摘要：
    /// ============================================================
    /// 1.【修正一个既有的严重 bug】HiddenMessageWindow 原本完全没有 override
    ///    WndProc，导致 UsbHidPort.ParseMessages() 永远不会被呼叫——这代表
    ///    装置插拔侦测 (WM_DEVICECHANGE) 与 HID 资料接收所依赖的 Windows 訊息
    ///    从来没有被转发给 USB 函式库处理。参考原版 Form_Fidget.cs 的 WndProc
    ///    override 补回了这段转发逻辑（详见文件末尾 HiddenMessageWindow）。
    ///    这个 bug 在原本 Program.cs 的简单来回转动範例里未必容易察觉
    ///    （因为 MoveToLimit 本来就可能因此而永远等不到状态更新、只能靠逾时
    ///    返回 false），但会直接影响雷达功能所需的「即时读取限位状态」。
    ///
    /// 2. 新增水平瞄准能力（CalibrateHorizontal / AimHorizontalTo /
    ///    RadarDetectionToNormalized），把雷达传来的偵測结果换算成发射器该转动的量。
    ///
    /// 3. 新增 FireSequence()，取代原本单次 Fire()，改用符合原版
    ///    Form_Fidget.cs 时序（连续补送 + 维持约 2.5 秒）的完整开火序列，
    ///    比单纯送一次 FIRE 指令更贴近实体装置需要的操作方式。
    ///
    /// 4. 所有会操作硬體的公開方法都加上 lock(_syncRoot)，防止未来不小心
    ///    从多个执行绪同时呼叫（目前设计下只有主执行绪会呼叫，这里是防御性
    ///    加固，详见档案最下方的执行绪安全备注）。
    /// ============================================================
    /// </summary>
    public class MissileLauncherController : IDisposable
    {
        // ---- 指令碼：原封不動取自 Form_Fidget.cs ----
        // 舊版硬體 (VID 0x0A81 / PID 0x0701)
        private static readonly byte[] UP0 = { 0, 2 };
        private static readonly byte[] DOWN0 = { 0, 1 };
        private static readonly byte[] LEFT0 = { 0, 4 };
        private static readonly byte[] RIGHT0 = { 0, 8 };
        private static readonly byte[] FIRE0 = { 0, 16 };
        private static readonly byte[] STOP0 = { 0, 32 };
        private static readonly byte[] GET_STATUS0 = { 0, 64 };

        // 新版硬體 (VID 0x2123 / PID 0x1010)
        private static readonly byte[] UP1 = { 0, 2, 2, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] DOWN1 = { 0, 2, 1, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] LEFT1 = { 0, 2, 4, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] RIGHT1 = { 0, 2, 8, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] FIRE1 = { 0, 2, 16, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] STOP1 = { 0, 2, 32, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] GET_STATUS1 = { 0, 1, 0, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] LED_ON = { 0, 3, 1, 0, 0, 0, 0, 0, 0 };
        private static readonly byte[] LED_OFF = { 0, 3, 0, 0, 0, 0, 0, 0, 0 };

        public enum Direction { Up, Down, Left, Right }

        private readonly UsbHidPort _usb;
        private readonly HiddenMessageWindow _window;

        // 所有会碰触硬體状态（_usb、CurrentStatus、水平位置估算值）的公開方法
        // 都用这个物件锁起来，防止未来有人不小心从雷达的背景执行绪或其他
        // 执行绪直接呼叫，造成两个执行绪同时对同一个 USB 装置送指令。
        // 目前的设计（见 Program.cs）只会有主执行绪呼叫这些方法，所以这层锁
        // 平常不会真的被阻塞，纯粹是防御性加固。
        private readonly object _syncRoot = new object();

        private int _versionProfile = -1; // 0 = 舊版, 1 = 新版

        private byte[] _up, _down, _left, _right, _fire, _stop, _getStatus;

        // ==== 水平瞄准所需的状态（新增） ====
        // 因为这款装置只有「碰到左/右限位开关」这种二元回报，没有连续的
        // 角度编码器，没办法直接读出「目前转到几度」。这里的做法是：
        //   1. 先用 MoveToLimit 让装置转到左限，定义为 0.0（校正基准点）。
        //   2. 再用 MoveToLimit 转到右限，量测这段全程实际花了多久
        //      (_fullSweepMs)，定义右限为 1.0。
        //   3. 之后每次用 Pulse() 移动一段时间，就用「移动时间 / 全程时间」
        //      估算移动了多少比例，累加更新 _normalizedPos。
        // 这是「用时间换算位置」的估算法，跟原版 Form_Fidget.cs 的 CMDHandle
        // 校正演算法本质相同，差别是这里包成了可重複调用、状态可追蹤的 API。
        //
        // ★ 已知限制：这个估算值会随著多次小幅度 Pulse 累积误差而漂移
        //   （马达启动/煞车都有惯性、不是完全线性）。AimHorizontalTo() 在
        //   目标接近任一端点时会改用 MoveToLimit 校正到底，顺便修正漂移；
        //   但如果长时间只在中间小范围来回瞄准、从未靠近端点，误差可能会
        //   持续累积。建议在没有侦测目标的空档时段（例如主迴圈里可以額外
        //   加一个「闲置超过N分钟就重新校正一次」的逻辑），本次先不实作
        //   避免过度复杂化，但在下方注解处标注了可扩充点。
        private double? _normalizedPos; // null = 尚未校正
        private double? _fullSweepMs;   // null = 尚未校正

        /// <summary>
        /// 雷達伺服角度 (0~180) 对应到发射器左右转向的方向，是否要反转。
        /// 因为雷达模组的实体安装方向跟发射器的左右不一定一致，这个要在
        /// 实机测试时确认：如果发现瞄准方向永远反过来，把这个改成 true。
        /// </summary>
        public bool InvertRadarMapping { get; set; }

        /// <summary>
        /// 發射器水平方向左限到右限之間，實際的物理可動角度（單位：度）。
        /// 這個數字沒辦法用軟體自動量出來（發射器只有限位開關、沒有角度
        /// 感測器），必須實際用量角器量測後手動設定。預設值 270 是實測結果
        /// （對照 CalibrateHorizontal() 量到的全程時間約 5700ms，兩者互相
        /// 驗證是一致的）。
        /// </summary>
        public double HorizontalRangeDegrees { get; set; } = 270.0;

        /// <summary>
        /// 發射器相對於雷達的水平位移（公分），正值代表發射器在雷達的
        /// 右邊。雷達的角度定義是 0°=正右方、90°=正前方、180°=正左方
        /// （對照 mini_radar_FINAL_v9.ino 畫面上用 cos/sin 畫掃描線的方式）。
        /// </summary>
        public double RadarOffsetRightCm { get; set; } = 0.0;

        /// <summary>
        /// 發射器相對於雷達的前後方向位移（公分），正值代表發射器在雷達
        /// 的前方（沿著雷達 90° 方向那條軸），負值代表在雷達後方。
        /// 目前預設 0（假設兩者前後對齊、只有純粹左右位移），之後如果
        /// 實際量測發現兩者前後位置也有差距，直接改這個值即可，換算公式
        /// 已經一併支援，不需要再改程式邏輯。
        /// </summary>
        public double RadarOffsetForwardCm { get; set; } = -20.0;

        /// <summary>裝置回傳的最新狀態位元組（限位開關狀態等）。</summary>
        public byte CurrentStatus { get; private set; }

        /// <summary>裝置目前是否已連線插上。</summary>
        public bool DevicePresent { get; private set; }

        /// <summary>是否已完成水平校正，可以呼叫 AimHorizontalTo。</summary>
        public bool IsHorizontalCalibrated => _normalizedPos.HasValue && _fullSweepMs.HasValue;

        public event EventHandler Connected;
        public event EventHandler Disconnected;

        public MissileLauncherController()
        {
            _usb = new UsbHidPort();
            // ★ 修正：HiddenMessageWindow 需要拿到 _usb 的參考，才能在 WndProc
            //   裡把收到的 Windows 訊息轉發給它解析（見下方 HiddenMessageWindow）。
            //   一定要先建立 _usb 再建立 _window，順序不能反過來。
            _window = new HiddenMessageWindow(_usb);
        }

        /// <summary>建立連線並開始監聽裝置插拔。</summary>
        public void Connect()
        {
            _usb.VID_List[0] = 2689;
            _usb.PID_List[0] = 1793; // 舊版 Dream Cheeky Thunder
            _usb.VID_List[1] = 8483;
            _usb.PID_List[1] = 4112; // 新版
            _usb.ID_List_Cnt = 2;

            _usb.OnSpecifiedDeviceArrived += OnDeviceArrived;
            _usb.OnSpecifiedDeviceRemoved += OnDeviceRemoved;
            _usb.OnDataRecieved += OnDataReceived;

            _usb.RegisterHandle(_window.Handle);
        }

        private void OnDeviceArrived(object sender, EventArgs e)
        {
            DevicePresent = true;
            _versionProfile = _usb.ProductId == 4112 ? 1 : 0;
            SetCommandProfile();

            // 診斷用：確認實際連上的裝置 VID/PID，以及判定成哪個版本的指令組。
            // 如果 VID/PID 跟原本假設的 (2689/1793 舊版, 8483/4112 新版) 對不上，
            // 代表可能是我們沒見過的第三種硬體版本，指令格式可能整組是錯的。
            Console.WriteLine($"[診斷] VID=0x{_usb.VendorId:X4} PID=0x{_usb.ProductId:X4} VersionProfile={_versionProfile}");

            if (_versionProfile == 1)
                Send(LED_ON);

            // 裝置重新插上時，先前的水平位置估算值已經不可信了——重插拔之間
            // 使用者完全可能手動轉動過發射器（或裝置重開機後回到出廠角度），
            // 這裡清掉校正狀態，強迫呼叫端在使用瞄準功能前重新呼叫
            // CalibrateHorizontal()，避免拿舊的、可能已經錯誤的位置估算值
            // 去驅動瞄準（那樣算出來的轉動角度會是錯的）。
            _normalizedPos = null;
            _fullSweepMs = null;

            Connected?.Invoke(this, EventArgs.Empty);
        }

        private void OnDeviceRemoved(object sender, EventArgs e)
        {
            DevicePresent = false;
            Disconnected?.Invoke(this, EventArgs.Empty);
        }

        private void OnDataReceived(object sender, DataRecievedEventArgs e)
        {
            // 裝置版本尚未判定前（理論上 OnDeviceArrived 一定先觸發，但多一層
            // 防呆不吃虧）就先不處理，避免用錯陣列索引。
            if (_versionProfile == -1)
                return;

            int idx = _versionProfile == 1 ? 2 : 1;

            // 防呆：如果收到的封包長度比預期短（理論上不該發生，但 USB HID
            // 封包偶爾因為裝置忙碌/驅動程式問題傳來不完整資料時，直接用
            // 固定索引去讀會丟 IndexOutOfRangeException 讓整個程式崩潰）。
            if (e.data == null || e.data.Length <= idx)
                return;

            byte newStatus = e.data[idx];

            // 診斷用：印出完整原始封包 + 解析出來的狀態位元組，
            // 只在狀態改變時印，避免洗版。
            if (newStatus != CurrentStatus)
            {
                Console.WriteLine(
                    $"[診斷] 原始封包=[{string.Join(",", e.data)}]  " +
                    $"狀態位元組=0x{newStatus:X2} ({Convert.ToString(newStatus, 2).PadLeft(8, '0')})");
            }

            CurrentStatus = newStatus;
        }

        private void SetCommandProfile()
        {
            if (_versionProfile == 0)
            {
                _up = UP0; _down = DOWN0; _left = LEFT0; _right = RIGHT0;
                _fire = FIRE0; _stop = STOP0; _getStatus = GET_STATUS0;
            }
            else
            {
                _up = UP1; _down = DOWN1; _left = LEFT1; _right = RIGHT1;
                _fire = FIRE1; _stop = STOP1; _getStatus = GET_STATUS1;
            }
        }

        private void Send(byte[] data)
        {
            if (_usb.SpecifiedDevice == null) return;
            try { _usb.SpecifiedDevice.SendData(data); }
            catch
            {
                // 裝置忙碌或短暫斷線時忽略，需要的話可以在這裡加上重試或記錄
            }
        }

        private byte[] GetCommand(Direction dir)
        {
            switch (dir)
            {
                case Direction.Up: return _up;
                case Direction.Down: return _down;
                case Direction.Left: return _left;
                case Direction.Right: return _right;
                default: throw new ArgumentOutOfRangeException(nameof(dir));
            }
        }

        /// <summary>取得指定方向的相反方向，用於「轉回原位」。</summary>
        public static Direction Opposite(Direction dir)
        {
            switch (dir)
            {
                case Direction.Up: return Direction.Down;
                case Direction.Down: return Direction.Up;
                case Direction.Left: return Direction.Right;
                case Direction.Right: return Direction.Left;
                default: throw new ArgumentOutOfRangeException(nameof(dir));
            }
        }

        // 限位開關狀態位元，取自原本 Form_Fidget.cs 的 STATUS enum：
        // DOWN_LIMIT=1, UP_LIMIT=2, LEFT_LIMIT=4, RIGHT_LIMIT=8
        private static byte LimitBitFor(Direction dir)
        {
            switch (dir)
            {
                case Direction.Up: return 2;
                case Direction.Down: return 1;
                case Direction.Left: return 4;
                case Direction.Right: return 8;
                default: throw new ArgumentOutOfRangeException(nameof(dir));
            }
        }

        /// <summary>
        /// 核心控制單元：送出方向指令 → 等待 durationMs 毫秒 → 自動送出 STOP。
        /// 這是脈衝式（pulse）控制，脈衝時間長短直接對應轉動角度大小，
        /// 不依賴使用者按鍵時長，結果可重現、可精確調整。
        ///
        /// ★★ 修正（重要）：實測發現原本「送一次指令後直接睡到底」的寫法，
        /// 跟 <see cref="MoveToLimit"/>（轉動過程中每 20ms 會重送一次
        /// GET_STATUS 查詢指令）比起來，實際轉動速度明顯快上不少——猜測
        /// 是裝置韌體收到 GET_STATUS 這種不同格式的封包時，會讓馬達頓一下
        /// 變慢。但 <see cref="CalibrateHorizontal"/> 量測「全程時間」用的
        /// 正是 MoveToLimit，如果 Pulse() 用不同的（更快的）速度去套用這個
        /// 時間換算出來的脈衝長度，換算出來的轉動量會嚴重失準——實測發現
        /// 用「全程時間的一半」呼叫 Pulse() 竟然幾乎轉完了「全部」的距離，
        /// 而不是預期的一半。
        /// 修正方式：讓 Pulse() 在等待期間也比照 MoveToLimit 的節奏，每 20ms
        /// 重送一次 GET_STATUS，讓兩者的實際轉動速度一致，這樣 Calibrate
        /// 量到的時間才能準確套用在 Pulse() 身上。
        /// </summary>
        /// <returns>true 表示脈衝完整跑完；false 表示中途因裝置離線而提早中止，實際轉動量未知。</returns>
        public bool Pulse(Direction dir, int durationMs)
        {
            lock (_syncRoot)
            {
                if (!DevicePresent)
                    throw new InvalidOperationException("裝置尚未連線，無法送出移動指令。");
                if (durationMs < 0)
                    throw new ArgumentOutOfRangeException(nameof(durationMs));

                Send(GetCommand(dir));

                bool completed = true;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < durationMs)
                {
                    if (!DevicePresent)
                    {
                        Console.WriteLine("[診斷] Pulse 中止：裝置已離線。");
                        completed = false;
                        break;
                    }
                    // 節奏刻意跟 MoveToLimit 一致（每 20ms 送一次 GET_STATUS），
                    // 確保兩者的實際轉動速度相同，讓校正量到的時間套用在
                    // 這裡才會準確。這裡不需要真的檢查回傳的狀態，純粹是為了
                    // 讓通訊節奏跟校正時一致。
                    Send(_getStatus);
                    Application.DoEvents();

                    // ★ 修正：原本固定 Thread.Sleep(20)，對於很短的脈衝
                    //   （例如 AimHorizontalTo 裡最小的 15ms）會導致總睡眠
                    //   時間被迫湊到 20ms 才跳出迴圈，等於小幅度微調時系統性
                    //   地多轉了一點（20ms vs 要求的15ms，多了約33%）。改成
                    //   只睡「剩餘需要的時間」跟 20ms 取較小值，長脈衝的
                    //   GET_STATUS節奏不受影響（還是大約每20ms一次），短脈衝
                    //   則能精準停在要求的時間點。
                    long remainingMs = durationMs - sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                        break;
                    Thread.Sleep((int)Math.Min(20, remainingMs));
                }

                Send(_stop);
                return completed;
            }
        }

        /// <summary>立即送出停止指令。</summary>
        public void Stop()
        {
            lock (_syncRoot)
                Send(_stop);
        }

        /// <summary>
        /// 讓馬達往指定方向轉，直到裝置回報「已碰到該方向的限位開關」為止，
        /// 才自動停止。這是真正的物理歸位/校正，不是靠時間猜測，
        /// 每次呼叫的結果都是同一個精確、可重現的實體位置。
        /// 建議用這個方法在程式一開始建立「基準原點」，
        /// 以及在結束時驗證是否真的回到同一個原點。
        /// </summary>
        /// <param name="dir">要移動的方向。</param>
        /// <param name="timeoutMs">最長等待時間，避免限位開關故障時無限期卡住。</param>
        /// <returns>true 表示成功碰到限位開關；false 表示逾時（可能限位開關故障或裝置卡住）。</returns>
        /// <remarks>
        /// ★ 逾時預設值調整說明：實測發現新版硬體 (VersionProfile=1) 光是單邊
        /// 轉到底、起始位置又剛好在對側最遠端的情況下，就可能耗時將近 5 秒。
        /// 對照原版 Form_Fidget.cs 對這兩種硬體的水平方向時間常數初始猜測值
        /// （皆為「半程時間」的量級，實際全程校正後會被覆蓋）：
        ///   VersionProfile=1（新版）：2.9640925 秒 → 換算全程約 5.9 秒
        ///   VersionProfile=0（舊版）：8.1919686 秒 → 換算全程約 16.4 秒（更慢！）
        /// 兩種硬體的實際轉動速度差異很大，原本寫死的 3000ms 對兩者都太短。
        /// 這裡先以新版硬體的實測結果為準調高到 6000ms；如果你用的是舊版
        /// 硬體，強烈建議依實機測試結果再往上調（可能需要 15000~20000ms
        /// 這個量級），否則校正/歸位動作幾乎必定會誤判逾時失敗。
        /// </remarks>
        public bool MoveToLimit(Direction dir, int timeoutMs = 6000)
        {
            lock (_syncRoot)
            {
                if (!DevicePresent)
                    throw new InvalidOperationException("裝置尚未連線，無法送出移動指令。");

                byte limitBit = LimitBitFor(dir);
                Console.WriteLine($"[診斷] MoveToLimit 開始：方向={dir}，目標限位位元=0x{limitBit:X2}，逾時={timeoutMs}ms");

                // 關鍵修正：CurrentStatus 是上一次收到的裝置狀態，可能是很久以前的殘留值
                // （例如上一次 MoveToLimit 已經碰到過這個限位，之後又用 Pulse() 移動離開，
                // 但 Pulse() 不會更新 CurrentStatus，導致這裡的欄位仍停留在舊的「已到達」狀態）。
                // 這裡先把目標限位那個 bit 清掉，強迫這次一定要等到「這次移動」真正回傳的
                // 新資料確認過，才算數，避免用殘留舊值誤判為瞬間到達。
                CurrentStatus = (byte)(CurrentStatus & ~limitBit);
                Console.WriteLine($"[診斷] 已清除舊狀態快取，清除後 CurrentStatus=0x{CurrentStatus:X2}");

                Send(GetCommand(dir));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool reached = false;
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    // 執行期間裝置被拔掉的話直接提早中止，不用傻等到 timeoutMs
                    // 才發現裝置早就不在了（OnDeviceRemoved 可能在下面
                    // Application.DoEvents() 幫浦訊息時被觸發，DevicePresent
                    // 因此會即時反映）。
                    if (!DevicePresent)
                    {
                        Console.WriteLine("[診斷] MoveToLimit 中止：裝置已離線。");
                        break;
                    }

                    Send(_getStatus);
                    // UsbHidPort 的資料接收是透過 Windows 訊息觸發，
                    // 這裡幫浦一下訊息佇列，讓 OnDataReceived 有機會執行、更新 CurrentStatus。
                    // ★ 這一步能真正生效的前提是 HiddenMessageWindow 有把訊息轉發給
                    //   _usb.ParseMessages()（見檔案末尾的修正），否則 CurrentStatus
                    //   永遠不會更新，這個迴圈只會靠 timeoutMs 逾時退出，MoveToLimit
                    //   實質上會失去「等到真正碰到限位」的意義，退化成純粹的定時等待。
                    Application.DoEvents();

                    // ★ 修正：檢查「是否到達限位」必須緊接在 Application.DoEvents()
                    //   之後，而不是放在下一輪迴圈開頭。原本的寫法（先檢查、再
                    //   Send/DoEvents/Sleep）有一個實測會發生的 race：狀態更新其實
                    //   是在 DoEvents() 當下發生的，如果這一輪已經接近 timeoutMs，
                    //   Sleep(20) 之後回到 while 開頭時，時間條件可能已經不成立，
                    //   迴圈就直接結束了——完全沒機會檢查這一輪才剛更新好的
                    //   CurrentStatus。結果會是：裝置其實已經確實碰到限位、
                    //   CurrentStatus 也確實更新對了，但 reached 卻回傳 false，
                    //   造成「假性逾時」。改成 DoEvents() 後立刻檢查，才能抓到
                    //   狀態更新發生的當下那一輪。
                    if ((CurrentStatus & limitBit) == limitBit)
                    {
                        reached = true;
                        break;
                    }

                    Thread.Sleep(20);
                }

                // 額外保險：即使上面的迴圈是因為逾時而跳出，也再檢查一次
                // CurrentStatus——防止還有其他極端時序（例如 Thread.Sleep 中
                // 剛好收到最後一筆更新）造成同樣的假性逾時。這一層檢查幾乎
                // 不花成本，純粹是防禦性加固。
                if (!reached && (CurrentStatus & limitBit) == limitBit)
                {
                    Console.WriteLine("[診斷] 迴圈已逾時退出，但收尾檢查發現狀態其實已經到位，視為成功。");
                    reached = true;
                }

                Console.WriteLine($"[診斷] MoveToLimit 結束：耗時={sw.ElapsedMilliseconds}ms，reached={reached}，最終CurrentStatus=0x{CurrentStatus:X2}");
                Send(_stop);
                return reached;
            }
        }

        /// <summary>發射（單次送出 FIRE 指令，不含後續維持/停止的完整時序）。</summary>
        /// <remarks>
        /// 一般情況建議改用 <see cref="FireSequence"/>，這個方法保留給需要自行
        /// 控制整個開火時序的進階用途。
        /// </remarks>
        public void Fire()
        {
            lock (_syncRoot)
                Send(_fire);
        }

        // ================================================================
        // 以下為雷達整合新增的功能：水平校正、瞄準、完整開火序列
        // ================================================================

        /// <summary>
        /// 校正水平方向的可動範圍：先轉到左限（定義為 0.0），再轉到右限
        /// （定義為 1.0），並實測全程花費的時間，作為之後 AimHorizontalTo()
        /// 換算轉動時長的依據。
        ///
        /// 建議在程式啟動、裝置剛連線時呼叫一次；裝置重新插拔後（OnDeviceArrived
        /// 觸發）內部會自動清掉舊的校正結果，需要重新呼叫才能再次使用瞄準功能。
        /// </summary>
        /// <returns>true 表示校正成功；false 表示過程中任一端逾時（限位開關可能故障或裝置卡住），此時瞄準功能將無法使用。</returns>
        /// <remarks>
        /// ★ 預設逾時同步調整為 8000ms，理由同 <see cref="MoveToLimit"/> 的說明：
        /// 校正時完全不知道裝置目前實際位置，最壞情況（剛好在對側端點）需要
        /// 接近全程時間，對新版硬體來說單邊就可能要將近 5~6 秒，5000ms 太緊繃。
        /// </remarks>
        public bool CalibrateHorizontal(int timeoutMs = 8000)
        {
            lock (_syncRoot)
            {
                if (!DevicePresent)
                    throw new InvalidOperationException("裝置尚未連線，無法校正。");

                Console.WriteLine("[診斷] 開始水平校正：先歸位到左限...");
                _normalizedPos = null;
                _fullSweepMs = null;

                bool leftOk = MoveToLimit(Direction.Left, timeoutMs);
                if (!leftOk)
                {
                    Console.WriteLine("[診斷] 水平校正失敗：轉到左限逾時。");
                    return false;
                }
                _normalizedPos = 0.0;

                Console.WriteLine("[診斷] 已到達左限，開始轉到右限並計時...");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool rightOk = MoveToLimit(Direction.Right, timeoutMs);
                sw.Stop();

                if (!rightOk)
                {
                    Console.WriteLine("[診斷] 水平校正失敗：轉到右限逾時。");
                    _normalizedPos = null;
                    return false;
                }

                _fullSweepMs = sw.ElapsedMilliseconds;
                _normalizedPos = 1.0;
                Console.WriteLine($"[診斷] 水平校正完成，左→右全程實測耗時 {_fullSweepMs:F0} ms。");
                return true;
            }
        }

        private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        private static (double xCm, double yCm) PolarToCartesian(
            double angleDeg, double distanceCm)
        {
            double radians = angleDeg * Math.PI / 180.0;
            return (
                distanceCm * Math.Cos(radians),
                distanceCm * Math.Sin(radians));
        }

        // 權重來自實機打靶補償，不是幾何推導；控制點取各角度和區間的中心值，
        // 區間之間改用線性內插，避免權重在區間交界瞬間跳變。
        private static readonly double[] WeightAngleSumsDeg =
            { 22.5, 67.5, 112.5, 157.5, 202.5, 247.5, 292.5, 337.5 };
        private static readonly double[] WeightMinValues =
            { 0.15s, 0.27, 0.327, 0.47, 0.53, 0.673, 0.73, 0.85 };

        private static (double minWeight, double maxWeight) GetBoundaryWeights(double angleSumDeg)
        {
            if (angleSumDeg < 0.0 || angleSumDeg > 360.0)
                throw new ArgumentOutOfRangeException(
                    nameof(angleSumDeg), angleSumDeg, "雷達邊界角度和必須介於 0 到 360 度之間。");

            int last = WeightAngleSumsDeg.Length - 1;
            double minWeight;

            if (angleSumDeg <= WeightAngleSumsDeg[0])
            {
                minWeight = WeightMinValues[0];
            }
            else if (angleSumDeg >= WeightAngleSumsDeg[last])
            {
                minWeight = WeightMinValues[last];
            }
            else
            {
                int i = 1;
                while (angleSumDeg > WeightAngleSumsDeg[i])
                    i++;

                double span = WeightAngleSumsDeg[i] - WeightAngleSumsDeg[i - 1];
                double t = (angleSumDeg - WeightAngleSumsDeg[i - 1]) / span;
                minWeight = WeightMinValues[i - 1] + t * (WeightMinValues[i] - WeightMinValues[i - 1]);
            }

            return (minWeight, 1.0 - minWeight);
        }

        /// <summary>把單一雷達極座標點換算成以發射器為原點的極座標。</summary>
        public static (double angleDeg, double distanceCm) RadarToTurretPolar(
            double radarAngleDeg, double radarDistanceCm,
            double radarOffsetRightCm, double radarOffsetForwardCm)
        {
            var (radarX, radarY) = PolarToCartesian(radarAngleDeg, radarDistanceCm);

            double turretX = radarX - radarOffsetRightCm;
            double turretY = radarY - radarOffsetForwardCm;

            double turretDistanceCm = Math.Sqrt(turretX * turretX + turretY * turretY);
            double turretAngleDeg = Math.Atan2(turretY, turretX) * 180.0 / Math.PI;

            return (turretAngleDeg, turretDistanceCm);
        }

        /// <summary>
        /// 把雷達偵測的兩個邊界轉成直角座標並依角度和加權，再換算成發射器目標位置。
        /// </summary>
                // 雷達邊界角度外擴量（度）：Min/Max 各往外推，補償雷達量到的邊界偏窄。
        private const double BoundaryExpandDeg = 7.5;

        /// <summary>
        /// 把雷達偵測的兩個邊界轉成直角座標並依角度和加權，再換算成發射器目標位置。
        /// </summary>
        public double RadarDetectionToNormalized(RadarDetection detection)
        {
            // 先把兩個邊界角度各往外推 7.5°（在轉直角座標之前完成）：
            //   Min < Max：Min -= 7.5、Max += 7.5
            //   Min > Max：Min += 7.5、Max -= 7.5
            //   Min == Max：無法判斷外側方向，維持原值
            // 用區域變數處理，不修改 detection 本身。
            double minAngle = detection.MinAngle;
            double maxAngle = detection.MaxAngle;

            if (minAngle < maxAngle)
            {
                minAngle -= BoundaryExpandDeg;
                maxAngle += BoundaryExpandDeg;
            }
            else if (minAngle > maxAngle)
            {
                minAngle += BoundaryExpandDeg;
                maxAngle -= BoundaryExpandDeg;
            }

            var (minRadarX, minRadarY) = PolarToCartesian(minAngle, detection.MinDistance);
            var (maxRadarX, maxRadarY) = PolarToCartesian(maxAngle, detection.MaxDistance);

            double angleSumDeg = minAngle + maxAngle;
            var (minWeight, maxWeight) = GetBoundaryWeights(angleSumDeg);
            double centerRadarX = minWeight * minRadarX + maxWeight * maxRadarX;
            double centerRadarY = minWeight * minRadarY + maxWeight * maxRadarY;

            double centerTurretX = centerRadarX - RadarOffsetRightCm;
            double centerTurretY = centerRadarY - RadarOffsetForwardCm;
            double turretDistanceCm = Math.Sqrt(
                centerTurretX * centerTurretX + centerTurretY * centerTurretY);
            double turretAngleDeg = Math.Atan2(centerTurretY, centerTurretX) * 180.0 / Math.PI;

            Console.WriteLine(
                $"[診斷] 雷達邊界極座標（原始）：Min=({detection.MinAngle}°, {detection.MinDistance}cm)，" +
                $"Max=({detection.MaxAngle}°, {detection.MaxDistance}cm)");
            Console.WriteLine(
                $"[診斷] 邊界角度外擴 ±{BoundaryExpandDeg}° 後：Min={minAngle:F1}°，Max={maxAngle:F1}°");
            Console.WriteLine(
                $"[診斷] 雷達邊界直角座標：Min=({minRadarX:F1}, {minRadarY:F1})cm，" +
                $"Max=({maxRadarX:F1}, {maxRadarY:F1})cm");
            Console.WriteLine(
                $"[診斷] 邊界加權：角度和={angleSumDeg:F1}°，a={minWeight:F2}，b={maxWeight:F2}；" +
                $"加權雷達座標=({centerRadarX:F1}, {centerRadarY:F1})cm");
            Console.WriteLine(
                $"[診斷] 扣除發射器位置 ({RadarOffsetRightCm:F1}, {RadarOffsetForwardCm:F1})cm 後，" +
                $"發射器直角座標=({centerTurretX:F1}, {centerTurretY:F1})cm");
            Console.WriteLine(
                $"[診斷] 最終發射器極座標：角度={turretAngleDeg:F1}°，距離={turretDistanceCm:F1}cm");

            double centerOffsetDeg = turretAngleDeg - 90.0;

            if (InvertRadarMapping)
                centerOffsetDeg = -centerOffsetDeg;

            double normalized = 0.5 + centerOffsetDeg / HorizontalRangeDegrees;
            double clampedNormalized = Clamp01(normalized);
            Console.WriteLine(
                $"[診斷] 發射器行程映射：原始={normalized:F3}，限制後={clampedNormalized:F3}，" +
                $"反轉={InvertRadarMapping}");
            return clampedNormalized;
        }

        /// <summary>
        /// 讓發射器水平轉動到指定的正規化位置 (0.0 = 左限, 1.0 = 右限)。
        /// 必須先呼叫過 <see cref="CalibrateHorizontal"/> 且成功，否則會丟例外。
        /// </summary>
        /// <returns>
        /// true 表示動作已送出且（若有經過 MoveToLimit 修正）確認到位；
        /// false 表示端點修正時逾時（裝置可能卡住），此時內部位置估算值
        /// 會被保留為修正前的狀態，不會被錯誤地更新。
        /// </returns>
        public bool AimHorizontalTo(double targetNormalized, int minPulseMs = 15)
        {
            lock (_syncRoot)
            {
                if (!IsHorizontalCalibrated)
                    throw new InvalidOperationException("尚未完成水平校正，請先呼叫 CalibrateHorizontal()。");
                if (!DevicePresent)
                    throw new InvalidOperationException("裝置尚未連線，無法瞄準。");

                targetNormalized = Clamp01(targetNormalized);
                double current = _normalizedPos.Value;
                double delta = targetNormalized - current;

                // 差異小於全程的 1% 就視為已經對準，不用再動——馬達為了修正
                // 極小誤差反覆抖動，除了沒有實質意義，也會加速機構磨損。
                const double deadband = 0.01;
                if (Math.Abs(delta) < deadband)
                {
                    Console.WriteLine($"[診斷] AimHorizontalTo：目前位置 {current:P0} 已接近目標 {targetNormalized:P0}，略過移動。");
                    return true;
                }

                // 如果目標非常靠近任一端限位，直接用 MoveToLimit 校正到底，
                // 精準度比用估算時間的 Pulse 高很多，同時也順便修正長期使用下
                // Pulse 估算位置累積的漂移誤差（見類別頂端的「已知限制」說明）。
                if (targetNormalized <= deadband)
                {
                    bool ok = MoveToLimit(Direction.Left);
                    // 逾時代表馬達已朝限位轉動過卻未確認到位，舊估算值必定失真。
                    _normalizedPos = ok ? 0.0 : (double?)null;
                    return ok;
                }
                if (targetNormalized >= 1.0 - deadband)
                {
                    bool ok = MoveToLimit(Direction.Right);
                    _normalizedPos = ok ? 1.0 : (double?)null;
                    return ok;
                }

                Direction dir = delta > 0 ? Direction.Right : Direction.Left;
                int durationMs = (int)Math.Round(Math.Abs(delta) * _fullSweepMs.Value);
                durationMs = Math.Max(durationMs, minPulseMs);
                durationMs = Math.Min(durationMs, (int)_fullSweepMs.Value);

                Console.WriteLine($"[診斷] AimHorizontalTo：{current:P0} → {targetNormalized:P0}，方向={dir}，脈衝={durationMs}ms");

                // 脈衝被腰斬代表實際轉動量未知，不能宣稱已到位。
                if (!Pulse(dir, durationMs))
                {
                    Console.WriteLine("[診斷] AimHorizontalTo：脈衝未完整執行，視為瞄準失敗。");
                    return false;
                }

                _normalizedPos = targetNormalized;
                return true;
            }
        }

        /// <summary>
        /// 完整開火序列。時序取材自原版 Form_Fidget.cs 的 timer1_Tick 對
        /// Firing 狀態的處理方式：
        ///   - 開火前 300ms 內每 40ms 補送一次 FIRE 指令（原版是每 2 個 20ms
        ///     tick 補送一次，即 FireTimeout&lt;15 &amp;&amp; FireTimeout%2==0），
        ///     確保 USB HID 封包即使偶爾遺失，裝置也一定收得到開火指令。
        ///   - 之後維持約 2.5 秒（原版是 FireTimeout&gt;125 個 20ms tick）讓
        ///     發射機構完成完整的物理動作（上膛/擊發/續轉）。
        ///   - 最後送出 STOP 收尾。
        /// 比新版原本單純呼叫一次 Fire() 更貼近實體裝置實際需要的操作方式。
        /// </summary>
        public void FireSequence()
        {
            lock (_syncRoot)
            {
                if (!DevicePresent)
                {
                    Console.WriteLine("[診斷] FireSequence：裝置未連線，取消開火。");
                    return;
                }

                Console.WriteLine("[診斷] 開火序列開始。");
                Send(_fire);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                long lastResendAt = 0;

                // 前 300ms：每 40ms 補送一次 FIRE，確保指令確實送達
                while (sw.ElapsedMilliseconds < 300)
                {
                    if (!DevicePresent)
                    {
                        Console.WriteLine("[診斷] FireSequence 中止：裝置已離線。");
                        return;
                    }
                    if (sw.ElapsedMilliseconds - lastResendAt >= 40)
                    {
                        Send(_fire);
                        lastResendAt = sw.ElapsedMilliseconds;
                    }
                    Application.DoEvents();
                    Thread.Sleep(10);
                }

                // 剩餘時間：維持不動作，讓發射機構完成物理動作
                while (sw.ElapsedMilliseconds < 2500)
                {
                    if (!DevicePresent)
                    {
                        Console.WriteLine("[診斷] FireSequence 中止：裝置已離線。");
                        return;
                    }
                    Application.DoEvents();
                    Thread.Sleep(20);
                }

                Send(_stop);
                Console.WriteLine("[診斷] 開火序列結束，已送出 STOP。");
            }
        }

        /// <summary>
        /// 讓發射器回到水平中央（正規化位置 0.5），並且用「先歸位到左限
        /// 重新錨定、再轉動全程一半」的方式進行，而不是直接呼叫
        /// AimHorizontalTo(0.5)（那樣只是依賴目前的估算位置去推算，長期
        /// 多次呼叫下累積誤差不會被修正）。
        ///
        /// 這個方法特別設計給「每次開火後都要回正待命」這種高頻率重複的
        /// 動作使用：因為每次都重新從硬體確認過的左限出發，「中央」這個
        /// 位置永遠不會因為前面多次 Pulse 估算的誤差而跟真正的實體中心
        /// 漸漸脫節。代價是比直接呼叫 AimHorizontalTo(0.5) 多花幾秒鐘
        /// （要先跑到底再轉回來），但考量開火序列本身就要 2.5 秒以上，
        /// 這個代價是值得的。
        /// </summary>
        /// <returns>true 表示成功回到中央；false 表示裝置未連線、尚未校正，或轉到左限逾時。</returns>
        public bool ReturnToCenter(int timeoutMs = 6000)
        {
            lock (_syncRoot)
            {
                if (!DevicePresent)
                {
                    Console.WriteLine("[診斷] ReturnToCenter：裝置未連線，取消回正。");
                    return false;
                }
                if (!IsHorizontalCalibrated)
                {
                    Console.WriteLine("[診斷] ReturnToCenter：尚未完成水平校正，無法得知全程時間，取消回正。");
                    return false;
                }

                Console.WriteLine("[診斷] ReturnToCenter：先歸位到左限重新錨定位置...");
                bool leftOk = MoveToLimit(Direction.Left, timeoutMs);
                if (!leftOk)
                {
                    // 馬達已朝左限轉動過卻未確認到位，舊估算值必定失真。
                    _normalizedPos = null;
                    Console.WriteLine("[診斷] ReturnToCenter：轉到左限逾時，位置估算已失效，主迴圈將自動重新校正。");
                    return false;
                }
                _normalizedPos = 0.0;

                int halfMs = (int)Math.Round(_fullSweepMs.Value / 2.0);
                Console.WriteLine($"[診斷] ReturnToCenter：已錨定左限，轉動全程一半（{halfMs}ms）回中央。");
                if (!Pulse(Direction.Right, halfMs))
                {
                    Console.WriteLine("[診斷] ReturnToCenter：脈衝未完整執行，未能回到中央。");
                    return false;
                }

                _normalizedPos = 0.5;
                return true;
            }
        }

        public void Dispose()
        {
            _usb.OnSpecifiedDeviceArrived -= OnDeviceArrived;
            _usb.OnSpecifiedDeviceRemoved -= OnDeviceRemoved;
            _usb.OnDataRecieved -= OnDataReceived;

            // 收尾前如果是新版硬體，關掉指示燈，呼應原版 Form_Fidget_FormClosing
            // 的行為（VersionProfile==1 時送 LED_OFF）。用 try/catch 包起來是
            // 因為此時裝置可能已經被拔掉，SendData 會丟例外，不應該讓收尾流程
            // 因此中斷、造成後面的 UnregisterHandle/Dispose 沒有執行到。
            try
            {
                if (_versionProfile == 1 && DevicePresent)
                    Send(LED_OFF);
            }
            catch
            {
                // 忽略，收尾階段沒有意義再處理
            }

            _usb.UnregisterHandle();
            _window.Dispose();
        }
    }

    /// <summary>
    /// 完全不顯示的隱藏視窗，唯一用途是提供 Win32 window handle
    /// 給 UsbHidPort 接收 WM_DEVICECHANGE（裝置插拔）與 HID 資料相關的
    /// Windows 訊息。不會出現任何畫面，也不處理任何滑鼠/鍵盤事件。
    /// </summary>
    internal class HiddenMessageWindow : NativeWindow, IDisposable
    {
        private readonly UsbHidPort _usb;

        public HiddenMessageWindow(UsbHidPort usb)
        {
            _usb = usb ?? throw new ArgumentNullException(nameof(usb));

            var cp = new CreateParams
            {
                Caption = "ThunderControllerHiddenWindow",
                Width = 0,
                Height = 0,
                X = 0,
                Y = 0,
                Style = 0
            };
            CreateHandle(cp);
        }

        /// <summary>
        /// ★ 這是本次修正的核心：原本這個類別完全沒有 override WndProc，
        ///   代表這個隱藏視窗雖然「存在」、也有合法的 Win32 handle，但收到的
        ///   任何 Windows 訊息都只會走預設處理、從來不會被轉發給
        ///   UsbHidPort.ParseMessages()。
        ///
        ///   後果：UsbHidPort 偵測裝置插拔所依賴的 WM_DEVICECHANGE 訊息，
        ///   以及（視函式庫實作而定，可能）HID 資料到達的相關訊息，都不會
        ///   被處理到。原版 Form_Fidget.cs 的 WndProc override 正是在做這件
        ///   事（this.USB.ParseMessages(ref m)），這裡補回同樣的轉發。
        ///
        ///   ⚠️ 提醒：這個視窗刻意「不是」訊息專用視窗（message-only window，
        ///   也就是不要把 Parent 設成 HWND_MESSAGE = (IntPtr)(-3)）。
        ///   WM_DEVICECHANGE 是用廣播 (HWND_BROADCAST) 方式送給所有一般
        ///   頂層視窗，訊息專用視窗不會收到廣播訊息。維持目前「一般頂層
        ///   視窗、但寬高為 0、樣式為 0」的做法，才能同時滿足「使用者看
        ///   不到」跟「收得到裝置插拔廣播」這兩個需求。
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            _usb.ParseMessages(ref m);
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }
}

// ============================================================================
// 執行緒安全設計備注（給之後維護/擴充這個檔案的人看）
// ============================================================================
// 整個雷達整合的執行緒模型是這樣的：
//
//   [主執行緒 / STA]                         [SerialPort 背景執行緒 (ThreadPool)]
//   ─────────────────                        ──────────────────────────────
//   Program.cs 的 while 迴圈                  RadarLink.OnDataReceived
//     不斷呼叫 Application.DoEvents()           只做：讀一行 → 解析 → 存最新值
//     順便處理 HiddenMessageWindow                          │
//     收到的 USB HID 訊息（WndProc→                         │
//     ParseMessages→觸發 OnDataReceived）                   │
//         │                                                 │
//         ├─ 呼叫 radar.TryTakeDetection() ←──────（唯一交會點，用 lock 保護）
//         │
//         └─ 呼叫 launcher.AimHorizontalTo() / FireSequence()
//            （這些方法內部又會呼叫 MoveToLimit/Pulse，
//             這些方法都需要 Application.DoEvents() 才能正常
//             收到裝置狀態回報，因此「必須」在主執行緒上執行）
//
// 換句話說：MissileLauncherController 的所有公開方法都只能從建立
// HiddenMessageWindow 的那個執行緒（也就是 Main() 的主執行緒）呼叫，
// 這是 Win32 訊息迴圈的天生限制（訊息只會送到建立該視窗 handle 的執行緒），
// 不是這裡刻意加的限制。_syncRoot 鎖是防止「未來有人不小心違反這個假設」，
// 不是用來取代正確的執行緒指派。
// ============================================================================
