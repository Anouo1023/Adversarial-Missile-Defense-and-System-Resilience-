using System.Drawing;
using RadarCoverageMonitor.Core;
using RadarCoverageMonitor.Runtime;
using LinkState = RadarCoverageMonitor.Core.LinkState;

namespace RadarCoverageMonitor.Ui;

/// <summary>Shows the radars, the current plan with its candidates, and lets the operator add radars and set a goal.</summary>
internal sealed class MainForm : Form
{
    private static readonly Color ChosenColor = Color.FromArgb(220, 240, 220);
    private static readonly Color WarnColor = Color.FromArgb(255, 235, 200);

    private readonly MonitorRuntime _runtime;
    private readonly NatsEndpoint _endpoint;
    private readonly CancellationTokenSource _stop = new();
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };

    private readonly Label _connection = new() { AutoSize = true };
    private readonly Label _planning = new() { AutoSize = true };
    private readonly Label _logFile = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly DataGridView _radars = NewGrid();
    private readonly Label _planTitle = new() { AutoSize = true, Font = new Font("Microsoft JhengHei UI", 11f, FontStyle.Bold) };
    private readonly Label _planCoverage = new() { AutoSize = true };
    private readonly Label _planDetail = new() { AutoSize = true };
    private readonly Label _planNote = new() { AutoSize = true, ForeColor = Color.DarkRed };
    private readonly DataGridView _candidates = NewGrid();
    private readonly TextBox _goal = new() { Width = 360 };
    private readonly TextBox _newId = new() { Width = 90 };
    private readonly NumericUpDown _newX = new() { Minimum = -150, Maximum = 150, Value = 0, Width = 95 };
    private readonly Label _addResult = new() { AutoSize = true };
    private readonly Label _radarCount = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    private FinalPlan? _shown;
    private bool _shownIsProvisional;
    private Button _applyGoal = null!;
    private Button _addButton = null!;

    public MainForm(MonitorRuntime runtime, NatsEndpoint endpoint)
    {
        _runtime = runtime;
        _endpoint = endpoint;

        Text = "雷達覆蓋監控（v19）";
        Font = new Font("Microsoft JhengHei UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(900, 600);
        WindowState = FormWindowState.Maximized;

        BuildLayout();

        _runtime.LogMessage += message => OnUi(() => AppendLog(message));
        _runtime.PlanUpdated += (plan, provisional) => OnUi(() => ShowPlan(plan, provisional));
        _runtime.StateChanged += () => OnUi(RenderHeader);
        _refresh.Tick += (_, _) =>
        {
            RenderRadars();
            RenderHeader();
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _refresh.Start();
        RenderHeader();
        RenderRadars();
        _ = Task.Run(() => _runtime.RunAsync(_endpoint, _stop.Token));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _refresh.Stop();
        _stop.Cancel();
        base.OnFormClosing(e);
    }

    /// <summary>Saves a picture of the window; used by the --snapshot check.</summary>
    public void SaveSnapshot(string path)
    {
        using var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height);
        DrawToBitmap(bitmap, new Rectangle(Point.Empty, ClientSize));
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>Presses the same buttons a person would; used by the --snapshot check.</summary>
    public void RunDemo(string? goal, string? radarId, int radarX)
    {
        if (goal is not null)
        {
            _goal.Text = goal;
            _applyGoal.PerformClick();
        }
        if (radarId is not null)
        {
            _newId.Text = radarId;
            _newX.Value = radarX;
            _addButton.PerformClick();
        }
    }

    // ---------- layout ----------

    private static DataGridView NewGrid() => new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = SystemColors.Window,
        MultiSelect = false,
    };

    private void BuildLayout()
    {
        _radars.Columns.AddRange(
            Column("雷達", 8), Column("連線", 16), Column("同步", 14), Column("目前座標 (X, Y)", 15),
            Column("朝向", 8), Column("建議座標 (X, Y)", 15), Column("最後資料", 12));
        _candidates.Columns.AddRange(
            Column("來源", 12), Column("有效", 6), Column("覆蓋率", 9), Column("加權", 9),
            Column("移動量", 9), Column("配置", 22), Column("說明／錯誤", 33));

        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        header.Controls.AddRange(new Control[] { _connection, Gap(), _planning, Gap(), _logFile });

        var planBox = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        planBox.Controls.AddRange(new Control[] { _planTitle, _planCoverage, _planDetail, _planNote });

        var goalButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _applyGoal = Button("套用目標並重新規劃", (_, _) => _runtime.SetOperatorGoal(_goal.Text));
        goalButtons.Controls.Add(_applyGoal);
        goalButtons.Controls.Add(Button("清除目標", (_, _) =>
        {
            _goal.Clear();
            _runtime.SetOperatorGoal(null);
        }));
        goalButtons.Controls.Add(Button("立即重新規劃", (_, _) => _runtime.RequestPlan(PlanTrigger.Operator)));
        var goalBox = new GroupBox { Text = "操作員目標（例如：優先保護左上角）", Dock = DockStyle.Fill, AutoSize = true };
        var goalLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        goalLayout.Controls.AddRange(new Control[] { _goal, goalButtons });
        goalBox.Controls.Add(goalLayout);

        _addButton = Button("新增雷達", (_, _) => AddRadar());
        var addRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        addRow.Controls.AddRange(new Control[]
        {
            new Label { Text = "編號", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _newId,
            new Label { Text = "X (cm)", AutoSize = true, Margin = new Padding(10, 8, 3, 3) }, _newX,
            new Label { Text = "視野半徑 100 cm、朝向 90°（固定，下邊界）", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(10, 8, 3, 3) },
            _addButton,
        });
        var addBox = new GroupBox { Text = "新增雷達", Dock = DockStyle.Fill, AutoSize = true };
        var addLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        addLayout.Controls.AddRange(new Control[] { addRow, _addResult, _radarCount });
        addBox.Controls.Add(addLayout);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        bottom.Controls.Add(goalBox, 0, 0);
        bottom.Controls.Add(addBox, 1, 0);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10), AutoScroll = true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 28));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(Titled("雷達狀態", _radars, 250), 0, 1);
        root.Controls.Add(planBox, 0, 2);
        root.Controls.Add(Titled("候選配置（覆蓋率為 5 cm 網格估算值，由 C# 重新計算）", _candidates, 190), 0, 3);
        root.Controls.Add(bottom, 0, 4);
        root.Controls.Add(Titled("紀錄", _log, 110), 0, 5);
        Controls.Add(root);
    }

    private static DataGridViewTextBoxColumn Column(string title, float weight) =>
        new() { HeaderText = title, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable };

    private static Control Gap() => new Label { Text = "　", AutoSize = true };

    private static Button Button(string text, EventHandler onClick)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
        button.Click += onClick;
        return button;
    }

    private static Control Titled(string title, Control content, int minimumHeight)
    {
        var box = new GroupBox { Text = title, Dock = DockStyle.Fill, MinimumSize = new Size(0, minimumHeight) };
        box.Controls.Add(content);
        return box;
    }

    // ---------- reactions ----------

    private void OnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }
        try
        {
            BeginInvoke(action);
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            // The window is closing.
        }
    }

    private void AppendLog(string message)
    {
        _log.AppendText(message + Environment.NewLine);
        if (_log.Lines.Length > 400)
        {
            _log.Lines = _log.Lines.Skip(_log.Lines.Length - 300).ToArray();
            _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }
    }

    private void AddRadar()
    {
        string id = _newId.Text.Trim();
        if (_runtime.TryAddRadar(id, (int)_newX.Value, out string? error))
        {
            _addResult.ForeColor = Color.DarkGreen;
            _addResult.Text = $"已新增 {id}（x = {(int)_newX.Value} cm）。穩定收到資料 10 秒後才會納入計畫。";
            _newId.Clear();
            RenderRadars();
        }
        else
        {
            _addResult.ForeColor = Color.DarkRed;
            _addResult.Text = error;
        }
    }

    // ---------- rendering ----------

    private void RenderHeader()
    {
        _connection.Text = $"NATS：{_runtime.ConnectionState}（{_endpoint.Url}，訂閱 {_endpoint.Subject}）";
        _planning.Text = _runtime.Planning ? "規劃中…" : "閒置";
        _logFile.Text = $"實驗紀錄：{_runtime.LogFile}";
    }

    private void RenderRadars()
    {
        IReadOnlyList<RadarView> views = _runtime.Monitor.GetRadarViews(DateTimeOffset.UtcNow);
        FinalPlan? plan = _runtime.LastPlan;

        while (_radars.Rows.Count < views.Count)
        {
            _radars.Rows.Add();
        }
        while (_radars.Rows.Count > views.Count)
        {
            _radars.Rows.RemoveAt(_radars.Rows.Count - 1);
        }

        for (int i = 0; i < views.Count; i++)
        {
            RadarDefinition definition = views[i].Definition;
            RadarStatus status = views[i].Status;
            DataGridViewRow row = _radars.Rows[i];

            string link = status.Link switch
            {
                LinkState.Online => "在線",
                LinkState.Recovering => "恢復確認中",
                _ => "離線",
            };
            if (status.IsUnstable)
            {
                link += "（不穩定）";
            }

            string recommended = plan is not null && plan.Poses.TryGetValue(definition.Id, out RadarPose pose)
                ? $"({pose.X}, {pose.Y})"
                : "—";
            string sync = status.Sync switch
            {
                SyncState.AwaitingSync => "等待設定同步",
                SyncState.Synced => "已同步",
                _ => "—",
            };

            row.Cells[0].Value = definition.Id;
            row.Cells[1].Value = link;
            row.Cells[2].Value = sync;
            row.Cells[3].Value = status.ReportedPose is { } reported ? $"({reported.X}, {reported.Y})" : "—";
            row.Cells[4].Value = $"{status.ReportedPose?.Theta ?? definition.Theta}°";
            row.Cells[5].Value = recommended;
            row.Cells[6].Value = status.LastValidAt is { } last ? $"{Math.Max(0, (DateTimeOffset.UtcNow - last).TotalSeconds):0} 秒前" : "—";

            Color back = status.Link switch
            {
                LinkState.Offline => WarnColor,
                LinkState.Recovering => Color.FromArgb(255, 250, 215),
                _ => SystemColors.Window,
            };
            row.DefaultCellStyle.BackColor = back;
            row.DefaultCellStyle.SelectionBackColor = back;
            row.DefaultCellStyle.SelectionForeColor = row.DefaultCellStyle.ForeColor.IsEmpty ? SystemColors.ControlText : row.DefaultCellStyle.ForeColor;
            row.Cells[2].Style.BackColor = status.Sync == SyncState.AwaitingSync ? Color.FromArgb(255, 235, 200) : back;
            row.Cells[2].Style.SelectionBackColor = row.Cells[2].Style.BackColor;
        }

        _radarCount.Text = $"目前 {views.Count} 台，上限 {_runtime.Settings.MaxRadars} 台。";
    }

    private void ShowPlan(FinalPlan plan, bool provisional)
    {
        if (plan.IsStale)
        {
            return;
        }
        _shown = plan;
        _shownIsProvisional = provisional;
        RenderPlan();
        RenderRadars();
    }

    private void RenderPlan()
    {
        FinalPlan? plan = _shown;
        if (plan is null)
        {
            _planTitle.Text = "尚無計畫";
            return;
        }

        string trigger = plan.Trigger switch
        {
            PlanTrigger.Startup => "啟動",
            PlanTrigger.Offline => "有雷達離線",
            PlanTrigger.Recovered => "有雷達恢復",
            PlanTrigger.Added => "新增雷達",
            _ => "操作員",
        };
        _planTitle.Text = $"計畫 v{plan.StateVersion}（觸發：{trigger}）" +
                          (_shownIsProvisional ? "　演算法暫定結果，等待 LLM 回覆…" : "");

        if (plan.OnlineIds.Count == 0)
        {
            _planCoverage.Text = "無可用雷達，覆蓋率 0%。";
            _planDetail.Text = "";
            _planNote.Text = "";
            _candidates.Rows.Clear();
            return;
        }

        string weighted = plan.WeightedCoverage is { } w ? $"　加權覆蓋率：{w:P1}" : "";
        _planCoverage.Text = $"覆蓋率（5 cm 網格估算值）：調整前 {plan.CurrentCoverage:P1} → 調整後 {plan.Coverage:P1}{weighted}";

        string source = plan.Source == PlanSource.Llm ? $"LLM（{plan.Model ?? "未知模型"}）" : "演算法";
        string llm = plan.Llm switch
        {
            LlmStatus.Answered => $"已回覆（{plan.LlmLatency?.TotalSeconds:0.0} 秒" + (plan.LlmModel is null ? "）" : $"，{plan.LlmModel}）"),
            LlmStatus.TimedOut => "逾時",
            LlmStatus.Failed => "失敗",
            _ => _shownIsProvisional ? "詢問中…" : "未詢問",
        };
        string goal = plan.OperatorGoal is null ? "" : $"　目標：{plan.OperatorGoal}";
        _planDetail.Text = $"採用來源：{source}　總移動量：{plan.TotalMovement} cm　LLM：{llm}{goal}";
        _planNote.Text = plan.FallbackReason is null || _shownIsProvisional ? "" : $"備註：{plan.FallbackReason}";

        RenderCandidates(plan);
    }

    private void RenderCandidates(FinalPlan plan)
    {
        _candidates.Rows.Clear();
        CandidateEvaluation? chosen = plan.Candidates.FirstOrDefault(c =>
            c.Source == plan.Source && c.IsValid && c.Layout is not null && c.Layout.OrderBy(p => p.Key).SequenceEqual(plan.Layout.OrderBy(p => p.Key)));

        foreach (CandidateEvaluation candidate in plan.Candidates)
        {
            string source = candidate.Source == PlanSource.Algorithm ? "演算法" : $"LLM #{candidate.Index}";
            string layout = candidate.Layout is null
                ? "—"
                : string.Join(", ", candidate.Layout.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));
            string note = candidate.IsValid ? candidate.Reason ?? "" : "無效：" + string.Join("；", candidate.Errors);

            int index = _candidates.Rows.Add(
                source + (ReferenceEquals(candidate, chosen) ? "　◀ 採用" : ""),
                candidate.IsValid ? "是" : "否",
                candidate.IsValid ? candidate.Coverage.ToString("P1") : "—",
                candidate.WeightedCoverage is { } cw ? cw.ToString("P1") : "—",
                candidate.IsValid ? $"{candidate.Movement} cm" : "—",
                layout,
                note);

            DataGridViewRow row = _candidates.Rows[index];
            Color back = ReferenceEquals(candidate, chosen) ? ChosenColor : SystemColors.Window;
            row.DefaultCellStyle.BackColor = back;
            row.DefaultCellStyle.SelectionBackColor = back;
            Color text = candidate.IsValid ? SystemColors.ControlText : Color.DarkRed;
            row.DefaultCellStyle.ForeColor = text;
            row.DefaultCellStyle.SelectionForeColor = text;
        }
    }
}
