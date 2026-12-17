using System;
using System.IO;
using System.Windows.Forms;

namespace KeyHoldMacro;

internal sealed partial class MainForm
{
    private static readonly string PresetPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyHoldMacro", "keys", "预设按键.json");
    private PresetKeys presets = PresetKeys.Defaults();
    private PresetEditor presetEditor;

    private void LoadPresetFile()
    {
        try
        {
            if (File.Exists(PresetPath)) presets = PresetKeys.Read(PresetPath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PresetPath));
                presets.Save(PresetPath);
            }
        }
        catch (Exception ex) { status.Text = L.T("预设文件不可用，已使用默认按键。") + ex.Message; }
    }

    private void EditPresets()
    {
        if (settingsOpen || editing != null) return;
        EmergencyStop(false);
        settingsOpen = true;
        try
        {
            using var dialog = new PresetEditor(this);
            presetEditor = dialog;
            dialog.ShowDialog(this);
        }
        finally
        {
            presetEditor = null;
            settingsOpen = false;
        }
    }

    private sealed class PresetEditor : SettingsForm
    {
        private readonly MainForm owner;
        private readonly DataGridView list = new FluentGrid
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, MultiSelect = false, ReadOnly = true, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        private readonly TextBox hotkey = new() { MaxLength = 48 };
        private readonly CheckBox enabled = new FluentToggle { Text = L.T("已启用") };
        private readonly CheckBox exact = new FluentToggle { Text = L.T("精确匹配修饰键") };
        private readonly Button capture;
        private PresetKeys draft;
        private bool updating, capturing, imported;
        private string Role => PresetKeys.Roles[list.CurrentCell?.RowIndex ?? 0];
        private PresetBinding Selected => draft.Presets[Role];

        internal PresetEditor(MainForm window) : base("预设按键", 706)
        {
            owner = window;
            draft = owner.presets.Copy();
            FluentUi.ConfigureGrid(list);
            list.Columns.Add("role", L.T("功能"));
            list.Columns.Add("key", L.T("触发按键"));
            list.Columns.Add("enabled", L.T("启用"));
            foreach (DataGridViewColumn column in list.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            list.Columns["enabled"].FillWeight = 45;
            foreach (string role in PresetKeys.Roles) list.Rows.Add(PresetKeys.Label(role));
            hotkey.TextChanged += (_, _) => Changed();
            enabled.CheckedChanged += (_, _) => Changed();
            exact.CheckedChanged += (_, _) => Changed();
            capture = Command("录入按键", BeginKeyCapture);
            var reset = Command("恢复本项", () =>
            {
                draft.Presets[Role] = PresetKeys.Defaults().Presets[Role];
                LoadSelected();
            });
            var restore = Command("恢复全部按键", () =>
            {
                draft.Presets = PresetKeys.Defaults().Presets;
                LoadSelected();
            });
            var import = Command("导入按键和时序", () => PickFile(true));
            var export = Command("导出按键和时序", () => PickFile(false));
            AddRow(38, Info(L.T("按键由所有配置共用。急停和录制点位在暂停时也有效。")));
            AddRow(354, list);
            AddRow(46, hotkey, capture);
            AddRow(44, enabled, exact);
            AddRow(44, reset, restore);
            AddRow(44, import, export);
            list.CurrentCellChanged += (_, _) => { if (!updating && list.CurrentCell != null) LoadSelected(); };
            FormClosing += (_, _) => CancelCapture();
            LoadSelected();
            FinishLayout();
        }

        private void LoadSelected()
        {
            updating = true;
            CancelCapture();
            enabled.Enabled = Role != "global_stop";
            enabled.Checked = Selected.Enabled;
            hotkey.AccessibleName = PresetKeys.Label(Role);
            string text = Selected.Hotkey ?? "";
            exact.Checked = text.StartsWith("=", StringComparison.Ordinal);
            hotkey.Text = exact.Checked ? text.Substring(1) : text;
            updating = false;
            Changed();
        }

        private void Changed()
        {
            if (updating || draft == null || list.CurrentCell == null) return;
            string input = hotkey.Text.Trim();
            Selected.Hotkey = input == "" ? null : (exact.Checked ? "=" : "") + input;
            Selected.Enabled = enabled.Checked;
            for (int i = 0; i < list.Rows.Count; i++)
            {
                var item = draft.Presets[PresetKeys.Roles[i]];
                list.Rows[i].Cells["key"].Value = item.Hotkey ?? "—";
                list.Rows[i].Cells["enabled"].Value = L.T(item.Enabled ? "已启用" : "已停用");
            }
            try
            {
                draft.Validate();
                Message.Text = imported ? L.T("应用后将更新当前配置的 BAauto 时序。") : Role switch
                {
                    "record" => L.T("在目标窗口按快捷键，15 秒内单击左键，坐标写入选中行。"),
                    "global_stop" => L.T("支持 Ctrl、Shift、Alt、Win 组合键。F6、F8、F12 保留。"),
                    "pause" => "Esc",
                    "frame_fast" or "frame_slow" => "Esc → Esc",
                    "auto" => "A", "speed" => "S",
                    "click_spam" => L.T("按住重复点击鼠标左键。"),
                    _ when Role.StartsWith("skill_") => L.F("单次点按 {0}", Role[Role.Length - 1]),
                    _ when Role.StartsWith("spam_") => L.F("按住重复 {0} → 左键", Role[Role.Length - 1]),
                    _ => L.F("Esc → {0} → 左键 → Esc", Role[Role.Length - 1])
                };
            }
            catch (ArgumentException ex) { Message.Text = ex.Message; }
        }

        private void BeginKeyCapture()
        {
            if (capturing) { CancelCapture(); return; }
            try
            {
                owner.worker?.CapturePreset();
                capturing = true;
                capture.Text = L.T("取消");
                Message.Text = L.T("请按键或单击鼠标侧键、中键、右键。Esc 取消，退格清除。");
            }
            catch (Exception ex) { Message.Text = ex.Message; }
        }

        internal void EndCapture()
        {
            if (!capturing) return;
            capturing = false;
            capture.Text = L.T("录入按键");
            Changed();
        }

        private void CancelCapture()
        {
            if (capturing) owner.worker?.Stop(WorkerReason.Requested);
            EndCapture();
        }

        internal void Receive(int vk, int mods)
        {
            if (!capturing) return;
            EndCapture();
            if (vk == 27) return;
            if (vk == 8)
            {
                if (Role != "global_stop") { hotkey.Text = ""; enabled.Checked = false; }
                return;
            }
            hotkey.Text = PresetChord.Format(vk | (mods << 8));
            enabled.Checked = true;
            Changed();
        }

        private void PickFile(bool import)
        {
            CancelCapture();
            try
            {
                using FileDialog picker = import ? new OpenFileDialog() : new SaveFileDialog { FileName = "baauto-keys.json" };
                picker.Filter = L.T("JSON 配置 (*.json)|*.json");
                if (!import) draft.Validate();
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (import)
                {
                    draft = PresetKeys.Read(picker.FileName);
                    imported = true;
                    LoadSelected();
                }
                else
                {
                    draft.Save(picker.FileName, imported ? null : owner.battle ?? new BattleSettings());
                    Message.Text = L.T("配置已导出。");
                }
            }
            catch (Exception ex) { Message.Text = ex.Message; }
        }

        protected override void Apply()
        {
            CancelCapture();
            try
            {
                draft.Validate();
                var settings = imported ? draft.ReadTiming(owner.battle) : null;
                if (!owner.previewOnly)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(PresetPath));
                    draft.Save(PresetPath);
                    owner.worker.SetPresets(draft);
                }
                owner.presets = draft;
                if (settings != null)
                {
                    owner.battle = settings;
                    owner.Changed(this, EventArgs.Empty);
                }
                owner.RefreshSummary();
                owner.status.Text = L.T("预设按键已保存。");
                base.Apply();
            }
            catch (Exception ex) { Message.Text = ex.Message; }
        }
    }
}
