namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// Parsed request DTO for `rimautotest/read_probe`. The caller supplies only
    /// the high-level concepts; reflection control (BindingFlags, private,
    /// member kind, assembly path, policy path, max recursion, method name,
    /// expression, code) is deliberately NOT part of the request surface.
    /// </summary>
    internal sealed class ProbeRequest
    {
        public string Root;
        public string ObjectId;  // 仅物体、角色及其组件需要稳定 ID。
        public string Type;      // 组件根要求提供确切的类型名。
        public string Path;      // dot path, e.g. Dead / Position.x
        public string Policy;    // policyId; resolved from ProbePolicies/{id}.xml only

        public static readonly string[] KnownRoots =
        {
            "pawn", "thing", "comp", "game_component", "world_component"
        };

        public bool HasComponentType => Root == "comp" || Root == "game_component" || Root == "world_component";

        public static bool IsKnownRoot(string root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            foreach (string known in KnownRoots)
            {
                if (string.Equals(root, known, System.StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
