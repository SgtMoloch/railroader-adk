using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using AssetPack.Common.Components;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LiveryWorkshop.EditorTests
{
    public sealed partial class LiveryBundleDependencyProbe
    {
        [Serializable]
        private sealed class LiveryManifest
        {
            public int schemaVersion;
            public string sourceDefinition;
            public string sourcePack;
            public string sourceBundle;
            public string sourceHash;
            public string sourceAddress;
            public MaterialChange[] materials;
            public string destinationDefinition;
        }

        [Serializable]
        private sealed class MaterialChange
        {
            public string name;
            public string property;
            public string png;
            public bool srgb;
            public bool tintChanged;
            public Color tint;
            public string tintProperty;
            public string[] rendererGroups;
            public bool finishChanged;
            public float metallic;
        }

        [SerializeField] private bool _exportMode;
        [SerializeField] private string _manifestPath = "";
        private LiveryManifest _manifest;

        [MenuItem("Tools/Livery Workshop/Build Livery Export")]
        private static void OpenLiveryExport()
        {
            var window = GetWindow<LiveryBundleDependencyProbe>("Livery Import / Build");
            window._exportMode = true;
        }

        private void ReadManifest(string path)
        {
            var manifest = JsonUtility.FromJson<LiveryManifest>(File.ReadAllText(path));
            if (manifest == null || manifest.schemaVersion != 1 || manifest.materials == null || manifest.materials.Length == 0 ||
                string.IsNullOrWhiteSpace(manifest.sourceHash) || string.IsNullOrWhiteSpace(manifest.sourceAddress) ||
                string.IsNullOrWhiteSpace(manifest.sourceBundle) || string.IsNullOrWhiteSpace(manifest.sourcePack) ||
                string.IsNullOrWhiteSpace(manifest.sourceDefinition) ||
                manifest.materials.Any(change => change == null || string.IsNullOrWhiteSpace(change.name)) ||
                manifest.materials.Select(change => change.name).Distinct(StringComparer.Ordinal).Count() != manifest.materials.Length)
                throw new InvalidOperationException("Invalid Livery Workshop export.");
            _manifest = manifest;
            _manifestPath = path;
            _realBundlePath = manifest.sourceBundle;
            _realPrefabAddress = manifest.sourceAddress;
            _status = "Ready to build.";
        }

        private Texture2D LoadPaintTexture(MaterialChange change, string scratch, int index, Texture2D original)
        {
            if (Path.GetFileName(change.png) != change.png || !change.png.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invalid paint file name.");
            string path = Path.Combine(Path.GetDirectoryName(_manifestPath), change.png);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, original == null || original.mipmapCount > 1, !change.srgb);
            if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(path), false))
                throw new InvalidOperationException("Could not decode " + path);
            if (original != null)
            {
                if (texture.width != original.width || texture.height != original.height)
                    throw new InvalidOperationException("Paint texture dimensions differ from source: " + change.name);
                texture.wrapModeU = original.wrapModeU;
                texture.wrapModeV = original.wrapModeV;
                texture.filterMode = original.filterMode;
                texture.anisoLevel = original.anisoLevel;
                texture.mipMapBias = original.mipMapBias;
            }
            texture.name = "LiveryPaint_" + index.ToString("D3");
            texture.Apply(texture.mipmapCount > 1, false);
            AssetDatabase.CreateAsset(texture, scratch + "/" + texture.name + ".asset");
            AssetDatabase.SaveAssetIfDirty(texture);
            return texture;
        }

        private Material MakeExportMaterial(Material source, MaterialChange change, string scratch, int index, Dictionary<Object, ExternalAsset> externals, StringBuilder report)
        {
            if (source == null) throw new InvalidOperationException("A renderer has a null material.");
            Dictionary<string, SavedTextureSlot> sourceSlots = ReadSavedTextures(source);
            DescribeSavedTextures(source, sourceSlots, report);
            string colorProperty = change != null ? change.property : ColorProperty(sourceSlots);
            Texture originalColor = colorProperty != null && sourceSlots.TryGetValue(colorProperty, out SavedTextureSlot originalSlot) ? originalSlot.Texture : null;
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
            material.name = source.name;
            Texture2D color = null;
            if (change != null && !string.IsNullOrEmpty(change.png))
            {
                if (!material.HasProperty(colorProperty)) throw new InvalidOperationException("Shader lacks exported slot: " + colorProperty);
                color = LoadPaintTexture(change, scratch, index, originalColor as Texture2D);
            }
            var replacements = new List<SavedTextureSlot>();
            foreach (SavedTextureSlot slot in sourceSlots.Values)
            {
                Texture replacement = slot.Texture;
                if (color != null && (slot.Name == colorProperty || (originalColor != null && IsColorSlot(slot, colorProperty, originalColor))))
                    replacement = color;
                else if (replacement != null)
                    replacement = (Texture)MakeExternalPlaceholder(replacement, scratch, externals, report);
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
            if (color != null && !replacements.Any(slot => slot.Name == colorProperty))
                replacements.Add(new SavedTextureSlot { Name = colorProperty, Texture = color, Scale = Vector2.one, Offset = Vector2.zero });
            WriteSavedTextures(material, replacements);
            if (change != null && change.tintChanged)
            {
                if (!string.IsNullOrEmpty(change.tintProperty))
                {
                    // Native colorizer exports already contain the effective corrected value.
                    // Do not apply gamma again or overwrite the legacy _Color property.
                    if (change.tintProperty != "_BaseColor")
                        throw new InvalidOperationException("Unsupported explicit tint property: " + change.tintProperty);
                    if (material.HasProperty(change.tintProperty))
                        material.SetColor(change.tintProperty, change.tint);
                    else
                        report.AppendLine("WARNING: resolved shader lacks native tint property on " + change.name);
                }
                else
                {
                    // Preserve compatibility with the original boxcar export schema.
                    foreach (string property in new[] { "_BaseColor", "_Color" })
                    {
                        if (!material.HasProperty(property)) continue;
                        Color tint = change.tint;
                        tint.a = material.GetColor(property).a;
                        material.SetColor(property, tint);
                    }
                }
            }
            if (change != null && change.finishChanged)
            {
                if (material.HasProperty("_PaintParamsBase"))
                {
                    Vector4 finish = material.GetVector("_PaintParamsBase");
                    finish.x = Mathf.Clamp01(change.metallic);
                    material.SetVector("_PaintParamsBase", finish);
                }
                else if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", Mathf.Clamp01(change.metallic));
                material.EnableKeyword("_PAINTMAP_ENABLE");
            }
            report.AppendLine("Local shader: " + shader.name);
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
            AssetDatabase.CreateAsset(material, scratch + "/LiveryMaterial_" + index.ToString("D3") + ".mat");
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

        private void BuildExport(StringBuilder report)
        {
            RequireNoLoadedBundles();
            string sourcePath = Path.GetFullPath(_realBundlePath);
            string sourceHash = HashFile(sourcePath);
            if (!string.Equals(sourceHash, _manifest.sourceHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Source bundle hash differs from the exported model. Choose the exact original bundle.");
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
                foreach (Component component in original.GetComponentsInChildren<Component>(true))
                {
                    if (component == null) throw new InvalidOperationException("Source prefab has a missing script. Install the corresponding ADK component before building.");
                    report.AppendLine("Preserving component: " + component.GetType().FullName + " on " + component.name);
                }
                scratch = CreateScratchFolder();
                clone = Object.Instantiate(original);
                clone.name = "Derived";
                if (PrefabUtility.IsPartOfPrefabInstance(clone)) PrefabUtility.UnpackPrefabInstance(clone, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var externals = new Dictionary<Object, ExternalAsset>();
                var materials = new Dictionary<Material, Material>();
                var remaining = _manifest.materials.ToDictionary(change => change.name, StringComparer.Ordinal);
                foreach (MeshFilter filter in clone.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (filter.sharedMesh != null) filter.sharedMesh = (Mesh)MakeExternalPlaceholder(filter.sharedMesh, scratch, externals, report);
                }
                foreach (MeshCollider collider in clone.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.sharedMesh != null) collider.sharedMesh = (Mesh)MakeExternalPlaceholder(collider.sharedMesh, scratch, externals, report);
                }
                foreach (SkinnedMeshRenderer renderer in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (renderer.sharedMesh != null) renderer.sharedMesh = (Mesh)MakeExternalPlaceholder(renderer.sharedMesh, scratch, externals, report);
                }
                Material ResolveMaterial(Material originalMaterial)
                {
                    if (originalMaterial == null) return null;
                    if (materials.TryGetValue(originalMaterial, out Material replacement)) return replacement;
                    remaining.TryGetValue(originalMaterial.name, out MaterialChange change);
                    if (change == null && _manifest.materials.Any(item => item.name == originalMaterial.name))
                        throw new InvalidOperationException("Ambiguous source material: " + originalMaterial.name);
                    replacement = MakeExportMaterial(originalMaterial, change, scratch, materials.Count, externals, report);
                    remaining.Remove(originalMaterial.name);
                    materials.Add(originalMaterial, replacement);
                    return replacement;
                }

                foreach (Renderer renderer in clone.GetComponentsInChildren<Renderer>(true))
                {
                    Material[] slots = renderer.sharedMaterials;
                    for (int i = 0; i < slots.Length; i++) slots[i] = ResolveMaterial(slots[i]);
                    renderer.sharedMaterials = slots;
                }
                foreach (MaterialMap map in clone.GetComponentsInChildren<MaterialMap>(true))
                {
                    map.ReplaceMaterials(ResolveMaterial);
                    report.AppendLine("Remapped MaterialMap on " + map.name + ": " + map.entries.Count + " entries.");
                }

                // Preserve all available component types. Remap serialized references instead
                // of rejecting a component just because it was absent from the boxcar probe.
                foreach (Component component in clone.GetComponentsInChildren<Component>(true))
                {
                    using (var serialized = new SerializedObject(component))
                    {
                        SerializedProperty property = serialized.GetIterator();
                        while (property.Next(true))
                        {
                            if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                            Object reference = property.objectReferenceValue;
                            if (reference == null || !EditorUtility.IsPersistent(reference) ||
                                !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(reference))) continue;
                            try
                            {
                                if (reference is Material sourceMaterial)
                                    property.objectReferenceValue = ResolveMaterial(sourceMaterial);
                                else if (reference is MonoScript && component is MonoBehaviour behaviour)
                                {
                                    MonoScript script = MonoScript.FromMonoBehaviour(behaviour);
                                    if (script == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(script)))
                                    {
                                        script = AssetDatabase.FindAssets("t:MonoScript")
                                            .Select(guid => AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid)))
                                            .FirstOrDefault(candidate => candidate != null && candidate.GetClass() == behaviour.GetType());
                                    }
                                    if (script == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(script)))
                                        throw new InvalidOperationException("No local ADK script for " + behaviour.GetType().FullName);
                                    property.objectReferenceValue = script;
                                }
                                else
                                    property.objectReferenceValue = MakeExternalPlaceholder(reference, scratch, externals, report);
                            }
                            catch (Exception ex)
                            {
                                throw new InvalidOperationException("Cannot preserve bundle reference: " + component.GetType().FullName +
                                    " / " + component.name + " / " + property.propertyPath + " / " + reference.name, ex);
                            }
                        }
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                    }
                }
                if (remaining.Count != 0) throw new InvalidOperationException("Unmatched exported materials: " + string.Join(", ", remaining.Keys));
                if (materials.Count == 0 || !externals.Keys.Any(x => x is Mesh))
                    throw new InvalidOperationException("No source meshes/materials found.");
                string prefabPath = scratch + "/Derived.prefab";
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(clone, prefabPath);
                if (saved == null) throw new InvalidOperationException("Could not save placeholder prefab.");
                if (saved.GetComponentsInChildren<Component>(true).Any(component => component == null))
                    throw new InvalidOperationException("Saved prefab contains a missing script.");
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
                WriteRealBundle(prefabPath, mappings, externalName, report, "livery-" + Guid.NewGuid().ToString("N"), "livery.prefab", "Bundle");
                var info = new RealRunInfo { sourcePath = sourcePath, sourceAddress = _realPrefabAddress.Trim(), sourceHash = sourceHash, unityVersion = Application.unityVersion, buildTarget = EditorUserBuildSettings.activeBuildTarget.ToString() };
                File.WriteAllText(Path.Combine(_folder, "RealRun.json"), JsonUtility.ToJson(info, true));
                report.AppendLine("Build completed. Prefab address: livery.prefab. Verify in Railroader.");
                foreach (MaterialChange change in _manifest.materials)
                {
                    if (change.rendererGroups == null || change.rendererGroups.Length == 0) continue;
                    report.AppendLine("Fixed livery: disable/remove source RendererGroup components for '" + change.name + "': " +
                        string.Join(", ", change.rendererGroups) + ". Otherwise runtime styles may overwrite exported paint.");
                }
            }
            finally
            {
                if (clone != null) Object.DestroyImmediate(clone);
                if (source != null) source.Unload(true);
                DeleteScratchFolder(scratch, report);
            }
        }

    }
}
