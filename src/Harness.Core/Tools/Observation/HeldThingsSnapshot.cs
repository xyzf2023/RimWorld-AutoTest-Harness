using System;
using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>每次从当前游戏解析宿主，仅沿实际 ThingOwner 中的直接成员取证。</summary>
    internal sealed class HeldThingsSnapshot
    {
        private sealed record Slot(string Name, IThingHolder Holder, ThingOwner Members);

        private readonly string anchorId;
        private readonly int maxDepth;
        private readonly int maxMembers;
        private readonly List<object> edges = new();
        private readonly List<object> issues = new();
        private readonly HashSet<string> seen = new(StringComparer.Ordinal);
        private readonly HashSet<string> path = new(StringComparer.Ordinal);
        private int inspected;
        private int? tick;
        private string gameId;
        private string mapId;
        private string holderSlot;
        private string ownerType;
        private bool resolved;
        private bool truncated;
        private bool memberLimit;

        private HeldThingsSnapshot(string anchorId, string mapId, string holderSlot, int maxDepth, int maxMembers)
        {
            this.anchorId = anchorId;
            this.mapId = mapId;
            this.holderSlot = holderSlot;
            this.maxDepth = maxDepth;
            this.maxMembers = maxMembers;
        }

        internal static object Capture(string anchorId, string mapId, string holderSlot, int maxDepth, int maxMembers)
        {
            var sample = new HeldThingsSnapshot(anchorId, mapId, holderSlot, maxDepth, maxMembers);
            try
            {
                sample.Read();
            }
            catch (Exception ex)
            {
                // 自定义持有者也可抛出异常；保留已读边并明确禁止使用残缺样本作断言。
                sample.Issue("ReadFailed", anchorId, null, ex.GetType().Name + ": " + ex.Message);
            }
            return sample.Result();
        }

        private object Result() => new
        {
            success = resolved, readOnly = true, complete = resolved && issues.Count == 0, truncated,
            anchorId, mapId, holderSlot, ownerType,
            slotState = !resolved || issues.Count != 0 ? "unavailable" : edges.Count == 0 ? "empty" : "occupied",
            gameId, gameTick = tick, tick, maxDepth, maxMembers, edges, issues,
            returnedCount = edges.Count
        };

        private void Issue(string code, string parentId, string childId, string message) =>
            issues.Add(new { code, parentId, childId, message });

        private void Read()
        {
            if (string.IsNullOrWhiteSpace(anchorId) || maxDepth < 1 || maxDepth > 2 ||
                maxMembers < 1 || maxMembers > 1024 ||
                (holderSlot != null && holderSlot != "direct" && !IsPawnSlot(holderSlot) &&
                 !(holderSlot.StartsWith("comp:", StringComparison.Ordinal) && holderSlot.Length > 5)))
            {
                Issue("InvalidRequest", anchorId, null, "Expected anchorId, depth 1..2, members 1..1024 and a supported holderSlot.");
                return;
            }

            if (Current.Game == null || Find.TickManager == null)
            {
                Issue("GameUnavailable", anchorId, null, "There is no active game.");
                return;
            }
            var moment = new SnapshotMoment(Current.Game);
            tick = moment.Tick;
            Map requestedMap = null;
            if (mapId != null)
            {
                requestedMap = SceneIdentity.FindLoadedMap(mapId, out bool ambiguous);
                if (requestedMap == null)
                {
                    Issue(ambiguous ? "AmbiguousMap" : "MapNotFound", anchorId, null, "Cannot resolve map '" + mapId + "'.");
                    return;
                }
                mapId = requestedMap.GetUniqueLoadID();
            }

            ILoadReferenceable anchor = null;
            foreach (ILoadReferenceable candidate in Anchors(requestedMap))
            {
                if (candidate.GetUniqueLoadID() != anchorId) continue;
                if (anchor != null)
                {
                    Issue("AmbiguousAnchor", anchorId, null, "Multiple live anchors match this ID.");
                    return;
                }
                anchor = candidate;
            }
            if (anchor == null)
            {
                Issue("AnchorNotFound", anchorId, null, "The anchor is absent from the requested live map/world scope.");
                return;
            }

            mapId = (anchor is Thing thing ? thing.Map : (anchor as MapParent)?.Map)?.GetUniqueLoadID();
            Slot slot = SelectSlot(anchor, anchorId, holderSlot, true);
            if (slot == null) return;
            holderSlot = slot.Name;
            ownerType = slot.Members.Owner?.GetType().FullName;
            resolved = true;
            seen.Add(anchorId);
            path.Add(anchorId);
            Visit(anchorId, slot, 1);
            gameId = moment.VerifiedGameId();
        }

        private static IEnumerable<ILoadReferenceable> Anchors(Map requestedMap)
        {
            foreach (Map map in Current.Game.Maps)
            {
                if (map == null || map.Disposed || (requestedMap != null && map != requestedMap)) continue;
                foreach (Thing thing in SceneIdentity.LiveMapThings(map)) yield return thing;
            }
            foreach (WorldObject item in SceneIdentity.LiveWorldObjects())
                if (requestedMap == null || (item as MapParent)?.Map == requestedMap) yield return item;
        }

        private static IEnumerable<(string Name, IThingHolder Holder)> Holders(ILoadReferenceable entity)
        {
            if (entity is IThingHolder direct) yield return ("direct", direct);
            if (entity is ThingWithComps withComps && withComps.AllComps != null)
                foreach (ThingComp comp in withComps.AllComps)
                    if (comp is IThingHolder holder) yield return ("comp:" + comp.GetType().FullName, holder);
        }

        private static bool IsPawnSlot(string name) =>
            name is "pawn:inventory" or "pawn:equipment" or "pawn:carry" or "pawn:apparel";

        private Slot SelectPawnSlot(ILoadReferenceable entity, string parentId, string name)
        {
            if (entity is not Pawn pawn)
            {
                Issue("SlotNotApplicable", parentId, null, "A Pawn tracker slot requires a Pawn anchor.");
                return null;
            }
            IThingHolder holder = name switch
            {
                "pawn:inventory" => pawn.inventory,
                "pawn:equipment" => pawn.equipment,
                "pawn:carry" => pawn.carryTracker,
                "pawn:apparel" => pawn.apparel,
                _ => null
            };
            if (holder == null)
            {
                Issue("TrackerMissing", parentId, null, "The Pawn has no tracker for " + name + ".");
                return null;
            }
            if (!ReferenceEquals(SceneIdentity.TrackerPawn(holder), pawn))
            {
                Issue("TrackerPawnMismatch", parentId, null, "The tracker in " + name + " points to a different Pawn instance.");
                return null;
            }
            ThingOwner members = holder.GetDirectlyHeldThings();
            if (members == null)
            {
                Issue("ContainerUnavailable", parentId, null, "The tracker in " + name + " has no readable container.");
                return null;
            }
            return new Slot(name, holder, members);
        }

        private Slot SelectSlot(ILoadReferenceable entity, string parentId, string requestedSlot, bool required)
        {
            // 只有显式点名才读取 Pawn 子容器；省略槽及递归读取均沿用直接容器范围。
            if (IsPawnSlot(requestedSlot)) return SelectPawnSlot(entity, parentId, requestedSlot);
            Slot match = null;
            foreach (var (name, holder) in Holders(entity))
            {
                if (requestedSlot != null && name != requestedSlot) continue;
                ThingOwner members = holder.GetDirectlyHeldThings();
                if (members == null) continue;
                if (match != null)
                {
                    Issue("AmbiguousSlot", parentId, null, "More than one container matches: " + match.Name + ", " + name);
                    return null;
                }
                match = new Slot(name, holder, members);
            }
            if (required && match == null)
                Issue("SlotNotFound", parentId, null, "No direct container matches the requested slot.");
            return match;
        }

        private void Visit(string parentId, Slot slot, int depth)
        {
            IThingHolder owner = slot.Members.Owner;
            if (!ReferenceEquals(owner, slot.Holder))
                Issue("ContainerOwnerMismatch", parentId, null, "The container in " + slot.Name + " points to a different holder.");
            for (int i = 0; i < slot.Members.Count; i++)
            {
                if (inspected == maxMembers)
                {
                    truncated = memberLimit = true;
                    Issue("MemberLimit", parentId, null, "Members remain in slot " + slot.Name + ".");
                    return;
                }
                inspected++;
                Thing child = slot.Members[i];
                string childId = child?.GetUniqueLoadID();
                if (string.IsNullOrWhiteSpace(childId))
                {
                    Issue("MissingChildId", parentId, null, "A listed member has no stable ID.");
                    continue;
                }
                ThingOwner reverse = child.holdingOwner;
                IThingHolder reverseOwner = reverse?.Owner;
                bool reverseMatches = ReferenceEquals(reverse, slot.Members) && ReferenceEquals(owner, slot.Holder);
                edges.Add(new
                {
                    parentId, holderSlot = slot.Name, childId, defName = child.def?.defName, child.stackCount,
                    ownerType = owner?.GetType().FullName, reverseOwnerType = reverseOwner?.GetType().FullName,
                    reverseMatches, reverseParentId = SceneIdentity.OwnerId(reverseOwner),
                    spawned = child.Spawned, mapId = child.Map?.GetUniqueLoadID(), depth
                });
                if (string.IsNullOrEmpty(child.def?.defName) || child.stackCount <= 0)
                    Issue("InvalidMember", parentId, childId, "The member lacks a Def or a positive stack count.");
                if (IsPawnSlot(slot.Name) && (child.Destroyed || child.Spawned))
                    Issue("InvalidMember", parentId, childId, "A Pawn tracker lists a destroyed or spawned member.");
                if (!reverseMatches)
                    Issue("ReverseMismatch", parentId, childId, "The member does not point back to this exact container and holder.");
                if (!seen.Add(childId))
                {
                    Issue(path.Contains(childId) ? "Cycle" : "DuplicateMember", parentId, childId,
                        "The member ID was encountered more than once.");
                    continue;
                }

                Slot next = SelectSlot(child, childId, null, false);
                if (next == null) continue;
                if (depth == maxDepth)
                {
                    if (next.Members.Count != 0)
                    {
                        truncated = true;
                        Issue("DepthLimit", childId, null, "The depth boundary leaves direct members unread.");
                    }
                    else if (!ReferenceEquals(next.Members.Owner, next.Holder))
                        Issue("ContainerOwnerMismatch", childId, null, "The empty container points to a different holder.");
                    continue;
                }
                path.Add(childId);
                Visit(childId, next, depth + 1);
                path.Remove(childId);
                if (memberLimit) return;
            }
        }

    }
}
