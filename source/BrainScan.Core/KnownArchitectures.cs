namespace BrainScan.Core;

/// <summary>
/// Architecture names llama.cpp can load. The LLM names are the values of LLM_ARCH_NAMES in
/// llama.cpp src/llama-arch.cpp as known for this 0.2.0 build (the table as of late 2025, plus
/// names added through 2026 that are already widely used). "clip" is the vision and audio
/// projector architecture from clip.cpp; loaders accept it. This list needs updating when
/// llama.cpp adds an architecture.
/// </summary>
public static class KnownArchitectures
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "llama", "llama4", "deci", "falcon", "grok", "gpt2", "gptj", "gptneox", "mpt",
        "baichuan", "starcoder", "refact", "bert", "nomic-bert", "neo-bert", "jina-bert",
        "bloom", "stablelm", "qwen", "qwen2", "qwen2moe", "qwen2vl", "qwen3", "qwen3moe",
        "qwen3vl", "qwen3next", "phi2", "phi3", "phimoe", "plamo", "plamo2", "plamo3",
        "codeshell", "orion", "internlm2", "minicpm", "minicpm3", "gemma", "gemma2",
        "gemma3", "gemma3n", "starcoder2", "mamba", "mamba2", "jamba", "xverse",
        "command-r", "cohere", "cohere2", "dbrx", "olmo", "olmo2", "olmoe", "openelm",
        "arctic", "deepseek", "deepseek2", "chatglm", "glm4", "glm4moe", "bitnet",
        "t5", "t5encoder", "jais", "nemotron", "nemotron_h", "exaone", "exaone4",
        "rwkv6", "rwkv6qwen2", "rwkv7", "arwkv7", "granite", "granitemoe", "granitehybrid",
        "chameleon", "wavtokenizer-dec", "plm", "bailingmoe", "dots1",
        "ernie4_5", "ernie4_5-moe", "ernie4_5_moe", "hunyuan-moe", "hunyuan-dense",
        "smollm3", "gpt-oss", "gptoss", "openai-moe", "lfm2", "lfm2moe", "smallthinker",
        "seed-oss", "apertus", "clip",
        // Seen in real files that current Ollama loads (2026-12).
        "qwen35", "qwen4exp",
    };

    public static bool Contains(string? arch) =>
        !string.IsNullOrWhiteSpace(arch) && Names.Contains(arch.Trim());

    public static IReadOnlyCollection<string> All => Names;
}
