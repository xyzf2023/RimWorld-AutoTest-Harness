using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorldAutoTestHarness.Tools.Probe;

namespace RimWorldAutoTestHarness.Tools.OwnedResources
{
    /// <summary>
    /// Narrow setup primitive for a live Thing created by Harness SpawnThing.
    /// It can only assign Faction.OfPlayer and only after stable-id/def/state guards.
    /// No arbitrary faction or method name is accepted from the caller.
    /// </summary>
    internal static class OwnedThingFixture
    {
        public static object SetPlayerFaction(string thingId, string expectedDefName)
        {
            if (string.IsNullOrWhiteSpace(thingId))
                return Failure("InvalidRequest", "A non-empty stable thingId is required.", thingId, expectedDefName);
            if (string.IsNullOrWhiteSpace(expectedDefName))
                return Failure("InvalidRequest", "A non-empty expectedDefName is required.", thingId, expectedDefName);

            object thing;
            try
            {
                thing = ProbeRootResolver.ResolveThing(thingId);
            }
            catch (ProbeException ex)
            {
                return Failure("ResolveFailed", ex.Code + ": " + ex.Message, thingId, expectedDefName);
            }

            try
            {
                string resolvedId = ProbeStableId.Read(thing);
                string resolvedDefName = ReadString(ReadMember(ReadMember(thing, "def"), "defName"), "defName");
                bool spawned = ReadBool(thing, "Spawned");
                bool destroyed = ReadBool(thing, "Destroyed");
                bool canHaveFaction = ReadBool(ReadMember(thing, "def"), "CanHaveFaction");

                if (!string.Equals(resolvedId, thingId, StringComparison.Ordinal) ||
                    !string.Equals(resolvedDefName, expectedDefName, StringComparison.Ordinal))
                {
                    return Failure("IdentityMismatch", "Stable id or defName did not match the SpawnThing-owned identity guard.", thingId, expectedDefName, resolvedDefName);
                }
                if (!spawned || destroyed)
                    return Failure("InvalidState", "Owned Thing must be spawned and not destroyed before fixture faction setup.", thingId, expectedDefName, resolvedDefName);
                if (!canHaveFaction)
                    return Failure("FactionUnsupported", "Resolved ThingDef cannot have a faction.", thingId, expectedDefName, resolvedDefName);

                Type factionType = ProbeTypeResolver.Resolve("RimWorld.Faction", null);
                object playerFaction = ReadStaticMember(factionType, "OfPlayer");
                if (playerFaction == null)
                    return Failure("PlayerFactionUnavailable", "RimWorld.Faction.OfPlayer is null.", thingId, expectedDefName, resolvedDefName);

                object beforeFaction = ReadMember(thing, "Faction");
                bool changed = !object.ReferenceEquals(beforeFaction, playerFaction);
                if (changed)
                {
                    Type pawnType = ProbeTypeResolver.Resolve("Verse.Pawn", null);
                    MethodInfo setFaction = FindSetFaction(thing.GetType(), factionType, pawnType);
                    if (setFaction == null)
                        return Failure("SetFactionMethodNotFound", "Thing.SetFaction(Faction, Pawn) was not found on the runtime type.", thingId, expectedDefName, resolvedDefName);

                    object[] args = setFaction.GetParameters().Length == 1
                        ? new[] { playerFaction }
                        : new[] { playerFaction, null };
                    try
                    {
                        setFaction.Invoke(thing, args);
                    }
                    catch (TargetInvocationException ex)
                    {
                        Exception inner = ex.InnerException ?? ex;
                        return Failure("SetFactionFailed", inner.GetType().Name + ": " + inner.Message, thingId, expectedDefName, resolvedDefName);
                    }
                }

                object afterFaction = ReadMember(thing, "Faction");
                if (!object.ReferenceEquals(afterFaction, playerFaction))
                    return Failure("VerificationFailed", "Thing.SetFaction returned but Faction is not Faction.OfPlayer.", thingId, expectedDefName, resolvedDefName);

                string factionDefName = ReadFactionDefName(afterFaction);
                Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
                result["success"] = true;
                result["thingId"] = thingId;
                result["expectedDefName"] = expectedDefName;
                result["resolvedDefName"] = resolvedDefName;
                result["playerFaction"] = true;
                result["factionDefName"] = factionDefName;
                result["changed"] = changed;
                result["spawned"] = spawned;
                result["destroyed"] = destroyed;
                result["verification"] = "Fresh stable-id identity matched and Thing.Faction == RimWorld.Faction.OfPlayer.";
                return result;
            }
            catch (Exception ex)
            {
                return Failure("UnexpectedError", ex.GetType().Name + ": " + ex.Message, thingId, expectedDefName);
            }
        }

        private static MethodInfo FindSetFaction(Type runtimeType, Type factionType, Type pawnType)
        {
            for (Type current = runtimeType; current != null; current = current.BaseType)
            {
                MethodInfo one = current.GetMethod("SetFaction", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                    null, new[] { factionType }, null);
                if (one != null) return one;
                MethodInfo two = current.GetMethod("SetFaction", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                    null, new[] { factionType, pawnType }, null);
                if (two != null) return two;
            }
            return null;
        }

        private static string ReadFactionDefName(object faction)
        {
            object def = ReadMember(faction, "def");
            return ReadString(ReadMember(def, "defName"), "faction.def.defName");
        }

        private static object ReadStaticMember(Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (property != null && property.CanRead) return property.GetValue(null, null);
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (field != null) return field.GetValue(null);
            throw new InvalidOperationException("Static member '" + type.FullName + "." + name + "' was not found.");
        }

        private static object ReadMember(object target, string name)
        {
            if (target == null) throw new InvalidOperationException("Cannot read '" + name + "' from null.");
            for (Type current = target.GetType(); current != null; current = current.BaseType)
            {
                PropertyInfo property = current.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0) return property.GetValue(target, null);
                FieldInfo field = current.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(target);
            }
            throw new InvalidOperationException("Member '" + name + "' was not found on '" + target.GetType().FullName + "'.");
        }

        private static bool ReadBool(object target, string name)
        {
            object value = ReadMember(target, name);
            if (!(value is bool)) throw new InvalidOperationException("Member '" + name + "' is not Boolean.");
            return (bool)value;
        }

        private static string ReadString(object value, string name)
        {
            string text = value as string;
            if (string.IsNullOrEmpty(text)) throw new InvalidOperationException("Member '" + name + "' is not a non-empty string.");
            return text;
        }

        private static object Failure(string code, string message, string thingId, string expectedDefName, string resolvedDefName = null)
        {
            Dictionary<string, object> error = new Dictionary<string, object>(StringComparer.Ordinal);
            error["code"] = code;
            error["message"] = message;
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            result["success"] = false;
            result["thingId"] = thingId;
            result["expectedDefName"] = expectedDefName;
            if (!string.IsNullOrEmpty(resolvedDefName)) result["resolvedDefName"] = resolvedDefName;
            result["error"] = error;
            return result;
        }
    }
}
