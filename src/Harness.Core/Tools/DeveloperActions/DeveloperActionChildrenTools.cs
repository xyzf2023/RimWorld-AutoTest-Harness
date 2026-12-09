using System;
using System.Collections.Generic;
using LudeonTK;
using Verse;

namespace RimWorldAutoTestHarness.Tools
{
    /// <summary>
    /// Read-only directed discovery for the immediate children of one exact
    /// vanilla DebugActionNode path. Kept separate from broad catalog traversal
    /// so a known submenu never requires expanding unrelated dynamic branches.
    /// </summary>
    internal static class DeveloperActionChildrenTools
    {
        [NativeTool("rimautotest/list_developer_action_children")]
        public static object ListDeveloperActionChildren(
            string parentPath = null,
            string parentPathEncoded = null,
            string category = null,
            string categoryEncoded = null,
            string label = null,
            string labelEncoded = null,
            int maxEntries = 256)
        {
            return DeveloperActions.DeveloperActionChildrenCatalog.ListChildren(
                parentPath,
                parentPathEncoded,
                category,
                categoryEncoded,
                label,
                labelEncoded,
                maxEntries);
        }
    }
}

namespace RimWorldAutoTestHarness.Tools.DeveloperActions
{
    internal static class DeveloperActionChildrenCatalog
    {
        private const int MaxDepth = 24;
        private const int MaxExaminedNodes = 65536;
        private const int MaxParentCandidates = 2048;
        private const int MaxDirectChildren = 8192;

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

        private sealed class Candidate
        {
            public DebugActionNode Node;
            public bool Visible;
        }

        private sealed class ParentResolution
        {
            public readonly List<Candidate> Candidates = new List<Candidate>();
            public int ExaminedCount;
        }

