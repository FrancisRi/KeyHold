using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyHoldMacro;

internal class SettingsForm : FluentWindow
{
    private readonly FluentTableLayoutPanel body = new() { ColumnCount = 1, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Padding = new Padding(0, 0, 12, 0) };
    protected readonly Label Message = Info("");
    private readonly Button apply;

    protected SettingsForm(string title, int height)
    {
        Text = L.T(title);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(770, height);
        MinimumSize = new Size(710, 410);
        var root = new FluentTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Padding = new Padding(20, 16, 12, 12) };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        var scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.SuspendLayout();
        scroll.Controls.Add(body);
        root.Controls.Add(scroll, 0, 0);
        var footer = new FluentTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        Message.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        Message.AutoEllipsis = true;
        footer.Controls.Add(Message, 0, 0);
        apply = Command("确认并应用", Apply);
        ((FluentButton)apply).Tone = FluentButtonTone.Primary;
        var cancel = Command("取消", () => DialogResult = DialogResult.Cancel);
        footer.Controls.Add(apply, 1, 0);
        footer.Controls.Add(cancel, 2, 0);
        AcceptButton = apply;
        CancelButton = cancel;
        root.Controls.Add(footer, 0, 1);
        Controls.Add(root);
    }

    protected void FinishLayout()
    {
        body.ResumeLayout(true);
        RefreshAppearance();
    }

    protected virtual void Apply() { DialogResult = DialogResult.OK; }

    protected static Label Info(string text) => new Label
    {
        Text = text, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, AutoSize = false,
        Margin = new Padding(3, 0, 3, 0), Tag = "muted"
    };

    protected static Button Command(string title, Action invoke)
    {
        var button = new FluentButton { Text = L.T(title), Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 36 };
        button.Click += (_, _) => invoke();
        return button;
    }

    protected void AddRow(int height, params Control[] fields)
    {
        var row = new FluentTableLayoutPanel { ColumnCount = fields.Length, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < fields.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / fields.Length));
            Control c = fields[i];
            if (c.Dock == DockStyle.None) c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            row.Controls.Add(c, i, 0);
        }
        int index = body.RowCount++;
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        body.Controls.Add(row, 0, index);
    }

    protected static Control Framed(Control field) => field is TextBox box
        ? new FluentTextField(box) { Margin = new Padding(3, 1, 3, 1), Anchor = AnchorStyles.Left | AnchorStyles.Right }
        : field;

    protected static Control WithLabel(Control field)
    {
        var group = new FluentTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        group.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        group.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        group.Controls.Add(Info(field.AccessibleName), 0, 0);
        field = Framed(field);
        field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        group.Controls.Add(field, 0, 1);
        return group;
    }
}

internal sealed class BattleDialog : SettingsForm
{
    private readonly Action<Action<GamePoint>> requestPoint;
    private readonly BattleSettings draft;
    private Action<BattleSettings> read;
    internal BattleSettings Result { get; private set; }

    internal BattleDialog(bool hand, BattleSettings settings, Action<Action<GamePoint>> capture)
        : base(hand ? "手牌校准" : "启动前确认 · 时序", hand ? 630 : 800)
    {
        requestPoint = capture;
        draft = settings?.Copy() ?? new BattleSettings();
        if (hand) BuildHand(); else BuildTiming();
        FinishLayout();
    }

    private static TextBox Field(string label) => new TextBox { AccessibleName = L.T(label), MaxLength = 8 };
    private static void SetValue(TextBox field, int value) => field.Text = value.ToString();
    private static int ReadField(TextBox field) => int.TryParse(field.Text, out int value) ? value :
        throw new ArgumentException(L.F("请填写整数：{0}", field.AccessibleName));

    protected override void Apply()
    {
        try
        {
            read(draft);
            draft.Validate();
            if (draft.Automatic) draft.ApplyRecommendation();
            Result = draft;
            base.Apply();
        }
        catch (ArgumentException ex) { Message.Text = ex.Message; Message.ForeColor = Palette.Danger; }
    }

