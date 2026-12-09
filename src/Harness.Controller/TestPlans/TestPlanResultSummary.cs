using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanResultSummary
    {
        internal static JsonObject Build(object result, string producer = null)
        {
            PawnSnapshot pawn = result as PawnSnapshot;
            if (pawn != null)
            {
                JsonObject pawnSummary = new JsonObject();
                pawnSummary.Add("pawnId", pawn.PawnId);
                pawnSummary.Add("position", SemanticJson.PositionObject(pawn.X, pawn.Z));
                return pawnSummary;
            }

            JsonObject source = result as JsonObject;
            if (source == null) return null;
            if (producer == "ActivateMainButton") return source;
            if (producer == "RemoveOwnedThing" || producer == "SpawnCorpse") return source;
            if (producer == "ReadBills" || producer == "SelectBill") return source;
            if (producer == "ReadCountedResource") return source;
            if (producer == "ReadGasDensity") return source;
            if (producer == "ReadCorpses" || producer == "AssertCorpseDelta") return source;
            if (producer == "BeginQuestSignals" || producer == "ReadQuestSignals" || producer == "EndQuestSignals" ||
                producer == "SelectQuestSignal" || producer == "SelectQuestSignalPart") return source;
            if (producer == "ReadPowerNetwork" || producer == "AssertPowerNetworkRelation") return source;
            if (producer == "ReadGameConditions" || producer == "AssertGameCondition") return source;
            if (producer == "ReadWorldPawnMembership" || producer == "ReadResearch") return source;
            if (producer == "ReadDirectPawnRelations" || producer == "AssertDirectPawnRelations") return source;
            if (producer == "ReadFactionRelation") return source;
            if (SemanticJson.GetString(source, "source") == "DefDatabase" && source.TryGet("defType", out _))
                return source;

            JsonObject output = new JsonObject();
            string[] fields =
            {
                "pawnId", "alreadyReady", "paused", "requestedTicks", "startTicksGame", "endTicksGame",
                "advancedTicks", "verified", "changed", "requestedDrafted", "beforeDrafted", "afterDrafted",
                "reached", "jobDef", "elapsedGameTicks", "operationId", "thingId", "defName", "stackCount",
                "faction", "factionVerified", "saveName", "accepted", "rejected", "dryRun", "mutated", "satisfied",
                "newErrorCount", "distance", "root", "objectId", "requestedType", "resolvedType", "path",
                "policyId", "policyVersion", "policySha256", "valueKind", "valueType", "truncated",
                "returnedCount", "totalCount", "value", "found", "enabled", "disabled", "disabledReason",
                "scope", "category", "mapId", "factionDefName", "centerX", "centerZ", "radius",
                "countsByDef", "entities", "entityId", "firstEntity", "readOnly",
                "anchorId", "holderSlot", "maxDepth", "maxMembers", "complete", "edges", "issues",
                "parentId", "childId", "present", "empty", "slotState", "ownerType", "sourceSlot", "targetSlot",
                "mode", "assembly", "query", "getterExecution", "getterExecutionPolicy", "formalProbeRequired",
                "typeCount", "memberCount", "safeReadableCount", "candidateCount", "readableCount",
                "typeTruncated", "memberTruncated", "entryTruncated", "members", "bindingStatus",
                "recommendedBinding", "topScore", "topCandidateCount", "topCandidates", "verification",
                "comparedCount", "changedCount", "changes", "recommendationStatus", "recommendedChange",
                "id", "label", "gizmoType", "selectionFingerprint", "ordinal", "reverseDesignator", "groupSize",
                "hotKeyDef", "requestedReverseDesignator", "requestedOrdinal", "supportsRightClick", "executed",
                "selectionChanged", "menuOpen", "menuId", "provider", "targetLabel", "optionCount", "index",
                "hasAction", "priority", "executedIndex", "executedLabel", "closed", "predicate", "pollCount",
                "elapsedMs", "lastObservation", "lastTicksGame", "tickProgressObserved", "absent",
                "pawnKindDefName", "spawned", "dead", "downed", "freshObservation",
                "captureId", "capturedFrame", "capturedAtUtc", "surfaceCount",
                "targetId", "surfaceId", "surfaceKind", "windowId", "windowType", "windowTitle", "valueText",
                "windowLayer", "kind", "source", "role", "stableText", "stableTextDerived",
                "stableTextAssociationAmbiguous", "stableTextSourceTargetId", "actionable", "isChecked",
                "clipCapable", "matchCount", "freshCapture", "freshResolved", "command", "selector",
                "rect", "screenRect", "scroll", "beforeCaptureId", "beforeTargetId", "beforeControl",
                "beforeWindow", "beforeIsChecked", "afterCaptureId", "afterTargetId", "afterControl",
                "afterWindow", "afterIsChecked", "bridgeChanged", "observedControlChanged",
                "focusVerifiedByRealControl", "requestedText", "expectedText", "observedText",
                "acceptedExactly", "requireExact", "pressEnter",
                "worldTargeting", "mapTargeting", "anyTargeting", "targeterStateReadable", "loadedMapCount", "loadedMaps",
                "owner", "sessionId", "afterOwner", "continuesTargeting", "afterSessionId", "actionEffectVerified",
                "worldObjectId", "tile", "tileId", "layerId", "beforeWorldTargeting", "afterWorldTargeting",
                "afterMapTargeting", "x", "z", "expectedAccepted",
                "reachable", "pathEndMode", "danger",
                "evidenceKind", "caseId", "name", "targetKind", "layout", "layoutPath",
                "screenshotPath", "evidencePath", "sizeBytes", "fileExists", "auxiliary",
                "bridgeSourceRemoved", "screenshotMetadata", "sequence", "cursorSequence", "entryCount", "afterSequence",
                "maxSequence", "limit", "bounded", "entries",
                "epoch", "ticksGame", "through", "matches", "count",
                "cursor", "baseline", "endpoint", "events", "samplingGap", "beforeBaselineKnown",
                "jobId", "event", "outcome",
                "playerWealth", "maps", "mapWealth", "forcedRecount", "fixtureId", "stacks", "targetDelta", "wealthDelta",
                "minWealth", "maxWealth", "factionId", "lordId", "lordJobType", "targetMapId", "phase",
                "preparedTick", "arrivalTick", "lastMapTick", "tick", "position", "health", "hostileToPlayer",
                "bodyDefName", "raceDefName", "gameTick", "hediffs", "beforeGameTick", "afterGameTick",
                "instances", "instancesTruncated", "instanceChanges", "single", "state",
                "abilityId", "singleOwned", "trackerPresent", "ownedCount", "temporaryCount", "issue",
                "gameId", "questId", "rootDef", "includesHistorical", "singleAdded", "singleRemoved", "singleChanged",
                "verdict", "sampleKind", "beforeGameId", "afterGameId", "beforePhase", "afterPhase",
                "saveOperationId", "loadOperationId", "comparisonBasis",
                "beforeMapId", "afterMapId", "beforeLordId", "afterLordId", "added", "removed", "addedCount", "removedCount",
                "addedIds", "removedIds", "retainedIds", "retainedCount",
                "part", "matchedEntries", "matchedCount", "missingDefNames", "excludedDefNames", "duplicateEntries",
                "uniqueBy", "minCount", "maxCount", "passed", "actual", "min", "max", "defNames", "matchedMemberCount", "removedStacks",
                "closestQuantity", "closestWealth", "closestTargetDelta"
            };

            for (int i = 0; i < fields.Length; i++) AddField(output, source, fields[i]);
            if (producer == "ReadReservations")
            {
                AddField(output, source, "success");
                AddField(output, source, "layer");
            }
            if (producer == "AssertReservation") AddField(output, source, "first");
            if (producer == "ReadQueuedIncidents")
            {
                AddField(output, source, "success");
                AddField(output, source, "target");
                AddField(output, source, "incidentDef");
                AddField(output, source, "execution");
            }
            AddObject(output, source, "start");
            AddObject(output, source, "target");
            AddObject(output, source, "end");
            AddObject(output, source, "before");
            AddObject(output, source, "bridge");
            AddObject(output, source, "receipt");
            AddObject(output, source, "finalSample");
            AddObject(output, source, "domain");
            AddObject(output, source, "targetDomain");
            AddObject(output, source, "after");
            return output;
        }

        private static void AddField(JsonObject target, JsonObject source, string name)
        {
            JsonValue value;
            if (source.TryGet(name, out value)) target.Add(name, value);
        }

        private static void AddObject(JsonObject target, JsonObject source, string name)
        {
            JsonValue value;
            if (source.TryGet(name, out value) && value.IsObject) target.Add(name, value);
        }
    }
}
