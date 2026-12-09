using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbeResult
    {
        public static Dictionary<string, object> Success(
            ProbeRequest request,
            string resolvedType,
            string policyVersion,
            string policySha256,
            string valueKind,
            string valueType,
            object value,
            bool truncated,
            int? returnedCount,
            int? totalCount)
        {
            Dictionary<string, object> envelope = new Dictionary<string, object>(StringComparer.Ordinal);
            envelope["success"] = true;
            envelope["root"] = request.Root;
            envelope["objectId"] = request.ObjectId;
            envelope["requestedType"] = request.Type;
            envelope["resolvedType"] = resolvedType;
            envelope["path"] = request.Path;
            envelope["policyId"] = request.Policy;
            envelope["policyVersion"] = policyVersion;
            envelope["policySha256"] = policySha256;
            envelope["valueKind"] = valueKind;
            envelope["valueType"] = valueType;
            envelope["value"] = value;
            envelope["truncated"] = truncated;

            if (valueKind == "collection" || returnedCount.HasValue)
            {
                envelope["returnedCount"] = returnedCount;
            }
            if (valueKind == "collection" || totalCount.HasValue)
            {
                envelope["totalCount"] = totalCount;
            }
            return envelope;
        }
    }
}
