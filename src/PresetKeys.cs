using System;
using System.Collections.Generic;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KeyHoldMacro;

internal sealed class PresetBinding
{
    public string Hotkey { get; set; }
    public bool Enabled { get; set; }
}

internal static class PresetChord
{
    private static readonly string[] Modifiers = { "Ctrl", "Shift", "Alt", "Win" };
    private static readonly Dictionary<string, int> Names = new(KeyCatalog.Keys, StringComparer.OrdinalIgnoreCase)
    {
        ["Esc"] = 27, ["PgUp"] = 33, ["PgDn"] = 34,
        ["RButton"] = 2, ["MButton"] = 4, ["XButton1"] = 5, ["XButton2"] = 6
    };

    // The same packed ID is used by the native engine. Only the low byte is a VK.
    internal static int Parse(string value)
    {
        ArgumentException Invalid() => new(L.F("无效或保留的预设按键：{0}", value));
        if (string.IsNullOrWhiteSpace(value)) throw Invalid();
        bool exact = value.StartsWith("=", StringComparison.Ordinal);
        var parts = (exact ? value.Substring(1) : value).Split('+').Select(p => p.Trim()).ToArray();
        int mask = 0;
        foreach (string part in parts.Take(parts.Length - 1))
        {
            int i = Array.FindIndex(Modifiers, m => m.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || (mask & (1 << i)) != 0) throw Invalid();
            mask |= 1 << i;
        }
        string key = parts[parts.Length - 1];
        if (!Names.TryGetValue(key, out int vk) &&
            !(key.StartsWith("VK", StringComparison.OrdinalIgnoreCase) && key.Length == 4 &&
              int.TryParse(key.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk)))
            throw Invalid();
        if (vk is 0 or 1 or 3 or 7 or 16 or 17 or 18 or 91 or 92 or 117 or 119 or 123 or >= 160 and <= 165)
            throw Invalid();
        return vk | (mask << 8) | (exact ? 4096 : 0);
    }

    internal static string Format(int id)
    {
        int vk = id & 255;
        string key = vk switch
        {
            27 => "Esc", 33 => "PgUp", 34 => "PgDn",
            >= 65 and <= 90 => ((char)(vk + 32)).ToString(),
            >= 96 and <= 111 or >= 136 => $"VK{vk:X2}",
            _ => Names.FirstOrDefault(pair => pair.Value == vk).Key ?? $"VK{vk:X2}"
        };
        string result = (id & 4096) == 0 ? "" : "=";
        for (int i = 0; i < Modifiers.Length; i++)
            if ((id & (256 << i)) != 0) result += Modifiers[i] + "+";
        return result + key;
    }

    internal static bool Overlaps(int a, int b)
    {
        if ((a & 255) != (b & 255)) return false;
        static bool Matches(int id, int mask)
        {
            int required = (id >> 8) & 15;
            return (id & 4096) != 0 ? mask == required : (mask & required) == required;
        }
        for (int mask = 0; mask < 16; mask++)
            if (Matches(a, mask) && Matches(b, mask)) return true;
        return false;
    }
}

