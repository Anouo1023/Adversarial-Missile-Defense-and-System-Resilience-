using System;
using System.IO.Ports;
using System.Threading;

namespace ThunderController
{
    /// <summary>
    /// 表示雷達偵測到「有物體連續在警戒距離內出現、隨後離開」的一次事件。
    /// </summary>
    public readonly struct RadarDetection
    {
        public readonly int MinAngle;
        public readonly int MinDistance;
        public readonly int MaxAngle;
        public readonly int MaxDistance;
        public readonly DateTime Timestamp;

        public RadarDetection(int minAngle, int minDistance, int maxAngle, int maxDistance)
        {
            MinAngle = minAngle;
            MinDistance = minDistance;
            MaxAngle = maxAngle;
            MaxDistance = maxDistance;
            Timestamp = DateTime.Now;
        }
    }

    /// <summary>
    /// 负责跟 Arduino 雷达模块 (mini_radar_FINAL_v8.ino) 沟通的序列埠封装。
    /// </summary>
    public sealed class RadarLink : IDisposable
    {
        private readonly SerialPort _port;
        private readonly object _detectionLock = new object();
        private RadarDetection? _pendingDetection;
        private bool _disposed;

        // ==== 除錯用心跳資訊 ====
        // Arduino 的 SerialOutput 現在輸出 4 欄：angle, distance, isobj, scanStep
        private readonly object _heartbeatLock = new object();
        private (int angle, int distance, int isobj, int scanStep, DateTime at)? _lastRawReading;
        private long _totalLinesParsed;
        private long _totalLinesReceived;

        // ==== 連續偵測期間的左右邊界追蹤 ====
        // 改成追蹤「第二小 / 第二大」：
        // 如果這段 episode 只有 1 筆資料，則第二小/第二大退回最小/最大。
        private bool _isObjectNear;

        private int _min1Angle;
        private int _min1Distance;
        private int _min2Angle;
        private int _min2Distance;
        private bool _hasSecondMin;

        private int _max1Angle;
        private int _max1Distance;
        private int _max2Angle;
        private int _max2Distance;
        private bool _hasSecondMax;

        public bool IsOpen => _port.IsOpen;
        public string PortName => _port.PortName;

        public long TotalLinesParsed => Interlocked.Read(ref _totalLinesParsed);
        public long TotalLinesReceived => Interlocked.Read(ref _totalLinesReceived);

        public RadarLink(string portName, int baudRate = 9600)
        {
            _port = new SerialPort(portName, baudRate)
            {
                Parity = Parity.None,
                StopBits = StopBits.One,
                DataBits = 8,
                Handshake = Handshake.None,
                NewLine = "\n",
                ReadTimeout = 500,
            };
        }

        private static bool TryParse(string line, out int angle, out int distance, out int isobj, out int scanStep)
        {
            angle = distance = isobj = scanStep = 0;
            string[] parts = line.Split(',');

            if (parts.Length != 4)
                return false;

            if (!int.TryParse(parts[0].Trim(), out angle)) return false;
            if (!int.TryParse(parts[1].Trim(), out distance)) return false;
            if (!int.TryParse(parts[2].Trim(), out isobj)) return false;
            if (!int.TryParse(parts[3].Trim(), out scanStep)) return false;

            // 角度超出 Arduino 伺服馬達實際行程 (0~180) 的資料一定是傳輸錯誤
            // 或解析錯位造成的，直接視為無效資料，避免拿去換算出荒謬的轉向指令。
            if (angle < 0 || angle > 180) return false;

            // 距離 0 通常代表回波遺失或超出量程，若採用會讓該邊界塌成雷達原點。
            if (distance <= 0) return false;

            return true;
        }

        /// <summary>
        /// 最新一次成功解析到的原始角度/距離/是否有物體/掃描步進值（不論是否為偵測事件），以及收到的時間。
        /// null 表示自開啟序列埠以來一次都還沒解析到過任何有效資料。
        /// </summary>
        public (int angle, int distance, int isobj, int scanStep, DateTime at)? GetLastRawReading()
        {
            lock (_heartbeatLock)
                return _lastRawReading;
        }

        /// <summary>
        /// 開啟序列埠並開始監聽。
        /// </summary>
        public void Open()
        {
            _port.DataReceived += OnDataReceived;
            _port.Open();
        }

