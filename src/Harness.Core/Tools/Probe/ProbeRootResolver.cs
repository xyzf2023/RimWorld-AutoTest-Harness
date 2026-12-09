using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbeRootResolver
    {
        public static object ResolvePawn(string objectId)
        {
            if (string.IsNullOrEmpty(objectId))
                throw new ProbeException(ProbeErrorCode.ObjectNotFound, "A pawn probe requires a non-empty objectId.");
            return ResolveByStableId(CollectPawns(), objectId, "pawn");
        }

        public static object ResolveThing(string objectId)
        {
            if (string.IsNullOrEmpty(objectId))
                throw new ProbeException(ProbeErrorCode.ObjectNotFound, "A thing probe requires a non-empty objectId.");
            return ResolveByStableId(CollectThings(), objectId, "thing");
        }

        public static object ResolveComp(string thingId, Type compType)
        {
            if (compType == null)
                throw new ProbeException(ProbeErrorCode.TypeNotFound, "A comp probe requires a type.");
            if (!IsAssignableTo(compType, ProbeWellKnown.VerseThingComp))
                throw new ProbeException(ProbeErrorCode.TypeNotFound,
                    "Type '" + compType.FullName + "' is not a Verse.ThingComp.");

            object thing = ResolveThing(thingId);
            if (!IsAssignableTo(thing.GetType(), ProbeWellKnown.VerseThingWithComps))
                throw new ProbeException(ProbeErrorCode.ComponentNotFound,
                    "Thing '" + thingId + "' is not a ThingWithComps; cannot resolve a comp.");

            object allComps = GetInstanceMember(thing, ProbeWellKnown.MemberAllComps);
            object match = null;
            foreach (object comp in AsObjectEnumerable(allComps))
            {
                if (comp == null || comp.GetType() != compType) continue;
                if (match != null)
                    throw new ProbeException(ProbeErrorCode.AmbiguousMatch,
                        "Multiple comps of type '" + compType.FullName + "' exist on thing '" + thingId + "'.");
                match = comp;
            }

            if (match == null)
                throw new ProbeException(ProbeErrorCode.ComponentNotFound,
                    "No comp of exact type '" + compType.FullName + "' was found on thing '" + thingId + "'.");
            return match;
        }

        public static object ResolveGameComponent(Type type)
        {
            if (type == null)
                throw new ProbeException(ProbeErrorCode.TypeNotFound, "A game_component probe requires a type.");
            if (!IsAssignableTo(type, ProbeWellKnown.VerseGameComponent))
                throw new ProbeException(ProbeErrorCode.TypeNotFound,
                    "Type '" + type.FullName + "' is not a Verse.GameComponent.");

            Type currentType = ProbeTypeResolver.Resolve(ProbeWellKnown.VerseCurrent, null);
            object game = GetStaticMember(currentType, ProbeWellKnown.MemberGame);
            if (game == null)
                throw new ProbeException(ProbeErrorCode.ProbeRootNotFound,
                    "Current.Game is not available; no game is loaded.");

            MethodInfo getComponent = game.GetType().GetMethod(
                ProbeWellKnown.MemberGetComponent,
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(Type) },
                null);
            if (getComponent == null)
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "Game.GetComponent(Type) was not found.");

            object component;
            try
            {
                component = getComponent.Invoke(game, new object[] { type });
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "Game.GetComponent(Type) failed: " + inner.GetType().Name + " - " + inner.Message);
            }
            if (component == null)
                throw new ProbeException(ProbeErrorCode.ComponentNotFound,
                    "Game has no component of type '" + type.FullName + "'.");
            return component;
        }

        public static object ResolveWorldComponent(Type type)
        {
            if (type == null || !IsAssignableTo(type, "RimWorld.Planet.WorldComponent"))
                throw new ProbeException(ProbeErrorCode.TypeNotFound, "A world_component probe requires a WorldComponent type.");
            Type current = ProbeTypeResolver.Resolve(ProbeWellKnown.VerseCurrent, null);
            object world = GetInstanceMember(GetStaticMember(current, ProbeWellKnown.MemberGame), "World");
            if (world == null)
                throw new ProbeException(ProbeErrorCode.ProbeRootNotFound, "The current world is unavailable.");

            object match = null;
            foreach (object component in AsObjectEnumerable(GetInstanceMember(world, "components")))
            {
                if (component == null || component.GetType() != type) continue;
                if (match != null)
                    throw new ProbeException(ProbeErrorCode.AmbiguousMatch, "Multiple world components have type '" + type.FullName + "'.");
                match = component;
            }
            return match ?? throw new ProbeException(ProbeErrorCode.ComponentNotFound,
                "The current world has no component of exact type '" + type.FullName + "'.");
        }

        private static object ResolveByStableId(IEnumerable<object> candidates, string objectId, string kind)
        {
            object match = null;
            foreach (object candidate in candidates)
            {
                if (candidate == null) continue;
                string id = ProbeStableId.Read(candidate);
                if (!string.Equals(id, objectId, StringComparison.Ordinal)) continue;
                if (match != null)
                    throw new ProbeException(ProbeErrorCode.AmbiguousMatch,
                        "Multiple " + kind + " objects share objectId '" + objectId + "'.");
                match = candidate;
            }

            if (match == null)
                throw new ProbeException(ProbeErrorCode.ObjectNotFound,
                    "No " + kind + " with objectId '" + objectId + "' was found.");
            return match;
        }

        private static IEnumerable<object> CollectPawns()
        {
            foreach (object map in EachMap())
            {
                object mapPawns = GetInstanceMember(map, ProbeWellKnown.MemberMapPawns);
                object allPawnsSpawned = GetInstanceMember(mapPawns, ProbeWellKnown.MemberAllPawnsSpawned);
                foreach (object pawn in AsObjectEnumerable(allPawnsSpawned)) yield return pawn;
            }
        }

        private static IEnumerable<object> CollectThings()
        {
            foreach (object map in EachMap())
            {
                object lister = GetInstanceMember(map, ProbeWellKnown.MemberListerThings);
                object allThings = GetInstanceMember(lister, ProbeWellKnown.MemberAllThings);
                foreach (object thing in AsObjectEnumerable(allThings)) yield return thing;
            }
        }

        private static IEnumerable<object> EachMap()
        {
            Type findType = ProbeTypeResolver.Resolve(ProbeWellKnown.VerseFind, null);
            object maps = GetStaticMember(findType, ProbeWellKnown.MemberMaps);
            foreach (object map in AsObjectEnumerable(maps)) yield return map;
        }

        private static IEnumerable<object> AsObjectEnumerable(object value)
        {
            if (value == null || value is string) yield break;
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable == null) yield break;
            foreach (object item in enumerable) yield return item;
        }

        private static object GetInstanceMember(object target, string name)
        {
            if (target == null) return null;
            for (Type current = target.GetType(); current != null; current = current.BaseType)
            {
                PropertyInfo property = current.GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                    return property.GetValue(target, null);
                FieldInfo field = current.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(target);
            }
            return null;
        }

        private static object GetStaticMember(Type type, string name)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                PropertyInfo property = current.GetProperty(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (property != null && property.CanRead && property.GetIndexParameters().Length == 0)
                    return property.GetValue(null, null);
                FieldInfo field = current.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(null);
            }
            return null;
        }

        private static bool IsAssignableTo(Type type, string baseFullName)
        {
            Type baseType = ProbeTypeResolver.Resolve(baseFullName, null);
            return baseType.IsAssignableFrom(type);
        }
    }
}
