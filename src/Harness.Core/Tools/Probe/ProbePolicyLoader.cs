using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbePolicyLoader
    {
        private static readonly Dictionary<string, ProbePolicy> Cache =
            new Dictionary<string, ProbePolicy>(StringComparer.Ordinal);
        private static readonly object CacheLock = new object();

        private static string PolicyDirectory
        {
            get
            {
                string assemblyLocation = typeof(ProbePolicyLoader).Assembly.Location;
                string baseDir = string.IsNullOrEmpty(assemblyLocation)
                    ? AppDomain.CurrentDomain.BaseDirectory
                    : Path.GetDirectoryName(assemblyLocation);
                return Path.Combine(baseDir, "ProbePolicies");
            }
        }

        public static ProbePolicy Load(string policyId)
        {
            if (!ProbeLimits.IsValidPolicyId(policyId))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Policy id '" + (policyId ?? "<null>") + "' is not a valid policy identifier.");

            lock (CacheLock)
            {
                ProbePolicy cached;
                if (Cache.TryGetValue(policyId, out cached)) return cached;
                ProbePolicy policy = LoadUncached(policyId);
                Cache.Add(policyId, policy);
                return policy;
            }
        }

        private static ProbePolicy LoadUncached(string policyId)
        {
            string directory = PolicyDirectory;
            string filePath;
            try
            {
                filePath = Path.GetFullPath(Path.Combine(directory, policyId + ".xml"));
            }
            catch (Exception ex)
            {
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Policy id '" + policyId + "' produced an invalid path: " + ex.Message);
            }

            string resolvedDir = Path.GetFullPath(directory);
            string resolvedFileDir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(resolvedFileDir) ||
                !string.Equals(resolvedFileDir, resolvedDir, StringComparison.OrdinalIgnoreCase))
                throw new ProbeException(ProbeErrorCode.ProbePolicyNotFound,
                    "Policy '" + policyId + "' is not contained within the ProbePolicies directory.");
            if (!File.Exists(filePath))
                throw new ProbeException(ProbeErrorCode.ProbePolicyNotFound,
                    "Probe policy '" + policyId + "' was not found.");

            byte[] rawBytes = File.ReadAllBytes(filePath);
            string sha256 = ComputeSha256(rawBytes);

            XmlDocument document = new XmlDocument();
            document.XmlResolver = null;
            XmlReaderSettings settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true
            };

            try
            {
                using (MemoryStream stream = new MemoryStream(rawBytes, writable: false))
                using (XmlReader reader = XmlReader.Create(stream, settings))
                {
                    document.Load(reader);
                }
            }
            catch (XmlException ex)
            {
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' is malformed XML: " + ex.Message);
            }

            return ParsePolicy(policyId, sha256, document);
        }

        private static ProbePolicy ParsePolicy(string policyId, string sha256, XmlDocument document)
        {
            XmlElement root = document.DocumentElement;
            if (root == null || !string.Equals(root.Name, "ProbePolicy", StringComparison.Ordinal))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' must have a <ProbePolicy> root element.");

            ProbePolicy policy = new ProbePolicy { Id = policyId, Sha256 = sha256 };
            string version = root.GetAttribute("version");
            if (version != "1")
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    string.IsNullOrEmpty(version)
                        ? "Probe policy '" + policyId + "' is missing the required version attribute."
                        : "Probe policy '" + policyId + "' has unsupported version '" + version + "'; only version 1 is accepted.");
            policy.Version = version;

            string idAttr = root.GetAttribute("id");
            if (!string.Equals(idAttr, policyId, StringComparison.Ordinal))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' id attribute ('" + idAttr + "') does not match the requested policy id.");

            foreach (XmlAttribute attribute in root.Attributes)
            {
                if (attribute.Name != "version" && attribute.Name != "id")
                    throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                        "Probe policy '" + policyId + "' has unknown attribute '" + attribute.Name + "'.");
            }

            foreach (XmlNode child in root.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Text && string.IsNullOrWhiteSpace(child.Value)) continue;
                if (child.NodeType != XmlNodeType.Element)
                    throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                        "Probe policy '" + policyId + "' contains unsupported root content.");

                XmlElement element = (XmlElement)child;
                if (!string.Equals(element.Name, "Allow", StringComparison.Ordinal))
                    throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                        "Probe policy '" + policyId + "' has unknown element <" + element.Name + ">.");
                policy.Rules.Add(ParseRule(policyId, element));
            }

            CheckDuplicates(policyId, policy.Rules);
            return policy;
        }

        private static ProbePolicyRule ParseRule(string policyId, XmlElement element)
        {
            foreach (XmlNode child in element.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Text && string.IsNullOrWhiteSpace(child.Value)) continue;
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> must not contain child content.");
            }

            ProbePolicyRule rule = new ProbePolicyRule();
            foreach (XmlAttribute attribute in element.Attributes)
            {
                switch (attribute.Name)
                {
                    case "root": rule.Root = attribute.Value; break;
                    case "type": rule.Type = attribute.Value; break;
                    case "assembly": rule.Assembly = attribute.Value; break;
                    case "path": rule.Path = attribute.Value; break;
                    case "typeMatch": rule.TypeMatch = attribute.Value; break;
                    case "allowNonPublic": rule.AllowNonPublic = ParseBoolAttribute(attribute.Value); break;
                    case "allowCollection": rule.AllowCollection = ParseBoolAttribute(attribute.Value); break;
                    default:
                        throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                            "Probe policy '" + policyId + "' <Allow> has unknown attribute '" + attribute.Name + "'.");
                }
            }

            if (string.IsNullOrEmpty(rule.Root) || !ProbeRequest.IsKnownRoot(rule.Root))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> has an invalid or missing root.");
            if (!ProbeTypeGrammar.IsValidTypeFullName(rule.Type))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> has an invalid or unsupported type full name.");
            if (!ProbePathGrammar.IsValidPath(rule.Path))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> has an invalid path.");

            if (string.IsNullOrEmpty(rule.TypeMatch)) rule.TypeMatch = "exact";
            else if (rule.TypeMatch != "exact" && rule.TypeMatch != "assignable")
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> has invalid typeMatch '" + rule.TypeMatch + "'.");

            if (rule.AllowNonPublic && !string.Equals(rule.TypeMatch, "exact", StringComparison.Ordinal))
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> may use allowNonPublic=true only with typeMatch=exact.");

            if (string.IsNullOrEmpty(rule.Assembly)) rule.Assembly = null;
            else if (rule.Assembly.IndexOfAny(new[] { '\\', '/', ':', '*' }) >= 0)
                throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                    "Probe policy '" + policyId + "' <Allow> assembly must be a literal simple name without path or wildcard syntax.");

            return rule;
        }

        private static void CheckDuplicates(string policyId, List<ProbePolicyRule> rules)
        {
            Dictionary<string, ProbePolicyRule> seen = new Dictionary<string, ProbePolicyRule>(StringComparer.Ordinal);
            foreach (ProbePolicyRule rule in rules)
            {
                string key = rule.Root + "|" + rule.Type + "|" + (rule.Assembly ?? "") + "|" + rule.Path + "|" + rule.TypeMatch;
                ProbePolicyRule prior;
                if (seen.TryGetValue(key, out prior))
                {
                    string kind = prior.AllowNonPublic == rule.AllowNonPublic && prior.AllowCollection == rule.AllowCollection
                        ? "duplicate"
                        : "conflicting";
                    throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                        "Probe policy '" + policyId + "' has a " + kind + " Allow rule: " + key);
                }
                seen[key] = rule;
            }
        }

        private static bool ParseBoolAttribute(string raw)
        {
            if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)) return false;
            throw new ProbeException(ProbeErrorCode.ProbePolicyInvalid,
                "Boolean attribute must be 'true' or 'false' (got '" + (raw ?? "<null>") + "').");
        }

        private static string ComputeSha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
