using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyHoldMacro;

internal sealed partial class MainForm
{
    private sealed class Candidate
    {
        internal int Number;
        internal GamePoint Point;
        public override string ToString() => $"#{Number}   {Point}";
    }

    private readonly ComboBox candidates = new FluentComboBox
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 196, DropDownWidth = 305,
        Margin = new Padding(4, 6, 4, 0), AccessibleName = L.T("候选点位"), Placeholder = L.T("候选点位")
    };
    private Button applyPoint, removePoint, recordRow;
    private int nextCandidate, nextRequest;
    private readonly int[] rowRevisions = new int[15];
    private (int Request, int Row, int Revision)? recording;
    private (Candidate Item, int Row)? bindingPoint;

    private void AddRecordingTools(FlowLayoutPanel tools)
    {
        Button record = CreateButton(L.T("＋ 录制"), (_, _) => BeginRecording(null), 94);
        record.Margin = new Padding(18, 3, 3, 3);
        tools.Controls.Add(record);
        tools.Controls.Add(candidates);
        applyPoint = CreateButton(L.T("带入本行"), (_, _) =>
        {
            if (candidates.SelectedItem is Candidate item) ApplyCandidate(grid.CurrentRow, item);
        }, 104);
        removePoint = CreateButton(L.T("删除候选"), (_, _) =>
        {
            RemoveCandidate();
            picked.Text = "";
            status.Text = L.F("剩余候选点：{0}", candidates.Items.Count);
        }, 96);
        tools.Controls.Add(applyPoint);
        tools.Controls.Add(removePoint);
        recordRow = CreateButton(L.T("录到本行"), (_, _) => BeginRecording(SelectedRow()), 118);
        grid.CurrentCellChanged += (_, _) => UpdatePointTools();
        candidates.SelectedIndexChanged += (_, _) => UpdatePointTools();
    }

    private void UpdatePointTools()
    {
        if (loading || grid.CurrentCell == null) return;
        bool hasPoint = candidates.SelectedItem is Candidate;
        bool editable = !grid.CurrentRow.Cells["x"].ReadOnly;
        recordRow.Enabled = editable;
        applyPoint.Enabled = editable && hasPoint;
        removePoint.Enabled = hasPoint;
    }

    private void RowEdited(int index)
    {
        rowRevisions[index]++;
        if (captureRow == index) CancelRowCapture();
    }

    private void BeginRowCapture()
    {
        if (!grid.EndEdit()) return;
        captureRow = SelectedRow();
        try { worker?.CaptureKey(); }
        catch (Exception ex) { captureRow = -1; Error(ex.Message); }
    }

    private void CancelRowCapture()
    {
        if (captureRow < 0) return;
        captureRow = -1;
        worker?.Stop(WorkerReason.CaptureCancelled);
    }

    private void BeginRecording(int? row)
    {
        if (!grid.EndEdit()) return;
        // Only an explicit row request may overwrite coordinates.
        int request = row.HasValue ? ++nextRequest : 0;
        recording = row.HasValue ? (request, row.Value, rowRevisions[row.Value]) : null;
        try { worker?.RecordPoint(request); }
        catch (Exception ex) { recording = null; Error(ex.Message); }
    }

    private void ReceiveRecording(WorkerEvent e)
    {
        if (e.Request != 0 && e.Request != recording?.Request) return;
        if (e.Client.Valid) lastCapturedClient = e.Client;
        var point = e.Position;
        if (e.Request != 0)
        {
            var target = recording.Value;
            recording = null;
            var row = grid.Rows[target.Row];
            if (!settingsOpen && editing == null && Enabled && !row.Cells["x"].ReadOnly &&
                rowRevisions[target.Row] == target.Revision &&
                !(grid.CurrentRow == row && grid.IsCurrentCellDirty))
            {
                if (string.IsNullOrEmpty(row.Cells["key"].Value as string))
                {
                    AddCandidate(point);
                    // Never start intercepting keys automatically in the clicked window.
                    status.Text = L.T("本行尚未绑键，已保留候选点。点击“带入本行”绑定按键。");
                    return;
                }
                FillPoint(target.Row, point);
                status.Text = picked.Text;
                return;
            }
        }
        AddCandidate(point);
    }

    private void AddCandidate(GamePoint point)
    {
        var item = new Candidate { Number = ++nextCandidate, Point = point };
        candidates.SelectedIndex = candidates.Items.Add(item);
        picked.Text = L.F("已记录候选点 {0}", item);
        status.Text = L.F("已录制 {0}。在宏列表的“候选点位”列选择导入。", item);
        if (!previewOnly) tray.ShowBalloonTip(1500, L.T("候选点位"), status.Text, ToolTipIcon.Info);
    }

    private void ShowCandidateMenu(DataGridViewRow row)
    {
        if (row.Cells["x"].ReadOnly || !grid.EndEdit()) return;
        if (candidates.Items.Count == 0)
        {
            status.Text = L.T("请先将鼠标移到目标位置，按 F6 记录候选点。");
            return;
        }
        var menu = CreateCandidateMenu(row);
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        var bounds = grid.GetCellDisplayRectangle(grid.Columns["candidate"].Index, row.Index, true);
        menu.Show(grid, new Point(bounds.Left, bounds.Bottom));
    }

    private ContextMenuStrip CreateCandidateMenu(DataGridViewRow row)
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, Font = grid.Font };
        foreach (Candidate item in candidates.Items)
            menu.Items.Add(item.ToString(), null, (_, _) => ApplyCandidate(row, item));
        return menu;
    }

    private void RemoveCandidate()
    {
        int index = candidates.SelectedIndex;
        if (index < 0) return;
        candidates.Items.RemoveAt(index);
        candidates.SelectedIndex = Math.Min(index, candidates.Items.Count - 1);
        UpdatePointTools();
    }

    private void ApplyCandidate(DataGridViewRow row, Candidate item)
    {
        if (!grid.Enabled || bindingPoint != null || row == null || row.Cells["x"].ReadOnly ||
            !candidates.Items.Contains(item) || !grid.EndEdit()) return;
        CancelPendingStart();
        CancelRowCapture();
        candidates.SelectedItem = item;
        if (string.IsNullOrEmpty(row.Cells["key"].Value as string))
        {
            // Stage both changes. A cancelled or conflicting binding leaves
            // the profile untouched and the candidate available for retry.
            bindingPoint = (item, row.Index);
            try { worker?.CaptureKey(true); }
            catch (Exception ex) { bindingPoint = null; Error(ex.Message); }
            return;
        }
        FillPoint(row.Index, item.Point);
        RemoveCandidate();
        status.Text = picked.Text;
    }

    private void FinishPointBinding(int vk)
    {
        if (bindingPoint is not { } pending) return;
        bindingPoint = null;
        SetRunning(false);
        var row = grid.Rows[pending.Row];
        string key = KeyCatalog.Keys.FirstOrDefault(pair => pair.Value == vk).Key;
        if (key == null || row.Cells["x"].ReadOnly || !candidates.Items.Contains(pending.Item) ||
            !string.IsNullOrEmpty(row.Cells["key"].Value as string)) return;
        if (occupied.Contains(vk) || grid.Rows.Cast<DataGridViewRow>().Any(r => Equals(r.Cells["key"].Value, key)))
        {
            status.Text = L.F("按键 {0} 已被占用。候选点已保留，请换键重试。", key);
            return;
        }
        row.Cells["key"].Value = key;
        row.Cells["enabled"].Value = true;
        FillPoint(row.Index, pending.Item.Point);
        candidates.SelectedItem = pending.Item;
        RemoveCandidate();
        status.Text = picked.Text;
    }

    private void ConvertLegacyPoints()
    {
        var area = lastCapturedClient;
        try
        {
            if (!area.Valid)
                throw new ArgumentException(L.T("请先恢复取点时的游戏窗口位置和大小，在游戏内按 F6，再回来转换。"));
            var draft = ClientMigration.Convert(GetProfile(), area);
            if (MessageBox.Show(this, L.F("按最近取点的游戏客户区转换全部旧像素坐标？左上角 ({0}, {1})，大小 {2} × {3}。请确认与原取点时一致，转换后需手动保存。",
                    area.Left, area.Top, area.Width, area.Height), L.T("转换旧坐标"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ApplyConversion(draft);
            status.Text = L.T("旧坐标已转换为客户区百分比，请核对后保存配置。");
        }
        catch (Exception ex) { Error(ex.Message); }
    }

    private void ApplyConversion(Profile draft)
    {
        loading = true;
        try
        {
            battle = draft.Battle;
            int next = 0;
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (string.IsNullOrEmpty(Convert.ToString(row.Cells["key"].Value))) continue;
                var m = draft.Macros[next++];
                RowEdited(row.Index);
                row.Tag = m.Clone();
                row.Cells["x"].Value = m.Position.DisplayX;
                row.Cells["y"].Value = m.Position.DisplayY;
            }
        }
        finally { loading = false; }
        Changed(this, EventArgs.Empty);
    }

    private void FillPoint(int index, GamePoint point)
    {
        grid.EndEdit();
        grid.Rows[index].Cells["x"].Value = point.DisplayX;
        grid.Rows[index].Cells["y"].Value = point.DisplayY;
        picked.Text = L.F("第 {0} 行已取点：({1}, {2})", index + 1, point.DisplayX, point.DisplayY);
        Changed(this, EventArgs.Empty);
    }
}
