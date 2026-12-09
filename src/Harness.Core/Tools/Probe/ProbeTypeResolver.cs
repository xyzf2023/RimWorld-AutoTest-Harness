using System;
using System.Reflection;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// Resolves a CLR Type by full name across the currently loaded assemblies.
    /// An optional assembly simple-name constraint narrows the search (a
    /// filesystem path is never accepted). Zero matches => TypeNotFound; more
    /// than one unambiguous match => AmbiguousMatch.
    /// </summary>
    internal static class ProbeTypeResolver
    {
        public static Type Resolve(string requestedType, string assembly)
        {
            if (string.IsNullOrEmpty(requestedType))
            {
                throw new ProbeException(
                    ProbeErrorCode.TypeNotFound,
                    "A type name is required to resolve this probe root.");
            }

            // Reject anything that looks like a filesystem path rather than a
            // managed type full name.
            if (requestedType.IndexOfAny(new[] { '\\', '/' }) >= 0 ||
                requestedType.IndexOf(':') >= 0)
            {
                throw new ProbeException(
                    ProbeErrorCode.TypeNotFound,
                    "Type '" + requestedType + "' is not a valid managed type full name.");
            }

            Type found = null;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!string.IsNullOrEmpty(assembly) &&
                    !string.Equals(asm.GetName().Name, assembly, StringComparison.Ordinal))
                {
                    continue;
                }

                Type candidate = asm.GetType(requestedType, throwOnError: false);
                if (candidate == null)
                {
                    continue;
                }

                if (found == null)
                {
                    found = candidate;
                }
                else if (found != candidate)
                {
                    throw new ProbeException(
                        ProbeErrorCode.AmbiguousMatch,
                        "Type '" + requestedType + "' resolved to multiple assemblies.");
                }
            }

            if (found == null)
            {
                throw new ProbeException(
                    ProbeErrorCode.TypeNotFound,
                    "Type '" + requestedType + "' was not found in the loaded assemblies.");
            }

            return found;
        }
    }
}
