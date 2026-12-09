using System;
using System.Collections.Generic;
using LudeonTK;
using Verse;

namespace RimWorldAutoTestHarness.Tools.DeveloperActions
{
    internal static class DeveloperActionCatalog
    {
        private const int MaxCatalogNodes = 8192;
        private const int MaxDepth = 24;
        private const int MaxExactExaminedNodes = 65536;
        private const int MaxExactCandidates = 2048;

        private sealed class Entry
        {
            public DebugActionNode Node;
            public string Path;
            public string Label;
            public string Category;
            public string ActionType;
            public bool Visible;
            public bool Active;
            public bool HasChildren;
            public bool Executable;
        }

        private sealed class TraversalItem
        {
            public DebugActionNode Node;
            public bool ParentVisible;
            public int Depth;
        }

        private sealed class ScanResult
        {
            public readonly List<Entry> Matches = new List<Entry>();
            public int MatchCount;
            public int VisitedCount;
            public int ExpandedNodeCount;
            public int ExpansionErrorCount;
            public bool CatalogTruncated;
            public string IncompleteReason;
        }

        private sealed class ExactCandidate
        {
            public DebugActionNode Node;
            public bool Visible;
        }

        private sealed class ExactResolution
        {
            public readonly List<Entry> Matches = new List<Entry>();
            public int ExaminedCount;
        }

        public static object ListActions(
            string category,
            string label,
            string path,
            string pathEncoded,
            string labelEncoded,
            string categoryEncoded,
            int maxEntries)
        {
            if (!Prefs.DevMode)
                return Failure("DevModeDisabled", "RimWorld developer mode is disabled.");

            try
            {
                category = ResolveSelector(category, categoryEncoded, "category");
                label = ResolveSelector(label, labelEncoded, "label");
                path = ResolveSelector(path, pathEncoded, "path");
            }
            catch (Exception ex)
            {
                return Failure("InvalidSelector", ex.Message);
            }

            if (maxEntries <= 0) maxEntries = 256;
            if (maxEntries > 2048) maxEntries = 2048;

            if (!string.IsNullOrEmpty(path))
            {
                ExactResolution resolution;
                try
                {
                    resolution = ResolveExactPath(path, category, label);
                }
                catch (Exception ex)
                {
                    return Failure("PathResolutionFailed", ex.GetType().Name + ": " + ex.Message);
                }

                return Success(
                    resolution.Matches,
                    resolution.Matches.Count,
                    maxEntries,
                    true,
                    false,
                    resolution.ExaminedCount,
                    0,
                    0,
                    null);
            }

            ScanResult scan;
            try
            {
                scan = ScanCatalog(category, label);
            }
            catch (Exception ex)
            {
                return Failure("CatalogBuildFailed", ex.GetType().Name + ": " + ex.Message);
            }

            return Success(
                scan.Matches,
                scan.MatchCount,
                maxEntries,
                !scan.CatalogTruncated,
                scan.CatalogTruncated,
                scan.VisitedCount,
                scan.ExpandedNodeCount,
                scan.ExpansionErrorCount,
                scan.IncompleteReason);
        }

        public static object Execute(string path, string pathEncoded, string policyId)
        {
            if (!Prefs.DevMode)
                return Failure("DevModeDisabled", "RimWorld developer mode is disabled.");
            try
            {
                path = ResolveSelector(path, pathEncoded, "path");
            }
            catch (Exception ex)
            {
                return Failure("InvalidSelector", ex.Message);
            }
            if (string.IsNullOrWhiteSpace(path))
                return Failure("InvalidSelector", "An exact developer action path is required.");
            if (path.Length > 512)
                return Failure("InvalidSelector", "Developer action path is too long.");

            DeveloperActionPolicy policy;
            try
            {
                policy = DeveloperActionPolicyLoader.Load(policyId);
            }
            catch (Exception ex)
            {
                return Failure("PolicyInvalid", ex.GetType().Name + ": " + ex.Message);
            }

            if (!policy.Allows(path))
                return Failure("PolicyDenied", "Developer action path is not allowlisted by policy '" + policyId + "'.");

