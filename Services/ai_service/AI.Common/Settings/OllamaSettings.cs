namespace AI.Common.Settings;

public sealed class OllamaSettings
{
    public string Endpoint { get; set; } = "http://ollama:11434";
    public string Model { get; set; } = "qwen2.5:7b";
    public int MaximumOutputTokens { get; set; } = 512;
    public int MaximumPromptCharacters { get; set; } = 12000;
    public int ReadinessTimeoutSeconds { get; set; } = 5;
    public int RequestTimeoutSeconds { get; set; } = 45;
    public double Temperature { get; set; } = 0.5;
    public string KeepAlive { get; set; } = "30m";
}
