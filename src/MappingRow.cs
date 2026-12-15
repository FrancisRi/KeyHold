using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KeyHoldMacro;

internal sealed class MappingRow : Grid
{
    private static readonly string[] ColumnNames = { "序号", "启用", "触发按键", "功能", "屏幕 X", "屏幕 Y", "备注", "选牌键 / 设置" };
    private static readonly string[] Keys = new[] { "" }.Concat(KeyCatalog.Keys.Keys).ToArray();
    private readonly int index;
    private readonly Action changed;
    private readonly RadioButton selection = new() { GroupName = "MappingSelection", MinWidth = 0 };
    private readonly CheckBox enabled = new() { MinWidth = 0 };
    private readonly ComboBox key = new() { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox technique = new() { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox skill = new() { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal string EnabledKey => enabled.IsChecked == true ? key.SelectedItem as string : null;

    private bool highlighted;
    internal void ShowConflict(bool conflict)
    {
        if (highlighted == conflict) return;
        highlighted = conflict;
        if (conflict)
            key.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        else key.ClearValue(Control.BorderBrushProperty);
    }

    internal bool EnabledFastPlay => enabled.IsChecked == true && Mode == Technique.FastPlay;
    internal Technique Mode => (Technique)Math.Max(0, technique.SelectedIndex);
    private bool editable = true;
    private readonly TextBox x = new() { MinWidth = 0 };
    private readonly TextBox y = new() { MinWidth = 0 };
    private readonly TextBox notes = new() { MinWidth = 0, MaxLength = 100 };
    private readonly Button customize = new();
    private readonly Control[] controls;
    private Macro personalization;
    private bool loading;

    internal MappingRow(int index, Action<int> select, Action changed, Action<int> edit, Style buttonStyle)
    {
        this.index = index;
        this.changed = changed;
        ConfigureColumns(this);
        selection.Content = (index + 1).ToString();
        selection.Click += (_, _) => select(index);
        GotFocus += (_, _) => select(index);
        key.ItemsSource = Keys;
        skill.ItemsSource = KeyCatalog.Keys.Keys.ToArray();
        skill.SelectionChanged += (_, _) => Changed();
        technique.SelectionChanged += (_, _) => { UpdateCustomize(); Changed(); };
        enabled.Checked += (_, _) => Changed();
        enabled.Unchecked += (_, _) => Changed();
        key.SelectionChanged += (_, _) => Changed();
        x.TextChanging += (_, _) => Changed();
        y.TextChanging += (_, _) => Changed();
        notes.TextChanging += (_, _) => Changed();
        customize.Style = buttonStyle;
        customize.Click += (_, _) => edit(index);
        controls = new Control[] { selection, enabled, key, technique, x, y, notes, customize };
        for (int column = 0; column < controls.Length; column++)
        {
            Put(this, controls[column], column);
            AutomationProperties.SetAutomationId(controls[column], $"Mapping{index + 1}Column{column + 1}");
        }
        Put(this, skill, controls.Length - 1);
        AutomationProperties.SetAutomationId(skill, $"Mapping{index + 1}Skill");
    }

    private static void ConfigureColumns(Grid grid)
    {
        grid.ColumnSpacing = 6;
        foreach (double width in new double[] { 50, 42, 104, 146, 72, 72 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
    }

    private static void Put(Grid grid, FrameworkElement element, int column)
    {
        SetColumn(element, column);
        element.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(element);
    }

    internal static Grid Header()
    {
        var header = new Grid { MinHeight = 22 };
        ConfigureColumns(header);
        for (int i = 0; i < ColumnNames.Length; i++)
            Put(header, new TextBlock { FontSize = 12 }, i);
        return header;
    }

    internal static void LocalizeHeader(Grid header)
    {
        for (int i = 0; i < ColumnNames.Length; i++)
            ((TextBlock)header.Children[i]).Text = L.T(ColumnNames[i]);
    }

    internal void Localize()
    {
        for (int column = 0; column < controls.Length; column++)
            AutomationProperties.SetName(controls[column], L.F("第 {0} 行 · {1}", index + 1, L.T(ColumnNames[column])));
        AutomationProperties.SetName(skill, L.F("第 {0} 行 · {1}", index + 1, L.T("选牌键")));
        loading = true;
        var current = Mode;
        technique.ItemsSource = Enum.GetValues<Technique>().Select(t => L.T(t switch
        {
            Technique.Custom => "自定义坐标", Technique.FastPlay => "最速出牌",
            Technique.SkillRepeat => "技能连点", Technique.FixedHold => "固定点位",
            Technique.PointReturn => "点击后回位", Technique.FrameFast => "卡帧暂停 · 快",
            Technique.FrameSlow => "卡帧暂停 · 慢", Technique.PausePlay => "暂停开牌",
            Technique.HandTarget => "手牌定点", Technique.Skill => "技能单按",
            Technique.Pause => "普通暂停", Technique.ClickRepeat => "鼠标连点",
            _ => throw new ArgumentOutOfRangeException()
        })).ToArray();
        technique.SelectedIndex = (int)current;
        loading = false;
        UpdateCustomize();
    }

    internal void Select() => selection.IsChecked = true;

    internal void SetEditable(bool value)
    {
        editable = value;
        foreach (Control control in controls) control.IsEnabled = value;
        skill.IsEnabled = value;
        UpdateCustomize();
    }

    internal void Load(Macro macro)
    {
        loading = true;
        try
        {
            personalization = macro?.Clone();
            technique.SelectedIndex = (int)(macro?.Technique ?? Technique.Custom);
            skill.SelectedItem = macro?.SkillKey ?? "1";
            enabled.IsChecked = macro?.Enabled ?? false;
            key.SelectedItem = macro?.Key ?? "";
            SetPoint(macro?.X ?? 0, macro?.Y ?? 0);
            notes.Text = macro?.Label ?? "";
            UpdateCustomize();
        }
        finally { loading = false; }
    }

    internal void SetPoint(int screenX, int screenY)
    {
        x.Text = screenX.ToString();
        y.Text = screenY.ToString();
    }

    internal void RecordKey(string name)
    {
        key.SelectedItem = name;
        enabled.IsChecked = true;
    }

    internal Macro Read(BattleSettings timing, bool forEditor = false)
    {
        string trigger = key.SelectedItem as string;
        if (string.IsNullOrEmpty(trigger))
        {
            if (enabled.IsChecked == true && !forEditor)
                throw new ArgumentException(L.F("第 {0} 行已启用，请先选择宏按键。", index + 1));
            return null;
        }
        bool validX = int.TryParse(x.Text, out int screenX) && screenX is >= -100000 and <= 100000;
        bool validY = int.TryParse(y.Text, out int screenY) && screenY is >= -100000 and <= 100000;
        if (NeedsPoint && (!validX || !validY))
            throw new ArgumentException(forEditor ? L.T("请先填写有效的原坐标。") :
                L.F("第 {0} 行坐标必须是整数。", index + 1));
        if (!validX) screenX = personalization?.X ?? 0;
        if (!validY) screenY = personalization?.Y ?? 0;
        Macro macro = personalization?.Clone() ?? new Macro
        {
            MainDurationMs = timing.ClickHoldMs,
            AfterMainDelayMs = timing.CycleMs
        };
        macro.Technique = Mode;
        macro.SkillKey = BattleSettings.UsesSkill(Mode) ? (string)skill.SelectedItem : null;
        macro.Enabled = enabled.IsChecked == true;
        macro.Key = trigger;
        macro.X = screenX;
        macro.Y = screenY;
        macro.Label = notes.Text;
        return macro;
    }

    private void Changed()
    {
        if (!loading) changed();
    }

    private bool NeedsPoint => Mode is Technique.Custom or Technique.FixedHold or Technique.PointReturn or Technique.HandTarget;

    private void UpdateCustomize()
    {
        x.IsEnabled = y.IsEnabled = editable && NeedsPoint;
        bool usesSkill = BattleSettings.UsesSkill(Mode);
        customize.Visibility = usesSkill ? Visibility.Collapsed : Visibility.Visible;
        skill.Visibility = usesSkill ? Visibility.Visible : Visibility.Collapsed;
        if (Mode != Technique.Custom)
        {
            customize.Content = L.T(Mode == Technique.HandTarget ? "校准" : "时序");
            return;
        }
        customize.Content = personalization == null ||
            (personalization.MouseMode == "Hold" && personalization.BeforeActions.Count + personalization.AfterActions.Count == 0)
            ? L.T("设置")
            : (personalization.MouseMode == "Click" ? L.T("点击") : L.T("按住")) + " · " +
              personalization.BeforeActions.Count + "/" + personalization.AfterActions.Count;
    }
}
