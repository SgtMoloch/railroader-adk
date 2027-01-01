using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Railroader.AssetTools;
using UnityEditor;
using UnityEngine;

namespace LiveryWorkshop.EditorTests
{
    public sealed partial class LiveryBundleDependencyProbe
    {
        // Unity ignores folders ending in ~. Keep the original transport files as
        // authoring sources, not normal Unity texture assets or published payload.
        private const string LiverySourceFolder = "LiverySources~";
        private const string BuildPathPreference = "AssetPackBuildPath";
        [SerializeField] private string _destinationPack = "";
        [SerializeField] private string _sourceDefinitions = "";
        [SerializeField] private string _destinationDefinition = "";
        [SerializeField] private string _displayName = "";
        private Vector2 _liveryScroll;

        [MenuItem("Railroader/Import Livery")]
        private static void OpenImportLivery()
        {
            OpenLiveryExport();
        }

        private string ImportedManifestPath => RailroaderAssetPackTools.ValidPack(_destinationPack)
            ? Path.Combine(RailroaderAssetPackTools.Absolute(_destinationPack), LiverySourceFolder, "Livery.json")
            : "";

        private void DrawLiveryExport()
        {
            RailroaderADKToolsVersion.DrawHeader("Import / Build Livery");
            _liveryScroll = EditorGUILayout.BeginScrollView(_liveryScroll);
            try
            {
                EditorGUILayout.HelpBox("Import into an existing, dedicated livery pack. Build Livery Pack uses the ADK's ModDev path. One livery per bundle for now; do not use the native Build action for this pack.", MessageType.Info);
                string pack = RailroaderAssetPackPicker.Draw("Destination pack", _destinationPack);
                if (pack != _destinationPack)
                {
                    bool wasImported = IsImportedSelection();
                    string selectedSource = wasImported ? "" : _manifestPath;
                    _destinationPack = pack;
                    ClearLiverySelection();
                    if (!string.IsNullOrEmpty(selectedSource)) LoadLiverySelection(selectedSource);
                    else if (File.Exists(ImportedManifestPath)) LoadLiverySelection(ImportedManifestPath);
                }
                if (_manifest == null && !string.IsNullOrEmpty(_manifestPath)) LoadLiverySelection(_manifestPath);

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Import source", EditorStyles.boldLabel);
                if (GUILayout.Button("Open Livery.json..."))
                {
                    string path = EditorUtility.OpenFilePanel("Select Workshop export", "", "json");
                    if (!string.IsNullOrEmpty(path)) LoadLiverySelection(path);
                }
                EditorGUILayout.SelectableLabel(_manifestPath ?? "", EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                if (_manifest != null)
                {
                    EditorGUILayout.LabelField("Source definition", _manifest.sourceDefinition);
                    EditorGUILayout.LabelField("Source pack", _manifest.sourcePack);
                    EditorGUILayout.LabelField("Changed materials", _manifest.materials.Length.ToString());
                    EditorGUILayout.LabelField("Original Bundle");
                    EditorGUILayout.SelectableLabel(_realBundlePath ?? "", EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                    if (GUILayout.Button("Locate original Bundle...")) RunLiveryAction(() => LocateLiveryBundle());
                    if (!IsImportedSelection())
                    {
                        EditorGUILayout.LabelField("Source Definitions.json");
                        EditorGUILayout.SelectableLabel(_sourceDefinitions ?? "", EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                        if (GUILayout.Button("Locate source Definitions.json..."))
                        {
                            string path = EditorUtility.OpenFilePanel("Source car definitions", GetSourceBundlePickerDirectory(), "json");
                            if (!string.IsNullOrEmpty(path)) _sourceDefinitions = path;
                        }
                        _destinationDefinition = EditorGUILayout.TextField("New definition ID", _destinationDefinition ?? "");
                        _displayName = EditorGUILayout.TextField("Display name (optional)", _displayName ?? "");
                        using (new EditorGUI.DisabledScope(!RailroaderAssetPackTools.ValidPack(_destinationPack) || !File.Exists(_realBundlePath)))
                        {
                            if (GUILayout.Button("Import Livery")) RunLiveryAction(ImportLivery);
                        }
                    }
                    else
                    {
                        EditorGUILayout.LabelField("Imported definition", _manifest.destinationDefinition);
                        EditorGUILayout.HelpBox("Edit the pack's Definitions.json normally. Rebuilding will not regenerate it.", MessageType.None);
                    }
                }

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Build imported livery", EditorStyles.boldLabel);
                string modDev = EditorPrefs.GetString(BuildPathPreference, "");
                EditorGUILayout.LabelField("ADK ModDev path");
                EditorGUILayout.SelectableLabel(modDev, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                if (string.IsNullOrWhiteSpace(modDev) || !Directory.Exists(modDev))
                    EditorGUILayout.HelpBox("Set the ModDev path in the native ADK Asset Packs window first.", MessageType.Warning);
                string importedPath = ImportedManifestPath;
                if (File.Exists(importedPath))
                {
                    if (!IsImportedSelection() && GUILayout.Button("Open imported livery")) LoadLiverySelection(importedPath);
                    if (GUILayout.Button("Show imported sources")) EditorUtility.RevealInFinder(Path.GetDirectoryName(importedPath));
                }
                using (new EditorGUI.DisabledScope(!File.Exists(importedPath) || !Directory.Exists(modDev)))
                {
                    if (GUILayout.Button("Build Livery Pack")) RunLiveryAction(() => BuildLiveryPack(modDev));
                }
                if (Directory.Exists(_folder) && GUILayout.Button("Show last build report")) EditorUtility.RevealInFinder(_folder);
                if (GUILayout.Button("Return to dependency tests")) _exportMode = false;
                EditorGUILayout.HelpBox(_status, MessageType.None);
            }
            finally
            {
                EditorGUILayout.EndScrollView();
            }
        }

        private void ClearLiverySelection()
        {
            _manifest = null;
            _manifestPath = "";
            _sourceDefinitions = "";
            _destinationDefinition = "";
            _displayName = "";
        }

        private void RunLiveryAction(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                _status = ex.Message;
                Debug.LogException(ex);
            }
        }

        private void LoadLiverySelection(string path)
        {
            try
            {
                ReadManifest(path);
                _sourceDefinitions = Path.Combine(Path.GetDirectoryName(_realBundlePath) ?? "", "Definitions.json");
                _destinationDefinition = _manifest.destinationDefinition;
                _displayName = "";
                if (File.Exists(ImportedManifestPath) && !IsImportedSelection())
                {
                    var existing = ReadObject(ImportedManifestPath);
                    _destinationDefinition = (string)existing["destinationDefinition"];
                }
                if (string.IsNullOrEmpty(_destinationDefinition) && RailroaderAssetPackTools.ValidPack(_destinationPack))
                    _destinationDefinition = ReadPackId(RailroaderAssetPackTools.Absolute(_destinationPack));
                _status = IsImportedSelection() ? "Imported livery ready to build." : "Ready to import.";
            }
            catch (Exception ex)
            {
                ClearLiverySelection();
                _status = ex.Message;
                Debug.LogException(ex);
            }
        }

        private bool IsImportedSelection()
        {
            return !string.IsNullOrEmpty(_manifestPath) && !string.IsNullOrEmpty(ImportedManifestPath) &&
                string.Equals(Path.GetFullPath(_manifestPath), Path.GetFullPath(ImportedManifestPath), StringComparison.OrdinalIgnoreCase);
        }

        private void LocateLiveryBundle()
        {
            string path = EditorUtility.OpenFilePanel("Original compiled Bundle", GetSourceBundlePickerDirectory(), "");
            if (string.IsNullOrEmpty(path)) return;
            VerifyBundle(path, _manifest.sourceHash);
            _realBundlePath = path;
            if (IsImportedSelection())
            {
                JObject json = ReadObject(_manifestPath);
                json["sourceBundle"] = path;
                File.WriteAllText(_manifestPath, json.ToString(Formatting.Indented));
                _manifest.sourceBundle = path;
            }
            else
            {
                _sourceDefinitions = Path.Combine(Path.GetDirectoryName(path), "Definitions.json");
            }
            _status = "Original bundle located.";
        }

        private static JObject ReadObject(string path)
        {
            return JObject.Parse(File.ReadAllText(path), new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
        }

        private static JArray GetDefinitionObjects(JObject root)
        {
            if (!(root["objects"] is JArray objects) || objects.Any(item => !(item is JObject)))
                throw new InvalidOperationException("Definitions.json must contain an objects array.");
            return objects;
        }

        private static string ReadPackId(string packRoot)
        {
            string id = (string)ReadObject(Path.Combine(packRoot, "Info.json"))["identifier"];
            if (!ValidIdentifier(id)) throw new InvalidOperationException("Invalid asset pack identifier in " + packRoot);
            return id;
        }

        private static bool ValidIdentifier(string value)
        {
            return !string.IsNullOrEmpty(value) && !value.Contains("..") &&
                System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-z0-9][a-z0-9.-]*/[a-z0-9][a-z0-9.-]*$");
        }

        private static void VerifyBundle(string path, string expectedHash)
        {
            if (!File.Exists(path)) throw new InvalidOperationException("Original bundle not found. Locate the exact source Bundle.");
            if (!string.Equals(HashFile(path), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Original bundle hash differs from the export. Locate the exact source Bundle.");
        }

        private static JObject FindDefinition(JArray entries, string identifier)
        {
            var matches = entries.OfType<JObject>().Where(item => (string)item["identifier"] == identifier).ToList();
            if (matches.Count > 1) throw new InvalidOperationException("Duplicate definition identifier: " + identifier);
            return matches.SingleOrDefault();
        }

        private static int RewriteRelativeReferences(JObject definition, string sourceDomain)
        {
            int count = 0;
            foreach (JValue value in definition.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.String).ToList())
            {
                string text = (string)value;
                if (!text.StartsWith("./", StringComparison.Ordinal)) continue;
                value.Value = sourceDomain + "/" + text.Substring(2);
                count++;
            }
            return count;
        }

        private static int RemoveOverriddenGroups(JObject definition, HashSet<string> names)
        {
            int removed = 0;
            if (definition["components"] is JObject map)
            {
                foreach (JProperty entry in map.Properties().ToList())
                {
                    if (!(entry.Value is JObject component) || (string)component["kind"] != "RendererGroup") continue;
                    if (!names.Contains(entry.Name) && !names.Contains((string)component["name"])) continue;
                    entry.Remove();
                    removed++;
                }
            }
            else if (definition["components"] is JArray array)
            {
                foreach (JObject component in array.OfType<JObject>().ToList())
                {
                    if ((string)component["kind"] != "RendererGroup" ||
                        (!names.Contains((string)component["name"]) && !names.Contains((string)component["id"]))) continue;
                    component.Remove();
                    removed++;
                }
            }
            return removed;
        }

        private static void AddRequiredDependency(JObject info, string sourcePack)
        {
            if (info["dependencies"] == null || info["dependencies"].Type == JTokenType.Null) info["dependencies"] = new JObject();
            if (!(info["dependencies"] is JObject dependencies)) throw new InvalidOperationException("Info.json dependencies must be an object.");
            if (dependencies["required"] == null || dependencies["required"].Type == JTokenType.Null) dependencies["required"] = new JArray();
            if (!(dependencies["required"] is JArray required)) throw new InvalidOperationException("Info.json required dependencies must be an array.");
            if (!required.Values<string>().Any(value => value != null && (value == sourcePack || value.StartsWith(sourcePack + " ", StringComparison.Ordinal))))
                required.Add(sourcePack);
        }

        private void CheckDedicatedPack(string pack, JArray definitions, string definitionId)
        {
            foreach (JObject entry in definitions.OfType<JObject>())
            {
                if ((string)entry["identifier"] == definitionId) continue;
                string model = (string)entry["definition"]?["modelIdentifier"];
                if (!string.IsNullOrEmpty(model) && (model.StartsWith("./", StringComparison.Ordinal) || !model.Contains("/")))
                    throw new InvalidOperationException("This pack already contains another local model definition: " + (string)entry["identifier"] + ". Multiple models per livery bundle are not supported yet.");
            }
            // The custom compiler does not merge Unity-authored assets into its bundle.
            // Refuse to overwrite those assets' bundle, even if they have no car definition.
            foreach (string filter in new[] { "t:Prefab", "t:Material", "t:Texture2D", "t:AudioClip", "t:Shader" })
            {
                string asset = AssetDatabase.FindAssets(filter, new[] { pack }).Select(AssetDatabase.GUIDToAssetPath)
                    .FirstOrDefault(path => !path.StartsWith(pack + "/" + LiverySourceFolder + "/", StringComparison.Ordinal));
                if (!string.IsNullOrEmpty(asset)) throw new InvalidOperationException("Destination pack contains a normal Unity asset: " + asset + ". Use a dedicated livery-only pack for now.");
            }
        }

        private void ImportLivery()
        {
            if (!RailroaderAssetPackTools.ValidPack(_destinationPack)) throw new InvalidOperationException("Select an existing asset pack.");
            if (IsImportedSelection()) throw new InvalidOperationException("Open a fresh Workshop export to reimport.");
            string packRoot = RailroaderAssetPackTools.Absolute(_destinationPack);
            string packId = ReadPackId(packRoot);
            if (!ValidIdentifier(_manifest.sourcePack) || !ValidIdentifier(_destinationDefinition) ||
                !_destinationDefinition.StartsWith(packId.Split('/')[0] + "/", StringComparison.Ordinal))
                throw new InvalidOperationException("Use a valid source pack and a lowercase destination definition ID in the destination pack's domain.");
            if (packId == _manifest.sourcePack || _destinationDefinition == _manifest.sourceDefinition)
                throw new InvalidOperationException("The livery must have a separate pack and definition from the source.");
            VerifyBundle(_realBundlePath, _manifest.sourceHash);
            string sourcePackRoot = Path.GetDirectoryName(_realBundlePath);
            if (File.Exists(Path.Combine(sourcePackRoot, "Info.json")) && ReadPackId(sourcePackRoot) != _manifest.sourcePack)
                throw new InvalidOperationException("Original Bundle's Info.json does not match the source pack.");
            string infoPath = Path.Combine(packRoot, "Info.json");
            string definitionsPath = Path.Combine(packRoot, "Definitions.json");
            JObject info = ReadObject(infoPath);
            JObject definitions = File.Exists(definitionsPath) ? ReadObject(definitionsPath) : new JObject { ["objects"] = new JArray() };
            JArray entries = GetDefinitionObjects(definitions);
            CheckDedicatedPack(_destinationPack, entries, _destinationDefinition);
            string importedPath = ImportedManifestPath;
            bool reimport = File.Exists(importedPath);
            JObject destination = FindDefinition(entries, _destinationDefinition);
            if (reimport)
            {
                JObject previous = ReadObject(importedPath);
                if ((string)previous["sourcePack"] != _manifest.sourcePack || (string)previous["sourceDefinition"] != _manifest.sourceDefinition ||
                    (string)previous["destinationDefinition"] != _destinationDefinition)
                    throw new InvalidOperationException("This pack already has a different imported livery. Use a separate pack.");
                if (!EditorUtility.DisplayDialog("Reimport livery", "Replace the stored paint export? Existing definition edits are preserved, except newly overridden renderer groups are removed.", "Reimport", "Cancel")) return;
            }
            else if (destination != null)
            {
                throw new InvalidOperationException("Destination definition ID already exists. Choose an unused ID.");
            }

            int rewritten = 0;
            if (destination == null)
            {
                if (!File.Exists(_sourceDefinitions)) throw new InvalidOperationException("Source Definitions.json not found. Locate the file containing the original car definition.");
                JObject source = FindDefinition(GetDefinitionObjects(ReadObject(_sourceDefinitions)), _manifest.sourceDefinition);
                if (source == null) throw new InvalidOperationException("Source definition not found: " + _manifest.sourceDefinition);
                destination = (JObject)source.DeepClone();
                destination["identifier"] = _destinationDefinition;
                if (!(destination["definition"] is JObject sourceDefinition)) throw new InvalidOperationException("Source definition is not an object.");
                rewritten = RewriteRelativeReferences(sourceDefinition, _manifest.sourcePack.Split('/')[0]);
                entries.Add(destination);
            }
            if (!(destination["definition"] is JObject car)) throw new InvalidOperationException("Destination definition is not an object.");
            car["modelIdentifier"] = "./livery.prefab";
            var groups = new HashSet<string>(_manifest.materials.SelectMany(change => change.rendererGroups ?? Array.Empty<string>()), StringComparer.Ordinal);
            int removed = RemoveOverriddenGroups(car, groups);
            if (!string.IsNullOrWhiteSpace(_displayName))
            {
                if (!(destination["metadata"] is JObject)) destination["metadata"] = new JObject();
                destination["metadata"]["name"] = _displayName.Trim();
            }
            AddRequiredDependency(info, _manifest.sourcePack);

            // Stage source files before altering the pack, and retain the old source
            // directory until the manifest and definition writes have succeeded.
            string sourceFolder = Path.GetDirectoryName(importedPath);
            string suffix = Guid.NewGuid().ToString("N");
            string staged = sourceFolder + ".stage-" + suffix + "~";
            string backup = sourceFolder + ".backup-" + suffix + "~";
            byte[] oldInfo = File.ReadAllBytes(infoPath);
            byte[] oldDefinitions = File.Exists(definitionsPath) ? File.ReadAllBytes(definitionsPath) : null;
            bool installed = false;
            try
            {
                Directory.CreateDirectory(staged);
                foreach (string png in _manifest.materials.Select(change => change.png).Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (Path.GetFileName(png) != png || !png.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid paint filename: " + png);
                    File.Copy(Path.Combine(Path.GetDirectoryName(_manifestPath), png), Path.Combine(staged, png));
                }
                JObject manifest = ReadObject(_manifestPath);
                manifest["sourceBundle"] = Path.GetFullPath(_realBundlePath);
                manifest["destinationDefinition"] = _destinationDefinition;
                File.WriteAllText(Path.Combine(staged, "Livery.json"), manifest.ToString(Formatting.Indented));
                if (Directory.Exists(sourceFolder)) Directory.Move(sourceFolder, backup);
                Directory.Move(staged, sourceFolder);
                installed = true;
                File.WriteAllText(infoPath, info.ToString(Formatting.Indented));
                File.WriteAllText(definitionsPath, definitions.ToString(Formatting.Indented));
            }
            catch
            {
                if (installed && Directory.Exists(sourceFolder)) Directory.Delete(sourceFolder, true);
                if (Directory.Exists(backup)) Directory.Move(backup, sourceFolder);
                File.WriteAllBytes(infoPath, oldInfo);
                if (oldDefinitions != null) File.WriteAllBytes(definitionsPath, oldDefinitions);
                else if (File.Exists(definitionsPath)) File.Delete(definitionsPath);
                throw;
            }
            finally
            {
                if (Directory.Exists(staged)) Directory.Delete(staged, true);
            }
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            AssetDatabase.Refresh();
            ReadManifest(importedPath);
            _status = "Imported " + _destinationDefinition + ". Removed " + removed + " overridden renderer groups; qualified " + rewritten + " source-relative references. Review definition, then Build Livery Pack.";
            if (groups.Count > removed) Debug.LogWarning("[Livery Import] Some exported renderer group names were not removed; they may already be absent. Check the definition against the exported rendererGroups list.");
        }

        private void BuildLiveryPack(string modDev)
        {
            if (!File.Exists(ImportedManifestPath)) throw new InvalidOperationException("Import a livery first.");
            ReadManifest(ImportedManifestPath);
            string packRoot = RailroaderAssetPackTools.Absolute(_destinationPack);
            string packId = ReadPackId(packRoot);
            string sourcePath = Path.GetFullPath(_realBundlePath);
            VerifyBundle(sourcePath, _manifest.sourceHash);
            JObject definitions = ReadObject(Path.Combine(packRoot, "Definitions.json"));
            JArray entries = GetDefinitionObjects(definitions);
            CheckDedicatedPack(_destinationPack, entries, _manifest.destinationDefinition);
            JObject definition = FindDefinition(entries, _manifest.destinationDefinition);
            if ((string)definition?["definition"]?["modelIdentifier"] != "./livery.prefab")
                throw new InvalidOperationException("Imported definition must reference ./livery.prefab.");
            JObject info = ReadObject(Path.Combine(packRoot, "Info.json"));
            JArray required = info["dependencies"]?["required"] as JArray;
            if (required == null || !required.Values<string>().Any(value => value != null &&
                (value == _manifest.sourcePack || value.StartsWith(_manifest.sourcePack + " ", StringComparison.Ordinal))))
                throw new InvalidOperationException("The source pack must remain a required dependency in Info.json.");
            string destination = Path.Combine(Path.GetFullPath(modDev), Path.GetFileName(packRoot));
            RequireOutsideProject(destination);
            string destinationBundle = Path.Combine(destination, "Bundle");
            if (string.Equals(Path.GetFullPath(destinationBundle), sourcePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cannot overwrite the original source bundle.");
            if (Directory.Exists(destination))
            {
                if (!File.Exists(Path.Combine(destination, "Info.json")) || ReadPackId(destination) != packId)
                    throw new InvalidOperationException("ModDev destination belongs to a different or unidentified pack: " + destination);
                if (File.Exists(Path.Combine(destination, "Definitions.json")))
                    CheckDedicatedPack(_destinationPack, GetDefinitionObjects(ReadObject(Path.Combine(destination, "Definitions.json"))), _manifest.destinationDefinition);
                if (!EditorUtility.DisplayDialog("Build Livery Pack", "Replace the existing Bundle and pack files in:\n" + destination + "\nPull any in-game edits first.", "Build", "Cancel")) return;
            }
            SetFolder(Path.Combine(Path.GetTempPath(), "RailroaderLiveryBuild-" + Guid.NewGuid().ToString("N")));
            Execute("BUILD LIVERY PACK", report =>
            {
                BuildExport(report);
                DeployLiveryPack(packRoot, destination, report);
            });
        }

        private void DeployLiveryPack(string packRoot, string destination, StringBuilder report)
        {
            var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Bundle"] = Path.Combine(_folder, "Bundle"),
                ["Info.json"] = Path.Combine(packRoot, "Info.json"),
                ["Definitions.json"] = Path.Combine(packRoot, "Definitions.json")
            };
            // Mirror the native payload extension set, but never ship authoring sources.
            var payloadExtensions = new HashSet<string>(new[] { ".json", ".riff", ".rrhorn", ".rrwhistle", ".rl" }, StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFiles(packRoot, "*", SearchOption.AllDirectories))
            {
                string relative = path.Substring(packRoot.TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace('\\', '/');
                string[] segments = relative.Split('/');
                if (segments.Any(segment => segment.StartsWith(".", StringComparison.Ordinal) || segment.EndsWith("~", StringComparison.Ordinal))) continue;
                if (relative.Equals("Build.json", StringComparison.OrdinalIgnoreCase) || copies.ContainsKey(relative)) continue;
                if (payloadExtensions.Contains(Path.GetExtension(path))) copies.Add(relative, path);
            }
            // Keep overwritten files in the report directory; restore them if a copy fails.
            string backupRoot = Path.Combine(_folder, "PreviousModDev");
            var touched = new List<string>();
            try
            {
                foreach (var copy in copies)
                {
                    string target = Path.Combine(destination, copy.Key);
                    string backup = Path.Combine(backupRoot, copy.Key);
                    if (File.Exists(target))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        File.Copy(target, backup);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    touched.Add(copy.Key);
                    File.Copy(copy.Value, target, true);
                    report.AppendLine("Deployed " + target);
                }
            }
            catch
            {
                foreach (string relative in touched)
                {
                    string target = Path.Combine(destination, relative);
                    string backup = Path.Combine(backupRoot, relative);
                    if (File.Exists(backup)) File.Copy(backup, target, true);
                    else if (File.Exists(target)) File.Delete(target);
                }
                throw;
            }
            report.AppendLine("Deployed to ADK ModDev path: " + destination + "; no source PNGs or livery manifest copied. Existing unrelated payload files left untouched.");
            EditorUtility.RevealInFinder(destination);
        }
    }
}
