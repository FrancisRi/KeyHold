using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeyHoldMacro
{
    // Persist unit fractions. The native plan uses millionths to keep its ABI
    // integral. 0 and 1 denote the first and last addressable client pixel.
    public sealed class ClientPoint
    {
        internal const int Units = 1000000;
        [JsonRequired, JsonInclude] public double X { get; internal set; }
        [JsonRequired, JsonInclude] public double Y { get; internal set; }
        internal void Validate()
        {
            if (!(X >= 0 && X <= 1 && Y >= 0 && Y <= 1))
                throw new ArgumentException(L.T("客户区坐标必须在 0% 到 100% 之间。"));
        }
        internal static int Pack(double value) => (int)Math.Round(value * Units, MidpointRounding.AwayFromZero);
        internal static string Format(double value) => (Pack(value) / 10000m).ToString("0.####", CultureInfo.InvariantCulture) + "%";
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClientArea
    {
        public int Left, Top, Width, Height;
        internal bool Valid => Width > 1 && Height > 1;
        internal bool Contains(int x, int y) => Valid &&
            (long)x - Left >= 0 && (long)x - Left < Width && (long)y - Top >= 0 && (long)y - Top < Height;
        internal ClientPoint Normalize(int x, int y)
        {
            long dx = (long)x - Left, dy = (long)y - Top;
            if (!Contains(x, y))
                throw new ArgumentException(L.F("点位 ({0}, {1}) 不在游戏客户区内，请检查原窗口位置。", x, y));
            return new ClientPoint { X = (double)dx / (Width - 1), Y = (double)dy / (Height - 1) };
        }
    }

    internal readonly struct GamePoint
    {
        internal readonly int X, Y;
        internal readonly ClientPoint Client;
        internal GamePoint(int x, int y, ClientPoint client = null)
        { X = x; Y = y; Client = client; }
        internal object DisplayX => Client == null ? X : ClientPoint.Format(Client.X);
        internal object DisplayY => Client == null ? Y : ClientPoint.Format(Client.Y);
        public override string ToString() => $"({DisplayX}, {DisplayY})";

        internal static GamePoint Parse(object x, object y)
        {
            string a = Convert.ToString(x).Trim(), b = Convert.ToString(y).Trim();
            if (int.TryParse(a, out int px) && int.TryParse(b, out int py)) return new GamePoint(px, py);
            static bool Percent(string text, out double value)
            {
                value = 0;
                return text.EndsWith("%", StringComparison.Ordinal) &&
                    double.TryParse(text.Substring(0, text.Length - 1), NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 100;
            }
            if (!Percent(a, out double u) || !Percent(b, out double v))
                throw new ArgumentException(L.T("X、Y 请同时填写百分比（如 25%、50%）或旧版整数像素。"));
            return new GamePoint(0, 0, new ClientPoint { X = u / 100, Y = v / 100 });
        }
    }

    public sealed class MacroAction
    {
        public const int DefaultDurationMs = BattleSettings.DefaultStageMs;
        public const int DefaultGapMs = BattleSettings.DefaultStageMs;
        public string Kind { get; set; }
        public string Key { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ClientPoint Client { get; set; }
        internal GamePoint Position
        {
            get => new GamePoint(X, Y, Client);
            set { X = value.X; Y = value.Y; Client = value.Client; }
        }
        public int DurationMs { get; set; }
        public int DelayAfterMs { get; set; }
        public MacroAction() { Kind = "KeyTap"; Key = "1"; DurationMs = DefaultDurationMs; DelayAfterMs = DefaultGapMs; }
        public MacroAction Clone() { return (MacroAction)MemberwiseClone(); }
        public void Validate()
        {
            Client?.Validate();
            int vk;
            if (Kind != "KeyTap" && Kind != "Click" && Kind != "Move") throw new ArgumentException(L.T("不支持的个性化动作。"));
            if (Kind == "KeyTap" && !KeyCatalog.TryGet(Key, out vk)) throw new ArgumentException(L.T("个性化动作包含不支持或保留的按键。"));
            if (X < -100000 || X > 100000 || Y < -100000 || Y > 100000) throw new ArgumentException(L.T("动作坐标超出支持范围。"));
            if (DurationMs < 1 || DurationMs > 60000 || DelayAfterMs < 0 || DelayAfterMs > 60000)
                throw new ArgumentException(L.T("按住时长须为 1～60000 ms，动作间隔须为 0～60000 ms。"));
        }
    }

    public sealed class Macro
    {
        public bool Enabled { get; set; }
        public string Key { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ClientPoint Client { get; set; }
        internal GamePoint Position
        {
            get => new GamePoint(X, Y, Client);
            set { X = value.X; Y = value.Y; Client = value.Client; }
        }
        public string Label { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Technique Technique { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SkillKey { get; set; }
        public string MouseMode { get; set; }
        public int MainDurationMs { get; set; }
        public int AfterMainDelayMs { get; set; }
        public List<MacroAction> BeforeActions { get; set; }
        public List<MacroAction> AfterActions { get; set; }
        public Macro()
        {
            Enabled = true; Label = ""; MouseMode = "Hold";
            MainDurationMs = MacroAction.DefaultDurationMs; AfterMainDelayMs = MacroAction.DefaultGapMs;
            BeforeActions = new List<MacroAction>(); AfterActions = new List<MacroAction>();
        }
        public Macro Clone()
        {
            Macro copy = (Macro)MemberwiseClone();
            copy.BeforeActions = BeforeActions.ConvertAll(a => a.Clone());
            copy.AfterActions = AfterActions.ConvertAll(a => a.Clone());
            return copy;
        }
        public void ValidateActions()
        {
            Client?.Validate();
            if (!Enum.IsDefined(typeof(Technique), Technique) || (SkillKey != null && !KeyCatalog.TryGet(SkillKey, out _)))
                throw new ArgumentException(L.T("战斗动作或选牌键无效。"));
            if (MouseMode != "Hold" && MouseMode != "Click") throw new ArgumentException(L.T("原坐标动作模式无效。"));
            if (MainDurationMs < 1 || MainDurationMs > 60000 || AfterMainDelayMs < 0 || AfterMainDelayMs > 60000)
                throw new ArgumentException(L.T("原坐标按住时长或后置间隔超出范围。"));
            if (BeforeActions == null || AfterActions == null || BeforeActions.Count > 10 || AfterActions.Count > 10)
                throw new ArgumentException(L.T("前置和后置动作分别最多 10 个，不能为空值。"));
            foreach (MacroAction a in BeforeActions) { if (a == null) throw new ArgumentException(L.T("动作不能为空值。")); a.Validate(); }
            foreach (MacroAction a in AfterActions)
            {
                if (a == null) throw new ArgumentException(L.T("动作不能为空值。")); a.Validate();
                if (MouseMode == "Hold" && a.Kind == "Click")
                    throw new ArgumentException(L.T("后置坐标点击需要把原坐标模式改为“单次点击”；持续按住时可使用“移动坐标”。"));
            }
        }
    }

    public sealed class Profile
    {
        public int Version { get; set; }
        public string Name { get; set; }
        public bool SuppressKeys { get; set; }
        public bool PauseOnFocusLoss { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BattleSettings Battle { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool DisablePresets { get; set; }
        public List<Macro> Macros { get; set; }
        public Profile()
        {
            Version = 2; Name = L.T("默认配置"); SuppressKeys = true;
            PauseOnFocusLoss = true; Macros = new List<Macro>();
        }
        public void Validate()
        {
            if (Version < 1 || Version > 4) throw new ArgumentException(L.T("不支持此配置版本。"));
            if (String.IsNullOrWhiteSpace(Name) || Name.Length > 80)
                throw new ArgumentException(L.T("配置名称须为 1～80 个字符。"));
            if (Macros == null || Macros.Count > 15)
                throw new ArgumentException(L.T("每组配置最多 15 个宏。"));
            Battle?.Validate();
            HashSet<int> keys = new HashSet<int>();
            foreach (Macro m in Macros)
            {
                int vk;
                if (m == null || !KeyCatalog.TryGet(m.Key, out vk))
                    throw new ArgumentException(L.T("配置包含不支持或保留的按键。"));
                if (!keys.Add(vk)) throw new ArgumentException(L.T("同一配置内的宏按键不能重复。"));
                if (m.Label != null && m.Label.Length > 100)
                    throw new ArgumentException(L.T("宏备注最多 100 个字符。"));
                if (m.X < -100000 || m.X > 100000 || m.Y < -100000 || m.Y > 100000)
                    throw new ArgumentException(L.T("坐标超出支持范围。"));
                m.ValidateActions();
            }
        }
    }

    internal static class ClientMigration
    {
        // Work on a detached draft so one out-of-bounds point cannot partially
        // convert a live profile. Never infer an original monitor or window.
        internal static Profile Convert(Profile source, ClientArea area)
        {
            var draft = new Profile { Name = source.Name, SuppressKeys = source.SuppressKeys,
                PauseOnFocusLoss = source.PauseOnFocusLoss, DisablePresets = source.DisablePresets,
                Battle = source.Battle?.Copy(), Macros = source.Macros.ConvertAll(m => m.Clone()) };
            foreach (var m in draft.Macros)
            {
                if (m.Technique is Technique.Custom or Technique.FixedHold or Technique.PointReturn or Technique.HandTarget)
                    m.Client ??= area.Normalize(m.X, m.Y);
                foreach (var list in new[] { m.BeforeActions, m.AfterActions })
                    foreach (var a in list)
                        if (a.Kind != "KeyTap") a.Client ??= area.Normalize(a.X, a.Y);
            }
            var b = draft.Battle;
            if (b != null && b.Calibrated && b.ClientTopLeft == null)
            {
                b.ClientTopLeft = area.Normalize(b.Left, b.Top);
                b.ClientBottomRight = area.Normalize(b.Right, b.Bottom);
            }
            draft.Validate();
            return draft;
        }
    }

    public static class KeyCatalog
    {
        public static readonly Dictionary<string, int> Keys = Build();
        private static Dictionary<string, int> Build()
        {
            Dictionary<string, int> d = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < 26; i++) d.Add(((char)('A' + i)).ToString(), 65 + i);
            for (int i = 0; i < 10; i++) d.Add(i.ToString(), 48 + i);
            for (int i = 1; i <= 24; i++)
                if (i != 6 && i != 8 && i != 12) d.Add("F" + i, 111 + i);
            for (int i = 0; i < 10; i++) d.Add("Num" + i, 96 + i);
            d.Add("Space", 32); d.Add("Tab", 9); d.Add("Enter", 13);
            d.Add("Escape", 27); d.Add("Backspace", 8);
            d.Add("Left", 37); d.Add("Up", 38); d.Add("Right", 39); d.Add("Down", 40);
            d.Add("Home", 36); d.Add("End", 35); d.Add("PageUp", 33); d.Add("PageDown", 34);
            d.Add("Insert", 45); d.Add("Delete", 46);
            d.Add("NumMultiply", 106); d.Add("NumAdd", 107); d.Add("NumSubtract", 109);
            d.Add("NumDecimal", 110); d.Add("NumDivide", 111);
            d.Add(";", 186); d.Add("=", 187); d.Add(",", 188); d.Add("-", 189);
            d.Add(".", 190); d.Add("/", 191); d.Add("`", 192);
            d.Add("[", 219); d.Add("\\", 220); d.Add("]", 221); d.Add("'", 222);
            return d;
        }
        public static bool TryGet(string key, out int vk)
        {
            vk = 0; return key != null && Keys.TryGetValue(key, out vk);
        }
    }

    public static class ProfileStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            AllowTrailingCommas = true
        };

        private static int Schema(Profile p) =>
            p.Battle?.ClientTopLeft != null || p.Macros.Exists(m => m.Client != null ||
                m.BeforeActions.Exists(a => a.Client != null) || m.AfterActions.Exists(a => a.Client != null)) ? 4 :
            p.DisablePresets || p.Battle != null || p.Macros.Exists(m => m.Technique != Technique.Custom || m.SkillKey != null) ? 3 : 2;

        public static string Serialize(Profile p)
        {
            p.Validate(); p.Version = Schema(p); return JsonSerializer.Serialize(p, JsonOptions);
        }

        internal static Profile Deserialize(string json)
        {
            if (String.IsNullOrWhiteSpace(json)) throw new ArgumentException(L.T("配置文件为空。"));
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var root = document.RootElement;
            bool recognized = false;
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (property.Name.Equals("schema", StringComparison.OrdinalIgnoreCase) &&
                        property.Value.ValueKind == JsonValueKind.String &&
                        property.Value.GetString() == "baauto-rs-keys-v2")
                        throw new ArgumentException(L.T("这是预设按键文件，请在“预设按键”中导入。"));
                    if ((property.Name.Equals("Macros", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Array) ||
                        (property.Name.Equals("Battle", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Object))
                        recognized = true;
                }
            }
            if (!recognized) throw new ArgumentException(L.T("请选择包含宏列表或战斗设置的 KeyHold 配置。"));
            Profile p = root.Deserialize<Profile>(JsonOptions);
            if (p == null) throw new ArgumentException(L.T("配置文件为空。"));
            p.Validate(); p.Version = Schema(p); return p;
        }

        public static Profile Read(string path)
        {
            if (new FileInfo(path).Length > 1024 * 1024)
                throw new ArgumentException(L.T("配置文件超过 1 MB。"));
            return Deserialize(File.ReadAllText(path, Encoding.UTF8));
        }
        public static void Write(string path, Profile p)
        {
            string json = Serialize(p);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                    fs.Write(bytes, 0, bytes.Length); fs.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak", true);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
