using System;
using System.Security.Cryptography;
using System.Text;
using LudeonTK;

namespace RimWorldAutoTestHarness.Runtime.Developer
{
    /// <summary>从原版开发者动作节点及其子节点计算的执行类别；用于标识和执行权限检查。</summary>
    public enum HarnessDeveloperExecutionKind
    {
        /// <summary>直接调用动作委托，不要求玩家目标。</summary>
        Direct,
        /// <summary>动作需要一个角色目标。</summary>
        PawnTarget,
        /// <summary>动作需要地图格子目标。</summary>
        MapTarget,
        /// <summary>仅用于浏览子动作的目录节点。</summary>
        BrowseOnly,
        /// <summary>需要世界目标的动作，当前执行接口不支持。</summary>
        WorldTarget,
        /// <summary>不受当前执行接口支持的动作类别。</summary>
        Unsupported
    }

    /// <summary>根据动作路径、原版动作类型和执行类别生成并解析稳定标识。</summary>
    public static class HarnessDeveloperActionIdentity
    {
        /// <summary>动作标识的协议版本前缀。</summary>
        public const string VersionPrefix = "da1";
        /// <summary>动作完整路径的最大字符数。</summary>
        public const int MaxPathLength = 256;
        /// <summary>动作标识的最大字符数。</summary>
        public const int MaxActionIdLength = 320;

        /// <summary>将动作路径、原版动作类型和执行类别组合为带摘要的版本化标识。</summary>
        public static string Compute(string path, string actionType, HarnessDeveloperExecutionKind kind)
        {
            string kindName = kind.ToString();
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path + "\x1f" + actionType + "\x1f" + kindName));
            }

            StringBuilder suffix = new StringBuilder(16);
            for (int i = 0; i < 8; i++)
            {
                suffix.Append(hash[i].ToString("x2"));
            }

            return VersionPrefix + ":" + kindName + ":" + actionType + ":" + path + ":" + suffix;
        }

        /// <summary>解析动作标识中的执行类别、原版动作类型与路径；执行前仍须重新核验摘要和节点。</summary>
        public static bool TryParse(string actionId, out string kindName, out string actionType, out string path)
        {
            kindName = null;
            actionType = null;
            path = null;
            if (string.IsNullOrWhiteSpace(actionId))
            {
                return false;
            }

            if (actionId.Length > MaxActionIdLength)
            {
                return false;
            }

            string[] parts = actionId.Split(':');
            if (parts.Length < 5)
            {
                return false;
            }

            if (!string.Equals(parts[0], VersionPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            kindName = parts[1];
            actionType = parts[2];
            path = string.Join(":", parts, 3, parts.Length - 4);
            return !string.IsNullOrWhiteSpace(path) && path.Length <= MaxPathLength;
        }
    }

    /// <summary>基于当前原版节点判断执行类别、目标类型及支持范围。</summary>
    internal static class HarnessDeveloperActionPolicy
    {
        public static HarnessDeveloperExecutionKind Classify(DebugActionNode node, bool hasChildren)
        {
            if (hasChildren)
            {
                return HarnessDeveloperExecutionKind.BrowseOnly;
            }

            if (node.settingsField != null)
            {
                return HarnessDeveloperExecutionKind.Unsupported;
            }

            switch (node.actionType)
            {
                case DebugActionType.Action:
                    if (node.action != null)
                    {
                        return HarnessDeveloperExecutionKind.Direct;
                    }

                    if (node.pawnAction != null)
                    {
                        return HarnessDeveloperExecutionKind.PawnTarget;
                    }

                    return HarnessDeveloperExecutionKind.Unsupported;
                case DebugActionType.ToolMap:
                    if (node.action != null)
                    {
                        return HarnessDeveloperExecutionKind.MapTarget;
                    }

                    return HarnessDeveloperExecutionKind.Unsupported;
                case DebugActionType.ToolMapForPawns:
                    if (node.pawnAction != null)
                    {
                        return HarnessDeveloperExecutionKind.PawnTarget;
                    }

                    return HarnessDeveloperExecutionKind.Unsupported;
                case DebugActionType.ToolWorld:
                    return HarnessDeveloperExecutionKind.WorldTarget;
                default:
                    return HarnessDeveloperExecutionKind.Unsupported;
            }
        }

        public static string TargetKindOf(HarnessDeveloperExecutionKind kind)
        {
            switch (kind)
            {
                case HarnessDeveloperExecutionKind.PawnTarget:
                    return "pawn";
                case HarnessDeveloperExecutionKind.MapTarget:
                    return "map";
                case HarnessDeveloperExecutionKind.Direct:
                    return "direct";
                default:
                    return "none";
            }
        }

        public static string SupportedReason(HarnessDeveloperExecutionKind kind)
        {
            switch (kind)
            {
                case HarnessDeveloperExecutionKind.Direct:
                    return "Direct action delegate is exposed.";
                case HarnessDeveloperExecutionKind.PawnTarget:
                    return "Pawn-targeted action delegate is exposed.";
                case HarnessDeveloperExecutionKind.MapTarget:
                    return "Map-targeted action delegate is exposed.";
                case HarnessDeveloperExecutionKind.BrowseOnly:
                    return "This debug node is a submenu; executing it directly is not supported.";
                case HarnessDeveloperExecutionKind.WorldTarget:
                    return "World-targeted actions are not supported in v1.";
                default:
                    return "This debug node does not expose a supported execution kind.";
            }
        }
    }
}