using EngineNS.Hotfix;
using NS_tutorials.water;

namespace GameProject.Patch;

public static class LakeFix
{
    [TtHotfix(typeof(lake), nameof(lake.InitializeMacrossNodePropertyValues), AutoInstall = false)]
    public static void Initialize(lake self)
    {
        var childCount = self.Root?.Children.Count;
        System.Console.WriteLine($"[Hotfix] lake initialized. Root children: {childCount?.ToString() ?? "unavailable"}");
    }
}
