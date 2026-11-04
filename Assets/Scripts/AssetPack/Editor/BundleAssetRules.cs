using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetPack.Common;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AssetPack.Editor
{
    /// <summary>
    /// Which files a pack's asset bundle lists by name, the name collisions that would make a load ambiguous, and
    /// which of its assets' references into other packs Unity can link rather than copy.
    /// </summary>
    public static class BundleAssetRules
    {
        // A model loads as a GameObject, as its prefab does, so a model named in the bundle next to a same-named
        // prefab can win the load. Models are never named; the prefab still pulls its model in as a dependency.
        private static readonly string[] ModelExtensions =
            { ".fbx", ".obj", ".blend", ".dae", ".3ds", ".ma", ".mb", ".c4d", ".max", ".dxf" };

        public static bool IsModelFile(string assetPath) =>
            ModelExtensions.Contains(Path.GetExtension(assetPath), StringComparer.OrdinalIgnoreCase);

        /// <summary>The asset types a bundle names.</summary>
        public static readonly (string SearchFilter, Type Type, string DisplayName)[] NamedTypes =
        {
            ("t:Prefab", typeof(GameObject), "Prefab"),
            ("t:Material", typeof(Material), "Material"),
            ("t:Texture2D", typeof(Texture2D), "Texture"),
            ("t:AudioClip", typeof(AudioClip), "Audio"),
            // A .shadergraph imports as a Shader, so this finds both.
            ("t:Shader", typeof(Shader), "Shader"),
        };

        public static bool IsNamedType(Type mainType) => NamedTypeDisplayName(mainType) != null;

        /// <returns>Null when the bundle never names <paramref name="mainType"/>.</returns>
        public static string NamedTypeDisplayName(Type mainType) => mainType == null
            ? null
            : NamedTypes.FirstOrDefault(named => named.Type.IsAssignableFrom(mainType)).DisplayName;

        /// <summary>
        /// Pairs of bundle assets of the same type that share a short name (filename without extension,
        /// which is what the runtime loads by), so a load by that name picks one arbitrarily. Loads are typed, so
        /// a material and a prefab sharing a name are fine. An unknown type counts as the same type.
        /// </summary>
        public static List<(string PathA, string PathB)> FindAmbiguousNames(IEnumerable<(string Path, Type MainType)> assets)
        {
            var ambiguous = new List<(string, string)>();
            var groups = assets.GroupBy(asset => Path.GetFileNameWithoutExtension(asset.Path),
                StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var members = group.ToList();
                for (var i = 0; i < members.Count; i++)
                for (var j = i + 1; j < members.Count; j++)
                {
                    var a = members[i];
                    var b = members[j];
                    if (a.MainType == null || b.MainType == null || a.MainType == b.MainType)
                        ambiguous.Add((a.Path, b.Path));
                }
            }
            return ambiguous;
        }

        public enum DependencyKind
        {
            /// <summary>Scripts, assemblies, and anything outside Assets/ (packages, builtin resources).</summary>
            Ignored,
            Own,
            /// <summary>Named by a pack this one requires directly, so Unity links to that pack's bundle.</summary>
            Link,
            /// <summary>Another pack's prefab, which Unity bakes into the referencing bundle.</summary>
            Copy,
            /// <summary>A project file under no pack, which Unity copies into the referencing bundle.</summary>
            OutsidePacks,
            Violation
        }

        public readonly struct DependencyVerdict
        {
            public DependencyKind Kind { get; }
            /// <summary>The pack whose folder holds the dependency, when that is not the referencing pack.</summary>
            public string TargetPack { get; }
            public string Reason { get; }

            /// <summary>
            /// Whether to walk this dependency's own dependencies. A link's or violation's targets belong to the other
            /// pack, so they aren't walked.
            /// </summary>
            public bool Descend => Kind is DependencyKind.Own or DependencyKind.Copy or DependencyKind.OutsidePacks;

            public DependencyVerdict(DependencyKind kind, string targetPack = null, string reason = null)
            {
                Kind = kind;
                TargetPack = targetPack;
                Reason = reason;
            }
        }

        /// <summary>A pack whose source is in the project.</summary>
        public sealed class KnownPack
        {
            public string Identifier { get; }
            /// <summary>Project path with '/' separators and no trailing slash.</summary>
            public string Root { get; }
            private readonly Lazy<HashSet<string>> _named;

            /// <param name="namedPaths">Read only when a reference lands in this pack, so an unrelated pack's
            /// Build.json can't fail the build.</param>
            public KnownPack(string identifier, string root, Func<IEnumerable<string>> namedPaths)
            {
                Identifier = identifier;
                Root = root;
                _named = new Lazy<HashSet<string>>(() => new HashSet<string>(namedPaths(), StringComparer.Ordinal));
            }

            public bool Names(string path) => _named.Value.Contains(path);

            public bool Holds(string path) => path.StartsWith(Root + "/", StringComparison.Ordinal);
        }

        private static readonly string[] IgnoredExtensions = { ".cs", ".dll", ".asmdef" };

        /// <summary>
        /// Classifies one dependency of an asset in <paramref name="pack"/> against every pack the project knows.
        /// </summary>
        /// <param name="directRequirements">Packs <paramref name="pack"/> requires directly, the implicit
        /// rr/game and rr/shared included. A requirement reached through a third pack doesn't count: that pack
        /// can drop it in an update.</param>
        /// <param name="optional">Packs <paramref name="pack"/> lists as optional, for a better message.</param>
        /// <param name="mainTypeOf">The main asset type at a path, null if unknown.</param>
        public static DependencyVerdict ClassifyDependency(string dependencyPath, KnownPack pack,
            IReadOnlyCollection<string> directRequirements, IReadOnlyCollection<string> optional,
            IEnumerable<KnownPack> knownPacks, Func<string, Type> mainTypeOf)
        {
            if (IgnoredExtensions.Contains(Path.GetExtension(dependencyPath), StringComparer.OrdinalIgnoreCase))
                return new DependencyVerdict(DependencyKind.Ignored);
            if (!dependencyPath.StartsWith("Assets/", StringComparison.Ordinal))
                return new DependencyVerdict(DependencyKind.Ignored);

            // The deepest root wins, so a pack nested in another pack's folder owns its own files.
            var owner = knownPacks.Append(pack)
                .Where(known => known.Holds(dependencyPath))
                .OrderByDescending(known => known.Root.Length)
                .FirstOrDefault();
            if (owner != null && owner.Root == pack.Root)
                return new DependencyVerdict(DependencyKind.Own);
            if (owner == null)
                return new DependencyVerdict(DependencyKind.OutsidePacks,
                    reason: "it's under no pack, so it will be copied into the bundle");

            var target = owner.Identifier;
            // Unity bakes a nested prefab into the dependent's bundle; what it references still links.
            if (string.Equals(Path.GetExtension(dependencyPath), ".prefab", StringComparison.OrdinalIgnoreCase))
                return new DependencyVerdict(DependencyKind.Copy, target,
                    $"it's a prefab from {target}, so it will be copied into the bundle");

            if (!owner.Names(dependencyPath))
            {
                if (IsModelFile(dependencyPath))
                    return new DependencyVerdict(DependencyKind.Violation, target,
                        $"models can't be linked across packs; copy it into {pack.Identifier}");
                var mainType = mainTypeOf(dependencyPath);
                if (!IsNamedType(mainType))
                    return new DependencyVerdict(DependencyKind.Violation, target,
                        $"{target} can't name {mainType?.Name ?? Path.GetExtension(dependencyPath)} assets; " +
                        $"copy it into {pack.Identifier}");
                var relativePath = dependencyPath.Substring(owner.Root.Length + 1);
                var slash = relativePath.LastIndexOf('/');
                var folder = slash < 0 ? "." : relativePath.Substring(0, slash);
                return new DependencyVerdict(DependencyKind.Violation, target,
                    $"{target} doesn't name it; {target} would have to list \"{folder}\" in its " +
                    $"{Filenames.Build} assets.folders");
            }

            if (directRequirements.Contains(target))
                return new DependencyVerdict(DependencyKind.Link, target);
            if (optional.Contains(target))
                return new DependencyVerdict(DependencyKind.Violation, target,
                    $"{target} is optional for {pack.Identifier}, so it may be absent at runtime; move it to dependencies.required");
            return new DependencyVerdict(DependencyKind.Violation, target,
                $"{pack.Identifier} doesn't list {target} in dependencies.required (a requirement through another pack doesn't count)");
        }

        /// <summary>
        /// The "./name" references in <paramref name="definitionsJson"/> that match nothing in the pack. A reference
        /// matches what the game's local lookup accepts: a name in the bundle (path, filename or short name, any
        /// case), a definition identifier, or a file <paramref name="packHasFile"/> accepts (Data/ files, scripts).
        /// </summary>
        /// <exception cref="Newtonsoft.Json.JsonException">The JSON doesn't parse.</exception>
        public static List<string> FindUnresolvedLocalReferences(string definitionsJson,
            IEnumerable<string> namedRelativePaths, Func<string, bool> packHasFile)
        {
            // Keep in step with AssetPackRuntimeStore.ContainsIdentifier(local: true).
            var root = JToken.Parse(definitionsJson);
            var identifiers = new HashSet<string>(StringComparer.Ordinal);
            if (root["objects"] is JArray objects)
                foreach (var obj in objects.OfType<JObject>())
                    if (obj["identifier"]?.Type == JTokenType.String)
                        identifiers.Add((string)obj["identifier"]);

            var bundleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in namedRelativePaths)
            {
                bundleNames.Add(path);
                bundleNames.Add(Path.GetFileName(path));
                bundleNames.Add(Path.GetFileNameWithoutExtension(path));
            }

            var tokens = root is JContainer container ? container.DescendantsAndSelf() : new[] { root };
            return tokens
                .OfType<JValue>()
                .Where(value => value.Type == JTokenType.String)
                .Select(value => (string)value)
                .Where(text => text.StartsWith("./", StringComparison.Ordinal) && text.Length > 2)
                .Select(text => text.Substring(2))
                .Distinct(StringComparer.Ordinal)
                .Where(name => !bundleNames.Contains(name) && !identifiers.Contains(name) && !packHasFile(name))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
        }
    }
}