            ExactResolution resolution;
            try
            {
                resolution = ResolveExactPath(path, null, null);
            }
            catch (Exception ex)
            {
                return Failure("PathResolutionFailed", ex.GetType().Name + ": " + ex.Message);
            }

            if (resolution.Matches.Count == 0)
                return Failure("NotFound", "No developer action exists at exact path '" + path + "'.");
            if (resolution.Matches.Count != 1)
                return Failure("Ambiguous", "Developer action path matched " + resolution.Matches.Count + " nodes; execution is fail-closed.");

            Entry match = resolution.Matches[0];
            if (!match.Visible)
                return Failure("NotVisible", "The requested developer action is not visible in the current game state.");
            if (!match.Active)
                return Failure("NotActive", "The requested developer action is not active in the current map/world state.");
            if (!match.Executable)
                return Failure("NotExecutable", "Only visible leaf DebugActionType.Action nodes are executable by this Harness fixture capability.");

            try
            {
                // DebugActionNode.Enter is the same vanilla node execution path used
                // by the developer-action menu. The Harness never reflects into or
                // invokes the target mod method directly.
                match.Node.Enter(null);
            }
            catch (Exception ex)
            {
                Dictionary<string, object> failure = Failure(
                    "ExecutionFailed",
                    ex.GetType().Name + ": " + ex.Message);
                failure.Add("path", path);
                failure.Add("policyId", policy.Id);
                failure.Add("policySha256", policy.Sha256);
                return failure;
            }

            Dictionary<string, object> result = ToPayload(match);
            result.Add("success", true);
            result.Add("executed", true);
            result.Add("policyId", policy.Id);
            result.Add("policyVersion", policy.Version);
            result.Add("policySha256", policy.Sha256);
            result.Add("examinedCount", resolution.ExaminedCount);
            return result;
        }

        private static ScanResult ScanCatalog(string category, string label)
        {
            DebugActionNode actionsRoot = CreateActionsRoot();
            ScanResult result = new ScanResult();
            Queue<TraversalItem> queue = new Queue<TraversalItem>();

            int rootCount = actionsRoot.children.Count;
            int rootToQueue = Math.Min(rootCount, MaxCatalogNodes);
            for (int i = 0; i < rootToQueue; i++)
            {
                queue.Enqueue(new TraversalItem
                {
                    Node = actionsRoot.children[i],
                    ParentVisible = true,
                    Depth = 1
                });
            }
            if (rootToQueue < rootCount)
            {
                MarkIncomplete(
                    result,
                    "Top-level developer action count exceeded the bounded traversal budget.");
            }

            while (queue.Count > 0 && result.VisitedCount < MaxCatalogNodes)
            {
                TraversalItem item = queue.Dequeue();
                Entry entry = CreateEntry(item.Node, item.ParentVisible);
                result.VisitedCount++;

                if (Matches(entry, category, label, null))
                {
                    result.MatchCount++;
                    result.Matches.Add(entry);
                }

                if (!entry.HasChildren)
                    continue;

                if (item.Depth >= MaxDepth)
                {
                    MarkIncomplete(
                        result,
                        "Developer action traversal reached the maximum depth of " + MaxDepth + ".");
                    continue;
                }

                try
                {
                    item.Node.TrySetupChildren();
                    item.Node.TrySort();
                    result.ExpandedNodeCount++;
                }
                catch (Exception ex)
                {
                    result.ExpansionErrorCount++;
                    MarkIncomplete(
                        result,
                        "Developer action submenu expansion failed at '" +
                        (entry.Path ?? string.Empty) + "': " + ex.GetType().Name + ": " + ex.Message);
                    continue;
                }

                int availableQueueSlots = MaxCatalogNodes - result.VisitedCount - queue.Count;
                if (availableQueueSlots <= 0)
                {
                    if (item.Node.children.Count > 0)
                    {
                        MarkIncomplete(
                            result,
                            "Developer action traversal exhausted the bounded node budget of " + MaxCatalogNodes + ".");
                    }
                    continue;
                }

                int childToQueue = Math.Min(item.Node.children.Count, availableQueueSlots);
                for (int i = 0; i < childToQueue; i++)
                {
                    queue.Enqueue(new TraversalItem
                    {
                        Node = item.Node.children[i],
                        ParentVisible = entry.Visible,
                        Depth = item.Depth + 1
                    });
                }
                if (childToQueue < item.Node.children.Count)
                {
                    MarkIncomplete(
                        result,
                        "Developer action traversal exhausted the bounded node budget of " + MaxCatalogNodes + ".");
                }
            }

            if (queue.Count > 0)
            {
                MarkIncomplete(
                    result,
                    "Developer action traversal exhausted the bounded node budget of " + MaxCatalogNodes + ".");
            }

            return result;
        }

