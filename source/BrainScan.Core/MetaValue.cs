namespace BrainScan.Core;

/// <summary>Compares GGUF metadata values and recognises split bookkeeping and prompt text.</summary>
internal static class MetaValue
{
    public static bool IsSplitBookkeeping(string key) =>
        key is "split.no" or "split.count" or "split.tensors.count";

    public static bool IsPrompt(string key) =>
        key is "tokenizer.chat_template"
        || key.StartsWith("tokenizer.chat_template.", StringComparison.Ordinal)
        || IsSystemPrompt(key);

    public static bool IsSystemPrompt(string key) =>
        key is "general.system"
        || key.EndsWith(".system_prompt", StringComparison.Ordinal)
        || key.Contains("system_prompt", StringComparison.Ordinal);

    public static bool Same(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is string sa && b is string sb) return string.Equals(sa, sb, StringComparison.Ordinal);
        if (a is bool ba && b is bool bb) return ba == bb;
        if (a.GetType() == b.GetType()) return a.Equals(b);
        var la = MetaNumbers.AsLong(a);
        var lb = MetaNumbers.AsLong(b);
        if (la is not null && lb is not null) return la.Value == lb.Value;
        return false;
    }
}
