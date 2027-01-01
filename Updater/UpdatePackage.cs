using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

// Shared by the in-game downloader and the independent post-exit installer.
namespace DuckovCoop.Update
{
    internal static class UpdatePackage
    {
        internal const int MaxBytes = 100000000;
        private const string Root = "DuckovCoopUnofficial/";
        private const string LegacyRoot = "联机Mod1/";
        private static readonly string[] Files =
        {
            "EscapeFromDuckovCoopMod.dll", "EscapeFromDuckovModApi.dll", "info.ini",
            "LICENSE.txt", "LICENSE_RESTRICTIONS.txt", "Assets/bg.png",
            "Assets/Difficulty_1.png", "Assets/Difficulty_2.png", "Assets/Difficulty_3.png",
            "Assets/Difficulty_4.png", "Assets/Difficulty_5.png",
            "Assets/NewYear1.png", "Assets/NewYear2.png", "Assets/NewYear3.png",
            "Assets/Rescue/Flatline.wav", "Assets/Rescue/Recovery.wav",
            "Localization/de-DE.json", "Localization/en-US.json", "Localization/ja-JP.json",
            "Localization/ko-KR.json", "Localization/pt-BR.json", "Localization/ru-RU.json",
            "Localization/zh-CN.json"
        };

        internal static void Verify(string zipPath, string sha256, string version)
            => ReadPackage(zipPath, sha256, version, null);

        internal static void Extract(string zipPath, string sha256, string version, string destination)
        {
            if (Directory.EnumerateFileSystemEntries(destination).Any() ||
                (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Expected a fresh staging directory.");
            ReadPackage(zipPath, sha256, version, destination);
        }

        private static void ReadPackage(string zipPath, string sha256, string version, string destination)
        {
            using var file = File.OpenRead(zipPath);
            using var hash = SHA256.Create();
            if (file.Length > MaxBytes || !string.Equals(
                BitConverter.ToString(hash.ComputeHash(file)).Replace("-", ""), sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package SHA-256 mismatch.");
            file.Position = 0;
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, false, Encoding.UTF8);
            // Accept either generation of release ZIP, never a mixture. The install
            // target remains the active mod's own folder regardless of the ZIP root.
            var root = archive.GetEntry(Root + "info.ini") != null ? Root : LegacyRoot;
            var required = new HashSet<string>(Files, StringComparer.Ordinal);
            var optional = new HashSet<string>(StringComparer.Ordinal)
            {
                "README.txt", root, root + "Assets/", root + "Assets/Rescue/", root + "Localization/"
            };
            var remaining = 128L * 1024 * 1024;
            if (archive.Entries.Count > required.Count + optional.Count)
                throw new InvalidDataException("Too many ZIP entries.");

            foreach (var entry in archive.Entries)
            {
                if (optional.Remove(entry.FullName)) continue;
                if (!entry.FullName.StartsWith(root, StringComparison.Ordinal) ||
                    !required.Remove(entry.FullName.Substring(root.Length)) ||
                    entry.Length <= 0 || (remaining -= entry.Length) < 0)
                    throw new InvalidDataException("Unexpected or oversized ZIP entry.");
            }
            if (required.Count != 0) throw new InvalidDataException("Incomplete update package.");

            var info = archive.GetEntry(root + "info.ini");
            if (info.Length > 65536) throw new InvalidDataException("Oversized mod metadata.");
            using (var data = new MemoryStream())
            {
                CopyEntry(info, data);
                var lines = Encoding.UTF8.GetString(data.ToArray()).TrimStart('\uFEFF').Split('\n').Select(x => x.Trim()).ToArray();
                if (!lines.Contains("name = EscapeFromDuckovCoopMod") ||
                    !lines.Any(x => x.StartsWith("displayName = EscapeFromDuckovCoopMod Unofficial-v" + version + " ", StringComparison.Ordinal)))
                    throw new InvalidDataException("Wrong mod or release version.");
            }

            if (destination == null) return;
            // Derive the output paths exclusively from our own package manifest.
            foreach (var name in Files)
            {
                var path = Path.Combine(destination, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                CopyEntry(archive.GetEntry(root + name), output);
            }
        }

        private static void CopyEntry(ZipArchiveEntry entry, Stream output)
        {
            using var input = entry.Open();
            var buffer = new byte[65536];
            long left = entry.Length;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if ((left -= read) < 0) throw new InvalidDataException("Invalid expanded size.");
                output.Write(buffer, 0, read);
            }
            if (left != 0) throw new InvalidDataException("Truncated ZIP entry.");
        }
    }
}
