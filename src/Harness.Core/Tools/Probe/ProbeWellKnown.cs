using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbeWellKnown
    {
        public const string VersePawn = "Verse.Pawn";
        public const string VerseThing = "Verse.Thing";
        public const string VerseThingWithComps = "Verse.ThingWithComps";
        public const string VerseThingComp = "Verse.ThingComp";
        public const string VerseGameComponent = "Verse.GameComponent";
        public const string VerseFind = "Verse.Find";
        public const string VerseCurrent = "Verse.Current";
        public const string VerseDef = "Verse.Def";
        public const string VerseIntVec3 = "Verse.IntVec3";

        public const string MemberMaps = "Maps";
        public const string MemberMapPawns = "mapPawns";
        public const string MemberAllPawnsSpawned = "AllPawnsSpawned";
        public const string MemberListerThings = "listerThings";
        public const string MemberAllThings = "AllThings";
        public const string MemberAllComps = "AllComps";
        public const string MemberGetUniqueLoadID = "GetUniqueLoadID";
        public const string MemberGame = "Game";
        public const string MemberGetComponent = "GetComponent";
        public const string MemberDefName = "defName";
        public const string MemberX = "x";
        public const string MemberY = "y";
        public const string MemberZ = "z";

        private static readonly Dictionary<string, Type> BaseTypeCache =
            new Dictionary<string, Type>(StringComparer.Ordinal);
        private static readonly object BaseTypeCacheLock = new object();

        public static bool IsDefType(Type type) { return IsAssignableTo(type, VerseDef); }
        public static bool IsPawnType(Type type) { return IsAssignableTo(type, VersePawn); }
        public static bool IsThingType(Type type) { return IsAssignableTo(type, VerseThing); }
        public static bool IsIntVec3Type(Type type)
        {
            return type != null && type.FullName == VerseIntVec3;
        }

        private static bool IsAssignableTo(Type type, string baseFullName)
        {
            if (type == null) return false;
            if (string.Equals(type.FullName, baseFullName, StringComparison.Ordinal)) return true;
            Type baseType = TryGetBaseType(baseFullName);
            return baseType != null && baseType.IsAssignableFrom(type);
        }

        private static Type TryGetBaseType(string baseFullName)
        {
            lock (BaseTypeCacheLock)
            {
                Type cached;
                if (BaseTypeCache.TryGetValue(baseFullName, out cached)) return cached;
            }

            try
            {
                Type resolved = ProbeTypeResolver.Resolve(baseFullName, null);
                lock (BaseTypeCacheLock)
                {
                    BaseTypeCache[baseFullName] = resolved;
                }
                return resolved;
            }
            catch (ProbeException)
            {
                return null;
            }
        }
    }
}
