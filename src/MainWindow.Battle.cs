using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Forms = System.Windows.Forms;

namespace KeyHoldMacro;

public sealed partial class MainWindow
{
    partial void ObserveSettings(ContentDialog dialog);

    private sealed record SettingsDialog(ContentDialog Dialog, ScrollViewer Scroll, TextBlock Warning,
        Action<BattleSettings> Load, Action<BattleSettings> Read);

    private SettingsDialog timingDialog, handDialog;
    private BattleSettings battle;
    private bool timingConfirmed;

    private bool NeedsConfirmation() => !timingConfirmed && rows.Exists(r => r.EnabledFastPlay && !Occupied(r.EnabledKey));

    private Profile GetStartProfile()
    {
        if (NeedsConfirmation())
            throw new ArgumentException(L.T("请先打开“启动前确认 · 时序”，确认最速出牌参数后再启用。"));
        var profile = GetProfile();
        var settings = profile.Battle ?? new BattleSettings();
        foreach (var macro in profile.Macros.Where(m => m.Enabled && !Occupied(m.Key))) settings.CheckBinding(macro);
        return profile;
    }

    private void RefreshBattleSummary()
    {
        var b = BattleSettings.Resolve(battle);
        BattleSummary.Text = L.F("最速 {0} / {1} / {2} / {3} ms · {4} · {5}",
            b.KeyHoldMs, b.KeyToClickMs, b.ClickHoldMs, b.CycleMs,
            L.T(timingConfirmed ? "已确认" : "待确认"), b.Calibrated ? L.F("手牌 {0} 格", b.Slots) : L.T("手牌未校准"));
    }

    private static TextBlock Info(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };

    private static TextBox Field(string title) => new()
    {
        Header = L.T(title), MinWidth = 0, MaxLength = 8
    };

    private static void SetValue(TextBox field, int value)
    {
        string text = value.ToString();
        if (field.Text != text) field.Text = text;
    }

    private static int ReadField(TextBox box)
    {
        if (!int.TryParse(box.Text, out int value)) throw new ArgumentException(L.F("请填写整数：{0}", box.Header));
        return value;
    }

