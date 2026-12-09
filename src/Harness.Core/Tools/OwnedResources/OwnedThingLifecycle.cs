using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorldAutoTestHarness.Tools.Probe;
using Verse;

namespace RimWorldAutoTestHarness.Tools.OwnedResources
{
    /// <summary>
    /// Narrow M3-A2 recovery primitive for a Thing that the Controller has already
    /// recorded as Harness-owned. The tool caller cannot select a DestroyMode or
    /// arbitrary method: this always resolves by stable id, validates defName, and
    /// invokes Thing.Destroy(DestroyMode.Vanish), then verifies the same object is
    /// destroyed/unspawned and no longer resolves from the live map Thing listers.
    /// </summary>
    internal static class OwnedThingLifecycle
    {
        private const int MaxMessageLength = 2048;

        public static object Destroy(string thingId, string expectedDefName, string expectedGameId = null)
        {
            if (string.IsNullOrWhiteSpace(thingId))
                return Failure("InvalidRequest", "A non-empty stable thingId is required.", thingId, expectedDefName);
            if (string.IsNullOrWhiteSpace(expectedDefName))
                return Failure("InvalidRequest", "A non-empty expectedDefName is required.", thingId, expectedDefName);
            var game = Current.Game;
            string gameId = ScenarioIdentity.GameId(game);
            if (expectedGameId != null && (gameId == null || !string.Equals(gameId, expectedGameId, StringComparison.Ordinal)))
                return Failure("GameIdentityMismatch", "The current Game does not match the owned creation receipt.", thingId, expectedDefName);

            object thing;
            try
            {
                // Fresh resolve for every tool invocation. No Verse Thing instance is
                // cached across calls or across save/load boundaries.
                thing = ProbeRootResolver.ResolveThing(thingId);
            }
            catch (ProbeException ex)
            {
                return Failure(
                    "ResolveFailed",
                    ex.Code + ": " + ex.Message,
                    thingId,
                    expectedDefName);
            }

