using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KeyHoldMacro
{
    // Keep one native UI/message-loop lifetime while language changes replace
    // the main form, without exiting and restarting the application.
    internal sealed class KeyHoldContext : ApplicationContext
    {
        private readonly Func<MainForm> createForm;
        internal MainForm Window { get { return MainForm as MainForm; } }
        // The worker owns the emergency/manual pause latch and paired key-ups.
        // Its lifetime spans every localized window in this application session.
        private readonly KeyboardWorker session;
        internal KeyHoldContext()
        {
            session = new KeyboardWorker();
            createForm = () => new MainForm(false, null, session);
            try { MainForm = createForm(); }
            catch { session.Dispose(); throw; }
        }
        protected override void Dispose(bool disposing)
        {
            try { base.Dispose(disposing); }
            finally { if (disposing) session?.Dispose(); }
        }
        internal KeyHoldContext(Func<MainForm> factory)
        { createForm = factory; MainForm = createForm(); }
        protected override void OnMainFormClosed(object sender, EventArgs e)
        {
            MainForm previous = (MainForm)sender;
            if (previous.NextLanguage == null) { base.OnMainFormClosed(sender, e); return; }
            L.Language = previous.NextLanguage;
            MainForm = createForm();
            previous.Dispose();
            MainForm.Show();
        }
    }

    internal sealed class ProfileItem
    {
        public string Name, Path;
        public override string ToString() { return Name; }
    }

    internal sealed partial class MainForm : FluentWindow
    {
        private readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyHoldMacro", "Profiles");
        private readonly KeyboardWorker worker;
        private readonly WorkerNotifications workerNotifications;
        private readonly System.Windows.Forms.Timer cursorTimer = new System.Windows.Forms.Timer { Interval = 40 };
        private readonly System.Windows.Forms.Timer countdownTimer = new System.Windows.Forms.Timer();
        private readonly Stopwatch countdownClock = new Stopwatch();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly DataGridView grid = new FluentGrid();
        private readonly ComboBox profiles = new FluentComboBox();
        private readonly TextBox name = new TextBox();
        private readonly CheckBox suppress = new FluentToggle();
        private readonly Label gameLock = FluentUi.Text(L.T("BlueArchive.exe · 切入启用，切出暂停"), 9F, false);
        private readonly Label status = new Label(), cursor = new Label(), picked = new Label();
        private readonly Button start = new FluentButton { Tone = FluentButtonTone.Primary };
        private readonly Label runState = new Label();
        private readonly TableLayoutPanel settings = new FluentTableLayoutPanel();
        private readonly ComboBox language = new FluentComboBox();
        private readonly CheckBox sound = new FluentToggle();
        private readonly Button testSound = new FluentButton();
        private readonly FeedbackAudio audio;
        private readonly Func<FeedbackCue, bool> soundSink;
        private bool soundEnabled = true, changingSound;
        private int previewSoundIndex;
        private readonly bool previewOnly, sharedWorker;
        private bool profileUnavailable, presetsUnavailable;
        internal string NextLanguage { get; private set; }
        private bool loading, dirty, closing, drainingWorkerEvents;
        private string currentPath, loadedName;
        private int captureRow = -1, countdownVersion;
        private Point? lastCursor;
        private Rectangle lastDesktop;
        private MacroEditor editing;
        private Action<GamePoint> actionPoint;
        private ClientArea lastCapturedClient, lastCursorArea;
        private IntPtr gameWindow;
        public MainForm() : this(false) { }
        internal MainForm(bool previewOnly) : this(previewOnly, null) { }
        internal MainForm(bool previewOnly, Func<FeedbackCue, bool> feedbackSink, KeyboardWorker session = null)
        {
            this.previewOnly = previewOnly;
            sharedWorker = session != null;
            if (previewOnly) soundSink = feedbackSink;
            else
            {
                soundEnabled = FeedbackPreference.Read(FeedbackPreference.PathName);
                audio = new FeedbackAudio(); soundSink = audio.Play;
            }
            Text = "KeyHold";
            ClientSize = new Size(1190, 850); MinimumSize = new Size(1080, 680);
            StartPosition = FormStartPosition.CenterScreen;
            if (!previewOnly) Directory.CreateDirectory(folder);
            BuildUI();
            if (previewOnly)
            {
                LoadProfile(new Profile(), null); RefreshAppearance();
                return;
            }
            try
            {
                LoadPresetFile(PresetPath);
                worker = session ?? new KeyboardWorker();
                UpdateDiagnosticButton();
                worker.SetPresets(presets);
                ConfigureTray();
                LoadProfile(new Profile(), null);
                RefreshProfiles();
                TryLoadLast();
                RefreshAppearance();
                cursorTimer.Tick += RefreshCursor;
                countdownTimer.Tick += TickCountdown;
                VisibleChanged += UpdateCursorTimer;
                Resize += delegate
                {
                    if (WindowState == FormWindowState.Minimized) Hide();
                    UpdateCursorTimer(this, EventArgs.Empty);
                };
                FormClosing += OnClosing;
                SystemEvents.SessionSwitch += SessionChanged;
                SystemEvents.PowerModeChanged += PowerChanged;
                Shown += delegate { grid.ClearSelection(); grid.Rows[0].Selected = true; ReviewOnLoad(); };
                workerNotifications = new WorkerNotifications(DrainWorkerEvents);
                worker.SetNotificationWindow(workerNotifications.Handle);
            }
            catch { Dispose(); throw; }
        }

        private Button CreateButton(string text, EventHandler action, int width)
        {
            using (Font font = FluentUi.Font(10F, FontStyle.Regular))
                width = Math.Max(width, TextRenderer.MeasureText(text, font).Width + 16);
            Button b = new FluentButton { Text = text, Width = width, Height = 36 };
            b.Click += (sender, args) =>
            {
                CancelPendingStart();
                CancelRowCapture();
                action(sender, args);
            };
            return b;
        }
        private FlowLayoutPanel Flow()
        {
            FlowLayoutPanel p = new FluentFlowLayoutPanel(); p.Dock = DockStyle.Fill;
            p.WrapContents = false; p.Padding = new Padding(0); p.Margin = new Padding(0); p.BackColor = Color.Transparent; return p;
        }
        private void BuildUI()
        {
            TableLayoutPanel root = new FluentTableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 12, 20, 12), ColumnCount = 1, RowCount = 4 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            // Preserve usable rows on compact displays. A short work area
            // scrolls the entire surface instead of collapsing the grid.
            root.MinimumSize = new Size(1010, 630);
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            viewport.Controls.Add(root);
            Controls.Add(viewport);

            var heading = new FluentTableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
            for (int i = 0; i < 5; i++) heading.ColumnStyles.Add(i == 1 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            Label title = FluentUi.Text(L.T("宏配置"), 21F, false);
            title.Font = FluentUi.Font(21F, FontStyle.Bold);
            title.Anchor = AnchorStyles.Left;
            heading.Controls.Add(title, 0, 0);
            var shortcuts = FluentUi.Text(L.T("F6 记录候选点   ·   F8 启停   ·   F12 急停"), 9F, true);
            shortcuts.Anchor = AnchorStyles.Left;
            shortcuts.Margin = new Padding(20, 0, 0, 0);
            heading.Controls.Add(shortcuts, 1, 0);
            runState.Text = L.T("●  已暂停"); runState.AutoSize = true;
            runState.Anchor = AnchorStyles.Right; runState.Font = FluentUi.Font(11F, FontStyle.Bold);
            runState.Margin = new Padding(0, 0, 14, 0);
            heading.Controls.Add(runState, 2, 0);
            testSound.Text = L.T("试听提示音"); testSound.Width = 120; testSound.Height = 36;
            testSound.Anchor = AnchorStyles.Right;
            testSound.Click += delegate { PreviewSound(); };
            heading.Controls.Add(testSound, 3, 0);
            language.DropDownStyle = ComboBoxStyle.DropDownList; language.Width = 150;
            language.Items.AddRange(new object[] { "简体中文", "English" });
            language.SelectedIndex = L.Language == "en" ? 1 : 0;
            language.AccessibleName = "Language / 语言";
            language.Anchor = AnchorStyles.Right; language.Margin = new Padding(12, 10, 0, 10);
            heading.Controls.Add(language, 4, 0);
            // Native combo selection (including UI Automation) must return
            // before its owning window is disposed and reconstructed.
            language.SelectedIndexChanged += delegate
            {
                if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { if (!IsDisposed && !closing) ChangeLanguage(); });
            };
            root.Controls.Add(heading, 0, 0);

            settings.Dock = DockStyle.Fill; settings.Margin = new Padding(0); settings.ColumnCount = 1; settings.RowCount = 4;
            settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 109));
            settings.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            root.Controls.Add(settings, 0, 1);

            FluentCard profileCard = new FluentCard { Dock = DockStyle.Fill, Padding = new Padding(14, 7, 14, 7), Margin = new Padding(0, 0, 0, 7) };
            TableLayoutPanel profileBody = new FluentTableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = new Padding(0) };
            profileBody.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            profileBody.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            FlowLayoutPanel p = Flow();
            Label label = FluentUi.Text(L.T("已存配置"), 9.5F, true); label.Padding = new Padding(0, 9, 12, 0); p.Controls.Add(label);
            profiles.DropDownStyle = ComboBoxStyle.DropDownList; profiles.FlatStyle = FlatStyle.Flat; profiles.Width = 255;
            profiles.Margin = new Padding(0, 6, 12, 0); p.Controls.Add(profiles);
            p.Controls.Add(CreateButton(L.T("读取"), delegate { ReadSelected(); }, 66));
            p.Controls.Add(CreateButton(L.T("新建"), delegate { if (DiscardOrSave()) LoadProfile(new Profile { Name = L.T("新配置") }, null); }, 66));
            p.Controls.Add(CreateButton(L.T("导入 JSON"), delegate { Import(); }, 106));
            p.Controls.Add(CreateButton(L.T("导出 JSON"), delegate { Export(); }, 106));
            p.Controls.Add(CreateButton(L.T("配置目录"), delegate { System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\""); }, 100));
            profileBody.Controls.Add(p, 0, 0);
            p = Flow(); label = FluentUi.Text(L.T("配置名称"), 9.5F, true); label.Padding = new Padding(0, 9, 12, 0); p.Controls.Add(label);
            name.MaxLength = 80; name.AccessibleName = L.T("配置名称");
            FluentTextField nameField = new FluentTextField(name) { Width = 255, Height = 36, Margin = new Padding(0, 3, 12, 0) };
            name.TextChanged += Changed; p.Controls.Add(nameField);
            p.Controls.Add(CreateButton(L.T("保存配置"), delegate { SaveProfile(); }, 106));
            usePresets.Text = L.T("启用战斗预设");
            usePresets.Width = 235; usePresets.Margin = new Padding(12, 5, 0, 0);
            usePresets.CheckedChanged += Changed;
            p.Controls.Add(usePresets);
            label = FluentUi.Text(L.T("改名后保存会新建一份，原配置保留。"), 9F, true); label.Padding = new Padding(8, 10, 0, 0); p.Controls.Add(label);
            profileBody.Controls.Add(p, 0, 1); profileCard.Controls.Add(profileBody); settings.Controls.Add(profileCard, 0, 0);

            FluentCard mappingCard = new FluentCard { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 8), Margin = new Padding(0, 0, 0, 4) };
            TableLayoutPanel mapping = new FluentTableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Margin = new Padding(0) };
            mapping.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            mapping.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            mapping.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var tools = Flow();
            tools.Controls.Add(CreateButton(L.T("启动前确认 · 时序"), delegate { EditTiming(); }, 154));
            tools.Controls.Add(CreateButton(L.T("手牌校准"), delegate { CalibrateHand(); }, 132));
            tools.Controls.Add(CreateButton(L.T("预设按键"), delegate { EditPresets(); }, 118));
            AddRecordingTools(tools);
            mapping.Controls.Add(tools, 0, 0);
            mapping.Controls.Add(summary, 0, 1);
            grid.Dock = DockStyle.Fill; grid.Margin = new Padding(0); grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false; grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.RowHeadersVisible = false; grid.AutoGenerateColumns = false; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            FluentUi.ConfigureGrid(grid);
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "number", HeaderText = L.T("序号"), ReadOnly = true, MinimumWidth = 68, FillWeight = 56 });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "enabled", HeaderText = L.T("启用"), MinimumWidth = 68, FillWeight = 56 });
            DataGridViewComboBoxColumn key = new DataGridViewComboBoxColumn { Name = "key", HeaderText = L.T("触发按键"), MinimumWidth = 126, FillWeight = 116, FlatStyle = FlatStyle.Flat };
            key.Items.Add(""); foreach (string k in KeyCatalog.Keys.Keys) key.Items.Add(k); grid.Columns.Add(key);
            var mode = new DataGridViewComboBoxColumn { Name = "mode", HeaderText = L.T("功能"), MinimumWidth = 158, FillWeight = 152, FlatStyle = FlatStyle.Flat };
            foreach (var item in ModeNames) mode.Items.Add(item);
            grid.Columns.Add(mode);
            var skill = new DataGridViewComboBoxColumn { Name = "skill", HeaderText = L.T("选牌键"), MinimumWidth = 98, FillWeight = 90, FlatStyle = FlatStyle.Flat };
            foreach (string k in KeyCatalog.Keys.Keys) skill.Items.Add(k);
            grid.Columns.Add(skill);
            grid.Columns.Add(FluentUi.CoordinateColumn("x"));
            grid.Columns.Add(FluentUi.CoordinateColumn("y"));
            grid.Columns.Add(new DataGridViewButtonColumn { Name = "candidate", HeaderText = L.T("候选点位"), MinimumWidth = 120, FillWeight = 110 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "label", HeaderText = L.T("备注"), FillWeight = 118 });
            grid.Columns.Add(new DataGridViewButtonColumn { Name = "custom", HeaderText = L.T("设置"), FillWeight = 105 });
            foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Rows.Add(15);
            grid.CellBeginEdit += (_, _) => { CancelPendingStart(); CancelRowCapture(); };
            grid.CurrentCellChanged += (_, _) =>
            {
                if (captureRow >= 0 && grid.CurrentRow?.Index != captureRow) CancelRowCapture();
            };
            grid.CellValueChanged += (_, e) =>
            {
                if (!loading && e.RowIndex >= 0) RowEdited(e.RowIndex);
                if (!loading && e.RowIndex >= 0 && e.ColumnIndex == mode.Index) UpdateCustom(grid.Rows[e.RowIndex]);
            };
            grid.CellFormatting += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                var row = grid.Rows[e.RowIndex];
                if (e.ColumnIndex == skill.Index && row.Cells["skill"].ReadOnly)
                { e.Value = ""; e.FormattingApplied = true; }
                if (e.ColumnIndex == key.Index && Conflict(row))
                    e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Palette.Danger;
            };
            grid.CellContentClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                if (e.ColumnIndex == grid.Columns["custom"].Index) EditMacro(e.RowIndex);
                else if (e.ColumnIndex == grid.Columns["candidate"].Index) ShowCandidateMenu(grid.Rows[e.RowIndex]);
            };
            grid.CellValueChanged += Changed;
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.DataError += delegate(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; status.Text = L.T("表格值无效，请重新输入。"); };
            mapping.Controls.Add(grid, 0, 2); mappingCard.Controls.Add(mapping); settings.Controls.Add(mappingCard, 0, 1);

            p = Flow();
            p.Controls.Add(CreateButton(L.T("录入选中行按键"), delegate { BeginRowCapture(); }, 152));
            p.Controls.Add(recordRow);
            p.Controls.Add(CreateButton(L.T("编辑选中功能"), delegate { EditMacro(SelectedRow()); }, 168));
            p.Controls.Add(CreateButton(L.T("清空选中行"), delegate
            {
                int i = SelectedRow(); LoadRow(i, null); Changed(this, EventArgs.Empty);
            }, 118));
            p.Controls.Add(CreateButton(L.T("转换旧坐标"), delegate { ConvertLegacyPoints(); }, 142));
            picked.AutoSize = true; picked.Padding = new Padding(4, 11, 0, 0); picked.Font = FluentUi.Font(9F, FontStyle.Regular); picked.Tag = "muted"; p.Controls.Add(picked);
            settings.Controls.Add(p, 0, 2);

            FluentCard behaviorCard = new FluentCard { Dock = DockStyle.Fill, Padding = new Padding(16, 5, 16, 5), Margin = new Padding(0, 0, 0, 5) };
            FlowLayoutPanel toggles = Flow(); suppress.Text = L.T("拦截宏按键（不传给目标应用）"); suppress.Width = 340;
            gameLock.Margin = new Padding(0, 7, 24, 0);
            suppress.Margin = new Padding(0, 0, 24, 0);
            suppress.CheckedChanged += Changed;
            sound.Text = L.T("状态提示音"); sound.Width = 180; sound.MinimumSize = new Size(180, 32); sound.Margin = new Padding(0);
            sound.Checked = soundEnabled; sound.CheckedChanged += delegate { ChangeSound(); };
            toggles.Controls.Add(suppress); toggles.Controls.Add(gameLock); toggles.Controls.Add(sound); behaviorCard.Controls.Add(toggles);
            settings.Controls.Add(behaviorCard, 0, 3);

            p = Flow();
            start.Text = L.T("3 秒后启用并最小化"); start.Width = 218; start.Height = 38; start.Margin = new Padding(0, 3, 10, 3);
            start.Click += delegate
            {
                if (countdownTimer.Enabled) { CancelPendingStart(); return; }
                CancelRowCapture();
                try
                {
                    if (NeedsConfirmation()) { EditTiming(); return; }
                    GetStartProfile(); countdownVersion = worker.NewStartRequest();
                    countdownClock.Restart();
                    countdownTimer.Start(); TickCountdown(this, EventArgs.Empty);
                    status.Text = L.T("请在 3 秒内切到 BlueArchive.exe 游戏窗口。");
                }
                catch (Exception ex) { Error(ex.Message); }
            };
            p.Controls.Add(start);
            FluentButton stop = (FluentButton)CreateButton(L.T("立即停止 · F12"), delegate { EmergencyStop(); }, 170); stop.Tone = FluentButtonTone.Danger; p.Controls.Add(stop);
            p.Controls.Add(CreateButton(L.T("最小化到托盘"), delegate { WindowState = FormWindowState.Minimized; }, 152));
            diagnosticButton = CreateButton(L.T("输入诊断 ▾"), ShowDiagnostics, 140);
            p.Controls.Add(diagnosticButton);
            label = FluentUi.Text(L.T("手动暂停后，在游戏中按 F8 恢复。"), 9F, true); label.Padding = new Padding(8, 13, 0, 0); p.Controls.Add(label); root.Controls.Add(p, 0, 2);
            var statusCard = new FluentCard { Dock = DockStyle.Fill, Padding = new Padding(12, 2, 12, 2), CornerRadius = 6, Margin = new Padding(0) };
            var footer = new FluentTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 345));
            status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; status.AutoEllipsis = true;
            status.Font = FluentUi.Font(9F, FontStyle.Regular);
            status.Text = L.T("已暂停。切到 BlueArchive.exe 游戏窗口后自动启用。");
            cursor.Dock = DockStyle.Fill; cursor.TextAlign = ContentAlignment.MiddleRight;
            cursor.Font = FluentUi.Font(9F, FontStyle.Regular); cursor.Tag = "muted";
            footer.Controls.Add(status, 0, 0); footer.Controls.Add(cursor, 1, 0);
            statusCard.Controls.Add(footer); root.Controls.Add(statusCard, 0, 3);
        }
        private void ConfigureTray()
        {
            tray.Icon = Icon; tray.Text = L.T("KeyHold：已暂停"); tray.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(L.T("打开配置（自动暂停）"), null, delegate { ShowSettings(); });
            menu.Items.Add(L.T("紧急停止 F12"), null, delegate { EmergencyStop(); });
            menu.Items.Add(L.T("退出"), null, delegate { Close(); });
            tray.ContextMenuStrip = menu; tray.DoubleClick += delegate { ShowSettings(); };
        }
        private void ShowSettings()
        {
            EmergencyStop(false); Show(); WindowState = FormWindowState.Normal; Activate();
        }
        private void ChangeLanguage()
        {
            string requested = language.SelectedIndex == 1 ? "en" : "zh-CN";
            if (requested == L.Language) return;
            if (previewOnly) { NextLanguage = requested; return; }
            EmergencyStop(false);
            if (!DiscardOrSave()) { language.SelectedIndex = L.Language == "en" ? 1 : 0; return; }
            try { L.SavePreference(L.PreferencePath, requested); }
            catch (Exception ex)
            {
                language.SelectedIndex = L.Language == "en" ? 1 : 0;
                Error(L.T("语言设置无法保存：") + ex.Message); return;
            }
            NextLanguage = requested;
            Close();
        }
        private void SetRunning(bool value)
        {
            diagnosticButton.Enabled = !value;
            language.Enabled = !value; settings.Enabled = !value; start.Enabled = !value; testSound.Enabled = !value;
            tray.Text = value ? L.T("KeyHold：运行中（F12 停止）") : L.T("KeyHold：已暂停");
            runState.Text = value ? L.T("●  运行中") : L.T("●  已暂停");
            runState.ForeColor = value ? Palette.Success : Palette.Muted;
            status.ForeColor = value ? Palette.Success : Palette.Text;
        }
        private void UpdateCursorTimer(object sender, EventArgs args)
        {
            if (closing) return;
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                if (!cursorTimer.Enabled)
                {
                    RefreshCursor(sender, args); cursorTimer.Start();
                }
            }
            else cursorTimer.Stop();
        }
        private void RefreshCursor(object sender, EventArgs args)
        {
            Native.POINT point;
            if (Visible && WindowState != FormWindowState.Minimized && Native.GetCursorPos(out point))
                UpdateCursor(point.x, point.y, Native.Desktop);
        }
        private void DrainWorkerEvents()
        {
            if (closing || drainingWorkerEvents) return;
            string warning = null;
            drainingWorkerEvents = true;
            try
            {
                WorkerEvent e;
                if (!worker.TryDequeue(out e)) return;
                FeedbackBatch feedback = new FeedbackBatch();
                do { HandleWorkerEvent(e, feedback, ref warning); }
                while (worker.TryDequeue(out e));
                if (!closing) PlayFeedback(feedback.Take(worker.StartVersion), false);
            }
            catch
            {
                if (!closing) worker.SetNotificationWindow(workerNotifications.Handle);
                throw;
            }
            finally { drainingWorkerEvents = false; }
            // A dialog has its own message loop. Show it after draining the batch.
            if (!closing && warning != null && warning == status.Text) ShowErrorDialog(warning);
        }
        private void HandleWorkerEvent(WorkerEvent e, FeedbackBatch feedback, ref string warning)
        {
            if (e.Kind != "autoError" || status.Text != e.Text || status.ForeColor != Palette.Danger)
                feedback.Add(e.Cue, e.StartVersion);
            // A queued result or acknowledgement can arrive after another capture
            // or a profile change. Row captures also check the original target.
            if (worker != null && (e.Kind is "key" or "preset" or "recorded" or "stopped") &&
                e.StartVersion != worker.StartVersion) return;
            if (e.Client.Valid && (e.Kind is "point" or "recorded" or "gameFocused" or "running")) gameWindow = e.Window;
            if (e.Kind == "point" && e.Client.Valid) lastCapturedClient = e.Client;
            if (e.Kind == "gameFocused")
            {
                if (closing || e.StartVersion != worker.StartVersion || countdownTimer.Enabled ||
                    editing != null || settingsOpen || captureRow >= 0 || recording != null ||
                    bindingPoint != null || actionPoint != null || !Native.IsWindowEnabled(Handle) ||
                    e.Window != Native.GetForegroundWindow()) return;
                try { worker.Start(GetStartProfile(), e.Window, e.StartVersion, true); }
                catch (Exception ex)
                {
                    // Never open a modal dialog on a foreground notification.
                    if (status.Text != ex.Message || status.ForeColor != Palette.Danger)
                        feedback.Add(FeedbackCue.Error, e.StartVersion);
                    status.Text = ex.Message; status.ForeColor = Palette.Danger;
                }
            }
            else if (e.Kind == "start")
            {
                if (e.StartVersion != worker.StartVersion) return;
                captureRow = -1; bindingPoint = null; recording = null;
                SetRunning(false);
                CancelCountdown();
                if (editing != null || settingsOpen || !Native.IsWindowEnabled(Handle)) { worker.Stop(WorkerReason.CloseEditor); return; }
                try { worker.Start(GetStartProfile(), e.Window, e.StartVersion); }
                catch (Exception ex) { warning = ex.Message; Error(warning, false); }
            }
            else if (e.Kind == "running" && e.StartVersion == worker.StartVersion)
            {
                SetRunning(true); status.Text = e.Text;
                if (countdownVersion != 0 && e.StartVersion == countdownVersion) WindowState = FormWindowState.Minimized;
            }
            else if (e.Kind == "stopped")
            {
                CancelCountdown(); SetRunning(false); status.Text = e.Text;
                if (e.Reason != WorkerReason.KeyCapture) { captureRow = -1; presetEditor?.EndCapture(); }
                if (e.Reason is WorkerReason.F12 or WorkerReason.PresetStop or WorkerReason.CaptureCancelled)
                    actionPoint = null;
                if (e.Reason == WorkerReason.CancelCountdown) return;
                if (e.Reason == WorkerReason.PointBinding && bindingPoint != null)
                    settings.Enabled = language.Enabled = start.Enabled = false;
                else bindingPoint = null;
                if (e.Reason != WorkerReason.Point && e.Reason != WorkerReason.RecordReady) recording = null;
                if (e.Reason == WorkerReason.RecordReady)
                {
                    runState.Text = L.T("●  录制中");
                    picked.Text = "";
                }
            }
            else if (e.Kind == "recorded") ReceiveRecording(e);
            else if (e.Kind == "key" && e.Reason == WorkerReason.PointBinding) FinishPointBinding(e.Key);
            else if (e.Kind == "preset") presetEditor?.Receive(e.Key, e.X);
            else if (e.Kind is "error" or "autoError")
            {
                if (e.Reason == WorkerReason.OutsideGame) lastCapturedClient = default;
                captureRow = -1; recording = null; bindingPoint = null;
                presetEditor?.EndCapture();
                actionPoint = null; CancelCountdown(); SetRunning(false);
                if (e.Kind == "autoError" || e.Reason is WorkerReason.PhysicalKey or WorkerReason.Foreground or WorkerReason.OutsideGame or WorkerReason.GeometryChanged)
                {
                    // A rejected target must never pull focus back from the foreground app.
                    warning = null;
                    status.Text = e.Text;
                    status.ForeColor = Palette.Danger;
                    return;
                }
                feedback.Clear(); warning = e.Text; Error(warning, false);
            }
            else if (e.Kind == "point")
            {
                if (actionPoint != null)
                {
                    Action<GamePoint> receive = actionPoint; actionPoint = null;
                    receive(e.Position); SetRunning(false); return;
                }
                if (settingsOpen || editing != null || !Enabled) return;
                recording = null;
                SetRunning(false);
                AddCandidate(e.Position);
            }
            else if (e.Kind == "key")
            {
                int index = captureRow;
                captureRow = -1;
                if (index < 0 || settingsOpen || editing != null || !Enabled) return;
                foreach (KeyValuePair<string, int> k in KeyCatalog.Keys)
                {
                    if (k.Value != e.Key) continue;
                    grid.Rows[index].Cells["key"].Value = k.Key;
                    grid.Rows[index].Cells["enabled"].Value = true;
                    status.Text = L.F("第 {0} 行按键已录入。", index + 1);
                    break;
                }
            }
        }
        private void TickCountdown(object sender, EventArgs args)
        {
            if (!countdownTimer.Enabled) return;
            long remaining = 3000 - countdownClock.ElapsedMilliseconds;
            if (remaining > 0)
            {
                int seconds = (int)((remaining + 999) / 1000);
                start.Text = L.F("倒计时 {0} 秒（点击取消）", seconds);
                countdownTimer.Interval = (int)(remaining - (seconds - 1) * 1000);
                return;
            }
            CancelCountdown();
            if (countdownVersion != worker.StartVersion) return;
            try
            {
                IntPtr target = Native.GetForegroundWindow();
                worker.Start(GetStartProfile(), target, countdownVersion);
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        private void UpdateCursor(int x, int y, Rectangle desktop)
        {
            Point point = new Point(x, y);
            var area = Native.GameArea(gameWindow);
            if (lastCursor == point && lastDesktop == desktop && lastCursorArea.Equals(area)) return;
            lastCursor = point; lastDesktop = desktop; lastCursorArea = area;
            if (area.Contains(x, y))
            {
                var p = area.Normalize(x, y);
                cursor.Text = $"X = {ClientPoint.Format(p.X)}    Y = {ClientPoint.Format(p.Y)}     ·     {area.Width} × {area.Height}";
                return;
            }
            cursor.Text = $"X = {x}    Y = {y}     ·     {desktop.Width} × {desktop.Height}";
        }
        private void CancelPendingStart()
        {
            if (!countdownTimer.Enabled) return;
            CancelCountdown();
            worker?.Stop(WorkerReason.CancelCountdown);
        }
        private void CancelCountdown()
        {
            countdownTimer.Stop(); countdownClock.Reset(); start.Text = L.T("3 秒后启用并最小化");
        }
        public void EmergencyStop()
        { EmergencyStop(true); }
        private void EmergencyStop(bool confirm)
        {
            captureRow = -1; recording = null; bindingPoint = null; actionPoint = null;
            CancelCountdown(); if (worker != null) worker.Stop(WorkerReason.Requested, confirm);
        }
        private void ChangeSound()
        {
            if (changingSound) return;
            bool requested = sound.Checked;
            try { if (!previewOnly) FeedbackPreference.Write(FeedbackPreference.PathName, requested); }
            catch (Exception ex)
            {
                changingSound = true; sound.Checked = soundEnabled; changingSound = false;
                Error(L.T("提示音设置无法保存：") + ex.Message); return;
            }
            soundEnabled = requested;
            if (!requested && audio != null) audio.Stop();
        }
        private void PlayFeedback(FeedbackCue cue, bool preview)
        {
            if (cue == FeedbackCue.None || (!soundEnabled && !preview) || soundSink == null) return;
            if (!soundSink(cue)) status.Text = L.T("提示音无法播放，请检查 Windows 音量和输出设备。");
        }
        private void PreviewSound()
        {
            FeedbackCue[] cues = { FeedbackCue.Enabled, FeedbackCue.Paused, FeedbackCue.Emergency, FeedbackCue.Error };
            string[] names = { L.T("已启用"), L.T("暂停"), L.T("紧急停止"), L.T("错误") };
            int index = previewSoundIndex++ % cues.Length;
            status.Text = L.F("试听：{0}（不会启用宏）。", names[index]);
            PlayFeedback(cues[index], true);
        }
        private void SessionChanged(object sender, SessionSwitchEventArgs e) { worker.Stop(WorkerReason.SessionChanged); }
        private void PowerChanged(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Suspend) worker.Stop(WorkerReason.Suspend); }
        private int SelectedRow() { return grid.CurrentCell == null ? 0 : grid.CurrentCell.RowIndex; }
        private void EditMacro(int rowIndex)
        {
            try
            {
                EmergencyStop(false); grid.EndEdit();
                DataGridViewRow row = grid.Rows[rowIndex];
                if (Mode(row) == Technique.HandTarget) { CalibrateHand(); return; }
                if (Mode(row) != Technique.Custom) { EditTiming(); return; }
                string key = Convert.ToString(row.Cells["key"].Value); int vk;
                if (!KeyCatalog.TryGet(key, out vk)) throw new ArgumentException(L.T("请先为该行选择宏按键。"));
                Macro current = MacroFor(row);
                current.Technique = Technique.Custom; current.SkillKey = null;
                current.Key = key; current.Position = GamePoint.Parse(row.Cells["x"].Value, row.Cells["y"].Value);
                using (MacroEditor dialog = new MacroEditor(current, delegate(Action<GamePoint> receive)
                {
                    worker.Stop(WorkerReason.ActionPoint); actionPoint = receive;
                }, delegate { actionPoint = null; }, BattleSettings.Resolve(battle)))
                {
                    editing = dialog;
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    { row.Tag = dialog.Result; UpdateCustom(row); Changed(this, EventArgs.Empty); }
                }
            }
            catch (Exception ex) { Error(ex.Message); }
            finally { editing = null; actionPoint = null; }
        }
        private void Changed(object sender, EventArgs e)
        {
            if (loading) return;
            CancelPendingStart();
            dirty = true;
            RefreshSummary();
            Text = "KeyHold · " + name.Text + " *";
        }
        private Profile GetProfile()
        {
            grid.EndEdit(); Validate();
            Profile p = new Profile { Name = name.Text.Trim(), Battle = battle?.Copy(), DisablePresets = !usePresets.Checked, SuppressKeys = suppress.Checked };
            for (int i = 0; i < 15; i++)
            {
                DataGridViewRow r = grid.Rows[i]; string key = Convert.ToString(r.Cells["key"].Value);
                bool enabled = Convert.ToBoolean(r.Cells["enabled"].Value);
                if (String.IsNullOrEmpty(key))
                {
                    if (enabled) throw new ArgumentException(L.F("第 {0} 行已启用，请先选择宏按键。", i + 1));
                    continue;
                }
                Macro m = MacroFor(r);
                try { m.Position = GamePoint.Parse(r.Cells["x"].Value, r.Cells["y"].Value); }
                catch (ArgumentException) when (r.Cells["x"].ReadOnly) { }
                catch (ArgumentException ex) { throw new ArgumentException(L.F("第 {0} 行：{1}", i + 1, ex.Message)); }
                m.Technique = Mode(r);
                m.SkillKey = BattleSettings.UsesSkill(m.Technique) ? (string)r.Cells["skill"].Value : null;
                m.Enabled = enabled; m.Key = key; m.Label = Convert.ToString(r.Cells["label"].Value);
                p.Macros.Add(m);
            }
            p.Validate(); return p;
        }
        private void LoadProfile(Profile p, string path)
        {
            p.Validate();
            CancelPendingStart();
            CancelRowCapture();
            if (recording != null || bindingPoint != null) worker?.Stop(WorkerReason.CaptureCancelled);
            loading = true;
            try
            {
                name.Text = p.Name; suppress.Checked = p.SuppressKeys;
                battle = p.Battle?.Copy() ?? presets.DefaultTiming();
                timingConfirmed = false; recording = null; bindingPoint = null; picked.Text = "";
                usePresets.Checked = !p.DisablePresets;
                for (int i = 0; i < 15; i++) LoadRow(i, i < p.Macros.Count ? p.Macros[i] : null);
                RefreshSummary();
                currentPath = path; loadedName = p.Name; dirty = false; profileUnavailable = false;
                Text = "KeyHold · " + p.Name;
                if (path != null) Remember(path);
            }
            finally { loading = false; UpdatePointTools(); }
        }
        private void RefreshProfiles()
        {
            profiles.Items.Clear();
            foreach (string path in Directory.GetFiles(folder, "*.json"))
            {
                try
                {
                    Profile p = ProfileStore.Read(path);
                    int index = profiles.Items.Add(new ProfileItem { Name = p.Name, Path = path });
                    if (String.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase)) profiles.SelectedIndex = index;
                }
                catch { /* A damaged file remains on disk and is not silently overwritten. */ }
            }
            if (profiles.SelectedIndex < 0 && profiles.Items.Count > 0) profiles.SelectedIndex = 0;
        }
        private void ReadSelected()
        {
            ProfileItem item = profiles.SelectedItem as ProfileItem;
            if (item == null || !DiscardOrSave()) return;
            try { LoadProfile(ProfileStore.Read(item.Path), item.Path); status.Text = L.T("已读取配置：") + name.Text; ReviewOnLoad(); }
            catch (Exception ex) { Error(ex.Message); }
        }
        private bool SaveProfile()
        {
            try
            {
                Profile p = GetProfile(); string path;
                if (currentPath != null && p.Name == loadedName) path = currentPath;
                else
                {
                    string filename = p.Name;
                    foreach (char c in Path.GetInvalidFileNameChars()) filename = filename.Replace(c, '_');
                    filename = filename.Trim().TrimEnd('.');
                    // Prefix prevents reserved DOS device names such as CON or NUL.
                    path = Path.Combine(folder, "profile_" + filename + ".json");
                    if (File.Exists(path) && MessageBox.Show(L.T("该名称对应的配置已存在，是否覆盖？"), L.T("保存配置"), MessageBoxButtons.YesNo) != DialogResult.Yes) return false;
                }
                ProfileStore.Write(path, p); profileUnavailable = false; currentPath = path; loadedName = p.Name; dirty = false;
                Remember(path); RefreshProfiles(); Text = "KeyHold · " + p.Name;
                status.Text = L.T("配置已保存：") + p.Name; return true;
            }
            catch (Exception ex) { Error(ex.Message); return false; }
        }
        private bool DiscardOrSave()
        {
            grid.EndEdit(); if (!dirty) return true;
            DialogResult r = MessageBox.Show(L.T("当前配置有修改，是否先保存？"), L.T("未保存的配置"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            return r == DialogResult.No || SaveProfile();
        }
        private void Import()
        {
            if (!DiscardOrSave()) return;
            using (OpenFileDialog d = new OpenFileDialog { Filter = L.T("JSON 配置 (*.json)|*.json"), Title = L.T("导入配置") })
                if (d.ShowDialog(this) == DialogResult.OK)
                    try { LoadProfile(ProfileStore.Read(d.FileName), null); Changed(this, EventArgs.Empty); status.Text = L.T("已导入；点击保存配置后可反复读取。"); ReviewOnLoad(); }
                    catch (Exception ex) { Error(ex.Message); }
        }
        private void Export()
        {
            try
            {
                Profile p = GetProfile();
                using (SaveFileDialog d = new SaveFileDialog { Filter = L.T("JSON 配置 (*.json)|*.json"), FileName = "macro-profile.json", Title = L.T("导出配置") })
                    if (d.ShowDialog(this) == DialogResult.OK) { ProfileStore.Write(d.FileName, p); status.Text = L.T("配置已导出。"); }
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        private void Remember(string path)
        {
            try { File.WriteAllText(Path.Combine(folder, "last-profile.txt"), Path.GetFileName(path)); } catch { }
        }
        private void TryLoadLast()
        {
            try
            {
                string marker = Path.Combine(folder, "last-profile.txt");
                string file;
                try { file = File.ReadAllText(marker).Trim(); }
                catch (FileNotFoundException) { return; } // No saved choice on first run.
                if (string.IsNullOrEmpty(file) || Path.GetFileName(file) != file)
                    throw new InvalidDataException(L.T("请选择包含宏列表或战斗设置的 KeyHold 配置。"));
                string path = Path.Combine(folder, file);
                LoadProfile(ProfileStore.Read(path), path); RefreshProfiles();
            }
            catch (Exception ex)
            {
                profileUnavailable = true;
                status.Text = L.T("上次配置无法读取，请重新选择或导入：") + ex.Message;
                status.ForeColor = Palette.Danger;
            }
        }
        private void Error(string message, bool showDialog = true)
        {
            PlayFeedback(FeedbackCue.Error, false);
            status.Text = message; status.ForeColor = Palette.Danger;
            tray.ShowBalloonTip(4000, L.T("KeyHold：需要处理"), message, ToolTipIcon.Warning);
            if (showDialog) ShowErrorDialog(message);
        }
        private void ShowErrorDialog(string message)
        {
            if (Visible && WindowState != FormWindowState.Minimized)
                MessageBox.Show(this, message, "KeyHold", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (closing) return;
            EmergencyStop(false);
            if (NextLanguage == null && e.CloseReason == CloseReason.UserClosing && !DiscardOrSave()) { e.Cancel = true; return; }
            DisposeBackground();
        }
        private void DisposeBackground()
        {
            if (closing) return;
            closing = true;
            cursorTimer.Dispose(); countdownTimer.Dispose();
            if (worker != null)
            {
                SystemEvents.SessionSwitch -= SessionChanged; SystemEvents.PowerModeChanged -= PowerChanged;
                if (sharedWorker) worker.SetNotificationWindow(IntPtr.Zero);
                else worker.Dispose();
            }
            if (workerNotifications != null) workerNotifications.Dispose();
            if (audio != null) audio.Dispose();
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeBackground();
            if (disposing) diagnosticMenu.Dispose();
            base.Dispose(disposing);
        }
    }
}
