using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace RimWorldAutoTestHarness.Tools.DeveloperActions
{
    internal sealed class DeveloperActionPolicy
    {
        public string Id;
        public string Version;
        public string Sha256;
        public readonly HashSet<string> AllowedPaths = new HashSet<string>(StringComparer.Ordinal);

        public bool Allows(string path)
        {
            return !string.IsNullOrEmpty(path) && AllowedPaths.Contains(path);
        }
    }

    internal static class DeveloperActionPolicyLoader
    {
        private static readonly Dictionary<string, DeveloperActionPolicy> Cache =
            new Dictionary<string, DeveloperActionPolicy>(StringComparer.Ordinal);
        private static readonly object CacheLock = new object();

        private static string PolicyDirectory
        {
            get
            {
                string assemblyLocation = typeof(DeveloperActionPolicyLoader).Assembly.Location;
                string baseDir = string.IsNullOrEmpty(assemblyLocation)
                    ? AppDomain.CurrentDomain.BaseDirectory
                    : Path.GetDirectoryName(assemblyLocation);
                return Path.Combine(baseDir, "DeveloperActionPolicies");
            }
        }

        public static DeveloperActionPolicy Load(string policyId)
        {
            ValidatePolicyId(policyId);
            lock (CacheLock)
            {
                DeveloperActionPolicy cached;
                if (Cache.TryGetValue(policyId, out cached)) return cached;
                DeveloperActionPolicy loaded = LoadUncached(policyId);
                Cache.Add(policyId, loaded);
                return loaded;
            }
        }

        private static DeveloperActionPolicy LoadUncached(string policyId)
        {
            string directory = Path.GetFullPath(PolicyDirectory);
            string filePath = Path.GetFullPath(Path.Combine(directory, policyId + ".xml"));
            string fileDirectory = Path.GetDirectoryName(filePath);
            if (!string.Equals(fileDirectory, directory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Developer action policy escaped its policy directory.");
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Developer action policy '" + policyId + "' was not found.", filePath);

            byte[] rawBytes = File.ReadAllBytes(filePath);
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

            using (MemoryStream stream = new MemoryStream(rawBytes, writable: false))
            using (XmlReader reader = XmlReader.Create(stream, settings))
            {
                document.Load(reader);
            }

            XmlElement root = document.DocumentElement;
            if (root == null || root.Name != "DeveloperActionPolicy")
                throw new InvalidOperationException("Developer action policy '" + policyId + "' must use <DeveloperActionPolicy> as its root.");
            if (root.GetAttribute("version") != "1")
                throw new InvalidOperationException("Developer action policy '" + policyId + "' must declare version=\"1\".");
            if (!string.Equals(root.GetAttribute("id"), policyId, StringComparison.Ordinal))
                throw new InvalidOperationException("Developer action policy id does not match the requested policy id.");

            foreach (XmlAttribute attribute in root.Attributes)
            {
                if (attribute.Name != "id" && attribute.Name != "version")
                    throw new InvalidOperationException("Unknown DeveloperActionPolicy attribute '" + attribute.Name + "'.");
            }

            DeveloperActionPolicy policy = new DeveloperActionPolicy
            {
                Id = policyId,
                Version = "1",
                Sha256 = ComputeSha256(rawBytes)
            };

            foreach (XmlNode child in root.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Text && string.IsNullOrWhiteSpace(child.Value)) continue;
                if (child.NodeType != XmlNodeType.Element || child.Name != "Allow")
                    throw new InvalidOperationException("Developer action policy '" + policyId + "' may only contain <Allow> elements.");

                XmlElement allow = (XmlElement)child;
                foreach (XmlNode nested in allow.ChildNodes)
                {
                    if (nested.NodeType == XmlNodeType.Text && string.IsNullOrWhiteSpace(nested.Value)) continue;
                    throw new InvalidOperationException("Developer action policy <Allow> must not contain child content.");
                }
                foreach (XmlAttribute attribute in allow.Attributes)
                {
                    if (attribute.Name != "path")
                        throw new InvalidOperationException("Unknown DeveloperActionPolicy <Allow> attribute '" + attribute.Name + "'.");
                }

                string path = allow.GetAttribute("path");
                if (string.IsNullOrWhiteSpace(path) || path.Length > 512)
                    throw new InvalidOperationException("Developer action policy contains an invalid exact path.");
                if (!policy.AllowedPaths.Add(path))
                    throw new InvalidOperationException("Developer action policy contains duplicate path '" + path + "'.");
            }

            return policy;
        }

        private static void ValidatePolicyId(string policyId)
        {
            if (string.IsNullOrWhiteSpace(policyId) || policyId.Length > 80)
                throw new ArgumentException("Developer action policy id is missing or too long.", "policyId");
            for (int i = 0; i < policyId.Length; i++)
            {
                char c = policyId[i];
                bool valid = char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.';
                if (!valid)
                    throw new ArgumentException("Developer action policy id contains unsupported characters.", "policyId");
            }
        }

        private static string ComputeSha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                StringBuilder builder = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) builder.Append(hash[i].ToString("x2"));
                return builder.ToString();
            }
        }
    }
}