        private static string ResolveSelector(string plain, string encoded, string name)
        {
            if (!string.IsNullOrEmpty(encoded))
            {
                if (!string.IsNullOrEmpty(plain))
                    throw new InvalidOperationException(
                        "Developer action " + name + " was supplied both plain and encoded; selection is fail-closed.");
                return DeveloperActionPathCodec.DecodeBase64Utf8(encoded);
            }
            return plain;
        }

        private static ExactResolution ResolveExactPath(
            string path,
            string category,
            string label)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Exact developer action path is empty.");
            if (path.Length > 512)
                throw new InvalidOperationException("Exact developer action path is too long.");

            DebugActionNode actionsRoot = CreateActionsRoot();
            string rootPath = actionsRoot.Path ?? actionsRoot.label ?? "Actions";
            if (string.Equals(path, rootPath, StringComparison.Ordinal))
                return new ExactResolution();

            string prefix = rootPath + "\\";
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
                return new ExactResolution();

            string[] segments = path.Split(new[] { '\\' }, StringSplitOptions.None);
            if (segments.Length < 2 ||
                !string.Equals(segments[0], rootPath, StringComparison.Ordinal))
            {
                return new ExactResolution();
            }
            if (segments.Length - 1 > MaxDepth)
            {
                throw new InvalidOperationException(
                    "Exact developer action path exceeded the maximum depth of " + MaxDepth + ".");
            }

            List<ExactCandidate> current = new List<ExactCandidate>
            {
                new ExactCandidate { Node = actionsRoot, Visible = true }
            };
            ExactResolution resolution = new ExactResolution();

            for (int segmentIndex = 1; segmentIndex < segments.Length; segmentIndex++)
            {
                string segment = segments[segmentIndex];
                List<ExactCandidate> next = new List<ExactCandidate>();

                for (int candidateIndex = 0; candidateIndex < current.Count; candidateIndex++)
                {
                    ExactCandidate parent = current[candidateIndex];
                    parent.Node.TrySetupChildren();
                    parent.Node.TrySort();

                    for (int childIndex = 0; childIndex < parent.Node.children.Count; childIndex++)
                    {
                        resolution.ExaminedCount++;
                        if (resolution.ExaminedCount > MaxExactExaminedNodes)
                        {
                            throw new InvalidOperationException(
                                "Exact developer action path resolution exceeded the bounded scan budget of " +
                                MaxExactExaminedNodes + " nodes.");
                        }

                        DebugActionNode child = parent.Node.children[childIndex];
                        string childLabel = child.label ?? string.Empty;
                        if (!string.Equals(childLabel, segment, StringComparison.Ordinal))
                            continue;

                        bool visible = parent.Visible && child.VisibleNow;
                        next.Add(new ExactCandidate
                        {
                            Node = child,
                            Visible = visible
                        });
                        if (next.Count > MaxExactCandidates)
                        {
                            throw new InvalidOperationException(
                                "Exact developer action path produced more than " +
                                MaxExactCandidates + " candidate nodes.");
                        }
                    }
                }

                if (next.Count == 0)
                    return resolution;

                current = next;
            }

            for (int i = 0; i < current.Count; i++)
            {
                ExactCandidate candidate = current[i];
                Entry entry = CreateEntryWithKnownVisibility(candidate.Node, candidate.Visible);
                if (Matches(entry, category, label, path))
                {
                    resolution.Matches.Add(entry);
                }
            }