internal sealed class PresetKeys
{
    public string Schema { get; set; }
    public Dictionary<string, PresetBinding> Presets { get; set; }
    public JsonObject Timing { get; set; }
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true
    };
    private static readonly string Template = ReadTemplate();
    internal static readonly string[] Roles = Defaults().Presets.Keys.ToArray();
    private static string ReadTemplate()
    {
        using var reader = new StreamReader(typeof(PresetKeys).Assembly.GetManifestResourceStream("KeyHold.PresetKeys"));
        return reader.ReadToEnd();
    }

    internal static PresetKeys Defaults() => JsonSerializer.Deserialize<PresetKeys>(Template, Options);
    internal PresetKeys Copy() => JsonSerializer.Deserialize<PresetKeys>(JsonSerializer.Serialize(this, Options), Options);
    internal static bool Global(string role) => role is "global_stop" or "record";
    internal int Id(string role) => Presets[role].Enabled ? PresetChord.Parse(Presets[role].Hotkey) : 0;

    internal static string Label(string role) => role switch
    {
        "global_stop" => L.T("紧急停止"), "record" => L.T("录制点位"),
        "pause" => L.T("普通暂停"), "frame_fast" => L.T("卡帧暂停（快）"),
        "frame_slow" => L.T("卡帧暂停（慢）"), "auto" => "AUTO", "speed" => L.T("加速"),
        "click_spam" => L.T("鼠标连点"),
        _ => L.T(role.StartsWith("skill_") ? "技能" : role.StartsWith("spam_") ? "技能连点" : "暂停开牌") + " " + role[role.Length - 1]
    };

    internal static Macro ActionFor(string role)
    {
        var macro = new Macro();
        macro.Technique = role switch
        {
            "pause" => Technique.Pause, "frame_fast" => Technique.FrameFast,
            "frame_slow" => Technique.FrameSlow, "click_spam" => Technique.ClickRepeat,
            "auto" or "speed" => Technique.Skill,
            _ when role.StartsWith("skill_") => Technique.Skill,
            _ when role.StartsWith("spam_") => Technique.SkillRepeat,
            _ when role.StartsWith("card_") => Technique.PausePlay,
            _ => throw new ArgumentException(role)
        };
        if (BattleSettings.UsesSkill(macro.Technique))
            macro.SkillKey = role switch { "auto" => "A", "speed" => "S", _ => role[role.Length - 1].ToString() };
        return macro;
    }

    internal HashSet<int> Reserved(bool disablePresets) =>
        Roles.Where(r => (Global(r) || !disablePresets) && Presets[r].Enabled)
             .Select(r => Id(r) & 255).ToHashSet();

    internal void Validate()
    {
        if (Schema != "baauto-rs-keys-v2" || Presets?.Count != Roles.Length ||
            Roles.Any(role => !Presets.TryGetValue(role, out var item) || item == null) || Timing == null)
            throw new ArgumentException(L.T("请选择包含 23 项预设和时序的 BAauto v2 按键文件。"));
        if (!Presets["global_stop"].Enabled) throw new ArgumentException(L.T("紧急停止必须启用。"));
        var used = new Dictionary<string, int>();
        foreach (string role in Roles)
        {
            var item = Presets[role];
            if (string.IsNullOrWhiteSpace(item.Hotkey))
            {
                if (item.Enabled) throw new ArgumentException(L.F("请设置按键或停用：{0}", Label(role)));
                item.Hotkey = null;
                continue;
            }
            int id = PresetChord.Parse(item.Hotkey);
            int vk = id & 255;
            if (Global(role) && vk < 8) throw new ArgumentException(L.T("紧急停止和录制点位仅支持键盘。"));
            if (!item.Enabled) continue;
            foreach (var other in used)
                if (PresetChord.Overlaps(id, other.Value))
                    throw new ArgumentException(L.F("预设按键冲突：{0} / {1}", Label(other.Key), Label(role)));
            if (vk == 27 && !Global(role) &&
                ActionFor(role).Technique is Technique.Pause or Technique.FrameFast or Technique.FrameSlow or Technique.PausePlay)
                throw new ArgumentException(L.T("暂停动作的触发键不能是 Escape。"));
            used.Add(role, id);
        }
        ReadTiming(null);
    }

    // BAauto stores these intervals with its keys. Preserve the identity and
    // other metadata, and keep KeyHold calibration and fastest-play stages local.
    // Profiles without a timing block inherit imported intervals. Avoid
    // upgrading legacy profiles when the shared file has stock intervals.
    internal BattleSettings DefaultTiming()
    {
        var result = ReadTiming(null);
        return JsonSerializer.Serialize(result) == JsonSerializer.Serialize(new BattleSettings()) ? null : result;
    }

    internal BattleSettings ReadTiming(BattleSettings basis)
    {
        var b = basis?.Copy() ?? new BattleSettings();
        TransferTiming(b, false);
        b.Validate();
        return b;
    }

    private void TransferTiming(BattleSettings b, bool write)
    {
        int Field(string group, string name, int value)
        {
            if (Timing[group] is not JsonObject fields)
                throw new ArgumentException(L.F("无效的预设时序：{0}", group + "." + name));
            // BAauto before preview.6 omitted this field and returned immediately.
            if (group == "point_card" && name == "up_to_return_ms" && !fields.ContainsKey(name))
                fields[name] = 0;
            if (fields[name] is JsonValue field)
            {
                if (!field.TryGetValue<int>(out int ms))
                {
                    if (!field.TryGetValue<decimal>(out decimal number) || number < 0 || number > 60000)
                        throw new ArgumentException(L.F("无效的预设时序：{0}", group + "." + name));
                    if (decimal.Truncate(number) != number)
                        throw new ArgumentException(L.F("时序 {0} 含小数，请先改为整数毫秒。", group + "." + name));
                    fields[name] = ms = (int)number;
                }
                if (!write) return ms;
                if (ms != value)
                {
                    fields[name] = value;
                    Timing["verified"] = false;
                    Timing["source"] = "manual";
                }
                return value;
            }
            throw new ArgumentException(L.F("无效的预设时序：{0}", group + "." + name));
        }
        b.FastEscMs = Field("frame_fast", "esc_gap_ms", b.FastEscMs);
        b.SlowEscMs = Field("frame_slow", "esc_gap_ms", b.SlowEscMs);
        b.RepeatClickMs = Field("spam", "key_to_click_ms", b.RepeatClickMs);
        b.RepeatCycleMs = Field("spam", "click_to_next_ms", b.RepeatCycleMs);
        b.MouseCycleMs = Field("click_spam", "click_to_next_ms", b.MouseCycleMs);
        b.OpenKeyMs = Field("card", "esc_to_key_ms", b.OpenKeyMs);
        b.OpenClickMs = Field("card", "key_to_click_ms", b.OpenClickMs);
        b.OpenEscMs = Field("card", "click_to_esc_ms", b.OpenEscMs);
        b.PinMs = Field("point", "maintain_period_ms", b.PinMs);
        b.TargetDownMs = Field("point_card", "key_to_down_ms", b.TargetDownMs);
        b.TargetHoldMs = Field("point_card", "down_to_up_ms", b.TargetHoldMs);
        b.TargetReturnMs = Field("point_card", "up_to_return_ms", b.TargetReturnMs);
        b.TargetCycleMs = Field("point_card", "return_to_next_ms", b.TargetCycleMs);
    }

    internal static PresetKeys Read(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new ArgumentException(L.T("配置文件超过 1 MB。"));
        var keys = JsonSerializer.Deserialize<PresetKeys>(File.ReadAllText(path), Options)
            ?? throw new ArgumentException(L.T("配置文件为空。"));
        keys.Validate();
        return keys;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string source, string destination, int flags);

    internal void Save(string path, BattleSettings timing = null)
    {
        var data = Copy();
        if (timing != null) data.TransferTiming(timing.Copy(), true);
        data.Validate();
        foreach (var item in data.Presets.Values)
            if (item.Hotkey != null) item.Hotkey = PresetChord.Format(PresetChord.Parse(item.Hotkey));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Options));
            if (!MoveFileEx(temp, path, 1 /* MOVEFILE_REPLACE_EXISTING */)) throw new Win32Exception();
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