    private void BuildTiming()
    {
        bool resetting = false;
        var hz = Field("屏幕刷新率 Hz");
        var fps = Field("游戏帧率 FPS");
        var sync = new FluentToggle { Text = L.T("垂直同步") };
        var auto = new FluentToggle { Text = L.T("自动应用推荐值") };
        var recommendation = Info("");
        var stages = new[] { Field("选牌按住"), Field("松键到点击"),
            Field("左键按住"), Field("下一轮") };

        void Update(bool apply)
        {
            if (resetting) return;
            bool automatic = auto.Checked;
            foreach (var box in stages)
            {
                box.ReadOnly = automatic;
                box.TabStop = !automatic;
            }
            if (!int.TryParse(hz.Text, out int h) || !int.TryParse(fps.Text, out int f)
                || h is < 30 or > 1000 || f is < 30 or > 1000)
            {
                recommendation.Text = L.T("刷新率和帧率须为 30～1000。");
                return;
            }
            var b = new BattleSettings { RefreshHz = h, GameFps = f, VSync = sync.Checked };
            recommendation.Text = L.F("基准 {0} Hz · {1:F2} ms/帧 · 推荐每阶段 {2} ms",
                b.EffectiveRate, 1000.0 / b.EffectiveRate, b.RecommendedMs);
            if (automatic || apply) foreach (var box in stages) SetValue(box, b.RecommendedMs);
        }

        AddRow(52, Info(L.T("最速出牌按下列四个阶段循环。垂直同步开启时按刷新率计算，关闭时按游戏帧率留 20% 余量。所有时间单位均为 ms。")));
        AddRow(62, WithLabel(hz), WithLabel(fps), sync);
        AddRow(43, new[] { 60, 90, 120, 144, 160, 240, 300 }.Select(rate =>
            Command(rate.ToString(), () => hz.Text = rate.ToString())).ToArray());
        AddRow(43, Command("30 FPS", () => fps.Text = "30"), Command("60 FPS", () => fps.Text = "60"));
        AddRow(30, recommendation);
        AddRow(43, auto, Command("立即应用推荐值", () => Update(true)));
        AddRow(62, stages.Select(WithLabel).ToArray());
        hz.TextChanged += (_, _) => Update(false);
        fps.TextChanged += (_, _) => Update(false);
        sync.CheckedChanged += (_, _) => Update(false);
        auto.CheckedChanged += (_, _) => Update(false);

        var fast = Field("快 · Esc 间隔");
        var slow = Field("慢 · Esc 间隔");
        var spam = Field("选牌到点击");
        var cycle = Field("点击到下一轮");
        var mouseCycle = Field("鼠标连点间隔");
        var opening = Field("Esc 到选牌");
        var click = Field("选牌到点击");
        var closing = Field("点击到 Esc");
        var down = Field("选牌到按下");
        var hold = Field("左键按住");
        var back = Field("放开到回位");
        var next = Field("下一轮");
        var pin = Field("锁定周期");
        var point = Field("点击时长");
        var restore = Field("松键到回位");
        void Section(string text, params Control[] fields)
        {
            var heading = Info(L.T(text));
            heading.Font = FluentUi.Font(11F, FontStyle.Bold);
            heading.Tag = null;
            AddRow(40, heading);
            AddRow(62, fields.Select(WithLabel).ToArray());
        }
        Section("卡帧暂停", fast, slow);
        Section("技能连点 / 鼠标连点", spam, cycle, mouseCycle);
        Section("暂停开牌", opening, click, closing);
        Section("手牌定点", down, hold, back, next);
        Section("固定点位 / 点击后回位", pin, point, restore);
        AddRow(48, Info(L.T("确认后仍保持暂停。保存配置可保留参数，实际识别效果需要在目标应用中验证。")));
        void Load(BattleSettings b)
        {
            resetting = true;
            try
            {
                SetValue(hz, b.RefreshHz); SetValue(fps, b.GameFps);
                sync.Checked = b.VSync; auto.Checked = b.Automatic;
                SetValue(stages[0], b.KeyHoldMs); SetValue(stages[1], b.KeyToClickMs);
                SetValue(stages[2], b.ClickHoldMs); SetValue(stages[3], b.CycleMs);
                SetValue(fast, b.FastEscMs); SetValue(slow, b.SlowEscMs);
                SetValue(spam, b.RepeatClickMs); SetValue(cycle, b.RepeatCycleMs); SetValue(mouseCycle, b.MouseCycleMs);
                SetValue(opening, b.OpenKeyMs); SetValue(click, b.OpenClickMs); SetValue(closing, b.OpenEscMs);
                SetValue(down, b.TargetDownMs); SetValue(hold, b.TargetHoldMs);
                SetValue(back, b.TargetReturnMs); SetValue(next, b.TargetCycleMs);
                SetValue(pin, b.PinMs); SetValue(point, b.PointHoldMs); SetValue(restore, b.PointReturnMs);
            }
            finally { resetting = false; }
            Update(false);
        }
        Load(draft);
        read = b =>
        {
            b.RefreshHz = ReadField(hz); b.GameFps = ReadField(fps);
            b.VSync = sync.Checked; b.Automatic = auto.Checked;
            b.KeyHoldMs = ReadField(stages[0]); b.KeyToClickMs = ReadField(stages[1]);
            b.ClickHoldMs = ReadField(stages[2]); b.CycleMs = ReadField(stages[3]);
            b.FastEscMs = ReadField(fast); b.SlowEscMs = ReadField(slow);
            b.RepeatClickMs = ReadField(spam); b.RepeatCycleMs = ReadField(cycle); b.MouseCycleMs = ReadField(mouseCycle);
            b.OpenKeyMs = ReadField(opening); b.OpenClickMs = ReadField(click); b.OpenEscMs = ReadField(closing);
            b.TargetDownMs = ReadField(down); b.TargetHoldMs = ReadField(hold);
            b.TargetReturnMs = ReadField(back); b.TargetCycleMs = ReadField(next);
            b.PinMs = ReadField(pin); b.PointHoldMs = ReadField(point); b.PointReturnMs = ReadField(restore);
        };
    }