            return resolution;
        }

        private static DebugActionNode CreateActionsRoot()
        {
            DebugActionNode absoluteRoot = new DebugActionNode("Root");
            DebugTabMenu_Actions menu = new DebugTabMenu_Actions(null, null, absoluteRoot);
            DebugActionNode actionsRoot = menu.InitActions(absoluteRoot);
            actionsRoot.TrySort();
            return actionsRoot;
        }

        private static Entry CreateEntry(DebugActionNode node, bool parentVisible)
        {
            return CreateEntryWithKnownVisibility(
                node,
                parentVisible && node.VisibleNow);
        }

        private static Entry CreateEntryWithKnownVisibility(
            DebugActionNode node,
            bool visible)
        {
            bool hasChildren = node.children.Count > 0 || node.childGetter != null;
            string label = node.LabelNow ?? node.label ?? string.Empty;
            return new Entry
            {
                Node = node,
                Path = node.Path ?? string.Empty,
                Label = label,
                Category = node.category ?? string.Empty,
                ActionType = node.actionType.ToString(),
                Visible = visible,
                Active = node.ActiveNow,
                HasChildren = hasChildren,
                Executable = !hasChildren &&
                             node.actionType == DebugActionType.Action &&
                             node.action != null
            };
        }

        private static bool Matches(Entry entry, string category, string label, string path)
        {
            if (!string.IsNullOrEmpty(category) &&
                !string.Equals(entry.Category, category, StringComparison.Ordinal)) return false;
            if (!string.IsNullOrEmpty(label) &&
                !string.Equals(entry.Label, label, StringComparison.Ordinal)) return false;
            if (!string.IsNullOrEmpty(path) &&
                !string.Equals(entry.Path, path, StringComparison.Ordinal)) return false;
            return true;
        }

        private static Dictionary<string, object> Success(
            List<Entry> matches,
            int matchCount,
            int maxEntries,
            bool complete,
            bool catalogTruncated,
            int visitedCount,
            int expandedNodeCount,
            int expansionErrorCount,
            string incompleteReason)
        {
            List<object> output = new List<object>();
            int returnedCount = Math.Min(matches.Count, maxEntries);
            for (int i = 0; i < returnedCount; i++)
            {
                output.Add(ToPayload(matches[i]));
            }

            bool resultTruncated = matchCount > output.Count;
            Dictionary<string, object> result = new Dictionary<string, object>
            {
                { "success", true },
                { "devMode", true },
                { "complete", complete },
                { "matchCount", matchCount },
                { "returnedCount", output.Count },
                { "truncated", catalogTruncated || resultTruncated },
                { "catalogTruncated", catalogTruncated },
                { "resultTruncated", resultTruncated },
                { "visitedCount", visitedCount },
                { "expandedNodeCount", expandedNodeCount },
                { "expansionErrorCount", expansionErrorCount },
                { "actions", output }
            };
            if (!complete && !string.IsNullOrEmpty(incompleteReason))
            {
                result.Add("incompleteReason", incompleteReason);
            }
            return result;
        }

        private static void MarkIncomplete(ScanResult result, string reason)
        {
            result.CatalogTruncated = true;
            if (string.IsNullOrEmpty(result.IncompleteReason))
                result.IncompleteReason = reason;
        }

        private static Dictionary<string, object> ToPayload(Entry entry)
        {
            return new Dictionary<string, object>
            {
                { "path", entry.Path },
                { "label", entry.Label },
                { "category", entry.Category },
                { "actionType", entry.ActionType },
                { "visible", entry.Visible },
                { "active", entry.Active },
                { "hasChildren", entry.HasChildren },
                { "executable", entry.Executable }
            };
        }

        private static Dictionary<string, object> Failure(string code, string message)
        {
            return new Dictionary<string, object>
            {
                { "success", false },
                { "error", new Dictionary<string, object>
                    {
                        { "code", code },
                        { "message", message }
                    }
                }
            };
        }
    }
}
