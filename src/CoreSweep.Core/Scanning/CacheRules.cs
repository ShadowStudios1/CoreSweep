using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;

namespace CoreSweep.Core.Scanning;

public sealed record CacheHit(string Name, string Path, long Bytes, string Note);

public sealed partial class ScannedVolumeTree
{
    // A rule can only identify a directory in a completed scan. It issues no cleanup capability.
    public List<CacheHit> InspectCaches(string[] names, ExclusionConfig config)
    {
        if (names.Length > 24 || names.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 64 ||
            s is "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Use up to 24 exact folder names of 1–64 characters each.");
        var labels = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Cache_Data"] = "Browser or embedded web cache. Use the app’s clear cache control.",
            ["GPUCache"] = "Graphics cache. Close the app before maintenance.",
            ["Code Cache"] = "Compiled scripts for a browser or messaging app.",
            ["Media Cache Files"] = "Creative media cache. Check project links in your editor.",
            ["ShaderCache"] = "Game shaders. Rebuilding can cause temporary stutter.",
            ["DerivedDataCache"] = "Generated editor data. Check shared projects first.",
            ["huggingface"] = "Local AI model store. Keep private models and offline downloads.",
            ["ollama"] = "Possible model storage. Use the model manager to remove individual downloads.",
            ["buildkit"] = "Container build data. Review in your container manager.",
            [".turbo"] = "Possible build cache. Verify the repository configuration.",
            [".parcel-cache"] = "Bundler cache. May need to be rebuilt."
        };
        foreach (var name in names) labels.TryAdd(name,"Custom name match. Inspect the folder before taking action.");
        var hits = new PriorityQueue<int,long>();
        for (int i = 0; i < _nodes.Length; i++)
        {
            ref readonly var n = ref _nodes[i];
            if (!n.IsDirectory || !n.IsReachable || n.IsReparsePoint || n.AllocatedBytes < 1048576 ||
                !labels.ContainsKey(n.Name)) continue;
            hits.Enqueue(i,n.AllocatedBytes);
            if (hits.Count > 100) hits.Dequeue();
        }
        var result = new List<CacheHit>();
        while (hits.TryDequeue(out int id,out long bytes))
        {
            var path = ReconstructPath(id);
            if (SafetyGuard.IsExcludedByUserRules(path, config)) continue;
            result.Add(new(_nodes[id].Name,path,bytes,labels[_nodes[id].Name]));
        }
        result.Reverse();
        return result;
    }
}
