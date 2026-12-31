using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KeyHoldMacro
{
    internal enum DiagnosticOperation { Disable, Enable, Clear, Snapshot }

    // Same layout as trace::Entry. The worker never formats messages or writes files.
    [StructLayout(LayoutKind.Sequential)]
    internal struct DiagnosticEntry
    {
        public ulong Serial, ElapsedUs, Sequence;
        public uint Step;
        public int Code, A, B, C, D;

        private static readonly string[] Actions = { "", "Tap", "Click", "Move", "Hold", "Here",
            "Visit", "Return", "Loop", "HandKey", "Pulse", "PulseClick", "ReturnOnUp", "Position" };
        private static readonly string[] Outputs = { "KeyDown", "KeyUp", "KeyPulse", "LeftDown",
            "LeftPulse", "MoveLeftDown", "Move", "LeftUp" };
        private static string Key(int value) => value == 0 ? "-" : PresetChord.Format(value);

        private string Describe() => Code switch
        {
            1 => $"TriggerDown {Key(A)} suppress={B}",
            2 => $"TriggerUp {Key(A)} current={B}",
            3 => "End " + (A switch { 1 => "complete", 2 => "takeover", 3 => "stop", 4 => "loop-release", _ => "unknown" }),
            4 => $"Takeover by={Key(A)} pending={B}",
            5 when A > 0 && A < Actions.Length => $"Action {Actions[A]} key={Key(B)} gap_ms={C} due_us~{ElapsedUs - Math.Min(ElapsedUs, (uint)D)} late_us={D}",
            6 => "Wait " + (A switch { 1 => "duration", 2 => "gap", _ => "release-then-gap" }) + $" ms={B}",
            7 => "Skip " + (A switch { 1 => $"key-held {Key(B)}", 2 => "mouse-held",
                3 => "outside-hand-retry", 4 => "physical-mouse-takeover", 5 => "cursor-moved",
                6 => $"physical-key-takeover {Key(B)}", _ => "unknown" }),
            8 => (A switch { 1 => "StartRequest", 2 => "Running", 3 => "Stopped", 4 => "Error", 10 => "AutoStartError", _ => "Control" })
                + $" reason={(WorkerReason)B} win32={(uint)C} ticket={D}",
            9 => (A switch { 5 => "CapturePoint", 8 => "Recorded", _ => "GameFocused" }) + $" ticket={B}",
            10 => $"WatchdogRelease {Key(A)}",
            11 => A == 1 ? "MouseHook attached" : "MouseHook detached",
            >= 20 and <= 27 => $"SendInput {Outputs[Code - 20]} key={Key(A)} sent={B}/{C} win32={(uint)D}",
            _ => "Unknown"
        };

        internal static string Format(DiagnosticEntry[] events)
        {
            var text = new StringBuilder();
            ulong overwritten = events.Length == 0 || events[0].Serial == 0 ? 0 : events[0].Serial - 1;
            text.AppendLine($"# KeyHold input trace v1   records={events.Length} overwritten={overwritten}");
            text.AppendLine("# elapsed_us since enable/clear. SendInput counts OS submissions only.");
            text.AppendLine("serial\telapsed_us\tsequence\tstep\tcode\tevent");
            foreach (var e in events)
                text.AppendLine($"{e.Serial}\t{e.ElapsedUs}\t{e.Sequence}\t{e.Step}\t{e.Code}\t{e.Describe()}");
            return text.ToString();
        }
    }

    internal sealed partial class MainForm
    {
        private Button diagnosticButton;
        private readonly ContextMenuStrip diagnosticMenu = new ContextMenuStrip();

        private void UpdateDiagnosticButton()
        {
            diagnosticButton.Text = worker.DiagnosticsEnabled ? L.T("诊断中 ▾") : L.T("输入诊断 ▾");
        }

        private void ShowDiagnostics(object sender, EventArgs args)
        {
            if (worker == null) return;
            PrepareDiagnosticMenu(worker.DiagnosticsEnabled);
            diagnosticMenu.Show(diagnosticButton, 0, diagnosticButton.Height);
        }

        private void PrepareDiagnosticMenu(bool enabled)
        {
            var items = diagnosticMenu.Items;
            for (int i = items.Count - 1; i >= 0; i--) items[i].Dispose();
            items.Add(L.T("仅保留最近 4096 条宏和控制事件")).Enabled = false;
            items.Add(new ToolStripSeparator());
            items.Add(enabled ? L.T("关闭并清空记录") : L.T("开启诊断（仅本次运行）"), null,
                delegate { ManageDiagnostics(enabled ? DiagnosticOperation.Disable : DiagnosticOperation.Enable); });
            items.Add(L.T("导出诊断记录…"), null, delegate { ManageDiagnostics(DiagnosticOperation.Snapshot); }).Enabled = enabled;
            items.Add(L.T("清空记录"), null, delegate { ManageDiagnostics(DiagnosticOperation.Clear); }).Enabled = enabled;
        }

        private void ManageDiagnostics(DiagnosticOperation op)
        {
            try
            {
                var entries = worker.Diagnostics(op);
                UpdateDiagnosticButton();
                status.ForeColor = Palette.Text;
                if (op != DiagnosticOperation.Snapshot)
                {
                    status.Text = op switch
                    {
                        DiagnosticOperation.Enable => L.T("已开启输入诊断。复现问题后暂停宏，再从此菜单导出记录。"),
                        DiagnosticOperation.Disable => L.T("输入诊断已关闭，内存记录已清空。"),
                        _ => L.T("已清空记录，输入诊断仍在运行。")
                    };
                    return;
                }
                if (entries.Length == 0) { status.Text = L.T("暂无诊断记录。"); return; }
                using var dialog = new SaveFileDialog
                {
                    Title = L.T("导出输入诊断记录"), Filter = "Text (*.txt)|*.txt",
                    FileName = $"KeyHold-input-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dialog.FileName, DiagnosticEntry.Format(entries), new UTF8Encoding(true));
                status.Text = L.T("已导出输入诊断记录。");
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
                status.ForeColor = Palette.Danger;
            }
        }
    }
}