    private static Grid Line(params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        foreach (var item in items)
        {
            Grid.SetColumn(item, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            item.VerticalAlignment = VerticalAlignment.Bottom;
            grid.Children.Add(item);
        }
        return grid;
    }

    private static Button Command(string title, Action apply)
    {
        var button = new Button { Content = L.T(title), HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => apply();
        return button;
    }

    private SettingsDialog CreateSettings(string title, StackPanel content,
        Action<BattleSettings> load, Action<BattleSettings> read)
    {
        var warning = Info("");
        warning.Visibility = Visibility.Collapsed;
        var body = new Grid { RowSpacing = 8 };
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer { Content = content };
        body.Children.Add(scroll);
        Grid.SetRow(warning, 1);
        body.Children.Add(warning);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Language = L.Language, Title = L.T(title),
            Content = body, PrimaryButtonText = L.T("确认并应用"), CloseButtonText = L.T("取消")
        };
        return new SettingsDialog(dialog, scroll, warning, load, read);
    }

    private async Task<bool> ShowSettings(SettingsDialog view)
    {
        // Reuse the visual tree only. A cancelled or invalid edit must never become
        // the next draft, even when another profile was loaded between openings.
        var draft = battle?.Copy() ?? new BattleSettings();
        view.Load(draft);
        view.Scroll.MaxHeight = Math.Max(220, Root.ActualHeight - 240);
        if (view.Scroll.VerticalOffset != 0) view.Scroll.ChangeView(null, 0, null, true);
        view.Warning.Visibility = Visibility.Collapsed;
        void Apply(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            try
            {
                view.Read(draft);
                draft.Validate();
                if (draft.Automatic) draft.ApplyRecommendation();
            }
            catch (ArgumentException ex)
            {
                args.Cancel = true;
                view.Warning.Text = ex.Message;
                view.Warning.Visibility = Visibility.Visible;
            }
        }

        var dialog = view.Dialog;
        dialog.PrimaryButtonClick += Apply;
        try
        {
            ObserveSettings(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        }
        finally { dialog.PrimaryButtonClick -= Apply; }
        if (JsonSerializer.Serialize(battle ?? new BattleSettings()) != JsonSerializer.Serialize(draft))
        {
            battle = draft;
            MarkDirty();
        }
        RefreshBattleSummary();
        return true;
    }

    private async Task EditTiming()
    {
        EmergencyStop(false);
        if (await ShowSettings(timingDialog ??= CreateTimingDialog()))
        {
            timingConfirmed = true;
            RefreshBattleSummary();
            Status.Text = L.T("时序已确认。切到目标应用按 F8 启用。");
        }
    }

    private SettingsDialog CreateTimingDialog()
    {
        bool resetting = false;
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 14, 4) };
        var hz = Field("屏幕刷新率 Hz");
        var fps = Field("游戏帧率 FPS");
        var sync = new CheckBox { Content = L.T("垂直同步"), MinWidth = 0 };
        var auto = new CheckBox { Content = L.T("自动应用推荐值"), MinWidth = 0 };
        var recommendation = Info("");
        var stages = new[] { Field("选牌按住"), Field("松键到点击"),
            Field("左键按住"), Field("下一轮") };

        void Update(bool apply)
        {
            if (resetting) return;
            bool automatic = auto.IsChecked == true;
            foreach (var box in stages) box.IsEnabled = !automatic;
            if (!int.TryParse(hz.Text, out int h) || !int.TryParse(fps.Text, out int f)
                || h is < 30 or > 1000 || f is < 30 or > 1000)
            {
                recommendation.Text = L.T("刷新率和帧率须为 30～1000。");
                return;
            }
            var b = new BattleSettings { RefreshHz = h, GameFps = f, VSync = sync.IsChecked == true };
            recommendation.Text = L.F("基准 {0} Hz · {1:F2} ms/帧 · 推荐每阶段 {2} ms",
                b.EffectiveRate, 1000.0 / b.EffectiveRate, b.RecommendedMs);
            if (automatic || apply) foreach (var box in stages) SetValue(box, b.RecommendedMs);
        }

        panel.Children.Add(Info(L.T("最速出牌按下列四个阶段循环。垂直同步开启时按刷新率计算，关闭时按游戏帧率留 20% 余量。所有时间单位均为 ms。")));
        panel.Children.Add(Line(hz, fps, sync));
        panel.Children.Add(Line(new[] { 60, 90, 120, 144, 160, 240, 300 }.Select(rate =>
            Command(rate.ToString(), () => hz.Text = rate.ToString())).ToArray()));
        panel.Children.Add(Line(Command("30 FPS", () => fps.Text = "30"), Command("60 FPS", () => fps.Text = "60")));
        panel.Children.Add(recommendation);
        panel.Children.Add(Line(auto, Command("立即应用推荐值", () => Update(true))));
        panel.Children.Add(Line(stages));
        hz.TextChanged += (_, _) => Update(false);
        fps.TextChanged += (_, _) => Update(false);
        sync.Checked += (_, _) => Update(false);
        sync.Unchecked += (_, _) => Update(false);
        auto.Checked += (_, _) => Update(false);
        auto.Unchecked += (_, _) => Update(false);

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
        void Section(string text, params FrameworkElement[] fields)
        {
            panel.Children.Add(new TextBlock { Text = L.T(text), Style = (Style)Root.Resources["SectionHeading"] });
            panel.Children.Add(Line(fields));
        }
        Section("卡帧暂停", fast, slow);
        Section("技能连点 / 鼠标连点", spam, cycle, mouseCycle);
        Section("暂停开牌", opening, click, closing);
        Section("手牌定点", down, hold, back, next);
        Section("固定点位 / 点击后回位", pin, point, restore);
        panel.Children.Add(Info(L.T("确认后仍保持暂停。保存配置可保留参数，实际识别效果需要在目标应用中验证。")));

        void Load(BattleSettings b)
        {
            resetting = true;
            try
            {
                SetValue(hz, b.RefreshHz); SetValue(fps, b.GameFps);
                sync.IsChecked = b.VSync; auto.IsChecked = b.Automatic;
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
        return CreateSettings("启动前确认 · 时序", panel, Load, b =>
        {
            b.RefreshHz = ReadField(hz); b.GameFps = ReadField(fps);
            b.VSync = sync.IsChecked == true; b.Automatic = auto.IsChecked == true;
            b.KeyHoldMs = ReadField(stages[0]); b.KeyToClickMs = ReadField(stages[1]);
            b.ClickHoldMs = ReadField(stages[2]); b.CycleMs = ReadField(stages[3]);
            b.FastEscMs = ReadField(fast); b.SlowEscMs = ReadField(slow);
            b.RepeatClickMs = ReadField(spam); b.RepeatCycleMs = ReadField(cycle); b.MouseCycleMs = ReadField(mouseCycle);
            b.OpenKeyMs = ReadField(opening); b.OpenClickMs = ReadField(click); b.OpenEscMs = ReadField(closing);
            b.TargetDownMs = ReadField(down); b.TargetHoldMs = ReadField(hold);
            b.TargetReturnMs = ReadField(back); b.TargetCycleMs = ReadField(next);
            b.PinMs = ReadField(pin); b.PointHoldMs = ReadField(point); b.PointReturnMs = ReadField(restore);
        });
    }

    private async Task CalibrateHand()
    {
        EmergencyStop(false);
        try { await ShowSettings(handDialog ??= CreateHandDialog()); }
        finally { actionPoint = null; }
    }

    private SettingsDialog CreateHandDialog()
    {
        bool resetting = false;
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 14, 4) };
        var slots = new ComboBox { ItemsSource = new[] { L.T("六人 · 3 格"), L.T("十人 · 5 格") },
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var reverse = new CheckBox { Content = L.T("从右向左") };
        var choices = KeyCatalog.Keys.Keys.ToArray();
        var keys = Enumerable.Range(0, 5).Select(i => new ComboBox
        {
            Header = (i + 1).ToString(), ItemsSource = choices,
            MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch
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
            for (int i = 3; i < 5; i++) keys[i].IsEnabled = count == 5;
            if (!int.TryParse(left.Text, out int x) || !int.TryParse(top.Text, out int y) ||
                !int.TryParse(right.Text, out int x2) || !int.TryParse(bottom.Text, out int y2) ||
                x2 - x < count || y2 <= y)
            {
                preview.Text = L.T("请按左上、右下的顺序校准整个手牌区。");
                return;
            }
            preview.Text = L.T("从左到右的中心点") + "\n" + string.Join("    ", Enumerable.Range(0, count).Select(i =>
                $"{keys[reverse.IsChecked == true ? count - 1 - i : i].SelectedItem}  ({x + (x2 - x) * (2 * i + 1) / (2 * count)}, {(y + y2) / 2})"));
        }
        void Capture(bool first)
        {
            worker.Stop(WorkerReason.ActionPoint);
            hint.Text = L.T(first ? "切到游戏，在手牌区左上角按 F6。" : "在手牌区右下角按 F6。");
            actionPoint = (x, y) =>
            {
                (first ? left : right).Text = x.ToString();
                (first ? top : bottom).Text = y.ToString();
                if (first) Capture(false);
                else hint.Text = L.T("已取两角，请核对中心点。");
            };
        }
        var screens = Array.Empty<System.Drawing.Rectangle>();
        var screen = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        void Preset(bool onLeft)
        {
            actionPoint = null;
            var r = screens[screen.SelectedIndex];
            double outer = Count() == 3 ? 0.664 : 0.500;
            left.Text = (r.X + (int)(r.Width * (onLeft ? 0.09 : outer))).ToString();
            right.Text = (r.X + (int)(r.Width * (onLeft ? 1 - outer : 0.91))).ToString();
            top.Text = (r.Y + (int)(r.Height * 0.781)).ToString();
            bottom.Text = (r.Y + (int)(r.Height * 0.924)).ToString();
            hint.Text = L.T("预估位置仅供参考，请用 F6 校准。");
        }
        slots.SelectionChanged += (_, _) => Preview();
        reverse.Checked += (_, _) => Preview();
        reverse.Unchecked += (_, _) => Preview();
        foreach (var key in keys) key.SelectionChanged += (_, _) => Preview();
        foreach (var box in new[] { left, top, right, bottom }) box.TextChanged += (_, _) => Preview();
        panel.Children.Add(Info(L.T("按住手牌定点键，把光标放在手牌上，向该行的固定坐标出牌。移出手牌区暂停，移到另一格切牌。")));
        panel.Children.Add(Line(slots, reverse));
        panel.Children.Add(Line(keys));
        panel.Children.Add(Info(L.T("全屏预估 · 先选显示器和手牌侧，或直接使用 F6 取两角。")));
        panel.Children.Add(screen);
        panel.Children.Add(Line(Command("左侧预估", () => Preset(true)), Command("右侧预估", () => Preset(false))));
        panel.Children.Add(Line(Command("连续取两角 · F6", () => Capture(true)), Command("重取右下角 · F6", () => Capture(false))));
        panel.Children.Add(hint);
        panel.Children.Add(Line(left, top, right, bottom));
        panel.Children.Add(preview);
        void Load(BattleSettings b)
        {
            resetting = true;
            try
            {
                hint.Text = "";
                var current = Forms.Screen.AllScreens.Select(s => s.Bounds).ToArray();
                if (!screens.SequenceEqual(current))
                {
                    screens = current;
                    screen.ItemsSource = screens.Select(r => $"{r.Width} × {r.Height}  ({r.X}, {r.Y})").ToArray();
                }
                screen.SelectedIndex = 0;
                slots.SelectedIndex = b.Slots == 3 ? 0 : 1;
                reverse.IsChecked = b.Reverse;
                for (int i = 0; i < keys.Length; i++) keys[i].SelectedItem = b.SlotKeys[i];
                SetValue(left, b.Left); SetValue(top, b.Top);
                SetValue(right, b.Right); SetValue(bottom, b.Bottom);
            }
            finally { resetting = false; }
            Preview();
        }
        return CreateSettings("手牌校准", panel, Load, b =>
        {
            b.Left = ReadField(left); b.Top = ReadField(top); b.Right = ReadField(right); b.Bottom = ReadField(bottom);
            b.Slots = Count(); b.Reverse = reverse.IsChecked == true;
            b.SlotKeys = keys.Select(k => (string)k.SelectedItem).ToArray();
            b.Validate();
            if (!b.Calibrated) throw new ArgumentException(L.T("请按左上、右下的顺序校准整个手牌区。"));
        });
    }
}
