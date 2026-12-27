using System.Collections.Generic;
using SPTarkov.Server.Core.Models.Spt.Mod;

namespace QuickCashExchangeServer;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.mandelbrot41.quicksell";
    public string Name { get; init; } = "QuickSell";
    public string Author { get; init; } = "Mandelbrot41";
    public List<string>? Contributors { get; init; } = ["Gemini"];
    public SemanticVersioning.Version Version { get; init; } = new(2, 1, 2);
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; } = [];
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; } = [];
    public string? Url { get; init; } = "https://github.com/Mandelbrot41/SPT-QuickSell";
    public string License { get; init; } = "MIT";
}
