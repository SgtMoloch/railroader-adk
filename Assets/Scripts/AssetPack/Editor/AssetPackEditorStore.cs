using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetPack.Common;
using AssetPack.Common.Dependencies;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace AssetPack.Editor
{
    public class AssetPackEditorStore
    {
        public static readonly string LocalBasePath = Path.Combine("Assets", "AssetPacks");
        public static readonly string SharedPacksBasePath = Path.Combine("Assets", "SharedPacks");

        public string Identifier
        {
            get => _info.Identifier;
            set => _info.Identifier = value;
        }

        public string Name
        {
            get => _info.Name;
            set => _info.Name = value;
        }

        /// <summary>
        /// Directory name on disk (e.g., "shared" for the rr/shared pack).
        /// Use this for constructing file paths, not Identifier.
        /// </summary>
        public string DirectoryName => _directoryName;

        /// <summary>
        /// Gets the full path to this pack's source assets directory.
        /// </summary>
        public string SourcePath => PathForAssetPackSource();

        /// <summary>
        /// When true, this pack is included in asset bundle builds for dependency resolution
        /// but its build output (bundle, Info.json, scripts, etc.) is not copied to the build path.
        /// Used for shared/reference packs in the ADK that the game already ships with.
        /// </summary>
        public bool IsReferencePack { get; }

        private string _path;
        private string _directoryName; // Directory name on disk (e.g., "shared")
        private string _sourceDirectoryName; // Differs only for a distribution build checkout
        private AssetPackInfo _info;

        private AssetPackEditorStore(string path, string directoryName, AssetPackInfo info, bool isReferencePack = false,
            string sourceDirectoryName = null)
        {
            _path = path;
            _directoryName = directoryName;
            _sourceDirectoryName = sourceDirectoryName ?? directoryName;
            _info = info ?? throw new ArgumentNullException(nameof(info));
            IsReferencePack = isReferencePack;
        }

        /// <summary>
        /// Gets the AssetPackInfo for this pack.
        /// </summary>
        public AssetPackInfo GetInfo()
        {
            return _info;
        }

        #region Dependency Management

        /// <summary>
        /// Ensures the Dependencies object exists.
        /// </summary>
        private void EnsureDependencies()
        {
            if (_info.Dependencies == null)
            {
                _info.Dependencies = new AssetPackDependencies();
            }
        }

        private static void ThrowIfInvalidDependency(string dependency)
        {
            var problem = DependencyInfo.DescribeProblem(dependency);
            if (problem != null)
                throw new ArgumentException($"Invalid dependency '{dependency}'. {problem}");
        }

        public void AddRequiredDependency(string dependency)
        {
            ThrowIfInvalidDependency(dependency);

            EnsureDependencies();
            if (_info.Dependencies.Required == null)
                _info.Dependencies.Required = new List<string>();
            if (!_info.Dependencies.Required.Contains(dependency))
                _info.Dependencies.Required.Add(dependency);
        }

        public void RemoveRequiredDependency(string dependency)
        {
            if (_info?.Dependencies?.Required != null)
                _info.Dependencies.Required.Remove(dependency);
        }

        public void AddOptionalDependency(string dependency)
        {
            ThrowIfInvalidDependency(dependency);

            EnsureDependencies();
            if (_info.Dependencies.Optional == null)
                _info.Dependencies.Optional = new List<string>();
            if (!_info.Dependencies.Optional.Contains(dependency))
                _info.Dependencies.Optional.Add(dependency);
        }

        public void RemoveOptionalDependency(string dependency)
        {
            if (_info?.Dependencies?.Optional != null)
                _info.Dependencies.Optional.Remove(dependency);
        }

        public void AddIncompatibleDependency(string dependency)
        {
            ThrowIfInvalidDependency(dependency);

            EnsureDependencies();
            if (_info.Dependencies.Incompatible == null)
                _info.Dependencies.Incompatible = new List<string>();
            if (!_info.Dependencies.Incompatible.Contains(dependency))
                _info.Dependencies.Incompatible.Add(dependency);
        }

        public void RemoveIncompatibleDependency(string dependency)
        {
            if (_info?.Dependencies?.Incompatible != null)
                _info.Dependencies.Incompatible.Remove(dependency);
        }

        public List<string> GetRequiredDependencies()
        {
            return _info?.Dependencies?.Required ?? new List<string>();
        }

        /// <summary>
        /// Identifiers of the required packs, without version constraints ("acme/base >=1.0" is "acme/base").
        /// </summary>
        public IEnumerable<string> RequiredPackIdentifiers() =>
            PackIdentifiers(GetRequiredDependencies(), DependencyInfo.DependencyType.Required);

        /// <summary>
        /// Identifiers of the optional packs, without version constraints.
        /// </summary>
        public IEnumerable<string> OptionalPackIdentifiers() =>
            PackIdentifiers(GetOptionalDependencies(), DependencyInfo.DependencyType.Optional);

        private IEnumerable<string> PackIdentifiers(List<string> dependencies, DependencyInfo.DependencyType type)
        {
            var field = $"dependencies.{type.ToString().ToLowerInvariant()}";
            foreach (var dependency in dependencies)
            {
                if (string.IsNullOrWhiteSpace(dependency))
                {
                    Debug.LogWarning($"{Identifier}: ignoring a blank entry in {field}");
                    continue;
                }

                string identifier;
                try
                {
                    identifier = DependencyInfo.Parse(dependency, type).Identifier;
                }
                catch (ArgumentException e)
                {
                    // The game rejects this pack at load anyway; the build shouldn't fail on another pack's account.
                    Debug.LogWarning($"{Identifier}: invalid {field} entry '{dependency}': {e.Message}");
                    identifier = dependency.Trim().Split(' ')[0];
                }
                yield return identifier;
            }
        }

        public List<string> GetOptionalDependencies()
        {
            return _info?.Dependencies?.Optional ?? new List<string>();
        }

        public List<string> GetIncompatibleDependencies()
        {
            return _info?.Dependencies?.Incompatible ?? new List<string>();
        }

        #endregion

        #region Source Serialization

        public static AssetPackEditorStore Load(string path, string directoryName, bool isReferencePack = false,
            string sourceDirectoryName = null)
        {
            var infoPath = Path.Combine(path, sourceDirectoryName ?? directoryName, Filenames.Info);
            AssetPackInfo info = null;

            if (File.Exists(infoPath))
            {
                // A present-but-unreadable Info.json is an error: falling back to defaults would
                // silently distribute the pack with the wrong name/version and dropped dependencies.
                try
                {
                    var json = File.ReadAllText(infoPath);
                    info = JsonConvert.DeserializeObject<AssetPackInfo>(json);
                }
                catch (Exception e)
                {
                    throw new InvalidOperationException(
                        $"Failed to parse Info.json for '{directoryName}' ({infoPath}): {e.Message}", e);
                }

                if (info == null)
                    throw new InvalidOperationException(
                        $"Info.json for '{directoryName}' ({infoPath}) deserialized to null.");
            }

            // If no Info.json exists, create a minimal one with directory name as identifier
            if (info == null)
            {
                info = new AssetPackInfo
                {
                    Identifier = directoryName,
                    Name = "New Asset Pack",
                    Version = "1.0.0"
                };
            }

            var store = new AssetPackEditorStore(path, directoryName, info, isReferencePack, sourceDirectoryName);
            return store;
        }

        public static AssetPackEditorStore Empty(string path, string directoryName, string identifier)
        {
            var info = new AssetPackInfo
            {
                Identifier = identifier,
                Name = "New Asset Pack",
                Version = "1.0.0",
                Dependencies = new AssetPackDependencies
                {
                    Required = new List<string> { GamePackDependencyHelper.DefaultGameRequirement(identifier, Application.version) },
                }
            };
            return new AssetPackEditorStore(path, directoryName, info);
        }

        public void Save()
        {
            if (IsReferencePack)
                throw new InvalidOperationException("Cannot save a reference pack through the editor.");

            // Note: We don't rename the directory when the identifier changes.
            // The directory name (_directoryName) stays constant, only the identifier in Info.json changes.
            var sourcePath = PathForAssetPackSource();

            Directory.CreateDirectory(sourcePath);

            // Update Info with current values
            _info.Identifier = Identifier;

            // Write Info.json
            var infoPath = Path.Combine(sourcePath, Filenames.Info);
            WriteInfoJson(infoPath);
            AssetDatabase.Refresh();

            // Newtonsoft JSON added by adding package name "com.unity.nuget.newtonsoft-json" (3.0.2)
            // https://github.com/jilleJr/Newtonsoft.Json-for-Unity/wiki/Install-official-via-UPM
        }

        public static List<string> FindAllStores(string path)
        {
            if (!Directory.Exists(path))
                return new List<string>();
            return Directory.GetDirectories(path).Select(directory =>
                {
                    var infoPath = Path.Combine(directory, Filenames.Info);
                    if (File.Exists(infoPath))
                        return Path.GetFileName(directory);
                    return null;
                })
                .Where(name => name != null)
                .ToList();
        }

        /// <summary>
        /// Loads all packs in SharedPacksBasePath as reference packs.
        /// These are included in builds for dependency resolution but their output is discarded.
        /// </summary>
        public static List<AssetPackEditorStore> LoadSharedPacks()
        {
            var result = new List<AssetPackEditorStore>();
            if (!Directory.Exists(SharedPacksBasePath))
                return result;

            foreach (var directoryName in FindAllStores(SharedPacksBasePath))
            {
                var store = Load(SharedPacksBasePath, directoryName, isReferencePack: true);
                result.Add(store);
            }

            return result;
        }

        private void WriteInfoJson(string infoPath)
        {
            var settings = new JsonSerializerSettings
            {
                ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver(),
                NullValueHandling = NullValueHandling.Ignore,
                DefaultValueHandling = DefaultValueHandling.Ignore,
                Formatting = Formatting.Indented
            };

            // Clean up empty arrays before serialization
            if (_info.Dependencies != null)
            {
                if (_info.Dependencies.Optional != null && _info.Dependencies.Optional.Count == 0)
                    _info.Dependencies.Optional = null;
                if (_info.Dependencies.Incompatible != null && _info.Dependencies.Incompatible.Count == 0)
                    _info.Dependencies.Incompatible = null;
            }

            var json = JsonConvert.SerializeObject(_info, settings);
            File.WriteAllText(infoPath, json);
        }

        /// <summary>
        /// Path for the source assets contained within this pack.
        /// These assets are used to build the asset bundle ("pack").
        /// Returns Unity-style path with forward slashes for AssetDatabase compatibility.
        /// Uses the folder on disk (e.g., "shared"), not the identifier (e.g., "rr/shared").
        /// </summary>
        private string PathForAssetPackSource()
        {
            return StandardizePathSeparators(Path.Combine(_path, _sourceDirectoryName));
        }

        #endregion

        #region Asset Management

        /// <summary>
        /// The assets the bundle names: those of the named types in the folders Build.json lists (the pack root
        /// alone by default).
        /// </summary>
        /// <exception cref="InvalidOperationException">Build.json is invalid, or a folder it lists names nothing.</exception>
        public List<Asset> EnumerateAssets()
        {
            var packRoot = PathForAssetPackSource();
            var assets = new List<Asset>();
            if (!Directory.Exists(packRoot))
                return assets;

            var settings = AssetPackBuildSettings.Load(packRoot);
            var seen = new HashSet<string>();
            foreach (var folder in settings.Folders)
            {
                var folderPath = folder.Path == "." ? packRoot : $"{packRoot}/{folder.Path}";
                var countBefore = assets.Count;
                foreach (var (searchFilter, _, displayName) in BundleAssetRules.NamedTypes)
                {
                    foreach (var guid in AssetDatabase.FindAssets(searchFilter, new[] { folderPath }))
                    {
                        var assetPath = AssetDatabase.GUIDToAssetPath(guid);
                        var inFolder = folder.Recursive
                            ? assetPath.StartsWith(folderPath + "/", StringComparison.Ordinal)
                            : StandardizePathSeparators(Path.GetDirectoryName(assetPath)) == folderPath;
                        if (!inFolder)
                            continue;
                        // FindAssets returns an .fbx under t:Prefab, t:Material and t:Texture2D
                        if (BundleAssetRules.IsModelFile(assetPath))
                            continue;
                        if (!seen.Add(assetPath))
                            continue;
                        // A filter also matches sub-assets, such as a shader graph's preview material.
                        var mainTypeName = BundleAssetRules.NamedTypeDisplayName(
                            AssetDatabase.GetMainAssetTypeAtPath(assetPath)) ?? displayName;
                        assets.Add(new Asset(Path.GetFileNameWithoutExtension(assetPath), mainTypeName,
                            assetPath.Substring(packRoot.Length + 1)));
                    }
                }

                if (settings.IsListed && assets.Count == countBefore)
                    throw new InvalidOperationException(
                        $"{Identifier}: {Filenames.Build} lists \"{folder}\", which holds no prefab, material, " +
                        "texture, audio clip or shader.");
            }
            return assets;
        }

        private static string StandardizePathSeparators(string path)
        {
            return path?.Replace('\\', '/');
        }

        #endregion

        public string PathForAsset(Asset asset) => $"{PathForAssetPackSource()}/{asset.path}";

        public void SelectAsset(Asset asset)
        {
            var mainAsset = AssetDatabase.LoadMainAssetAtPath(PathForAsset(asset));
            Selection.activeObject = mainAsset;
            EditorGUIUtility.PingObject(mainAsset);
        }
        
        #region Build

        /// <summary>How a build treats an asset that references another pack's file it can't link to.</summary>
        public enum ViolationSeverity
        {
            Warning,
            Error
        }

        /// <param name="knownStores">Every pack whose source the project holds, built or not, so a reference into
        /// any of them is checked against that pack.</param>
        /// <param name="bundleCachePath">Where to keep Unity's bundle output between builds so unchanged bundles
        /// are skipped. Null builds every bundle from scratch in a throwaway directory.</param>
        public static void BuildBundles(string basePath, List<AssetPackEditorStore> assetPackStores,
            IEnumerable<AssetPackEditorStore> knownStores, ViolationSeverity violationSeverity,
            string bundleCachePath = null)
        {
            ThrowOnDuplicateIdentifiers(assetPackStores);

            var numBundles = assetPackStores.Count;
            var buildPaths = new string[numBundles];
            var packAnalyses = new List<AssetPackTextureBudgetAnalyzer.PackTextureAnalysis>();
            var crossPackChecks = new List<(AssetPackEditorStore Store, IReadOnlyCollection<string> NamedPaths)>();

            // Some packs have no assets (only Definitions.json, scripts, etc.) and produce no bundle.
            var bundleBuilds = new Dictionary<int, AssetBundleBuild>();
            for (var index = 0; index < numBundles; index++)
            {
                var store = assetPackStores[index];
                // buildPath is unused for reference packs (output is discarded).
                var buildPath = Path.Combine(basePath, store.DirectoryName);
                buildPaths[index] = buildPath;

                if (store.IsReferencePack)
                {
                    Debug.Log($"Build (reference only, output will be discarded): {store.Identifier}");
                }
                else
                {
                    Debug.Log($"Build: {store.Identifier} -> {buildPath}");

                    if (!Directory.Exists(buildPath))
                    {
                        Debug.Log($"Create directory: {buildPath}");
                        Directory.CreateDirectory(buildPath);
                    }
                }

                var build = store.MakeAssetBundleBuild();
                if (build.HasValue)
                {
                    bundleBuilds[index] = build.Value;
                }

                if (!store.IsReferencePack)
                {
                    store.WarnOnUnresolvedDefinitionReferences(build?.addressableNames ?? Array.Empty<string>());
                    if (build.HasValue)
                        crossPackChecks.Add((store, build.Value.assetNames));
                }
            }

            ReportCrossPackReferences(crossPackChecks, assetPackStores.Concat(knownStores), violationSeverity);

            // Build the bundles into a directory of their own so that we can easily take only the bundle file.
            // Note that the BuildAssetBundle method determines the name of the bundle. This determines both the name
            // inside the bundle, but also the filename. For loading purposes we want the name to be stable, so we
            // copy only that file (ignoring the .manifest and other files) and give it a stable name.
            var incremental = bundleCachePath != null;
            var outputPath = incremental
                ? bundleCachePath
                : Path.Combine(Application.temporaryCachePath, Guid.NewGuid().ToString());
            try
            {
                if (incremental)
                    PrepareBundleCache(bundleCachePath, bundleBuilds.Values);
                Directory.CreateDirectory(outputPath);

                if (bundleBuilds.Count > 0)
                {
                    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                    BuildAssetBundles(outputPath, bundleBuilds.Values.ToArray(), forceRebuild: !incremental);
                    Debug.Log($"BuildAssetBundles ({(incremental ? "incremental" : "full")}, " +
                              $"{bundleBuilds.Count} bundles) took {stopwatch.Elapsed.TotalSeconds:N1}s");
                }

                // Copy the built bundles into their respective local locations:
                foreach (var (index, assetBundleBuild) in bundleBuilds)
                {
                    // Reference packs are built for dependency resolution but output is discarded.
                    if (assetPackStores[index].IsReferencePack)
                        continue;

                    var buildPath = buildPaths[index];
                    // Unity writes the bundle under its lowercased name.
                    var sourceFileName = Path.Combine(outputPath, assetBundleBuild.assetBundleName.ToLowerInvariant());
                    var destFileName = Path.Combine(buildPath, Filenames.AssetBundle);
                    if (!File.Exists(sourceFileName))
                        throw new Exception($"Pack {assetPackStores[index].Identifier}: the build produced no bundle " +
                                            $"at {sourceFileName}");
                    Debug.Log($"Copy bundle: {sourceFileName} to {destFileName}");
                    File.Copy(sourceFileName, destFileName, true);
                }
            }
            finally
            {
                if (!incremental && Directory.Exists(outputPath))
                    Directory.Delete(outputPath, true);
            }

            for (var index = 0; index < numBundles; index++)
            {
                var store = assetPackStores[index];

                // Reference packs: no output to copy or analyze.
                if (store.IsReferencePack)
                    continue;

                var buildPath = buildPaths[index];

                var sourcePath = store.PathForAssetPackSource();

                // A build reproduces the source, so every artifact copies unconditionally. Protecting a
                // newer file in the destination is a development-time concern, and it belongs to the
                // workspace window's Push Text / Pull (which asks before replacing) rather than here:
                // the built pack is output, not somewhere edits are meant to live.
                foreach (var filename in new[] {Filenames.Definitions, Filenames.Info})
                {
                    var sourceFilePath = Path.Combine(sourcePath, filename);
                    if (!File.Exists(sourceFilePath)) continue;
                    var destFilePath = Path.Combine(buildPath, filename);
                    Debug.Log($"Copying {sourceFilePath} to {destFilePath}");
                    File.Copy(sourceFilePath, destFilePath, true);
                }

                // Definitions reference payload files by path, so they have to land at the same relative
                // path or the reference dangles in the shipped pack.
                var dataPlan = AssetPackSyncHelper.MirrorPayload(
                    sourcePath, buildPath);
                if (dataPlan.Writes.Count > 0)
                    Debug.Log($"Copying payload: {string.Join(", ", dataPlan.Writes)}");
                // Deletions are the destructive half, so they are never silent.
                if (dataPlan.Deletes.Count > 0)
                    Debug.LogWarning($"Removing payload the source no longer has, from {buildPath}: " +
                                     string.Join(", ", dataPlan.Deletes));

                // Analyze texture memory usage for this pack
                var analysis = AssetPackTextureBudgetAnalyzer.AnalyzePackTextures(store, buildPath);
                packAnalyses.Add(analysis);
            }

            // Generate and display texture budget report
            AssetPackTextureBudgetAnalyzer.GenerateTextureBudgetReport(packAnalyses);
        }

        private static void ThrowOnDuplicateIdentifiers(IEnumerable<AssetPackEditorStore> stores)
        {
            // Ignoring case, as Unity lowercases bundle names.
            var duplicates = stores
                .GroupBy(store => store.Identifier, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .ToList();
            if (duplicates.Count > 0)
                throw new Exception("Packs in the build share an identifier, so their bundles would collide:\n" +
                                    string.Join("\n", duplicates.Select(group =>
                                        $"  {group.Key}: {string.Join(", ", group.Select(store => store.SourcePath))}")));
        }

        private AssetBundleBuild? MakeAssetBundleBuild()
        {
            var assets = EnumerateAssets();
            Debug.Log($"Building asset bundle for pack {Identifier} with {assets.Count} assets");

            if (assets.Count == 0)
            {
                Debug.Log($"Asset pack {Identifier} has no assets; skipping bundle.");
                return null;
            }

            var assetPaths = assets.Select(PathForAsset).ToArray();
            var missing = assetPaths.Where(path => !File.Exists(path)).ToList();
            if (missing.Count > 0)
                throw new Exception($"Pack {Identifier} lists assets that aren't on disk:\n  " +
                                    string.Join("\n  ", missing));

            ThrowOnAmbiguousNames(assetPaths);
            if (!IsReferencePack)
                WarnOnModelEmbeddedMaterials(assetPaths);

            return new()
            {
                assetBundleName = Identifier,
                assetNames = assetPaths,
                // Pack-relative, so the bundle's names don't depend on where the pack was built.
                addressableNames = assets.Select(asset => asset.path).ToArray()
            };
        }

        private BundleAssetRules.KnownPack AsKnownPack(IReadOnlyCollection<string> namedPaths = null) =>
            new BundleAssetRules.KnownPack(Identifier, PathForAssetPackSource(),
                () => namedPaths ?? EnumerateAssets().Select(PathForAsset));

        /// <summary>
        /// Checks the references <paramref name="stores"/> make into other packs as a build does, without building:
        /// warns about copies, and reports what can't link by <paramref name="severity"/>.
        /// </summary>
        /// <param name="knownStores">Every other pack whose source the project holds.</param>
        public static void CheckCrossPackReferences(IReadOnlyList<AssetPackEditorStore> stores,
            IEnumerable<AssetPackEditorStore> knownStores, ViolationSeverity severity)
        {
            var checks = stores
                .Where(store => !store.IsReferencePack)
                .Select(store => (store, (IReadOnlyCollection<string>)store.EnumerateAssets().Select(store.PathForAsset).ToList()))
                .ToList();
            ReportCrossPackReferences(checks, stores.Concat(knownStores), severity);
        }

        private static void ReportCrossPackReferences(
            IReadOnlyList<(AssetPackEditorStore Store, IReadOnlyCollection<string> NamedPaths)> checks,
            IEnumerable<AssetPackEditorStore> knownStores, ViolationSeverity severity)
        {
            var checkedNamedPaths = checks
                .GroupBy(check => check.Store.PathForAssetPackSource())
                .ToDictionary(group => group.Key, group => group.First().NamedPaths);
            var knownPacks = knownStores
                .GroupBy(store => store.PathForAssetPackSource())
                .Select(group => group.First().AsKnownPack(checkedNamedPaths.GetValueOrDefault(group.Key)))
                .ToList();
            var dependencyCache = new Dictionary<string, string[]>();
            var reports = checks
                .Select(check => check.Store.CheckCrossPackReferences(check.NamedPaths, knownPacks, dependencyCache))
                .Where(report => report != null)
                .ToList();

            if (reports.Count > 0 && severity == ViolationSeverity.Error)
                throw new Exception(string.Join("\n\n", reports));
            foreach (var report in reports)
                Debug.LogWarning(report);
        }

        /// <summary>
        /// Walks every named asset's dependencies, stopping at links, and warns about copies. Unity silently
        /// copies an unnamed file from another pack, and silently drops a link into a pack that isn't loaded.
        /// </summary>
        /// <returns>The references that can't link, as one report, or null if there are none.</returns>
        private string CheckCrossPackReferences(IEnumerable<string> namedPaths,
            IReadOnlyList<BundleAssetRules.KnownPack> knownPacks, Dictionary<string, string[]> dependencyCache)
        {
            var self = knownPacks.First(known => known.Root == PathForAssetPackSource());
            var required = GamePackDependencyHelper.DirectRequirements(_info, RequiredPackIdentifiers());
            var optional = new HashSet<string>(OptionalPackIdentifiers());
            var verdicts = new Dictionary<string, BundleAssetRules.DependencyVerdict>();
            var violations = new List<(string Dependency, string FirstReferrer, string Reason)>();
            var copies = new Dictionary<string, string>();
            var violationsReachedFrom = new Dictionary<string, HashSet<string>>();

            HashSet<string> ViolationsReachedFrom(string assetPath, string namedPath)
            {
                if (violationsReachedFrom.TryGetValue(assetPath, out var reached))
                    return reached;
                // Registered before the walk so a cycle terminates (members may undercount each other's violations).
                reached = new HashSet<string>();
                violationsReachedFrom[assetPath] = reached;

                if (!dependencyCache.TryGetValue(assetPath, out var dependencies))
                    dependencyCache[assetPath] = dependencies = AssetDatabase.GetDependencies(assetPath, false);
                foreach (var dependency in dependencies)
                {
                    if (!verdicts.TryGetValue(dependency, out var verdict))
                    {
                        verdict = BundleAssetRules.ClassifyDependency(dependency, self, required, optional,
                            knownPacks, AssetDatabase.GetMainAssetTypeAtPath);
                        verdicts[dependency] = verdict;
                        if (verdict.Kind == BundleAssetRules.DependencyKind.Violation)
                            violations.Add((dependency, namedPath, verdict.Reason));
                        else if (verdict.Kind is BundleAssetRules.DependencyKind.Copy
                                 or BundleAssetRules.DependencyKind.OutsidePacks)
                            copies[dependency] = $"  {namedPath} -> {dependency}: {verdict.Reason}";
                    }

                    if (verdict.Kind == BundleAssetRules.DependencyKind.Violation)
                        reached.Add(dependency);
                    else if (verdict.Descend)
                        reached.UnionWith(ViolationsReachedFrom(dependency, namedPath));
                }
                return reached;
            }

            var reach = new Dictionary<string, int>();
            foreach (var namedPath in namedPaths)
                foreach (var dependency in ViolationsReachedFrom(namedPath, namedPath))
                    reach[dependency] = reach.GetValueOrDefault(dependency) + 1;

            if (copies.Count > 0)
                Debug.LogWarning($"Pack {Identifier}'s bundle will carry its own copy of these files from outside the pack:\n" + string.Join("\n", copies.Values));

            if (violations.Count == 0)
                return null;
            var lines = violations.Select(violation =>
            {
                var others = reach.GetValueOrDefault(violation.Dependency) - 1;
                var referrers = others > 0
                    ? $"{violation.FirstReferrer} and {others} more named asset{(others == 1 ? "" : "s")}"
                    : violation.FirstReferrer;
                return $"  {violation.Dependency}: {violation.Reason} (reached from {referrers})";
            });
            return $"Pack {Identifier} references files in other packs that its bundle can't link to:\n" +
                   string.Join("\n", lines);
        }

        /// <summary>
        /// A "./name" reference that matches nothing in the pack would otherwise only show up in game, as a missing
        /// model or sound.
        /// </summary>
        private void WarnOnUnresolvedDefinitionReferences(IEnumerable<string> namedRelativePaths)
        {
            var sourcePath = PathForAssetPackSource();
            var definitionsPath = Path.Combine(sourcePath, Filenames.Definitions);
            if (!File.Exists(definitionsPath))
                return;

            List<string> unresolved;
            try
            {
                unresolved = BundleAssetRules.FindUnresolvedLocalReferences(File.ReadAllText(definitionsPath),
                    namedRelativePaths,
                    name => File.Exists(Path.Combine(sourcePath, "Data", name)) ||
                            File.Exists(Path.Combine(sourcePath, "Scripts", name + ".rl")));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Pack {Identifier}: couldn't scan {definitionsPath} for asset references: {e.Message}");
                return;
            }

            if (unresolved.Count > 0)
                Debug.LogWarning($"Pack {Identifier}: {Filenames.Definitions} references assets the pack doesn't " +
                                 "name, define or hold under Data/ or Scripts/. If they sit in a subfolder, list " +
                                 $"it in {Filenames.Build}:\n  " + string.Join("\n  ", unresolved.Select(name => "./" + name)));
        }

        private void ThrowOnAmbiguousNames(IEnumerable<string> assetNames)
        {
            var ambiguous = BundleAssetRules.FindAmbiguousNames(
                assetNames.Select(path => (path, AssetDatabase.GetMainAssetTypeAtPath(path))));
            if (ambiguous.Count > 0)
                throw new Exception($"Pack {Identifier} has assets of the same type sharing a name, so loading " +
                                    "by that name would pick one arbitrarily. Rename one of each pair:\n" +
                                    string.Join("\n", ambiguous.Select(pair => $"  {pair.PathA}\n  {pair.PathB}")));
        }

        /// <summary>
        /// A renderer left on a model's embedded material renders with the model importer's default shader
        /// (URP Lit), which the bundle then carries its own copy of, instead of the pack's car material.
        /// </summary>
        private void WarnOnModelEmbeddedMaterials(IEnumerable<string> assetNames)
        {
            foreach (var prefabPath in assetNames.Where(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (prefab == null)
                    continue;

                var uses = new List<string>();
                foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (material == null)
                            continue;
                        var materialPath = AssetDatabase.GetAssetPath(material);
                        if (BundleAssetRules.IsModelFile(materialPath))
                            uses.Add($"  {renderer.name}: {material.name} ({Path.GetFileName(materialPath)})");
                    }
                }

                if (uses.Count > 0)
                    Debug.LogWarning($"Pack {Identifier}: {prefabPath} has renderers using materials embedded in a " +
                                     "model, so they render with the model's default shader rather than the pack's " +
                                     "materials. Remap them in the model's import settings (Materials > Search and " +
                                     "Remap), or assign the pack's materials on the renderers:\n" +
                                     string.Join("\n", uses));
            }
        }

        private static void BuildAssetBundles(string directory, AssetBundleBuild[] buildMap, bool forceRebuild)
        {
            var options = BuildAssetBundleOptions.ChunkBasedCompression // LZ4: lossless, smaller download, cheap on-demand decompress
                          | BuildAssetBundleOptions.StrictMode;
            if (forceRebuild)
                options |= BuildAssetBundleOptions.ForceRebuildAssetBundle;
            var manifest = BuildPipeline.BuildAssetBundles(directory, buildMap, options, BuildTarget);
            if (manifest == null)
                throw new Exception("BuildAssetBundles returned null manifest");
        }

        private const string BundleCacheStampFilename = "bundle-set.txt";

        // A bundle's content depends on which other bundles are in the same build (an asset in no listed bundle is
        // copied into every bundle that uses it), so the cache only carries over between builds of the same set.
        private static void PrepareBundleCache(string cachePath, IEnumerable<AssetBundleBuild> builds)
        {
            var stamp = string.Join("\n", new[] { Application.unityVersion, BuildTarget.ToString() }
                .Concat(builds.Select(build => build.assetBundleName.ToLowerInvariant())
                    .OrderBy(name => name, StringComparer.Ordinal)));
            var stampPath = Path.Combine(cachePath, BundleCacheStampFilename);
            if (File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp)
                return;

            if (Directory.Exists(cachePath))
            {
                Debug.Log($"Bundle set changed since the last build; clearing the bundle cache at {cachePath}");
                Directory.Delete(cachePath, true);
            }
            Directory.CreateDirectory(cachePath);
            File.WriteAllText(stampPath, stamp);
        }

        private static BuildTarget BuildTarget
        {
            get
            {
#if UNITY_EDITOR_OSX
                return BuildTarget.StandaloneOSX;
#else
                return BuildTarget.StandaloneWindows;
#endif
            }
        }
        
        #endregion

    }
}