    private void BuildHand()
    {
        bool resetting = false;
        var slots = new FluentComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        slots.Items.AddRange(new[] { L.T("六人 · 3 格"), L.T("十人 · 5 格") });
        var reverse = new FluentToggle { Text = L.T("从右向左") };
        var choices = KeyCatalog.Keys.Keys.ToArray();
        var keys = Enumerable.Range(0, 5).Select(i =>
        {
            var combo = new FluentComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = (i + 1).ToString() };
            combo.Items.AddRange(choices);
            return combo;
        }).ToArray();
        var left = Field("左 X");
        var top = Field("上 Y");
        var right = Field("右 X");
        var bottom = Field("下 Y");
        var preview = Info("");
        var hint = Info("");
        int Count() => slots.SelectedIndex == 0 ? 3 : 5;
        void Preview()
        {
            if (resetting) return;
            int count = Count();
            for (int i = 3; i < 5; i++) keys[i].Enabled = count == 5;
            try
            {
                var a = GamePoint.Parse(left.Text, top.Text);
                var b = GamePoint.Parse(right.Text, bottom.Text);
                string Center(int i)
                {
                    if (a.Client == null && b.Client == null && (long)b.X - a.X >= count && b.Y > a.Y)
                        return $"({a.X + ((long)b.X - a.X) * (2 * i + 1) / (2 * count)}, {((long)a.Y + b.Y) / 2})";
                    if (a.Client == null || b.Client == null || b.Client.X <= a.Client.X || b.Client.Y <= a.Client.Y)
                        throw new ArgumentException();
                    double u = a.Client.X + (b.Client.X - a.Client.X) * (2 * i + 1) / (2 * count);
                    double v = (a.Client.Y + b.Client.Y) / 2;
                    return $"({u * 100:0.##}%, {v * 100:0.##}%)";
                }
                preview.Text = L.T("从左到右的中心点") + "\n" + string.Join("    ", Enumerable.Range(0, count).Select(i =>
                    $"{keys[reverse.Checked ? count - 1 - i : i].SelectedItem}  {Center(i)}"));
            }
            catch (ArgumentException) { preview.Text = L.T("请按左上、右下的顺序校准整个手牌区。"); }
        }
        void Capture(bool first)
        {
            hint.Text = L.T(first ? "切到游戏，在手牌区左上角按 F6。" : "在手牌区右下角按 F6。");
            requestPoint(point =>
            {
                (first ? left : right).Text = point.DisplayX.ToString();
                (first ? top : bottom).Text = point.DisplayY.ToString();
                if (first) Capture(false);
                else hint.Text = L.T("已取两角，请核对中心点。");
            });
        }
        void Preset(bool onLeft)
        {
            requestPoint(null);
            double outer = Count() == 3 ? 0.664 : 0.500;
            left.Text = ClientPoint.Format(onLeft ? 0.09 : outer);
            right.Text = ClientPoint.Format(onLeft ? 1 - outer : 0.91);
            top.Text = ClientPoint.Format(0.781);
            bottom.Text = ClientPoint.Format(0.924);
            hint.Text = L.T("预估位置仅供参考，请用 F6 校准。");
        }
        slots.SelectedIndexChanged += (_, _) => Preview();
        reverse.CheckedChanged += (_, _) => Preview();
        foreach (var key in keys) key.SelectedIndexChanged += (_, _) => Preview();
        foreach (var box in new[] { left, top, right, bottom }) box.TextChanged += (_, _) => Preview();
        AddRow(48, Info(L.T("按住手牌定点键，把光标放在手牌上，向该行的固定坐标出牌。移出手牌区暂停，移到另一格切牌。")));
        AddRow(44, slots, reverse);
        AddRow(62, keys.Select(WithLabel).ToArray());
        AddRow(44, Info(L.T("按游戏客户区比例预估，或在游戏内按 F6 取两角。")));
        AddRow(44, Command("左侧预估", () => Preset(true)), Command("右侧预估", () => Preset(false)));
        AddRow(44, Command("连续取两角 · F6", () => Capture(true)), Command("重取右下角 · F6", () => Capture(false)));
        AddRow(36, hint);
        AddRow(62, WithLabel(left), WithLabel(top), WithLabel(right), WithLabel(bottom));
        AddRow(76, preview);
        void Load(BattleSettings b)
        {
            resetting = true;
            try
            {
                slots.SelectedIndex = b.Slots == 3 ? 0 : 1;
                reverse.Checked = b.Reverse;
                for (int i = 0; i < keys.Length; i++) keys[i].SelectedItem = b.SlotKeys[i];
                var a = new GamePoint(b.Left, b.Top, b.ClientTopLeft);
                var z = new GamePoint(b.Right, b.Bottom, b.ClientBottomRight);
                left.Text = a.DisplayX.ToString(); top.Text = a.DisplayY.ToString();
                right.Text = z.DisplayX.ToString(); bottom.Text = z.DisplayY.ToString();
            }
            finally { resetting = false; }
            Preview();
        }
        Load(draft);
        read = b =>
        {
            var a = GamePoint.Parse(left.Text, top.Text);
            var z = GamePoint.Parse(right.Text, bottom.Text);
            b.Left = a.X; b.Top = a.Y; b.ClientTopLeft = a.Client;
            b.Right = z.X; b.Bottom = z.Y; b.ClientBottomRight = z.Client;
            b.Slots = Count(); b.Reverse = reverse.Checked;
            b.SlotKeys = keys.Select(k => (string)k.SelectedItem).ToArray();
            b.Validate();
            if (!b.Calibrated) throw new ArgumentException(L.T("请按左上、右下的顺序校准整个手牌区。"));
        };
    }
}
