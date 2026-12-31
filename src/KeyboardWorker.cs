using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace KeyHoldMacro
{
    // Keep these numbers aligned with rust/src/worker.rs.
    internal enum WorkerReason
    {
        None = 0, Requested = 1, CancelCountdown = 3, CloseEditor = 4,
        SessionChanged = 5, Suspend = 6, ActionPoint = 7, KeyCapture = 8, Focus = 9,
        F8 = 10, F12 = 11, Point = 12, RecordReady = 13, PresetStop = 14, CaptureCancelled = 15, PointBinding = 16, Empty = 20, NeedsRelease = 21, PhysicalKey = 22,
        Mouse = 23, Keyboard = 24, DisplayChanged = 25, OutsideDisplay = 26,
        Foreground = 27, Cursor = 28, Thread = 29, OutsideGame = 30, GeometryChanged = 31, MouseHook = 32
    }

    internal sealed class WorkerEvent
    {
        public string Kind, Text;
        public int X, Y, Key, StartVersion, Request;
        public WorkerReason Reason;
        public FeedbackCue Cue;
        public ClientArea Client;
        public GamePoint Position => new GamePoint(X, Y, Client.Valid ? Client.Normalize(X, Y) : null);
        public IntPtr Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WorkerNativeEvent
    {
        public IntPtr Window;
        public int Kind, Reason, Cue, Ticket, X, Y, Key;
        public uint OsError;
        public int Request;
        public ClientArea Client;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WorkerBinding { public int Key, First, Count; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WorkerHand
    {
        public int Left, Top, Right, Bottom, Count, Key1, Key2, Key3, Key4, Key5;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WorkerStep { public int Kind, Key, X, Y, Duration, Gap, Relative; }

    // This message-only HWND lives on the UI thread independently of the form's handle.
    internal sealed class WorkerNotifications : NativeWindow, IDisposable
    {
        internal const int EventsReady = 0x8001; // WM_APP + 1, shared with the DLL.
        private readonly Action drain;

        internal WorkerNotifications(Action drain)
        {
            this.drain = drain;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == EventsReady) drain();
            else base.WndProc(ref message);
        }

        public void Dispose() { DestroyHandle(); }
    }

    // C# owns JSON and key names. Only validated numeric plans cross into Rust.
    internal sealed class WorkerSnapshot
    {
        public readonly WorkerBinding[] Bindings;
        public readonly WorkerStep[] Steps;
        public readonly WorkerHand Hand;
        public readonly int Suppress;
        public WorkerSnapshot(Profile profile, PresetKeys presets = null)
        {
            profile.Validate();
            var b = BattleSettings.Resolve(profile.Battle);
            int Slot(int i) => KeyCatalog.Keys[b.SlotKeys[b.Reverse && i < b.Slots ? b.Slots - 1 - i : i]];
            Hand = new WorkerHand { Left = b.ClientTopLeft == null ? b.Left : ClientPoint.Pack(b.ClientTopLeft.X),
                Top = b.ClientTopLeft == null ? b.Top : ClientPoint.Pack(b.ClientTopLeft.Y),
                Right = b.ClientBottomRight == null ? b.Right : ClientPoint.Pack(b.ClientBottomRight.X),
                Bottom = b.ClientBottomRight == null ? b.Bottom : ClientPoint.Pack(b.ClientBottomRight.Y),
                Count = b.Slots, Key1 = Slot(0), Key2 = Slot(1), Key3 = Slot(2), Key4 = Slot(3), Key5 = Slot(4) };
            List<WorkerBinding> bindings = new List<WorkerBinding>();
            List<WorkerStep> steps = new List<WorkerStep>();
            void Bind(int id, Macro macro, BattleSettings timing)
            {
                int first = steps.Count;
                timing.CheckBinding(macro);
                Compile(steps, macro, timing);
                bindings.Add(new WorkerBinding { Key = id, First = first, Count = steps.Count - first });
            }
            var reserved = presets?.Reserved(profile.DisablePresets);
            if (presets != null && !profile.DisablePresets)
                foreach (var role in PresetKeys.Roles)
                    if (!PresetKeys.Global(role) && presets.Presets[role].Enabled)
                        Bind(presets.Id(role), PresetKeys.ActionFor(role), b.ForPreset(role));
            foreach (Macro macro in profile.Macros)
            {
                int vk = KeyCatalog.Keys[macro.Key];
                if (macro.Enabled && reserved?.Contains(vk) != true) Bind(vk, macro, b);
            }
            Bindings = bindings.ToArray(); Steps = steps.ToArray();
            Suppress = profile.SuppressKeys ? 1 : 0;
        }
        // Numeric opcodes are validated again in rust/src/lib.rs.
        private static void Compile(List<WorkerStep> steps, Macro m, BattleSettings b)
        {
            const int Tap = 1, Click = 2, Hold = 4, Here = 5, Visit = 6, Return = 7,
                Loop = 8, HandKey = 9, Pulse = 10, PulseClick = 11, ReturnOnUp = 12, Position = 13;
            const int Esc = 27;
            int skill = KeyCatalog.Keys[m.SkillKey ?? "1"];
            void Add(int kind, int gap = 0, int duration = 1, int key = 0)
            {
                var step = new WorkerStep { Kind = kind, Key = key, Duration = duration, Gap = gap };
                if (kind is Click or Hold or Visit or Position) SetPoint(ref step, m.Position);
                if (kind == HandKey && b.ClientTopLeft != null) step.Relative = 1;
                steps.Add(step);
            }

            switch (m.Technique)
            {
                case Technique.Custom:
                    foreach (MacroAction action in m.BeforeActions) steps.Add(Step(action));
                    Add(m.MouseMode == "Click" ? Click : Hold, m.AfterActions.Count == 0 ? 0 : m.AfterMainDelayMs, m.MainDurationMs);
                    foreach (MacroAction action in m.AfterActions) steps.Add(Step(action));
                    break;
                case Technique.FastPlay:
                    Add(Tap, b.KeyToClickMs, b.KeyHoldMs, skill);
                    Add(Here, b.CycleMs, b.ClickHoldMs);
                    Add(Loop);
                    break;
                case Technique.SkillRepeat:
                case Technique.ClickRepeat:
                    if (m.Technique == Technique.SkillRepeat) Add(Pulse, b.RepeatClickMs, key: skill);
                    Add(PulseClick, m.Technique == Technique.SkillRepeat ? b.RepeatCycleMs : b.MouseCycleMs);
                    Add(Loop);
                    break;
                case Technique.FixedHold:
                    Add(Hold, b.PinMs);
                    Add(Loop);
                    break;
                case Technique.PointReturn:
                    Add(Position, gap: 1);
                    Add(Click, duration: b.PointHoldMs);
                    Add(ReturnOnUp, b.PointReturnMs);
                    Add(Return);
                    break;
                case Technique.FrameFast:
                case Technique.FrameSlow:
                    Add(Pulse, m.Technique == Technique.FrameFast ? b.FastEscMs : b.SlowEscMs, key: Esc);
                    Add(Pulse, key: Esc);
                    break;
                case Technique.PausePlay:
                    Add(Pulse, b.OpenKeyMs, key: Esc);
                    Add(Pulse, b.OpenClickMs, key: skill);
                    Add(PulseClick, b.OpenEscMs);
                    Add(Pulse, key: Esc);
                    break;
                case Technique.HandTarget:
                    Add(HandKey, b.TargetDownMs);
                    Add(Visit, b.TargetReturnMs, b.TargetHoldMs);
                    Add(Return, b.TargetCycleMs);
                    Add(Loop);
                    break;
                case Technique.Skill: Add(Pulse, key: skill); break;
                case Technique.Pause: Add(Pulse, key: Esc); break;
                default: throw new ArgumentException(L.T("战斗动作或选牌键无效。"));
            }
        }

        private static void SetPoint(ref WorkerStep step, GamePoint point)
        {
            step.Relative = point.Client == null ? 0 : 1;
            step.X = point.Client == null ? point.X : ClientPoint.Pack(point.Client.X);
            step.Y = point.Client == null ? point.Y : ClientPoint.Pack(point.Client.Y);
        }

        private static WorkerStep Step(MacroAction action)
        {
            var step = new WorkerStep { Kind = action.Kind == "KeyTap" ? 1 : action.Kind == "Click" ? 2 : 3,
                Key = action.Kind == "KeyTap" ? KeyCatalog.Keys[action.Key] : 0,
                Duration = action.DurationMs, Gap = action.DelayAfterMs };
            if (action.Kind != "KeyTap") SetPoint(ref step, action.Position);
            return step;
        }
    }

    internal sealed class KeyboardWorker : IDisposable
    {
        private readonly object gate = new object();
        private readonly WorkerHandle handle;

        private PresetKeys presets;

        public KeyboardWorker()
        {
            try
            {
                if (Api.kh_abi_version() != 9) throw ComponentError(null);
                int[] keys = new int[KeyCatalog.Keys.Count]; KeyCatalog.Keys.Values.CopyTo(keys, 0);
                uint error;
                IntPtr value = Api.kh_create(keys, keys.Length, out error);
                if (value == IntPtr.Zero)
                {
                    if (error == 1460) throw new InvalidOperationException(L.T("键盘监听线程启动超时。"));
                    throw new InvalidOperationException(L.T("无法安装全局键盘钩子。"), new Win32Exception(unchecked((int)error)));
                }
                handle = new WorkerHandle(value);
            }
            catch (DllNotFoundException ex) { throw ComponentError(ex); }
            catch (BadImageFormatException ex) { throw ComponentError(ex); }
            catch (EntryPointNotFoundException ex) { throw ComponentError(ex); }
        }

        private static InvalidOperationException ComponentError(Exception inner)
        { return new InvalidOperationException(L.T("无法加载 Rust 后台组件。请完整解压同一版本的 x64 发行包。"), inner); }

        internal bool DiagnosticsEnabled { get; private set; }

        internal DiagnosticEntry[] Diagnostics(DiagnosticOperation op)
        {
            lock (gate)
            {
                var entries = op == DiagnosticOperation.Snapshot ? new DiagnosticEntry[4096] : null;
                int count = handle.IsClosed ? -1 : Api.kh_diagnostics(handle, (int)op, entries, entries?.Length ?? 0);
                if (count == -2) throw new InvalidOperationException(L.T("请暂停宏并确认诊断已开启。"));
                if (count < 0 || count > (entries?.Length ?? 0))
                    throw new InvalidOperationException(L.T("输入诊断操作失败，请检查后台状态。"));
                if (op == DiagnosticOperation.Enable || op == DiagnosticOperation.Disable)
                    DiagnosticsEnabled = op == DiagnosticOperation.Enable;
                if (entries != null) Array.Resize(ref entries, count);
                return entries;
            }
        }

        internal int StartVersion { get { lock (gate) return handle.IsClosed ? 0 : Api.kh_ticket(handle); } }
        public int NewStartRequest() { lock (gate) return handle.IsClosed ? 0 : Api.kh_request_start(handle); }
        internal void SetNotificationWindow(IntPtr window)
        { lock (gate) if (!handle.IsClosed) Api.kh_set_notification_window(handle, window); }

        public void Start(Profile profile, IntPtr foreground, int version, bool automatic = false)
        {
            WorkerSnapshot snapshot = new WorkerSnapshot(profile, presets);
            lock (gate)
            {
                if (handle.IsClosed) return;
                int result = Api.kh_start(handle, foreground, version, snapshot.Bindings, snapshot.Bindings.Length,
                    snapshot.Steps, snapshot.Steps.Length, snapshot.Suppress, automatic ? 1 : 0, in snapshot.Hand);
                if (result == 0) throw new InvalidOperationException(L.T("后台监听线程已停止，请重新启动程序。"));
                if (result < 0) throw new InvalidOperationException(L.T("后台组件无法读取宏配置。"));
            }
        }

        public void Stop(WorkerReason reason, bool confirmStop = false)
        { lock (gate) if (!handle.IsClosed) Api.kh_stop(handle, (int)reason, confirmStop ? 1 : 0); }

        internal void SetPresets(PresetKeys keys)
        {
            keys.Validate();
            lock (gate)
            {
                if (handle.IsClosed || Api.kh_set_shortcuts(handle, keys.Id("global_stop"), keys.Id("record")) == 0)
                    throw new InvalidOperationException(L.T("后台监听线程已停止，请重新启动程序。"));
                presets = keys;
            }
        }

        internal void CapturePreset()
        {
            lock (gate)
                if (handle.IsClosed || Api.kh_capture_preset(handle) == 0)
                    throw new InvalidOperationException(L.T("后台监听线程已停止，请重新启动程序。"));
        }

        // Only a hint for a direct click while the settings window still has focus.
        // The native command pump validates the image and PID before arming.
        private static IntPtr GameWindowHint()
        {
            System.Diagnostics.Process[] games;
            try { games = System.Diagnostics.Process.GetProcessesByName("BlueArchive"); }
            catch (InvalidOperationException) { return IntPtr.Zero; }
            catch (Win32Exception) { return IntPtr.Zero; }
            try
            {
                foreach (var game in games)
                {
                    try
                    {
                        var hwnd = game.MainWindowHandle;
                        if (hwnd != IntPtr.Zero) return hwnd;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
                return IntPtr.Zero;
            }
            finally { foreach (var game in games) game.Dispose(); }
        }

        internal void RecordPoint(int request)
        {
            lock (gate)
                if (handle.IsClosed || Api.kh_record_point(handle, request, GameWindowHint()) == 0)
                    throw new InvalidOperationException(L.T("后台监听线程已停止，请重新启动程序。"));
        }

        public void CaptureKey(bool bindPoint = false)
        {
            lock (gate)
                if (handle.IsClosed || Api.kh_capture_key(handle, bindPoint ? 1 : 0) == 0)
                    throw new InvalidOperationException(L.T("后台监听线程已停止，请重新启动程序。"));
        }

        public bool TryDequeue(out WorkerEvent result)
        {
            WorkerNativeEvent native;
            lock (gate)
                if (handle.IsClosed || Api.kh_poll(handle, out native) == 0) { result = null; return false; }
            result = Decode(native);
            return true;
        }

        internal static WorkerEvent Decode(WorkerNativeEvent e)
        {
            string kind;
            switch (e.Kind)
            {
                case 1: kind = "start"; break;
                case 2: kind = "running"; break;
                case 3: kind = "stopped"; break;
                case 4: kind = "error"; break;
                case 5: kind = "point"; break;
                case 6: kind = "key"; break;
                case 7: kind = "preset"; break;
                case 8: kind = "recorded"; break;
                case 9: kind = "gameFocused"; break;
                case 10: kind = "autoError"; break;
                default: throw ComponentError(null);
            }
            return new WorkerEvent { Kind = kind, Reason = (WorkerReason)e.Reason,
                Text = e.Kind == 2 ? L.T("运行中：") + Native.WindowTitle(e.Window) : Message(e),
                Window = e.Window, X = e.X, Y = e.Y, Key = e.Key, StartVersion = e.Ticket,
                Client = e.Client, Request = e.Request, Cue = (FeedbackCue)e.Cue };
        }

        private static string Message(WorkerNativeEvent e)
        {
            switch ((WorkerReason)e.Reason)
            {
                case WorkerReason.Requested: return L.T("已停止并请求释放鼠标。");
                case WorkerReason.CancelCountdown: return L.T("已取消启用倒计时。");
                case WorkerReason.CloseEditor: return L.T("请先关闭个性化设置窗口，再按 F8 启用。");
                case WorkerReason.SessionChanged: return L.T("会话发生变化，已暂停。");
                case WorkerReason.Suspend: return L.T("系统休眠，已暂停。");
                case WorkerReason.ActionPoint: return L.T("请切换到目标应用，按 F6 为个性化动作取点。");
                case WorkerReason.PointBinding: return L.T("请在 15 秒内按一个触发键，Esc 或 F12 取消。");
                case WorkerReason.KeyCapture: return L.T("请在 15 秒内按要绑定的单键，F12 取消录入。");
                case WorkerReason.Focus: return L.T("已暂停。回到 BlueArchive.exe 游戏窗口后自动启用。");
                case WorkerReason.F8: return L.T("已手动暂停。请在游戏中按 F8 恢复。");
                case WorkerReason.F12: return L.T("已急停并释放输入（F12）。请在游戏中按 F8 恢复。");
                case WorkerReason.CaptureCancelled: return L.T("录入已取消或超时。");
                case WorkerReason.RecordReady: return L.T("录制中，15 秒内在目标窗口单击左键。Esc 或 F12 取消。");
                case WorkerReason.PresetStop: return L.T("已通过预设按键急停。请在游戏中按 F8 恢复。");
                case WorkerReason.Point: return L.T("已取点；宏保持暂停。按 F8 启用。");
                case WorkerReason.Empty: return L.T("至少启用一个宏后才能开始。");
                case WorkerReason.NeedsRelease: return L.T("输入释放尚未成功，请先按 F12 重试。");
                case WorkerReason.PhysicalKey:
                    foreach (KeyValuePair<string, int> k in KeyCatalog.Keys)
                        if (k.Value == e.Key) return L.F("待点按的 {0} 键正被实体键盘按住，请先松开。", k.Key);
                    return L.F("待点按的 {0} 键正被实体键盘按住，请先松开。", e.Key);
                case WorkerReason.MouseHook: return L.T("无法启动鼠标监听，请重试。") + new Win32Exception(unchecked((int)e.OsError)).Message;
                case WorkerReason.Mouse: return L.T("Windows 未完整接受鼠标输入。若目标程序以管理员运行，请以相同权限启动本程序。");
                case WorkerReason.Keyboard: return L.T("Windows 未接受键盘输入，请检查目标程序权限。");
                case WorkerReason.DisplayChanged: return L.T("显示器布局已改变，请重新取点。");
                case WorkerReason.OutsideDisplay: return L.F("目标坐标 ({0}, {1}) 不在当前任何显示器内，请重新取点。", e.X, e.Y);
                case WorkerReason.Foreground: return L.T("未启用。请确认 BlueArchive.exe 在前台，再按 F8。");
                case WorkerReason.GeometryChanged: return L.T("游戏窗口或显示器位置、尺寸已变化，正在重新检查。请核对坐标。");
                case WorkerReason.OutsideGame: return L.T("已暂停。鼠标落点不在游戏窗口内，请检查坐标和窗口遮挡。");
                case WorkerReason.Cursor: return L.T("无法读取当前鼠标坐标。");
                case WorkerReason.Thread:
                    return e.OsError == 0 ? L.T("后台监听线程已停止，请重新启动程序。") :
                        L.T("后台线程停止：") + new Win32Exception(unchecked((int)e.OsError)).Message;
                default: return "";
            }
        }

        public void Dispose() { lock (gate) handle.Dispose(); }

        private sealed class WorkerHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public WorkerHandle(IntPtr value) : base(true) { SetHandle(value); }
            protected override bool ReleaseHandle() { Api.kh_destroy(handle); return true; }
        }

        private static class Api
        {
            private const string Dll = "keyhold_worker.dll";
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
            public static extern uint kh_abi_version();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern IntPtr kh_create([In] int[] keys, int count, out uint error);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern void kh_destroy(IntPtr handle);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_ticket(WorkerHandle handle);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_request_start(WorkerHandle handle);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_start(WorkerHandle handle, IntPtr foreground, int version,
                [In] WorkerBinding[] bindings, int count, [In] WorkerStep[] steps, int stepCount, int suppress, int automatic, in WorkerHand hand);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern void kh_stop(WorkerHandle handle, int reason, int confirm);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_set_shortcuts(WorkerHandle handle, int stop, int record);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_capture_preset(WorkerHandle handle);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
            public static extern int kh_diagnostics(WorkerHandle handle, int op, [Out] DiagnosticEntry[] entries, int capacity);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_record_point(WorkerHandle handle, int request, IntPtr hint);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_capture_key(WorkerHandle handle, int bindPoint);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern void kh_set_notification_window(WorkerHandle handle, IntPtr window);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            public static extern int kh_poll(WorkerHandle handle, out WorkerNativeEvent native);
        }
    }
}
