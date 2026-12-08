using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class PluginCatalog
    {
        [DataMember(Name = "schemaVersion", IsRequired = true)] public int Version { get; set; }
        [DataMember(Name = "entries", IsRequired = true)] public List<PluginCatalogEntry> Entries { get; set; }

        private static readonly Regex Hex = new Regex("^[a-fA-F0-9]{64}$");
        private static readonly Regex Id = new Regex("^[a-z][a-z0-9.-]{0,63}$");

        public static PluginCatalog Read(string index, string signature, string certificate, string trustedFingerprint)
        {
            if (!Hex.IsMatch(trustedFingerprint ?? "")) throw new InvalidDataException("请输入受信任发布者证书的 SHA-256 指纹。");
            var bytes = ReadBounded(index, 1024 * 1024);
            var proof = ReadBounded(signature, 16384);
            using (var publisher = new X509Certificate2(ReadBounded(certificate, 16384)))
            using (var key = publisher.PublicKey.Key as RSACryptoServiceProvider)
            {
                if (!string.Equals(Hash(publisher.RawData), trustedFingerprint, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("发布者证书与固定指纹不一致。");
                if (key == null || key.KeySize < 2048 || !key.VerifyData(bytes, "SHA256", proof))
                    throw new InvalidDataException("插件索引签名无效，或发布者未使用 2048 位以上 RSA 公钥。");
            }
            PluginCatalog catalog;
            using (var input = new MemoryStream(bytes)) catalog = (PluginCatalog)Json.Read(typeof(PluginCatalog), input);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (catalog == null || catalog.Version != 1 || catalog.Entries == null || catalog.Entries.Count > 1000 ||
                catalog.Entries.Any(entry => entry == null || !Id.IsMatch(entry.Id ?? "") || !ids.Add(entry.Id) ||
                    string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 100 || entry.Name.Any(char.IsControl) ||
                    !Hex.IsMatch(entry.Sha256 ?? "") || !IsPackageUrl(entry.Url)))
                throw new InvalidDataException("插件索引 v1 含有无效条目。");
            return catalog;
        }

        public static DeviceDefinition LoadDevice(PluginCatalogEntry entry, string path)
        {
            if (entry == null || !Hex.IsMatch(entry.Sha256 ?? "") ||
                !string.Equals(Path.GetExtension(path), ".efdevice", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("索引只接受 .efdevice 数据包。");
            var bytes = ReadBounded(path, 1024 * 1024);
            if (!string.Equals(entry.Sha256, Hash(bytes), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("设备包 SHA-256 与签名索引不一致。");
            using (var input = new MemoryStream(bytes))
            {
                var device = (DeviceDefinition)Json.Read(typeof(DeviceDefinition), input);
                Devices.Validate(device);
                return device;
            }
        }

        private static bool IsPackageUrl(string text)
        {
            Uri uri;
            return Uri.TryCreate(text, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.UserInfo.Length == 0 && uri.AbsolutePath.EndsWith(".efdevice", StringComparison.OrdinalIgnoreCase);
        }

        private static byte[] ReadBounded(string path, int limit)
        {
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length <= 0 || stream.Length > limit) throw new InvalidDataException("文件为空或超出大小限制。");
                using (var reader = new BinaryReader(stream))
                    return reader.ReadBytes((int)stream.Length);
            }
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }
    }

    [DataContract]
    public sealed class PluginCatalogEntry
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "name", IsRequired = true)] public string Name { get; set; }
        [DataMember(Name = "url", IsRequired = true)] public string Url { get; set; }
        [DataMember(Name = "sha256", IsRequired = true)] public string Sha256 { get; set; }
    }
}