            try
            {
                string resolvedId = ProbeStableId.Read(thing);
                string resolvedDefName = ReadDefName(thing);
                bool spawnedBefore = ReadBool(thing, "Spawned");
                bool destroyedBefore = ReadBool(thing, "Destroyed");
                bool destroyable = ReadDefBool(thing, "destroyable");

                if (!string.Equals(resolvedId, thingId, StringComparison.Ordinal))
                {
                    return Failure(
                        "IdentityMismatch",
                        "Resolved Thing stable id does not match the requested thingId.",
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }
                if (!string.Equals(resolvedDefName, expectedDefName, StringComparison.Ordinal))
                {
                    return Failure(
                        "IdentityMismatch",
                        "Resolved Thing defName '" + resolvedDefName +
                        "' does not match expectedDefName '" + expectedDefName + "'.",
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }
                if (destroyedBefore)
                {
                    return Failure(
                        "InvalidState",
                        "Resolved Thing is already destroyed; removal cannot be proven from a fresh live-map resolve.",
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }
                if (!spawnedBefore)
                {
                    return Failure(
                        "InvalidState",
                        "Resolved Thing is not spawned; M3-A2 only removes live map resources created by SpawnThing.",
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }
                if (!destroyable)
                {
                    return Failure(
                        "NotDestroyable",
                        "Resolved ThingDef is not destroyable; refusing to call Thing.Destroy.",
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }

                Type destroyModeType = ProbeTypeResolver.Resolve("Verse.DestroyMode", null);
                object vanish = Enum.Parse(destroyModeType, "Vanish", ignoreCase: false);
                MethodInfo destroy = FindInstanceMethod(
                    thing.GetType(),
                    "Destroy",
                    new[] { destroyModeType });
                if (destroy == null)
                {
                    return Failure(
                        "DestroyMethodNotFound",
                        "Thing.Destroy(Verse.DestroyMode) was not found on runtime type '" +
                        thing.GetType().FullName + "'.",
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }

                try
                {
                    destroy.Invoke(thing, new[] { vanish });
                }
                catch (TargetInvocationException ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    return Failure(
                        "DestroyFailed",
                        "Thing.Destroy(Vanish) failed: " + inner.GetType().Name + " - " + inner.Message,
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }

                bool destroyedAfter = ReadBool(thing, "Destroyed");
                bool spawnedAfter = ReadBool(thing, "Spawned");
                bool resolvableAfter = true;
                string resolverFailure = null;
                try
                {
                    ProbeRootResolver.ResolveThing(thingId);
                }
                catch (ProbeException ex)
                {
                    if (ex.Code == ProbeErrorCode.ObjectNotFound)
                    {
                        resolvableAfter = false;
                    }
                    else
                    {
                        resolverFailure = ex.Code + ": " + ex.Message;
                    }
                }

                if (resolverFailure != null)
                {
                    return Failure(
                        "VerificationFailed",
                        "Post-destroy stable-id verification failed: " + resolverFailure,
                        thingId,
                        expectedDefName,
                        resolvedDefName);
                }

                if (expectedGameId != null && Current.Game != game)
                    return Failure("GameIdentityMismatch", "The current Game changed during removal.", thingId, expectedDefName, resolvedDefName);
                if (!destroyedAfter || spawnedAfter || resolvableAfter)
                {
                    return Failure(
                        "VerificationFailed",
                        "Thing.Destroy(Vanish) returned but removal verification failed " +
                        "(destroyed=" + destroyedAfter +
                        ", spawned=" + spawnedAfter +
                        ", resolvableAfter=" + resolvableAfter + ").",
                        thingId,
                        expectedDefName,
                        resolvedDefName,
                        destroyedAfter,
                        spawnedAfter,
                        resolvableAfter);
                }

                Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
                result["success"] = true;
                result["removed"] = true;
                result["thingId"] = thingId;
                result["expectedDefName"] = expectedDefName;
                result["resolvedDefName"] = resolvedDefName;
                if (gameId != null) result["gameId"] = gameId;
                result["destroyMode"] = "Vanish";
                result["spawnedBefore"] = spawnedBefore;
                result["destroyedBefore"] = destroyedBefore;
                result["destroyedAfter"] = destroyedAfter;
                result["spawnedAfter"] = spawnedAfter;
                result["resolvableAfter"] = resolvableAfter;
                result["verification"] = "Destroyed=true, Spawned=false, and fresh stable-id resolve returned ObjectNotFound.";
                return result;
            }
            catch (ProbeException ex)
            {
                return Failure(
                    "ReflectionReadFailed",
                    ex.Code + ": " + ex.Message,
                    thingId,
                    expectedDefName);
            }
            catch (Exception ex)
            {
                return Failure(
                    "UnexpectedError",
                    ex.GetType().Name + ": " + ex.Message,
                    thingId,
                    expectedDefName);
            }
        }

        private static string ReadDefName(object thing)
        {
            object def = ReadMember(thing, "def");
            object value = ReadMember(def, "defName");
            string text = value as string;
            if (string.IsNullOrEmpty(text))
                throw new InvalidOperationException("Resolved Thing has no readable def.defName.");
            return text;
        }

        private static bool ReadDefBool(object thing, string memberName)
        {
            object def = ReadMember(thing, "def");
            object value = ReadMember(def, memberName);
            if (!(value is bool))
                throw new InvalidOperationException(
                    "Resolved ThingDef member '" + memberName + "' is not a boolean.");
            return (bool)value;
        }

        private static bool ReadBool(object target, string memberName)
        {
            object value = ReadMember(target, memberName);
            if (!(value is bool))
                throw new InvalidOperationException(
                    "Runtime member '" + memberName + "' is not a boolean on type '" +
                    (target == null ? "<null>" : target.GetType().FullName) + "'.");
            return (bool)value;
        }

        private static object ReadMember(object target, string memberName)
        {
            if (target == null)
                throw new InvalidOperationException("Cannot read member '" + memberName + "' from null.");

            for (Type current = target.GetType(); current != null; current = current.BaseType)
            {
                PropertyInfo property = current.GetProperty(
                    memberName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                    return property.GetValue(target, null);

                FieldInfo field = current.GetField(
                    memberName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null)
                    return field.GetValue(target);
            }

            throw new InvalidOperationException(
                "Runtime member '" + memberName + "' was not found on type '" + target.GetType().FullName + "'.");
        }

        private static MethodInfo FindInstanceMethod(Type runtimeType, string name, Type[] parameterTypes)
        {
            for (Type current = runtimeType; current != null; current = current.BaseType)
            {
                MethodInfo method = current.GetMethod(
                    name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                    null,
                    parameterTypes,
                    null);
                if (method != null && !method.IsStatic)
                    return method;
            }
            return null;
        }

        private static Dictionary<string, object> Failure(
            string code,
            string message,
            string thingId,
            string expectedDefName,
            string resolvedDefName = null,
            bool? destroyedAfter = null,
            bool? spawnedAfter = null,
            bool? resolvableAfter = null)
        {
            Dictionary<string, object> error = new Dictionary<string, object>(StringComparer.Ordinal);
            error["code"] = code;
            error["message"] = Bound(message);

            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            result["success"] = false;
            result["removed"] = false;
            result["thingId"] = Bound(thingId);
            result["expectedDefName"] = Bound(expectedDefName);
            if (!string.IsNullOrEmpty(resolvedDefName)) result["resolvedDefName"] = Bound(resolvedDefName);
            if (destroyedAfter.HasValue) result["destroyedAfter"] = destroyedAfter.Value;
            if (spawnedAfter.HasValue) result["spawnedAfter"] = spawnedAfter.Value;
            if (resolvableAfter.HasValue) result["resolvableAfter"] = resolvableAfter.Value;
            result["error"] = error;
            return result;
        }

        private static string Bound(string value)
        {
            if (value == null) return null;
            return value.Length <= MaxMessageLength ? value : value.Substring(0, MaxMessageLength);
        }
    }
}
