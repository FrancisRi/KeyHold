using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace KeyHoldMacro;

internal sealed partial class MainForm
{
    private readonly CheckBox usePresets = new FluentToggle();
    private readonly Label summary = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
    private BattleSettings battle;
    private bool timingConfirmed, settingsOpen;
    private HashSet<int> occupied = new();

    private readonly string[] ModeNames = Enum.GetValues(typeof(Technique)).Cast<Technique>().Select(t => L.T(t switch
    {
        Technique.Custom => "自定义坐标", Technique.FastPlay => "最速出牌",
        Technique.SkillRepeat => "技能连点", Technique.FixedHold => "固定点位",
        Technique.PointReturn => "点击后回位", Technique.FrameFast => "卡帧暂停 · 快",
        Technique.FrameSlow => "卡帧暂停 · 慢", Technique.PausePlay => "暂停开牌",
        Technique.HandTarget => "手牌定点", Technique.Skill => "技能单按",
        Technique.Pause => "普通暂停", Technique.ClickRepeat => "鼠标连点",
        _ => throw new ArgumentOutOfRangeException()
    })).ToArray();

    private Technique Mode(DataGridViewRow row) =>
        (Technique)Math.Max(0, Array.IndexOf(ModeNames, row.Cells["mode"].Value as string));

    private Macro MacroFor(DataGridViewRow row)
    {
        if (row.Tag is Macro existing) return existing.Clone();
        var timing = BattleSettings.Resolve(battle);
        return new Macro { MainDurationMs = timing.ClickHoldMs, AfterMainDelayMs = timing.CycleMs };
    }

    private void LoadRow(int i, Macro macro)
    {
        RowEdited(i);
        var row = grid.Rows[i];
        row.Tag = macro?.Clone();
        row.SetValues(i + 1, macro?.Enabled ?? false, macro?.Key ?? "", ModeNames[(int)(macro?.Technique ?? Technique.Custom)],
            macro?.SkillKey ?? "1", macro?.Position.DisplayX ?? 0, macro?.Position.DisplayY ?? 0, null, macro?.Label ?? "");
        UpdateCustom(row);
    }

    private void UpdateCustom(DataGridViewRow row)
    {
        var mode = Mode(row);
        bool point = mode is Technique.Custom or Technique.FixedHold or Technique.PointReturn or Technique.HandTarget;
        var skill = (DataGridViewComboBoxCell)row.Cells["skill"];
        skill.ReadOnly = !BattleSettings.UsesSkill(mode);
        skill.DisplayStyle = skill.ReadOnly ? DataGridViewComboBoxDisplayStyle.Nothing : DataGridViewComboBoxDisplayStyle.DropDownButton;
        row.Cells["x"].ReadOnly = row.Cells["y"].ReadOnly = !point;
        row.Cells["candidate"].ReadOnly = !point;
        row.Cells["candidate"].Value = point ? L.T("导入 ▾") : "";
        foreach (var cell in new[] { skill, row.Cells["x"], row.Cells["y"] })
            cell.Style.BackColor = cell.ReadOnly ? Palette.Subtle : Palette.Surface;
        if (row == grid.CurrentRow) UpdatePointTools();
        var m = row.Tag as Macro;
        row.Cells["custom"].Value = mode != Technique.Custom ? L.T(mode == Technique.HandTarget ? "校准" : "时序")
            : m == null || (m.MouseMode == "Hold" && m.BeforeActions.Count + m.AfterActions.Count == 0)
            ? L.T("设置") : (m.MouseMode == "Click" ? L.T("点击") : L.T("按住")) + " · " + m.BeforeActions.Count + "/" + m.AfterActions.Count;
    }

    private bool Conflict(DataGridViewRow row) => Convert.ToBoolean(row.Cells["enabled"].Value) &&
        KeyCatalog.TryGet(row.Cells["key"].Value as string, out int vk) && occupied.Contains(vk);

    private void RefreshSummary()
    {
        occupied = presets.Reserved(!usePresets.Checked);
        grid.InvalidateColumn(grid.Columns["key"].Index);
        var conflicts = grid.Rows.Cast<DataGridViewRow>().Where(Conflict)
            .Select(row => $"{row.Index + 1} ({row.Cells["key"].Value})").ToArray();
        var b = BattleSettings.Resolve(battle);
        summary.ForeColor = conflicts.Length > 0 ? Palette.Danger : Palette.Muted;
        summary.Text = conflicts.Length > 0
            ? L.F("预设优先，以下行暂停使用：{0}", string.Join(", ", conflicts))
            : L.F("最速 {0} / {1} / {2} / {3} ms · {4} · {5}", b.KeyHoldMs, b.KeyToClickMs, b.ClickHoldMs, b.CycleMs,
                L.T(timingConfirmed ? "已确认" : "待确认"), b.Calibrated ? L.F("手牌 {0} 格", b.Slots) : L.T("手牌未校准"))
                + "     " + L.F("急停 {0}   ·   录制点位 {1}", presets.Presets["global_stop"].Hotkey,
                    presets.Presets["record"].Enabled ? presets.Presets["record"].Hotkey : L.T("已停用"));
    }

    private bool NeedsConfirmation() => !timingConfirmed && grid.Rows.Cast<DataGridViewRow>().Any(r =>
        Convert.ToBoolean(r.Cells["enabled"].Value) && Mode(r) == Technique.FastPlay && !Conflict(r));

    private void ReviewOnLoad()
    {
        if (!previewOnly && !profileUnavailable && !presetsUnavailable && NeedsConfirmation()) EditTiming();
    }

    private Profile GetStartProfile()
    {
        if (profileUnavailable) throw new ArgumentException(L.T("上次配置未恢复。请读取、导入、新建或确认保存配置后再启用。"));
        if (presetsUnavailable) throw new ArgumentException(L.T("预设加载失败。请打开“预设按键”，核对并确认应用后再启用。"));
        var p = GetProfile();
        if (!p.Macros.Any(m => m.Enabled && !occupied.Contains(KeyCatalog.Keys[m.Key])) &&
            (p.DisablePresets || !PresetKeys.Roles.Any(r => !PresetKeys.Global(r) && presets.Presets[r].Enabled)))
            throw new ArgumentException(L.T("至少启用一个宏后才能开始。"));
        if (NeedsConfirmation())
            throw new ArgumentException(L.T("请先打开“启动前确认 · 时序”，确认最速出牌参数后再启用。"));
        var timing = BattleSettings.Resolve(p.Battle);
        foreach (var m in p.Macros.Where(m => m.Enabled && !occupied.Contains(KeyCatalog.Keys[m.Key])))
            timing.CheckBinding(m);
        return p;
    }

    private void EditTiming() => EditBattle(false);
    private void CalibrateHand() => EditBattle(true);

    private void EditBattle(bool hand)
    {
        if (settingsOpen || editing != null) return;
        EmergencyStop(false);
        settingsOpen = true;
        try
        {
            using var dialog = new BattleDialog(hand, battle, receive =>
            {
                actionPoint = receive;
                if (receive != null) worker?.Stop(WorkerReason.ActionPoint);
            });
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (JsonSerializer.Serialize(battle ?? new BattleSettings()) != JsonSerializer.Serialize(dialog.Result))
            {
                battle = dialog.Result;
                Changed(this, EventArgs.Empty);
            }
            if (!hand)
            {
                timingConfirmed = true;
                status.Text = L.T("时序已确认。切到 BlueArchive.exe 后自动启用。");
            }
            RefreshSummary();
        }
        finally { actionPoint = null; settingsOpen = false; }
    }
}