        public static object ListChildren(
            string parentPath,
            string parentPathEncoded,
            string category,
            string categoryEncoded,
            string label,
            string labelEncoded,
            int maxEntries)
        {
            if (!Prefs.DevMode)
                return Failure("DevModeDisabled", "RimWorld developer mode is disabled.");

            try
            {
                parentPath = ResolveSelector(parentPath, parentPathEncoded, "parentPath");
                category = ResolveSelector(category, categoryEncoded, "category");
                label = ResolveSelector(label, labelEncoded, "label");
            }
            catch (Exception ex)
            {
                return Failure("InvalidSelector", ex.Message);
            }

            if (string.IsNullOrWhiteSpace(parentPath))
                return Failure("InvalidSelector", "An exact developer action parent path is required.");
            if (parentPath.Length > 512)
                return Failure("InvalidSelector", "Developer action parent path is too long.");
            if (maxEntries <= 0) maxEntries = 256;
            if (maxEntries > 2048) maxEntries = 2048;

            ParentResolution resolution;
            try
            {
                resolution = ResolveExactParent(parentPath);
            }
            catch (Exception ex)
            {
                return Failure(
                    "ParentResolutionFailed",
                    ex.GetType().Name + ": " + ex.Message);
            }

            if (resolution.Candidates.Count == 0)
            {
                return Success(
                    parentPath,
                    null,
                    0,
                    0,
                    resolution.ExaminedCount,
                    new List<Entry>(),
                    0,
                    maxEntries,
                    true,
                    false,
                    null);
            }

            if (resolution.Candidates.Count != 1)
            {
                Dictionary<string, object> failure = Failure(
                    "ParentAmbiguous",
                    "Developer action parent path matched " +
                    resolution.Candidates.Count +
                    " nodes; child discovery is fail-closed.");
                failure.Add("parentPath", parentPath);
                failure.Add("parentMatchCount", resolution.Candidates.Count);
                failure.Add("examinedCount", resolution.ExaminedCount);
                return failure;
            }

            Candidate parentCandidate = resolution.Candidates[0];
            DebugActionNode parentNode = parentCandidate.Node;
            try
            {
                parentNode.TrySetupChildren();
                parentNode.TrySort();
            }
            catch (Exception ex)
            {
                Dictionary<string, object> failure = Failure(
                    "ParentExpansionFailed",
                    ex.GetType().Name + ": " + ex.Message);
                failure.Add("parentPath", parentPath);
                failure.Add("parentMatchCount", 1);
                failure.Add("examinedCount", resolution.ExaminedCount);
                return failure;
            }

            Entry parentEntry = CreateEntry(parentNode, parentCandidate.Visible);
            int directChildCount = parentNode.children.Count;
            int examinedChildren = Math.Min(directChildCount, MaxDirectChildren);
            bool childrenTruncated = directChildCount > MaxDirectChildren;
            List<Entry> matches = new List<Entry>();
            int matchCount = 0;

            for (int i = 0; i < examinedChildren; i++)
            {
                Entry child = CreateEntry(
                    parentNode.children[i],
                    parentEntry.Visible);
                if (!Matches(child, category, label))
                    continue;

                matchCount++;
                matches.Add(child);
            }

            string incompleteReason = childrenTruncated
                ? "Developer action parent had more than the bounded direct-child budget of " +
                  MaxDirectChildren + "."
                : null;

            return Success(
                parentPath,
                parentEntry,
                1,
                directChildCount,
                resolution.ExaminedCount + examinedChildren,
                matches,
                matchCount,
                maxEntries,
                !childrenTruncated,
                childrenTruncated,
                incompleteReason);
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

        private static ParentResolution ResolveExactParent(string parentPath)
        {
            DebugActionNode actionsRoot = CreateActionsRoot();
            string rootPath = actionsRoot.Path ?? actionsRoot.label ?? "Actions";
            ParentResolution resolution = new ParentResolution();

            if (string.Equals(parentPath, rootPath, StringComparison.Ordinal))
            {
                resolution.Candidates.Add(new Candidate
                {
                    Node = actionsRoot,
                    Visible = true
                });
                return resolution;
            }

            string prefix = rootPath + "\\";
            if (!parentPath.StartsWith(prefix, StringComparison.Ordinal))
                return resolution;

            string[] segments = parentPath.Split(new[] { '\\' }, StringSplitOptions.None);
            if (segments.Length < 2 ||
                !string.Equals(segments[0], rootPath, StringComparison.Ordinal))
            {
                return resolution;
            }
            if (segments.Length - 1 > MaxDepth)
            {
                throw new InvalidOperationException(
                    "Exact developer action parent path exceeded the maximum depth of " +
                    MaxDepth + ".");
            }

            List<Candidate> current = new List<Candidate>
            {
                new Candidate { Node = actionsRoot, Visible = true }
            };

            for (int segmentIndex = 1; segmentIndex < segments.Length; segmentIndex++)
            {
                string segment = segments[segmentIndex];
                List<Candidate> next = new List<Candidate>();

                for (int candidateIndex = 0; candidateIndex < current.Count; candidateIndex++)
                {
                    Candidate parent = current[candidateIndex];
                    parent.Node.TrySetupChildren();
                    parent.Node.TrySort();

                    for (int childIndex = 0; childIndex < parent.Node.children.Count; childIndex++)
                    {
                        resolution.ExaminedCount++;
                        if (resolution.ExaminedCount > MaxExaminedNodes)
                        {
                            throw new InvalidOperationException(
                                "Exact developer action parent resolution exceeded the bounded scan budget of " +
                                MaxExaminedNodes + " nodes.");
                        }

                        DebugActionNode child = parent.Node.children[childIndex];
                        string childLabel = child.label ?? string.Empty;
                        if (!string.Equals(childLabel, segment, StringComparison.Ordinal))
                            continue;

                        bool visible = parent.Visible && child.VisibleNow;
                        next.Add(new Candidate
                        {
                            Node = child,
                            Visible = visible
                        });
                        if (next.Count > MaxParentCandidates)
                        {
                            throw new InvalidOperationException(
                                "Exact developer action parent path produced more than " +
                                MaxParentCandidates + " candidate nodes.");
                        }
                    }
                }

                if (next.Count == 0)
                    return resolution;

                current = next;
            }

            resolution.Candidates.AddRange(current);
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
            bool visible = parentVisible && node.VisibleNow;
            bool hasChildren = node.children.Count > 0 || node.childGetter != null;
            string currentLabel = node.LabelNow ?? node.label ?? string.Empty;
            return new Entry
            {
                Node = node,
                Path = node.Path ?? string.Empty,
                Label = currentLabel,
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

        private static bool Matches(Entry entry, string category, string label)
        {
            if (!string.IsNullOrEmpty(category) &&
                !string.Equals(entry.Category, category, StringComparison.Ordinal))
                return false;
            if (!string.IsNullOrEmpty(label) &&
                !string.Equals(entry.Label, label, StringComparison.Ordinal))
                return false;
            return true;
        }

        private static Dictionary<string, object> Success(
            string parentPath,
            Entry parent,
            int parentMatchCount,
            int directChildCount,
            int examinedCount,
            List<Entry> matches,
            int matchCount,
            int maxEntries,
            bool complete,
            bool childrenTruncated,
            string incompleteReason)
        {
            List<object> output = new List<object>();
            int returnedCount = Math.Min(matches.Count, maxEntries);
            for (int i = 0; i < returnedCount; i++)
                output.Add(ToPayload(matches[i]));

            bool resultTruncated = matchCount > output.Count;
            Dictionary<string, object> result = new Dictionary<string, object>
            {
                { "success", true },
                { "devMode", true },
                { "complete", complete },
                { "parentPath", parentPath },
                { "parentFound", parent != null },
                { "parentMatchCount", parentMatchCount },
                { "directChildCount", directChildCount },
                { "examinedCount", examinedCount },
                { "matchCount", matchCount },
                { "returnedCount", output.Count },
                { "truncated", childrenTruncated || resultTruncated },
                { "childrenTruncated", childrenTruncated },
                { "resultTruncated", resultTruncated },
                { "actions", output }
            };
            if (parent != null)
                result.Add("parent", ToPayload(parent));
            if (!complete && !string.IsNullOrEmpty(incompleteReason))
                result.Add("incompleteReason", incompleteReason);
            return result;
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
