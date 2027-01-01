using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Build.Content;
using Unity.Content;
using Unity.IO.Archive;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LiveryWorkshop.EditorTests
{
    public sealed partial class LiveryBundleDependencyProbe : EditorWindow
    {
        private const string Version = "0.3.3";
        private const string SourceBundleName = "lwprobe-source";
        private const string DerivedBundleName = "lwprobe-derived";
        private const string SourceAddress = "probe-source.prefab";
        private const string DerivedAddress = "probe-derived.prefab";
        private const string FolderPreference = "LiveryWorkshop.BundleProbe.Folder";
        private string _folder = string.Empty;
        private string _status = "Create a source bundle, then build and verify the derived bundle.";

        [Serializable]
        private sealed class RunInfo
        {
            public string unityVersion;
            public string buildTarget;
            public string sourceAssetFolder;
            public string sourceMeshName;
        }

        [MenuItem("Tools/Livery Workshop/AssetBundle Dependency Test")]
        private static void Open()
        {
            var window = GetWindow<LiveryBundleDependencyProbe>("Bundle Dependency Test");
            window._exportMode = false;
        }

        private void OnEnable()
        {
            _folder = EditorPrefs.GetString(FolderPreference, string.Empty);
            minSize = new Vector2(560, 560);
            _realBundlePath = EditorPrefs.GetString(FolderPreference + ".RealBundle", string.Empty);
            _realPrefabAddress = EditorPrefs.GetString(FolderPreference + ".RealAddress", _realPrefabAddress);
        }

        private void OnGUI()
        {
            if (_exportMode) { DrawLiveryExport(); return; }
            Railroader.AssetTools.RailroaderADKToolsVersion.DrawHeader("AssetBundle Dependency Test");
            EditorGUILayout.LabelField("Probe version " + Version, EditorStyles.miniLabel);
            EditorGUILayout.HelpBox("Test 1: standard prefab save. Test 2: explicit external references. Test 3: real prefab meshes and supporting textures. No existing project or game assets are modified.", MessageType.Info);
            EditorGUILayout.LabelField("Test output folder (outside Assets)", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.SelectableLabel(_folder, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                if (GUILayout.Button("Open run...", GUILayout.Width(100)))
                {
                    string selected = EditorUtility.OpenFolderPanel("Open existing test run", _folder, string.Empty);
                    if (!string.IsNullOrEmpty(selected))
                    {
                        SetFolder(selected);
                    }
                }
            }
            if (GUILayout.Button("1. Create source bundle (new run)"))
            {
                string parent = EditorUtility.OpenFolderPanel("Choose output parent outside the Unity project", string.Empty, string.Empty);
                if (!string.IsNullOrEmpty(parent))
                {
                    try
                    {
                        RequireOutsideProject(parent);
                        SetFolder(Path.Combine(parent, "LWBundleProbe-" + Guid.NewGuid().ToString("N")));
                        Execute("CREATE SOURCE", CreateSource);
                    }
                    catch (Exception ex)
                    {
                        _status = ex.Message;
                        Debug.LogException(ex);
                    }
                }
            }
            using (new EditorGUI.DisabledScope(!File.Exists(Path.Combine(_folder, "Run.json"))))
            {
                if (GUILayout.Button("2. Build derived prefab from compiled bundle"))
                {
                    Execute("BUILD DERIVED", BuildDerived);
                }
                if (GUILayout.Button("3. Verify independent bundle loading"))
                {
                    Execute("VERIFY", Verify);
                }
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Test 2 — explicit build references", EditorStyles.boldLabel);
                if (GUILayout.Button("4. Build low-level control and external bundles"))
                {
                    Execute("TEST 2 BUILD", BuildLowLevel);
                }
                if (GUILayout.Button("5. Verify low-level bundles"))
                {
                    Execute("TEST 2 VERIFY", VerifyLowLevel);
                }
            }
            DrawRealTest();
            using (new EditorGUI.DisabledScope(!Directory.Exists(_folder)))
            {
                if (GUILayout.Button("Show output folder"))
                {
                    EditorUtility.RevealInFinder(_folder);
                }
            }
            EditorGUILayout.HelpBox(_status, MessageType.None);
        }

        private void SetFolder(string folder)
        {
            _folder = Path.GetFullPath(folder);
            EditorPrefs.SetString(FolderPreference, _folder);
        }

        private static void RequireOutsideProject(string folder)
        {
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(project, candidate, StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith(project + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Select a folder outside the Unity project.");
            }
        }

        private void Execute(string title, Action<StringBuilder> action)
        {
            var report = new StringBuilder();
            report.AppendLine("=== " + title + " | " + DateTime.UtcNow.ToString("O") + " ===");
            report.AppendLine("Unity: " + Application.unityVersion + "; target: " + EditorUserBuildSettings.activeBuildTarget);
            Application.LogCallback capture = (message, stack, type) =>
            {
                if (type == LogType.Warning || type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    report.AppendLine("Unity " + type + ": " + message);
                }
            };
            Application.logMessageReceived += capture;
            try
            {
                RequireOutsideProject(_folder);
                Directory.CreateDirectory(_folder);
                action(report);
                _status = title + " completed. See ProbeReport.txt for results (completion does not imply success).";
            }
            catch (Exception ex)
            {
                report.AppendLine("FAILED: " + ex);
                _status = title + " failed: " + ex.Message;
            }
            finally
            {
                Application.logMessageReceived -= capture;
                try
                {
                    RequireOutsideProject(_folder);
                    File.AppendAllText(Path.Combine(_folder, "ProbeReport.txt"), report.ToString() + Environment.NewLine);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
                Debug.Log("[Bundle Probe]\n" + report);
            }
        }

        private static string CreateScratchFolder()
        {
            string name = "__LWBundleProbe_" + Guid.NewGuid().ToString("N");
            string guid = AssetDatabase.CreateFolder("Assets", name);
            if (string.IsNullOrEmpty(guid))
            {
                throw new InvalidOperationException("Could not create isolated scratch asset folder.");
            }
            return "Assets/" + name;
        }

        private static void DeleteScratchFolder(string folder, StringBuilder report)
        {
            if (!string.IsNullOrEmpty(folder) && folder.StartsWith("Assets/__LWBundleProbe_", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(folder))
            {
                bool deleted = AssetDatabase.DeleteAsset(folder);
                AssetDatabase.Refresh();
                report.AppendLine("Deleted generated scratch assets: " + deleted + " (" + folder + ")");
                if (!deleted || AssetDatabase.IsValidFolder(folder))
                {
                    report.AppendLine("WARNING: scratch assets remain; do not treat the test as source-independent.");
                }
            }
        }

        private static Material CreateMaterial(string folder, string name, Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
            {
                shader = Shader.Find("Standard");
            }
            if (shader == null)
            {
                throw new InvalidOperationException("No URP/Lit or Standard shader found.");
            }
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            texture.name = name + "Texture";
            var pixels = new Color[16];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = color;
            }
            texture.SetPixels(pixels);
            texture.Apply();
            AssetDatabase.CreateAsset(texture, folder + "/" + name + "Texture.asset");
            var material = new Material(shader) { name = name };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
            AssetDatabase.CreateAsset(material, folder + "/" + name + ".mat");
            AssetDatabase.SaveAssetIfDirty(texture);
            AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        private static void BuildBundle(string output, string bundleName, string prefabPath, string address, StringBuilder report)
        {
            if (Directory.Exists(output))
            {
                throw new InvalidOperationException("Output directory already exists. Start a new run rather than overwriting an existing result: " + output);
            }
            Directory.CreateDirectory(output);
            var build = new AssetBundleBuild
            {
                assetBundleName = bundleName,
                assetNames = new[] { prefabPath },
                addressableNames = new[] { address }
            };
            AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(prefabPath));
            AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(output, new[] { build }, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle, EditorUserBuildSettings.activeBuildTarget);
            string path = Path.Combine(output, bundleName);
            if (manifest == null || !File.Exists(path))
            {
                throw new InvalidOperationException("BuildPipeline failed to produce " + path);
            }
            report.AppendLine("Bundle: " + path + " (" + new FileInfo(path).Length + " bytes)");
            report.AppendLine("Unity manifest dependencies: " + string.Join(", ", manifest.GetAllDependencies(bundleName)));
            string textManifest = path + ".manifest";
            if (File.Exists(textManifest))
            {
                report.AppendLine("Text manifest:\n" + File.ReadAllText(textManifest));
            }
        }

        private void CreateSource(StringBuilder report)
        {
            string scratch = CreateScratchFolder();
            GameObject root = null;
            try
            {
                string meshName = "LWProbeCustomMesh_" + Guid.NewGuid().ToString("N");
                var mesh = new Mesh { name = meshName };
                mesh.vertices = new[] { new Vector3(-1, 0, -0.5f), new Vector3(1, 0, -0.5f), new Vector3(0, 1.3f, -0.5f), new Vector3(0, 0.2f, 0.9f) };
                mesh.triangles = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 };
                mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, scratch + "/" + meshName + ".asset");
                AssetDatabase.SaveAssetIfDirty(mesh);
                Material material = CreateMaterial(scratch, "ProbeRed", Color.red);
                root = new GameObject("ProbeSource");
                root.AddComponent<MeshFilter>().sharedMesh = mesh;
                root.AddComponent<MeshRenderer>().sharedMaterial = material;
                string prefabPath = scratch + "/Source.prefab";
                if (PrefabUtility.SaveAsPrefabAsset(root, prefabPath) == null)
                {
                    throw new InvalidOperationException("Could not save the source prefab.");
                }
                BuildBundle(Path.Combine(_folder, "Source"), SourceBundleName, prefabPath, SourceAddress, report);
                var info = new RunInfo { unityVersion = Application.unityVersion, buildTarget = EditorUserBuildSettings.activeBuildTarget.ToString(), sourceAssetFolder = scratch, sourceMeshName = meshName };
                File.WriteAllText(Path.Combine(_folder, "Run.json"), JsonUtility.ToJson(info, true));
                report.AppendLine("Custom source mesh: " + meshName);
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                DeleteScratchFolder(scratch, report);
            }
        }

        private RunInfo ReadRun()
        {
            var info = JsonUtility.FromJson<RunInfo>(File.ReadAllText(Path.Combine(_folder, "Run.json")));
            if (info == null || string.IsNullOrEmpty(info.sourceMeshName) || string.IsNullOrEmpty(info.sourceAssetFolder))
            {
                throw new InvalidOperationException("Invalid Run.json.");
            }
            if (info.unityVersion != Application.unityVersion || info.buildTarget != EditorUserBuildSettings.activeBuildTarget.ToString())
            {
                throw new InvalidOperationException("Use the same Unity version and active build target as the source build.");
            }
            if (AssetDatabase.IsValidFolder(info.sourceAssetFolder) || AssetDatabase.FindAssets(info.sourceMeshName + " t:Mesh").Length > 0)
            {
                throw new InvalidOperationException("Original generated source assets still exist in the AssetDatabase. Use a clean second project or remove the probe's generated source assets.");
            }
            return info;
        }

        private static AssetBundle LoadBundle(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Bundle not found", path);
            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null) throw new InvalidOperationException("Unity could not load bundle: " + path);
            return bundle;
        }

        private static GameObject LoadPrefab(AssetBundle bundle, string address)
        {
            GameObject prefab = bundle.LoadAsset<GameObject>(address);
            if (prefab == null) throw new InvalidOperationException("Prefab not found: " + address);
            return prefab;
        }

        private static Mesh Describe(GameObject root, string label, StringBuilder report)
        {
            MeshFilter filter = root.GetComponentInChildren<MeshFilter>(true);
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            MeshRenderer renderer = root.GetComponentInChildren<MeshRenderer>(true);
            Material mat = renderer != null ? renderer.sharedMaterial : null;
            report.AppendLine(label + ": mesh=" + (mesh == null ? "NULL" : mesh.name + " (id=" + mesh.GetInstanceID() + ", vertices=" + mesh.vertexCount + ", persistent=" + EditorUtility.IsPersistent(mesh) + ", assetPath='" + AssetDatabase.GetAssetPath(mesh) + "')"));
            report.AppendLine(label + ": material=" + (mat == null ? "NULL" : mat.name + " (id=" + mat.GetInstanceID() + ")"));
            Texture texture = GetColorTexture(mat);
            report.AppendLine(label + ": texture=" + (texture == null ? "NULL" : texture.name + " (id=" + texture.GetInstanceID() + ")"));
            if (texture is Texture2D readable && readable.isReadable)
            {
                report.AppendLine(label + ": pixel=" + readable.GetPixel(0, 0));
            }
            if (mesh != null)
            {
                bool found = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long localId);
                report.AppendLine(label + ": AssetDatabase identifier found=" + found + "; GUID=" + guid + "; localId=" + localId);
            }
            return mesh;
        }

        private static Texture GetColorTexture(Material material)
        {
            if (material == null) return null;
            if (material.HasProperty("_BaseMap")) return material.GetTexture("_BaseMap");
            if (material.HasProperty("_MainTex")) return material.GetTexture("_MainTex");
            return null;
        }

        private void BuildDerived(StringBuilder report)
        {
            RunInfo info = ReadRun();
            report.AppendLine("Original source assets absent from AssetDatabase.");
            string scratch = null;
            AssetBundle source = null;
            GameObject clone = null;
            try
            {
                source = LoadBundle(Path.Combine(_folder, "Source", SourceBundleName));
                GameObject original = LoadPrefab(source, SourceAddress);
                Mesh originalMesh = Describe(original, "Source bundle prefab", report);
                if (originalMesh == null || originalMesh.name != info.sourceMeshName)
                {
                    throw new InvalidOperationException("Source control mesh missing or unexpected.");
                }
                scratch = CreateScratchFolder();
                Material blue = CreateMaterial(scratch, "ProbeBlue", Color.blue);
                clone = Object.Instantiate(original);
                clone.name = "ProbeDerived";
                if (PrefabUtility.IsPartOfPrefabInstance(clone))
                {
                    PrefabUtility.UnpackPrefabInstance(clone, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                }
                clone.GetComponentInChildren<MeshRenderer>(true).sharedMaterial = blue;
                Mesh cloneMesh = Describe(clone, "Derived clone before save", report);
                report.AppendLine("Clone shares original mesh: " + (cloneMesh != null && cloneMesh == originalMesh));
                string path = scratch + "/Derived.prefab";
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(clone, path);
                if (saved == null) throw new InvalidOperationException("SaveAsPrefabAsset returned null.");
                Mesh savedMesh = Describe(saved, "Saved derived prefab", report);
                report.AppendLine("Saved prefab shares original mesh: " + (savedMesh != null && savedMesh == originalMesh));
                AssetDatabase.SaveAssetIfDirty(saved);
                File.Copy(Path.GetFullPath(Path.Combine(Application.dataPath, "..", path)), Path.Combine(_folder, "DerivedPrefab.snapshot"), true);
                report.AppendLine("AssetDatabase dependencies: " + string.Join(", ", AssetDatabase.GetDependencies(path, true)));
                BuildBundle(Path.Combine(_folder, "Derived"), DerivedBundleName, path, DerivedAddress, report);
                report.AppendLine("Derived build returned successfully; this is NOT proof of a usable external reference.");
            }
            finally
            {
                if (clone != null) Object.DestroyImmediate(clone);
                try
                {
                    DeleteScratchFolder(scratch, report);
                }
                finally
                {
                    if (source != null) source.Unload(true);
                }
            }
        }

        private const string ControlBundleName = "lwprobe-lowlevel-control";
        private const string ExternalBundleName = "lwprobe-lowlevel-external";
        private const string PlaceholderName = "LWProbePlaceholderMesh";

        private static string GetSerializedFileName(string bundlePath, StringBuilder report)
        {
            // Use Unity's archive reader, not a guess based on the public bundle name.
            var ns = ContentNamespace.GetOrCreateNamespace("LWBundleProbe");
            ArchiveHandle handle = ArchiveFileInterface.MountAsync(ns, bundlePath, Guid.NewGuid().ToString("N") + ":");
            handle.JobHandle.Complete();
            try
            {
                report.AppendLine("Archive mount status: " + handle.Status);
                var files = handle.GetFileInfo();
                var candidates = new List<string>();
                foreach (var file in files)
                {
                    string name = file.Filename.ToString();
                    report.AppendLine("Archive entry: " + name);
                    if (name.StartsWith("CAB-", StringComparison.OrdinalIgnoreCase) && name.IndexOf('.') < 0)
                    {
                        candidates.Add(name);
                    }
                }
                if (candidates.Count != 1)
                {
                    throw new InvalidOperationException("Expected exactly one CAB serialized file in the source bundle.");
                }
                return candidates[0];
            }
            finally
            {
                handle.Unmount().Complete();
            }
        }

        private void BuildLowLevel(StringBuilder report)
        {
            RunInfo info = ReadRun();
            string sourcePath = Path.Combine(_folder, "Source", SourceBundleName);
            string output = Path.Combine(_folder, "LowLevel");
            if (Directory.Exists(output))
            {
                throw new InvalidOperationException("LowLevel output already exists. Rename it outside Unity or create a new run to retry.");
            }
            string cab = GetSerializedFileName(sourcePath, report);
            string externalName = "archive:/" + cab + "/" + cab;
            long sourceId;
            AssetBundle source = null;
            GameObject clone = null;
            string scratch = null;
            try
            {
                source = LoadBundle(sourcePath);
                GameObject original = LoadPrefab(source, SourceAddress);
                Mesh mesh = Describe(original, "Compiled source", report);
                if (mesh == null || mesh.name != info.sourceMeshName ||
                    !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string sourceGuid, out sourceId) || sourceId == 0)
                {
                    throw new InvalidOperationException("Could not identify the compiled source mesh.");
                }
                report.AppendLine("External destination: " + externalName + " / " + sourceId + "; source GUID: " + sourceGuid);
                scratch = CreateScratchFolder();
                // Deliberately different geometry: the control has three vertices, the source four.
                var placeholder = new Mesh { name = PlaceholderName };
                placeholder.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                placeholder.triangles = new[] { 0, 1, 2 };
                placeholder.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
                placeholder.RecalculateNormals();
                placeholder.RecalculateBounds();
                string meshPath = scratch + "/Placeholder.asset";
                AssetDatabase.CreateAsset(placeholder, meshPath);
                Material blue = CreateMaterial(scratch, "ProbeBlue", Color.blue);
                clone = Object.Instantiate(original);
                clone.name = "ProbeDerived";
                if (PrefabUtility.IsPartOfPrefabInstance(clone))
                {
                    PrefabUtility.UnpackPrefabInstance(clone, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                }
                clone.GetComponentInChildren<MeshFilter>(true).sharedMesh = placeholder;
                clone.GetComponentInChildren<MeshRenderer>(true).sharedMaterial = blue;
                string prefabPath = scratch + "/Derived.prefab";
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(clone, prefabPath);
                if (saved == null || Describe(saved, "Saved placeholder prefab", report) != placeholder)
                {
                    throw new InvalidOperationException("Placeholder prefab did not retain its valid local mesh reference.");
                }
                AssetDatabase.SaveAssetIfDirty(placeholder);
                AssetDatabase.SaveAssetIfDirty(saved);
                Object.DestroyImmediate(clone);
                clone = null;
                source.Unload(true);
                source = null;
                report.AppendLine("Source bundle unloaded before both low-level writes.");
                Directory.CreateDirectory(output);
                WriteLowLevelBundle(output, ControlBundleName, prefabPath, meshPath, null, 0, report);
                WriteLowLevelBundle(output, ExternalBundleName, prefabPath, meshPath, externalName, sourceId, report);
                report.AppendLine("Both writes returned. Restart Unity and use button 5 for actual verification.");
            }
            finally
            {
                if (clone != null) Object.DestroyImmediate(clone);
                if (source != null) source.Unload(true);
                DeleteScratchFolder(scratch, report);
            }
        }

        private static void WriteLowLevelBundle(string output, string bundleName, string prefabPath, string meshPath,
            string externalName, long externalId, StringBuilder report)
        {
            bool external = externalName != null;
            report.AppendLine("--- " + bundleName + " ---");
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            var guid = new GUID(AssetDatabase.AssetPathToGUID(prefabPath));
            var meshGuid = new GUID(AssetDatabase.AssetPathToGUID(meshPath));
            ObjectIdentifier[] included = ContentBuildInterface.GetPlayerObjectIdentifiersInAsset(guid, target);
            ObjectIdentifier[] meshObjects = ContentBuildInterface.GetPlayerObjectIdentifiersInAsset(meshGuid, target);
            if (included.Length == 0 || meshObjects.Length != 1)
            {
                throw new InvalidOperationException("Unexpected prefab or placeholder identifier inventory.");
            }
            ObjectIdentifier placeholder = meshObjects[0];
            ObjectIdentifier[] dependencies = ContentBuildInterface.GetPlayerDependenciesForObjects(included, target, null);
            if (!dependencies.Contains(placeholder))
            {
                throw new InvalidOperationException("Unity did not discover the placeholder in the prefab dependency list.");
            }
            var allObjects = included.Concat(dependencies).Distinct().ToArray();
            var serialized = new List<SerializationInfo>();
            string cab = "CAB-" + Guid.NewGuid().ToString("N");
            string internalName = "archive:/" + cab + "/" + cab;
            long index = 3;
            foreach (ObjectIdentifier identifier in allObjects)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(identifier.guid);
                string filePath = identifier.filePath ?? string.Empty;
                // Engine-owned resources are handled by the player, not copied into the probe.
                if (IsBuiltinResource(assetPath) || IsBuiltinResource(filePath))
                {
                    report.AppendLine("Engine resource (not serialized): " + identifier);
                    continue;
                }
                if (external && identifier.Equals(placeholder))
                {
                    report.AppendLine("External mapping (not serialized): " + identifier + " => " + externalName + " / " + externalId);
                    continue;
                }
                serialized.Add(new SerializationInfo { serializationObject = identifier, serializationIndex = index++ });
                report.AppendLine("Local object: " + identifier + " (" + assetPath + ")");
            }
            string raw = Path.Combine(output, bundleName + "-serialized");
            Directory.CreateDirectory(raw);
            var settings = new BuildSettings
            {
                target = target,
                group = BuildPipeline.GetBuildTargetGroup(target)
            };
            var globalUsage = ContentBuildInterface.GetGlobalUsageFromActiveScene(target);
            using (var usage = new BuildUsageTagSet())
            using (var map = new BuildReferenceMap())
            {
                ContentBuildInterface.CalculateBuildUsageTags(included, dependencies, globalUsage, usage);
                map.AddMappings(internalName, serialized.ToArray());
                if (external)
                {
                    map.AddMapping(externalName, externalId, placeholder);
                }
                var loadInfo = new AssetLoadInfo
                {
                    asset = guid,
                    address = DerivedAddress,
                    includedObjects = included.ToList(),
                    referencedObjects = dependencies.Except(included).ToList()
                };
                var command = new WriteCommand
                {
                    internalName = internalName,
                    fileName = cab,
                    serializeObjects = serialized
                };
                report.AppendLine("WriteSerializedFile: " + serialized.Count + " local objects; placeholder included=" + serialized.Any(x => x.serializationObject.Equals(placeholder)));
                WriteResult result = ContentBuildInterface.WriteSerializedFile(raw, new WriteParameters
                {
                    writeCommand = command,
                    settings = settings,
                    globalUsage = globalUsage,
                    usageSet = usage,
                    referenceMap = map,
                    bundleInfo = new AssetBundleInfo { bundleName = bundleName, bundleAssets = new List<AssetLoadInfo> { loadInfo } }
                });
                var files = result.resourceFiles.ToArray();
                if (files.Length == 0) throw new InvalidOperationException("Unity returned no serialized resource files.");
                string destination = Path.Combine(output, bundleName);
                uint crc = ContentBuildInterface.ArchiveAndCompress(files, destination, BuildCompression.LZ4);
                if (!File.Exists(destination)) throw new InvalidOperationException("ArchiveAndCompress did not produce the bundle.");
                report.AppendLine("Wrote bundle: " + destination + " (" + new FileInfo(destination).Length + " bytes), CRC=" + crc);
            }
        }

        private static bool IsBuiltinResource(string path)
        {
            return string.Equals(path, "library/unity default resources", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "library/unity editor resources", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "resources/unity_builtin_extra", StringComparison.OrdinalIgnoreCase);
        }

        private void VerifyLowLevel(StringBuilder report)
        {
            ReadRun();
            string output = Path.Combine(_folder, "LowLevel");
            AssetBundle control = null;
            bool controlPassed = false;
            try
            {
                control = LoadBundle(Path.Combine(output, ControlBundleName));
                GameObject prefab = LoadPrefab(control, DerivedAddress);
                Mesh mesh = Describe(prefab, "Low-level local control", report);
                Texture texture = GetColorTexture(prefab.GetComponentInChildren<MeshRenderer>(true).sharedMaterial);
                controlPassed = mesh != null && mesh.vertexCount == 3 && texture != null && texture.name == "ProbeBlueTexture";
                report.AppendLine("Control retains local placeholder and blue texture: " + controlPassed);
            }
            catch (Exception ex)
            {
                report.AppendLine("Local control failed: " + ex);
            }
            finally
            {
                if (control != null) control.Unload(true);
            }
            if (!controlPassed)
            {
                report.AppendLine("WARNING: Low-level control did not pass; a failure of the external build is inconclusive.");
            }
            VerifyExternal(report, Path.Combine(output, ExternalBundleName));
        }

        private void Verify(StringBuilder report)
        {
            VerifyExternal(report, Path.Combine(_folder, "Derived", DerivedBundleName));
        }

        private void VerifyExternal(StringBuilder report, string derivedPath)
        {
            RunInfo info = ReadRun();
            string sourcePath = Path.Combine(_folder, "Source", SourceBundleName);
            AssetBundle source = null;
            AssetBundle derived = null;
            bool standaloneMesh = false;
            bool standaloneChecked = false;
            bool sourceAlreadyMounted = false;
            foreach (AssetBundle mounted in AssetBundle.GetAllLoadedAssetBundles())
            {
                if (mounted.name.IndexOf(SourceBundleName, StringComparison.OrdinalIgnoreCase) >= 0 || mounted.name.IndexOf(DerivedBundleName, StringComparison.OrdinalIgnoreCase) >= 0 || mounted.name.IndexOf("lwprobe-lowlevel", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    sourceAlreadyMounted = true;
                }
            }
            if (sourceAlreadyMounted) throw new InvalidOperationException("A probe bundle is already mounted. Restart Unity before verification.");
            try
            {
                derived = LoadBundle(derivedPath);
                GameObject prefab = LoadPrefab(derived, DerivedAddress);
                standaloneMesh = Describe(prefab, "Derived alone (source unmounted)", report) != null;
                standaloneChecked = true;
            }
            catch (Exception ex)
            {
                report.AppendLine("Derived-alone load failed: " + ex.Message);
            }
            finally
            {
                if (derived != null) derived.Unload(true);
                derived = null;
            }
            try
            {
                source = LoadBundle(sourcePath);
                GameObject sourcePrefab = LoadPrefab(source, SourceAddress);
                Mesh sourceMesh = Describe(sourcePrefab, "Source mounted first", report);
                derived = LoadBundle(derivedPath);
                GameObject derivedPrefab = LoadPrefab(derived, DerivedAddress);
                Mesh derivedMesh = Describe(derivedPrefab, "Derived with source mounted", report);
                var sourceMaterial = sourcePrefab.GetComponentInChildren<MeshRenderer>(true).sharedMaterial;
                var derivedMaterial = derivedPrefab.GetComponentInChildren<MeshRenderer>(true).sharedMaterial;
                Texture red = GetColorTexture(sourceMaterial);
                Texture blue = GetColorTexture(derivedMaterial);
                bool sameMesh = sourceMesh != null && derivedMesh != null && sourceMesh == derivedMesh && sourceMesh.name == info.sourceMeshName;
                bool independentMaterials = sourceMaterial != null && derivedMaterial != null && sourceMaterial != derivedMaterial && red != null && blue != null && red != blue && red.name == "ProbeRedTexture" && blue.name == "ProbeBlueTexture";
                report.AppendLine("Same Unity mesh object with both bundles loaded: " + sameMesh);
                report.AppendLine("Independent red/blue materials and textures: " + independentMaterials);
                report.AppendLine("Derived-alone mesh check completed: " + standaloneChecked + "; mesh present: " + standaloneMesh);
                report.AppendLine("Addressable Mesh assets in derived bundle (NOT a complete serialized inventory): " + derived.LoadAllAssets<Mesh>().Length);
                report.AppendLine(sameMesh && independentMaterials && standaloneChecked && !standaloneMesh
                    ? "RESULT: External mesh reference behavior demonstrated. Independent binary inspection still needed to prove no embedded mesh payload."
                    : "RESULT: This build has not demonstrated the desired external mesh reference behavior.");
            }
            finally
            {
                if (derived != null) derived.Unload(true);
                if (source != null) source.Unload(true);
            }
        }
        private const string RealAddress = "probe-real-derived.prefab";
        private const string RealBundleName = "lwprobe-real-external";
        private string _realBundlePath = string.Empty;
        private string _realPrefabAddress = "assets/assetpacks/ipdboxcar/sclripd.prefab";

        [Serializable]
        private sealed class RealRunInfo
        {
            public string sourcePath;
            public string sourceAddress;
            public string sourceHash;
            public string unityVersion;
            public string buildTarget;
        }

        private sealed class ExternalAsset
        {
            public Object Placeholder;
            public long SourceId;
            public string SourceName;
        }

        private string GetSourceBundlePickerDirectory()
        {
            // A first-time user has no saved bundle path. A persisted path can
            // also be invalid or point to a directory that no longer exists.
            if (!string.IsNullOrWhiteSpace(_realBundlePath))
            {
                try
                {
                    string directory = Path.GetDirectoryName(_realBundlePath);
                    if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    {
                        return directory;
                    }
                }
                catch (ArgumentException)
                {
                    // Invalid path: fall back to the project Assets directory.
                }
                catch (NotSupportedException)
                {
                    // Unsupported path syntax: use the same fallback.
                }
                catch (PathTooLongException)
                {
                    // An outdated preference should not prevent opening the picker.
                }
            }

            return Application.dataPath;
        }

        private void DrawRealTest()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Test 3 — real prefab, external meshes and textures", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.SelectableLabel(_realBundlePath, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                if (GUILayout.Button("Source bundle...", GUILayout.Width(125)))
                {
                    string selected = EditorUtility.OpenFilePanel("Choose original compiled Bundle", GetSourceBundlePickerDirectory(), string.Empty);
                    if (!string.IsNullOrEmpty(selected))
                    {
                        _realBundlePath = selected;
                        EditorPrefs.SetString(FolderPreference + ".RealBundle", selected);
                    }
                }
            }
            EditorGUI.BeginChangeCheck();
            _realPrefabAddress = EditorGUILayout.TextField("Prefab address", _realPrefabAddress);
            if (EditorGUI.EndChangeCheck()) EditorPrefs.SetString(FolderPreference + ".RealAddress", _realPrefabAddress);
            using (new EditorGUI.DisabledScope(!File.Exists(_realBundlePath) || string.IsNullOrWhiteSpace(_realPrefabAddress)))
            {
                if (GUILayout.Button("6. Build real prefab external bundle (new run)"))
                {
                    string parent = EditorUtility.OpenFolderPanel("Choose output parent outside Unity project", string.Empty, string.Empty);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        try
                        {
                            RequireOutsideProject(parent);
                            SetFolder(Path.Combine(parent, "LWBundleProbe-Real-" + Guid.NewGuid().ToString("N")));
                            Execute("TEST 3 BUILD", BuildReal);
                        }
                        catch (Exception ex)
                        {
                            _status = ex.Message;
                            Debug.LogException(ex);
                        }
                    }
                }
            }
            using (new EditorGUI.DisabledScope(!File.Exists(Path.Combine(_folder, "RealRun.json"))))
            {
                if (GUILayout.Button("7. Verify real prefab external bundle")) Execute("TEST 3 VERIFY", VerifyReal);
            }
        }

        private static string HashFile(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty);
            }
        }

        private static void RequireNoLoadedBundles()
        {
            var loaded = AssetBundle.GetAllLoadedAssetBundles().ToArray();
            if (loaded.Length != 0)
            {
                throw new InvalidOperationException("Restart Unity and close any bundle preview tools. Already mounted: " + string.Join(", ", loaded.Select(x => x.name)));
            }
        }

        private static void RequireSupportedPrefab(GameObject prefab)
        {
            foreach (Component component in prefab.GetComponentsInChildren<Component>(true))
            {
                if (component == null) throw new InvalidOperationException("Source prefab has a missing script.");
                if (!(component is Transform || component is MeshFilter || component is MeshRenderer ||
                    component is BoxCollider || component is MeshCollider))
                {
                    throw new InvalidOperationException("Test 3 supports simple rolling-stock prefabs only. Unsupported component: " + component.GetType().FullName);
                }
            }
        }

        private static Object MakeExternalPlaceholder(Object source, string scratch, Dictionary<Object, ExternalAsset> externals, StringBuilder report)
        {
            if (source == null) throw new InvalidOperationException("Cannot map a missing source asset.");
            if (externals.TryGetValue(source, out ExternalAsset existing)) return existing.Placeholder;
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string sourceGuid, out long id) || id == 0 ||
                sourceGuid != "00000000000000000000000000000000" || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(source)))
            {
                throw new InvalidOperationException("Source asset lacks an unambiguous compiled object ID: " + source.name);
            }
            // Only the selected source bundle is mounted, and its archive must contain one CAB.
            if (externals.Values.Any(x => x.SourceId == id)) throw new InvalidOperationException("Duplicate compiled object ID: " + id);
            Object placeholder;
            string name = "LWExternal_" + externals.Count.ToString("D4");
            if (source is Mesh sourceMesh)
            {
                var mesh = new Mesh { name = name };
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.subMeshCount = Math.Max(1, sourceMesh.subMeshCount);
                for (int i = 0; i < mesh.subMeshCount; i++) mesh.SetTriangles(new[] { 0, 1, 2 }, i);
                mesh.RecalculateBounds();
                placeholder = mesh;
            }
            else if (source is Texture2D)
            {
                var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = name };
                texture.SetPixels(Enumerable.Repeat(Color.gray, 16).ToArray());
                texture.Apply();
                placeholder = texture;
            }
            else if (source is AnimationClip clip)
            {
                placeholder = new AnimationClip { name = name, legacy = clip.legacy };
            }
            else
            {
                throw new InvalidOperationException("Unsupported external asset type: " + source.GetType().FullName);
            }
            string extension = placeholder is AnimationClip ? ".anim" : ".asset";
            AssetDatabase.CreateAsset(placeholder, scratch + "/" + name + extension);
            AssetDatabase.SaveAssetIfDirty(placeholder);
            externals.Add(source, new ExternalAsset { Placeholder = placeholder, SourceId = id, SourceName = source.name });
            report.AppendLine("External " + source.GetType().Name + " '" + source.name + "' => " + name + " / " + id);
            return placeholder;
        }

        private static bool IsUsableLocalShader(Shader shader, Dictionary<string, SavedTextureSlot> slots)
        {
            if (shader == null || shader.name == "Hidden/InternalErrorShader" ||
                string.IsNullOrEmpty(AssetDatabase.GetAssetPath(shader)))
            {
                return false;
            }

            return slots.Values.Where(slot => slot.Texture != null)
                .All(slot => shader.FindPropertyIndex(slot.Name) >= 0);
        }

        private static Shader FindLocalShader(Material source, Dictionary<string, SavedTextureSlot> slots, StringBuilder report)
        {
            Shader original = source.shader;
            bool unresolved = original == null || original.name == "Hidden/InternalErrorShader";
            if (IsUsableLocalShader(original, slots))
            {
                return original;
            }

            // The SCL boxcar inspection in the game identified the Standard Car Metallic
            // shader. In this standalone Editor probe, the shared shader can resolve to
            // InternalErrorShader instead. Recover the actual installed ADK shader.
            bool metallic = slots.TryGetValue("_MetallicGlossMap", out SavedTextureSlot metal) && metal.Texture != null;
            bool specular = slots.TryGetValue("_SpecGlossMap", out SavedTextureSlot spec) && spec.Texture != null;

            if (unresolved && metallic == specular)
            {
                throw new InvalidOperationException("Cannot identify the missing source shader on " + source.name);
            }

            if (unresolved)
            {
                Shader resolved = Railroader.AssetTools.RailroaderAssetPackTools.FindCarShader(specular);
                report.AppendLine("Missing source shader on " + source.name + "; ADK resolver returned '" +
                    (resolved == null ? "NULL" : resolved.name) + "' at '" + (resolved == null ? string.Empty : AssetDatabase.GetAssetPath(resolved)) + "'.");
                if (IsUsableLocalShader(resolved, slots))
                {
                    return resolved;
                }
            }

            // Prefer a persistent project asset over a similarly named loaded bundle object.
            var candidates = new List<Shader>();
            foreach (string guid in AssetDatabase.FindAssets("t:Shader")
                .Concat(AssetDatabase.FindAssets("t:ShaderGraph")).Distinct())
            {
                Shader candidate = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid));
                if (!IsUsableLocalShader(candidate, slots))
                {
                    continue;
                }

                if (!unresolved && candidate.name == original.name)
                {
                    return candidate;
                }

                if (unresolved && candidate.name.IndexOf("Railroader/Standard Car", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    candidate.FindPropertyIndex(specular ? "_SpecGlossMap" : "_MetallicGlossMap") >= 0)
                {
                    candidates.Add(candidate);
                }
            }

            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            throw new InvalidOperationException("No unambiguous usable project shader for " + source.name +
                "; source shader=" + (original == null ? "NULL" : original.name) +
                "; required texture properties=" + string.Join(", ", slots.Values.Where(slot => slot.Texture != null).Select(slot => slot.Name)) +
                "; matching candidates=" + string.Join(", ", candidates.Select(candidate => candidate.name)));
        }

        private static Texture2D CreateRealColor(string scratch, int index, Color color)
        {
            string name = "LWTest3Color_" + index.ToString("D3");
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, true, false) { name = name };
            texture.SetPixels(Enumerable.Repeat(color, 256).ToArray());
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, scratch + "/" + name + ".asset");
            AssetDatabase.SaveAssetIfDirty(texture);
            return texture;
        }

        private sealed class SavedTextureSlot
        {
            public string Name;
            public Texture Texture;
            public Vector2 Scale;
            public Vector2 Offset;
        }

        private static SerializedProperty SavedTextureArray(SerializedObject material)
        {
            SerializedProperty array = material.FindProperty("m_SavedProperties.m_TexEnvs");
            if (array == null || !array.isArray)
                throw new InvalidOperationException("Cannot inspect serialized material texture entries.");
            return array;
        }

        private static Dictionary<string, SavedTextureSlot> ReadSavedTextures(Material material)
        {
            var result = new Dictionary<string, SavedTextureSlot>(StringComparer.Ordinal);
            using (var serialized = new SerializedObject(material))
            {
                SerializedProperty array = SavedTextureArray(serialized);
                for (int i = 0; i < array.arraySize; i++)
                {
                    SerializedProperty pair = array.GetArrayElementAtIndex(i);
                    SerializedProperty key = pair.FindPropertyRelative("first");
                    SerializedProperty value = pair.FindPropertyRelative("second");
                    if (key == null || value == null)
                        throw new InvalidOperationException("Unexpected serialized texture entry layout on " + material.name);
                    var slot = new SavedTextureSlot
                    {
                        Name = key.stringValue,
                        Texture = value.FindPropertyRelative("m_Texture").objectReferenceValue as Texture,
                        Scale = value.FindPropertyRelative("m_Scale").vector2Value,
                        Offset = value.FindPropertyRelative("m_Offset").vector2Value
                    };
                    result.Add(slot.Name, slot);
                }
            }
            return result;
        }

        private static void WriteSavedTextures(Material material, IEnumerable<SavedTextureSlot> slots)
        {
            using (var serialized = new SerializedObject(material))
            {
                SerializedProperty array = SavedTextureArray(serialized);
                SavedTextureSlot[] entries = slots.ToArray();
                array.arraySize = entries.Length;
                for (int i = 0; i < entries.Length; i++)
                {
                    SerializedProperty pair = array.GetArrayElementAtIndex(i);
                    pair.FindPropertyRelative("first").stringValue = entries[i].Name;
                    SerializedProperty value = pair.FindPropertyRelative("second");
                    value.FindPropertyRelative("m_Texture").objectReferenceValue = entries[i].Texture;
                    value.FindPropertyRelative("m_Scale").vector2Value = entries[i].Scale;
                    value.FindPropertyRelative("m_Offset").vector2Value = entries[i].Offset;
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private static string ColorProperty(Dictionary<string, SavedTextureSlot> slots)
        {
            foreach (string name in new[] { "_MainTex", "_BaseMap" })
            {
                if (slots.TryGetValue(name, out SavedTextureSlot slot) && slot.Texture != null)
                    return name;
            }
            return null;
        }

        private static bool IsColorSlot(SavedTextureSlot slot, string colorProperty, Texture originalColor)
        {
            return slot.Name == colorProperty ||
                ((slot.Name == "_MainTex" || slot.Name == "_BaseMap") && slot.Texture == originalColor);
        }

        private static void DescribeSavedTextures(Material material, Dictionary<string, SavedTextureSlot> slots, StringBuilder report)
        {
            report.AppendLine("Material inspection: '" + material.name + "'; shader=" +
                (material.shader == null ? "NULL" : material.shader.name));
            report.AppendLine("  Shader-exposed texture properties: " + string.Join(", ", material.GetTexturePropertyNames()));
            foreach (SavedTextureSlot slot in slots.Values)
            {
                report.AppendLine("  Saved " + slot.Name + " = " +
                    (slot.Texture == null ? "NULL" : slot.Texture.name + " (" + slot.Texture.width + "x" + slot.Texture.height + ")") +
                    "; shader exposes=" + material.HasProperty(slot.Name) + "; scale=" + slot.Scale + "; offset=" + slot.Offset);
            }
        }

        private static Material MakeRealMaterial(Material source, string scratch, int index, Dictionary<Object, ExternalAsset> externals, StringBuilder report)
        {
            if (source == null) throw new InvalidOperationException("A renderer has a null material.");
            Dictionary<string, SavedTextureSlot> sourceSlots = ReadSavedTextures(source);
            DescribeSavedTextures(source, sourceSlots, report);
            string colorProperty = ColorProperty(sourceSlots);
            if (colorProperty == null)
                throw new InvalidOperationException("No assigned _MainTex or _BaseMap in serialized material data on " + source.name);
            Texture originalColor = sourceSlots[colorProperty].Texture;
            Shader shader = FindLocalShader(source, sourceSlots, report);
            var material = new Material(shader);
            material.CopyPropertiesFromMaterial(source);
            material.shader = shader;
            foreach (SavedTextureSlot slot in sourceSlots.Values)
            {
                if (slot.Texture != null && !material.HasProperty(slot.Name))
                    throw new InvalidOperationException("Resolved shader lacks assigned texture property: " + shader.name + " / " + slot.Name);
            }
            report.AppendLine("Resolved local shader: " + shader.name + " at " + AssetDatabase.GetAssetPath(shader));
            material.name = "LWTest3Material_" + index.ToString("D3");
            Texture2D color = CreateRealColor(scratch, index, index % 2 == 0 ? Color.magenta : Color.cyan);
            var replacements = new List<SavedTextureSlot>();
            foreach (SavedTextureSlot slot in sourceSlots.Values)
            {
                Texture replacement = slot.Texture;
                if (replacement != null)
                {
                    replacement = IsColorSlot(slot, colorProperty, originalColor)
                        ? color
                        : (Texture)MakeExternalPlaceholder(replacement, scratch, externals, report);
                }
                replacements.Add(new SavedTextureSlot
                {
                    Name = slot.Name,
                    Texture = replacement,
                    Scale = slot.Scale,
                    Offset = slot.Offset
                });
            }
            // Shared or stripped shaders may not expose the serialized texture slots in the Editor.
            // Preserve the actual serialized material data rather than guessing from HasProperty.
            WriteSavedTextures(material, replacements);
            report.AppendLine("Local shader exposes color property: " + material.HasProperty(colorProperty));
            // Saved material properties may include textures no longer exposed by the active shader.
            // Remap these as well instead of allowing invalid GUIDs to leak into the asset.
            using (var serialized = new SerializedObject(material))
            {
                SerializedProperty property = serialized.GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    Object reference = property.objectReferenceValue;
                    if (reference == null || !EditorUtility.IsPersistent(reference) || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(reference))) continue;
                    if (!(reference is Texture2D)) throw new InvalidOperationException("Unexpected external material reference: " + property.propertyPath + " / " + reference.name);
                    property.objectReferenceValue = MakeExternalPlaceholder(reference, scratch, externals, report);
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.CreateAsset(material, scratch + "/" + material.name + ".mat");
            AssetDatabase.SaveAssetIfDirty(material);
            Dictionary<string, SavedTextureSlot> savedSlots = ReadSavedTextures(material);
            foreach (SavedTextureSlot expected in replacements)
            {
                if (!savedSlots.TryGetValue(expected.Name, out SavedTextureSlot saved) ||
                    saved.Texture != expected.Texture || saved.Scale != expected.Scale || saved.Offset != expected.Offset)
                    throw new InvalidOperationException("Saved material lost texture slot: " + source.name + " / " + expected.Name);
            }
            report.AppendLine("Material '" + source.name + "' => " + material.name + "; color property=" + colorProperty + "; shader=" + shader.name + " (local project shader)");
            return material;
        }

        private void BuildReal(StringBuilder report)
        {
            RequireNoLoadedBundles();
            string sourcePath = Path.GetFullPath(_realBundlePath);
            string sourceHash = HashFile(sourcePath);
            string cab = GetSerializedFileName(sourcePath, report);
            string externalName = "archive:/" + cab + "/" + cab;
            string scratch = null;
            AssetBundle source = null;
            GameObject clone = null;
            try
            {
                source = LoadBundle(sourcePath);
                report.AppendLine("Source bundle: " + sourcePath + "; SHA256=" + sourceHash);
                report.AppendLine("Addressable assets: " + string.Join(", ", source.GetAllAssetNames()));
                GameObject original = LoadPrefab(source, _realPrefabAddress.Trim());
                RequireSupportedPrefab(original);
                scratch = CreateScratchFolder();
                clone = Object.Instantiate(original);
                clone.name = "Derived";
                if (PrefabUtility.IsPartOfPrefabInstance(clone)) PrefabUtility.UnpackPrefabInstance(clone, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var externals = new Dictionary<Object, ExternalAsset>();
                var materials = new Dictionary<Material, Material>();
                foreach (MeshFilter filter in clone.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (filter.sharedMesh != null) filter.sharedMesh = (Mesh)MakeExternalPlaceholder(filter.sharedMesh, scratch, externals, report);
                }
                foreach (MeshCollider collider in clone.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.sharedMesh != null) collider.sharedMesh = (Mesh)MakeExternalPlaceholder(collider.sharedMesh, scratch, externals, report);
                }
                foreach (MeshRenderer renderer in clone.GetComponentsInChildren<MeshRenderer>(true))
                {
                    Material[] slots = renderer.sharedMaterials;
                    for (int i = 0; i < slots.Length; i++)
                    {
                        Material originalMaterial = slots[i];
                        if (originalMaterial == null) throw new InvalidOperationException("Null material slot on " + renderer.name);
                        if (!materials.TryGetValue(originalMaterial, out Material replacement))
                        {
                            replacement = MakeRealMaterial(originalMaterial, scratch, materials.Count, externals, report);
                            materials.Add(originalMaterial, replacement);
                        }
                        slots[i] = replacement;
                    }
                    renderer.sharedMaterials = slots;
                }
                if (materials.Count == 0 || !externals.Keys.Any(x => x is Mesh) || !externals.Keys.Any(x => x is Texture2D))
                    throw new InvalidOperationException("Test requires meshes, color materials and unchanged supporting textures.");
                foreach (Component component in clone.GetComponentsInChildren<Component>(true))
                {
                    using (var serialized = new SerializedObject(component))
                    {
                        SerializedProperty property = serialized.GetIterator();
                        while (property.Next(true))
                        {
                            if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                            Object reference = property.objectReferenceValue;
                            if (reference != null && EditorUtility.IsPersistent(reference) && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(reference)))
                                throw new InvalidOperationException("Unmapped bundle reference: " + component.name + "/" + property.propertyPath + " / " + reference.name);
                        }
                    }
                }
                string prefabPath = scratch + "/Derived.prefab";
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(clone, prefabPath);
                if (saved == null) throw new InvalidOperationException("Could not save placeholder prefab.");
                AssetDatabase.SaveAssetIfDirty(saved);
                report.AppendLine("Saved placeholder prefab: " + saved.GetComponentsInChildren<MeshRenderer>(true).Length + " renderers; " + materials.Count + " distinct materials; " + externals.Count + " external asset mappings.");
                var mappings = externals.Values.ToList();
                Object.DestroyImmediate(clone);
                clone = null;
                externals.Clear();
                materials.Clear();
                source.Unload(true);
                source = null;
                report.AppendLine("Source bundle unloaded before serialization.");
                WriteRealBundle(prefabPath, mappings, externalName, report);
                var info = new RealRunInfo { sourcePath = sourcePath, sourceAddress = _realPrefabAddress.Trim(), sourceHash = sourceHash, unityVersion = Application.unityVersion, buildTarget = EditorUserBuildSettings.activeBuildTarget.ToString() };
                File.WriteAllText(Path.Combine(_folder, "RealRun.json"), JsonUtility.ToJson(info, true));
                report.AppendLine("Restart Unity and run button 7. Build completion alone is not a pass.");
            }
            finally
            {
                if (clone != null) Object.DestroyImmediate(clone);
                if (source != null) source.Unload(true);
                DeleteScratchFolder(scratch, report);
            }
        }

        private void WriteRealBundle(string prefabPath, List<ExternalAsset> externals, string externalName, StringBuilder report, string bundleName = RealBundleName, string address = RealAddress, string outputName = null)
        {
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            var guid = new GUID(AssetDatabase.AssetPathToGUID(prefabPath));
            ObjectIdentifier[] included = ContentBuildInterface.GetPlayerObjectIdentifiersInAsset(guid, target);
            ObjectIdentifier[] dependencies = ContentBuildInterface.GetPlayerDependenciesForObjects(included, target, null);
            if (included.Length == 0) throw new InvalidOperationException("No prefab objects discovered.");
            var externalMap = new Dictionary<ObjectIdentifier, ExternalAsset>();
            foreach (ExternalAsset entry in externals)
            {
                string path = AssetDatabase.GetAssetPath(entry.Placeholder);
                var objects = ContentBuildInterface.GetPlayerObjectIdentifiersInAsset(new GUID(AssetDatabase.AssetPathToGUID(path)), target);
                if (objects.Length != 1 || !dependencies.Contains(objects[0]))
                {
                    report.AppendLine("Placeholder diagnostic: " + path + "; identifiers=" + objects.Length +
                        "; matching dependency GUIDs=" + dependencies.Count(dependency => dependency.guid == new GUID(AssetDatabase.AssetPathToGUID(path))));
                    foreach (ObjectIdentifier identifier in objects)
                        report.AppendLine("  Placeholder object: " + identifier + "; dependency contains=" + dependencies.Contains(identifier));
                    throw new InvalidOperationException("Placeholder is missing or ambiguous in build dependencies: " + path);
                }
                externalMap.Add(objects[0], entry);
            }
            string cab = "CAB-" + Guid.NewGuid().ToString("N");
            string internalName = "archive:/" + cab + "/" + cab;
            var serialized = new List<SerializationInfo>();
            long index = 3;
            foreach (ObjectIdentifier identifier in included.Concat(dependencies).Distinct())
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(identifier.guid);
                if (externalMap.TryGetValue(identifier, out ExternalAsset external))
                {
                    report.AppendLine("Excluded placeholder: " + identifier + " => " + externalName + " / " + external.SourceId + " (" + external.SourceName + ")");
                    continue;
                }
                if (IsBuiltinResource(assetPath) || IsBuiltinResource(identifier.filePath ?? string.Empty)) continue;
                if (!string.IsNullOrEmpty(assetPath) && AssetDatabase.LoadMainAssetAtPath(assetPath) is Mesh) throw new InvalidOperationException("Unexpected local mesh dependency: " + assetPath);
                serialized.Add(new SerializationInfo { serializationObject = identifier, serializationIndex = index++ });
                report.AppendLine("Local serialized object: " + identifier + " (" + assetPath + ")");
            }
            string raw = Path.Combine(_folder, "RealSerialized");
            Directory.CreateDirectory(raw);
            var settings = new BuildSettings { target = target, group = BuildPipeline.GetBuildTargetGroup(target) };
            var globalUsage = ContentBuildInterface.GetGlobalUsageFromActiveScene(target);
            using (var usage = new BuildUsageTagSet())
            using (var map = new BuildReferenceMap())
            {
                ContentBuildInterface.CalculateBuildUsageTags(included, dependencies, globalUsage, usage);
                map.AddMappings(internalName, serialized.ToArray());
                foreach (var pair in externalMap) map.AddMapping(externalName, pair.Value.SourceId, pair.Key);
                var loadInfo = new AssetLoadInfo { asset = guid, address = address, includedObjects = included.ToList(), referencedObjects = dependencies.Except(included).ToList() };
                var command = new WriteCommand { internalName = internalName, fileName = cab, serializeObjects = serialized };
                report.AppendLine("Writing " + serialized.Count + " local objects; external mappings excluded=" + externalMap.Count);
                WriteResult result = ContentBuildInterface.WriteSerializedFile(raw, new WriteParameters
                {
                    writeCommand = command, settings = settings, globalUsage = globalUsage, usageSet = usage, referenceMap = map,
                    bundleInfo = new AssetBundleInfo { bundleName = bundleName, bundleAssets = new List<AssetLoadInfo> { loadInfo } }
                });
                var files = result.resourceFiles.ToArray();
                if (files.Length == 0) throw new InvalidOperationException("No resource files returned.");
                string destination = Path.Combine(_folder, outputName ?? bundleName);
                uint crc = ContentBuildInterface.ArchiveAndCompress(files, destination, BuildCompression.LZ4);
                if (!File.Exists(destination)) throw new InvalidOperationException("ArchiveAndCompress did not produce the bundle.");
                report.AppendLine("Wrote real bundle: " + destination + " (" + new FileInfo(destination).Length + " bytes), CRC=" + crc);
            }
        }

        private static bool CompareReal(GameObject original, GameObject derived, StringBuilder report)
        {
            bool passed = true;
            Transform[] sourceNodes = original.GetComponentsInChildren<Transform>(true);
            Transform[] derivedNodes = derived.GetComponentsInChildren<Transform>(true);
            if (sourceNodes.Length != derivedNodes.Length) { report.AppendLine("Hierarchy count mismatch."); return false; }
            var sharedMaterials = new Dictionary<Material, Material>();
            int meshBindings = 0;
            int textureBindings = 0;
            int colorBindings = 0;
            for (int n = 0; n < sourceNodes.Length; n++)
            {
                Transform a = sourceNodes[n];
                Transform b = derivedNodes[n];
                string label = n + ":" + a.name;
                bool hierarchy = (n == 0 || (a.name == b.name && a.GetSiblingIndex() == b.GetSiblingIndex() && Array.IndexOf(sourceNodes, a.parent) == Array.IndexOf(derivedNodes, b.parent))) &&
                    a.localPosition == b.localPosition && a.localRotation == b.localRotation && a.localScale == b.localScale && a.gameObject.activeSelf == b.gameObject.activeSelf &&
                    a.GetComponents<Component>().Select(x => x == null ? null : x.GetType()).SequenceEqual(b.GetComponents<Component>().Select(x => x == null ? null : x.GetType()));
                if (!hierarchy) { report.AppendLine("Hierarchy/component mismatch: " + label); passed = false; }
                MeshFilter[] af = a.GetComponents<MeshFilter>();
                MeshFilter[] bf = b.GetComponents<MeshFilter>();
                if (af.Length != bf.Length) passed = false;
                for (int i = 0; i < Math.Min(af.Length, bf.Length); i++)
                {
                    bool same = af[i].sharedMesh == bf[i].sharedMesh;
                    if (af[i].sharedMesh != null) meshBindings++;
                    report.AppendLine("Mesh " + label + " [" + i + "]: " + same + " / " + (af[i].sharedMesh == null ? "NULL" : af[i].sharedMesh.name));
                    passed &= same;
                }
                MeshCollider[] ac = a.GetComponents<MeshCollider>();
                MeshCollider[] bc = b.GetComponents<MeshCollider>();
                if (ac.Length != bc.Length) passed = false;
                for (int i = 0; i < Math.Min(ac.Length, bc.Length); i++)
                {
                    bool same = ac[i].sharedMesh == bc[i].sharedMesh && ac[i].convex == bc[i].convex && ac[i].cookingOptions == bc[i].cookingOptions && ac[i].enabled == bc[i].enabled && ac[i].isTrigger == bc[i].isTrigger;
                    if (ac[i].sharedMesh != null) meshBindings++;
                    report.AppendLine("Collider mesh " + label + ": " + same);
                    passed &= same;
                }
                BoxCollider[] ab = a.GetComponents<BoxCollider>();
                BoxCollider[] bb = b.GetComponents<BoxCollider>();
                if (ab.Length != bb.Length) passed = false;
                for (int i = 0; i < Math.Min(ab.Length, bb.Length); i++)
                {
                    bool same = ab[i].center == bb[i].center && ab[i].size == bb[i].size && ab[i].enabled == bb[i].enabled && ab[i].isTrigger == bb[i].isTrigger;
                    report.AppendLine("Box collider " + label + ": " + same);
                    passed &= same;
                }
                MeshRenderer[] ar = a.GetComponents<MeshRenderer>();
                MeshRenderer[] br = b.GetComponents<MeshRenderer>();
                if (ar.Length != br.Length) passed = false;
                for (int r = 0; r < Math.Min(ar.Length, br.Length); r++)
                {
                    Material[] am = ar[r].sharedMaterials;
                    Material[] bm = br[r].sharedMaterials;
                    if (am.Length != bm.Length) passed = false;
                    for (int i = 0; i < Math.Min(am.Length, bm.Length); i++)
                    {
                        Material x = am[i]; Material y = bm[i];
                        if (x == null || y == null || x == y) { passed = false; report.AppendLine("Invalid material: " + label); continue; }
                        if (sharedMaterials.TryGetValue(x, out Material mapped))
                        {
                            if (mapped != y) passed = false;
                            continue;
                        }
                        if (sharedMaterials.Values.Contains(y)) passed = false;
                        sharedMaterials.Add(x, y);
                        Dictionary<string, SavedTextureSlot> oldSlots = ReadSavedTextures(x);
                        Shader expectedShader = FindLocalShader(x, oldSlots, report);
                        bool shaderMatches = y.shader != null && y.shader.name == expectedShader.name &&
                            oldSlots.Values.Where(slot => slot.Texture != null).All(slot => y.HasProperty(slot.Name));
                        report.AppendLine("Derived shader " + x.name + ": expected=" + expectedShader.name +
                            "; actual=" + (y.shader == null ? "NULL" : y.shader.name) + "; match=" + shaderMatches);
                        passed &= shaderMatches;
                        Dictionary<string, SavedTextureSlot> newSlots = ReadSavedTextures(y);
                        string colorProperty = ColorProperty(oldSlots);
                        if (colorProperty == null) { passed = false; continue; }
                        Texture originalColor = oldSlots[colorProperty].Texture;
                        foreach (SavedTextureSlot slot in oldSlots.Values)
                        {
                            if (!newSlots.TryGetValue(slot.Name, out SavedTextureSlot replacementSlot))
                            {
                                report.AppendLine("Missing serialized texture slot: " + x.name + " / " + slot.Name);
                                passed = false;
                                continue;
                            }
                            Texture old = slot.Texture;
                            Texture replacement = replacementSlot.Texture;
                            bool isColor = old != null && IsColorSlot(slot, colorProperty, originalColor);
                            bool ok;
                            if (isColor)
                            {
                                colorBindings++;
                                ok = replacement != null && replacement != old && replacement.name.StartsWith("LWTest3Color_", StringComparison.Ordinal);
                                if (replacement is Texture2D readable && readable.isReadable)
                                {
                                    Color pixel = readable.GetPixel(0, 0);
                                    report.AppendLine("Replacement color sample: " + pixel);
                                    ok &= pixel.b > 0.8f && ((pixel.r > 0.8f && pixel.g < 0.2f) || (pixel.g > 0.8f && pixel.r < 0.2f));
                                }
                            }
                            else
                            {
                                if (old != null) textureBindings++;
                                ok = replacement == old;
                            }
                            ok &= slot.Scale == replacementSlot.Scale && slot.Offset == replacementSlot.Offset;
                            report.AppendLine("Material " + x.name + " / " + slot.Name + ": " + (isColor ? "independent color" : "same source texture") + "=" + ok);
                            passed &= ok;
                        }
                    }
                }
            }
            report.AppendLine("Compared nodes=" + sourceNodes.Length + "; mesh bindings=" + meshBindings + "; distinct materials=" + sharedMaterials.Count + "; unchanged texture properties=" + textureBindings + "; replaced color properties=" + colorBindings);
            return passed && meshBindings > 0 && textureBindings > 0 && colorBindings > 0;
        }

        private void VerifyReal(StringBuilder report)
        {
            RequireNoLoadedBundles();
            var info = JsonUtility.FromJson<RealRunInfo>(File.ReadAllText(Path.Combine(_folder, "RealRun.json")));
            if (info == null || info.unityVersion != Application.unityVersion || info.buildTarget != EditorUserBuildSettings.activeBuildTarget.ToString() || HashFile(info.sourcePath) != info.sourceHash)
                throw new InvalidOperationException("Source bundle, Unity version or build target changed since Test 3 build.");
            string derivedPath = Path.Combine(_folder, RealBundleName);
            AssetBundle source = null;
            AssetBundle derived = null;
            bool standaloneChecked = false;
            int standaloneMeshes = 0;
            try
            {
                derived = LoadBundle(derivedPath);
                GameObject alone = LoadPrefab(derived, RealAddress);
                standaloneMeshes = alone.GetComponentsInChildren<MeshFilter>(true).Count(x => x.sharedMesh != null) + alone.GetComponentsInChildren<MeshCollider>(true).Count(x => x.sharedMesh != null);
                standaloneChecked = true;
                report.AppendLine("Derived alone non-null mesh bindings: " + standaloneMeshes);
            }
            catch (Exception ex) { report.AppendLine("Derived-alone check failed: " + ex); }
            finally { if (derived != null) derived.Unload(true); derived = null; }
            try
            {
                source = LoadBundle(info.sourcePath);
                GameObject original = LoadPrefab(source, info.sourceAddress);
                derived = LoadBundle(derivedPath);
                GameObject prefab = LoadPrefab(derived, RealAddress);
                bool same = CompareReal(original, prefab, report);
                report.AppendLine("Addressable Mesh assets (not complete inventory): " + derived.LoadAllAssets<Mesh>().Length);
                report.AppendLine("RESULT: " + (same && standaloneChecked && standaloneMeshes == 0 ? "PASS — real prefab external mesh and supporting texture references demonstrated." : "FAIL — real prefab reference behavior not fully demonstrated."));
                report.AppendLine("Independent binary inventory and visual/game validation remain outstanding.");
            }
            finally
            {
                if (derived != null) derived.Unload(true);
                if (source != null) source.Unload(true);
            }
        }
    }
}