        private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            string line;
            try
            {
                line = _port.ReadLine();
            }
            catch (TimeoutException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[雷達][診斷] 讀取序列埠時發生例外，已忽略此次資料：{ex.Message}");
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
                return;

            Interlocked.Increment(ref _totalLinesReceived);

            if (!TryParse(line, out int angle, out int distance, out int isobj, out int scanStep))
            {
                if (_totalLinesReceived <= 5)
                    Console.WriteLine($"[雷達][診斷] 收到但無法解析的資料行（樣本）：\"{line}\"");
                return;
            }

            Interlocked.Increment(ref _totalLinesParsed);
            lock (_heartbeatLock)
            {
                _lastRawReading = (angle, distance, isobj, scanStep, DateTime.Now);
            }

            //bool isObjectDetected = isobj == 1;
            bool isObjectDetected = (isobj == 1) && (scanStep == 2);

            if (isObjectDetected)
            {
                if (!_isObjectNear)
                {
                    _isObjectNear = true;

                    _min1Angle = angle;
                    _min1Distance = distance;
                    _min2Angle = angle;
                    _min2Distance = distance;
                    _hasSecondMin = false;

                    _max1Angle = angle;
                    _max1Distance = distance;
                    _max2Angle = angle;
                    _max2Distance = distance;
                    _hasSecondMax = false;
                }
                else
                {
                    // 最小值維護：拿第二小
                    if (angle < _min1Angle)
                    {
                        _min2Angle = _min1Angle;
                        _min2Distance = _min1Distance;
                        _min1Angle = angle;
                        _min1Distance = distance;
                        _hasSecondMin = true;
                    }
                    else if (!_hasSecondMin || angle < _min2Angle)
                    {
                        _min2Angle = angle;
                        _min2Distance = distance;
                        _hasSecondMin = true;
                    }

                    // 最大值維護：拿第二大
                    if (angle > _max1Angle)
                    {
                        _max2Angle = _max1Angle;
                        _max2Distance = _max1Distance;
                        _max1Angle = angle;
                        _max1Distance = distance;
                        _hasSecondMax = true;
                    }
                    else if (!_hasSecondMax || angle > _max2Angle)
                    {
                        _max2Angle = angle;
                        _max2Distance = distance;
                        _hasSecondMax = true;
                    }
                }
            }
            else if (_isObjectNear)
            {
                _isObjectNear = false;

                bool isBoundaryAngle = (angle > 0 && angle < 10) ||
                                        (angle > 170 && angle < 180);
                if (scanStep != 2 && !isBoundaryAngle)
                {
                    Console.WriteLine(
                    $"[雷達][診斷] 不處理這次事件，因為偵測結束時掃描步進值為 {scanStep}，而非 2。");
                    return;
                }
                int finalMinAngle = _hasSecondMin ? _min2Angle : _min1Angle;
                int finalMinDistance = _hasSecondMin ? _min2Distance : _min1Distance;

                int finalMaxAngle = _hasSecondMax ? _max2Angle : _max1Angle;
                int finalMaxDistance = _hasSecondMax ? _max2Distance : _max1Distance;

                Console.WriteLine(
                    $"[雷達][診斷] 建立偵測事件：Min=({finalMinAngle}°, {finalMinDistance}cm)，" +
                    $"Max=({finalMaxAngle}°, {finalMaxDistance}cm)，掃描步進={scanStep}。" +
                    "直角座標中點與發射器極座標將由控制器換算。");

                lock (_detectionLock)
                {
                    _pendingDetection = new RadarDetection(
                        finalMinAngle, finalMinDistance,
                        finalMaxAngle, finalMaxDistance);
                }
            }
        }

        /// <summary>
        /// 由主執行緒呼叫：如果有尚未處理的偵測事件就取出並清空，回傳 true；
        /// 沒有的話回傳 false。
        /// </summary>
        public bool TryTakeDetection(out RadarDetection detection)
        {
            lock (_detectionLock)
            {
                if (_pendingDetection.HasValue)
                {
                    detection = _pendingDetection.Value;
                    _pendingDetection = null;
                    return true;
                }
            }

            detection = default;
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _port.DataReceived -= OnDataReceived;
                if (_port.IsOpen)
                    _port.Close();
            }
            catch
            {
                // 收尾階段的例外沒有意義，忽略即可
            }

            _port.Dispose();
        }
    }
}