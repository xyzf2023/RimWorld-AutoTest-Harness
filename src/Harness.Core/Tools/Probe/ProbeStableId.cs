using System;
using System.Reflection;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// Controlled Harness infrastructure accessor for RimWorld stable Pawn/Thing
    /// identity. This fixed zero-argument method is not reachable through a user
    /// probe path.
    /// </summary>
    internal static class ProbeStableId
    {
        public static string Read(object target)
        {
            if (target == null)
            {
                return null;
            }

            for (Type current = target.GetType(); current != null; current = current.BaseType)
            {
                MethodInfo method = current.GetMethod(
                    ProbeWellKnown.MemberGetUniqueLoadID,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                    null,
                    Type.EmptyTypes,
                    null);
                if (method == null || method.IsStatic)
                {
                    continue;
                }

                try
                {
                    object result = method.Invoke(target, null);
                    string id = result as string;
                    if (id == null)
                    {
                        throw new ProbeException(
                            ProbeErrorCode.ProbeReadFailed,
                            "GetUniqueLoadID() returned a non-string value for type '" + target.GetType().FullName + "'.");
                    }

                    return id;
                }
                catch (TargetInvocationException ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    throw new ProbeException(
                        ProbeErrorCode.ProbeReadFailed,
                        "GetUniqueLoadID() failed for type '" + target.GetType().FullName + "': " +
                        inner.GetType().Name + " - " + inner.Message);
                }
            }

            throw new ProbeException(
                ProbeErrorCode.ProbeReadFailed,
                "GetUniqueLoadID() was not found on type '" + target.GetType().FullName + "'.");
        }
    }
}
