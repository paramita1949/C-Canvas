using System;
using System.Security.Cryptography;
using System.Text.Json;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>语义操作共用参数和状态冲突检查；不从界面文案反推业务状态。</summary>
    public static class CanvasMcpActionArguments
    {
        public static string Hash(object state) => Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(state, CanvasMcpJsonRpcRouter.JsonOptions)));
        public static void CheckState(JsonElement args, object state)
        {
            if (!string.Equals(CanvasMcpArguments.GetRequiredString(args, "expectedStateSha256"), Hash(state), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标状态已变化，请重新读取后操作。");
        }
        public static bool Boolean(JsonElement args, string name)
        {
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) ||
                value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException($"{name} 必须为布尔值。");
            return value.GetBoolean();
        }
        public static void Confirm(JsonElement args)
        { if (!Boolean(args, "confirm")) throw new ArgumentException("此操作请传 confirm=true。"); }
        public static double Number(JsonElement args, string name, double min, double max)
        {
            double value = CanvasMcpArguments.GetRequiredDouble(args, name);
            if (!double.IsFinite(value) || value < min || value > max) throw new ArgumentException($"{name} 为 {min}–{max}。");
            return value;
        }
        public static int OptionalInt(JsonElement args, string name, int fallback, int min, int max)
        {
            int value = args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out _) ? CanvasMcpArguments.GetRequiredInt32(args, name) : fallback;
            if (value < min || value > max) throw new ArgumentException($"{name} 为 {min}–{max} 的整数。");
            return value;
        }
        public static string Choice(JsonElement args, string name, params string[] choices)
        {
            string value = CanvasMcpArguments.GetRequiredString(args, name);
            if (Array.IndexOf(choices, value) < 0) throw new ArgumentException($"{name} 应为 {string.Join('/', choices)}。");
            return value;
        }
        public static string Text(JsonElement args, string name, int max = 50000, bool allowEmpty = true)
        {
            string text = CanvasMcpArguments.GetRequiredString(args, name);
            if (text.Length > max || !allowEmpty && string.IsNullOrWhiteSpace(text)) throw new ArgumentException($"{name} 请提供有效字符串，最多 {max} 字。");
            return text;
        }
    }
}
