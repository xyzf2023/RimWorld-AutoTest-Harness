using System;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal sealed class ProbePolicyRule
    {
        public string Root;
        public string Type;
        public string Assembly;
        public string Path;
        public string TypeMatch = "exact";
        public bool AllowNonPublic;
        public bool AllowCollection;

        private Type resolvedType;
        private readonly object resolvedTypeLock = new object();

        public bool IsAssignableMatch
        {
            get { return string.Equals(TypeMatch, "assignable", StringComparison.Ordinal); }
        }

        /// <summary>
        /// Resolve the policy-declared CLR type, honoring the optional assembly
        /// simple-name constraint. Successful metadata is cached; resolution
        /// failures are deliberately not cached and preserve their exact
        /// ProbeException code (TypeNotFound or AmbiguousMatch).
        /// </summary>
        public Type ResolveType()
        {
            lock (resolvedTypeLock)
            {
                if (resolvedType != null)
                {
                    return resolvedType;
                }
            }

            Type resolved = ProbeTypeResolver.Resolve(Type, Assembly);
            lock (resolvedTypeLock)
            {
                if (resolvedType == null)
                {
                    resolvedType = resolved;
                }

                return resolvedType;
            }
        }
    }
}
