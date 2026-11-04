using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetPack.Common;
using Newtonsoft.Json;

namespace AssetPack.Editor
{
    /// <summary>
    /// A pack's build inputs, read from the optional Build.json in its source folder. The runtime never reads it
    /// and it never ships.
    /// </summary>
    public sealed class AssetPackBuildSettings
    {
        /// <summary>A folder whose assets the bundle names: its own files, or with <see cref="Recursive"/> its whole subtree.</summary>
        public readonly struct NamedFolder
        {
            /// <summary>Pack-relative, with '/' separators; "." is the pack root.</summary>
            public string Path { get; }
            public bool Recursive { get; }

            public NamedFolder(string path, bool recursive)
            {
                Path = path;
                Recursive = recursive;
            }

            public override string ToString() => Recursive ? Path + RecursiveSuffix : Path;
        }

        private const string Root = ".";
        private const string RecursiveSuffix = "/**";
        private static readonly char[] GlobCharacters = { '*', '?', '[', ']', '{', '}' };

        public IReadOnlyList<NamedFolder> Folders { get; }

        /// <summary>
        /// Whether Build.json lists the folders. The default root is allowed to name nothing (a definitions-only
        /// pack); a listed folder isn't.
        /// </summary>
        public bool IsListed { get; }

        private AssetPackBuildSettings(IReadOnlyList<NamedFolder> folders, bool isListed)
        {
            Folders = folders;
            IsListed = isListed;
        }

        private static AssetPackBuildSettings Default =>
            new AssetPackBuildSettings(new[] { new NamedFolder(Root, false) }, false);

        private class BuildJson
        {
            [JsonProperty("assets")]
            public AssetsJson Assets { get; set; }
        }

        private class AssetsJson
        {
            [JsonProperty("folders")]
            public List<string> Folders { get; set; }
        }

        /// <summary>
        /// Reads <c>Build.json</c> from <paramref name="packRoot"/>. A missing file, or one without
        /// <c>assets.folders</c>, names the pack root alone.
        /// </summary>
        /// <exception cref="InvalidOperationException">The file is unreadable or an entry is invalid.</exception>
        public static AssetPackBuildSettings Load(string packRoot)
        {
            var path = Path.Combine(packRoot, Filenames.Build);
            if (!File.Exists(path))
                return Default;

            BuildJson json;
            try
            {
                json = JsonConvert.DeserializeObject<BuildJson>(File.ReadAllText(path),
                    new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error });
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"Failed to parse {path}: {e.Message}", e);
            }

            var entries = json?.Assets?.Folders;
            if (entries == null)
                return Default;

            var folders = entries.Select(entry => ParseEntry(entry, packRoot, path)).ToList();
            ThrowOnOverlap(folders, path);
            return new AssetPackBuildSettings(folders, true);
        }

        private static NamedFolder ParseEntry(string entry, string packRoot, string buildJsonPath)
        {
            Exception Invalid(string problem) =>
                new InvalidOperationException($"{buildJsonPath}: assets.folders entry \"{entry}\" {problem}");

            if (string.IsNullOrWhiteSpace(entry))
                throw Invalid("is empty.");
            if (entry.Contains('\\'))
                throw Invalid("uses a backslash. Separate folders with forward slashes.");

            var recursive = entry.EndsWith(RecursiveSuffix, StringComparison.Ordinal);
            var folder = recursive ? entry.Substring(0, entry.Length - RecursiveSuffix.Length) : entry;

            if (folder.Length == 0 || folder.StartsWith("/", StringComparison.Ordinal))
                throw Invalid("must be a path relative to the pack, or \".\" for its root.");
            if (folder.IndexOfAny(GlobCharacters) >= 0)
                throw Invalid("uses glob syntax. Only a trailing \"/**\" is allowed, to include a whole subtree.");
            if (folder.StartsWith("./", StringComparison.Ordinal))
                throw Invalid("starts with \"./\". Write the path without it.");
            if (folder.EndsWith("/", StringComparison.Ordinal))
                throw Invalid("ends with a slash. Remove it.");
            if (folder == Root)
                return new NamedFolder(Root, recursive);

            var segments = folder.Split('/');
            if (segments.Contains(".."))
                throw Invalid("leaves the pack folder.");
            if (segments.Any(segment => segment.Length == 0 || segment == "."))
                throw Invalid("has an empty or \".\" segment.");

            // Prefix checks are ordinal, so a case mismatch the file system allows would name nothing.
            var current = packRoot;
            foreach (var segment in segments)
            {
                var next = Path.Combine(current, segment);
                if (!Directory.Exists(next))
                    throw Invalid("doesn't exist.");
                var onDisk = Directory.GetDirectories(current).Select(Path.GetFileName);
                if (!onDisk.Contains(segment, StringComparer.Ordinal))
                    throw Invalid("doesn't match the folder's case on disk.");
                if ((File.GetAttributes(next) & FileAttributes.ReparsePoint) != 0)
                    throw Invalid("is or passes through a symbolic link.");
                current = next;
            }

            return new NamedFolder(folder, recursive);
        }

        private static void ThrowOnOverlap(List<NamedFolder> folders, string buildJsonPath)
        {
            for (var i = 0; i < folders.Count; i++)
            for (var j = i + 1; j < folders.Count; j++)
            {
                if (Overlap(folders[i], folders[j]) || Overlap(folders[j], folders[i]))
                    throw new InvalidOperationException(
                        $"{buildJsonPath}: assets.folders entries \"{folders[i]}\" and \"{folders[j]}\" overlap.");
            }
        }

        private static bool Overlap(NamedFolder a, NamedFolder b)
        {
            if (a.Path == b.Path)
                return true;
            return a.Recursive && (a.Path == Root || b.Path.StartsWith(a.Path + "/", StringComparison.Ordinal));
        }
    }
}
