#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Railroader.AssetTools
{
    internal enum RailroaderLoadModelKind
    {
        StaticLoadModel,
        LinearLoadModel
    }

    [Serializable]
    internal sealed class RailroaderLoadModelDefinitionOptions
    {
        internal RailroaderLoadModelKind Kind = RailroaderLoadModelKind.StaticLoadModel;
        internal string IdentifierName = "";
        internal string DisplayName = "";
        internal string LoadIdentifiers = "";
        internal string CarTypeFilter = "*";
        internal Vector3 Size = new Vector3(2.6f, 2.0f, 11.0f);
        internal Vector3 MinimumSize = new Vector3(2.0f, 1.0f, 8.0f);
        internal Vector3 MaximumSize = new Vector3(100.0f, 100.0f, 100.0f);
        internal float LinearSpacing = 1.0f;
        internal float LinearAmount = 1000.0f;
        internal float LinearLength = 1.0f;
    }

    internal static class RailroaderLoadModelDefinitionPreset
    {
        internal static void DrawOptions(RailroaderLoadModelDefinitionOptions options, bool showKind = true)
        {
            if (showKind)
            {
                options.Kind = (RailroaderLoadModelKind)EditorGUILayout.EnumPopup("Load model kind", options.Kind);
            }
            options.IdentifierName = EditorGUILayout.TextField("Definition ID (name)", options.IdentifierName);
            options.DisplayName = EditorGUILayout.TextField("Display Name", options.DisplayName);
            EditorGUILayout.LabelField("Load identifiers (one per line)");
            options.LoadIdentifiers = EditorGUILayout.TextArea(options.LoadIdentifiers, GUILayout.MinHeight(48));
            options.CarTypeFilter = EditorGUILayout.TextField("AAR car type filter", options.CarTypeFilter);
            options.Size = EditorGUILayout.Vector3Field("Size (m)", options.Size);
            options.MinimumSize = EditorGUILayout.Vector3Field("Minimum size (m)", options.MinimumSize);
            options.MaximumSize = EditorGUILayout.Vector3Field("Maximum size (m)", options.MaximumSize);

            if (options.Kind == RailroaderLoadModelKind.LinearLoadModel)
            {
                options.LinearAmount = EditorGUILayout.FloatField("Load amount / model", options.LinearAmount);
                options.LinearLength = EditorGUILayout.FloatField("Model length (m)", options.LinearLength);
                options.LinearSpacing = EditorGUILayout.FloatField("Spacing (m)", options.LinearSpacing);
            }
            EditorGUILayout.HelpBox("The selected root prefab becomes the visual model reference. " +
                "Use an existing Load identifier such as rr/ties or your own domain/load-id. " +
                "The '*' car type filter includes freight cars of any type. " +
                "Check size values and placement in-game; they are initial estimates.",
                MessageType.Info);
        }

        internal static JObject BuildDraft(string pack, string prefabName,
            RailroaderLoadModelDefinitionOptions options)
        {
            string[] loadIds = Validate(pack, prefabName, options, true);
            string name = string.IsNullOrWhiteSpace(options.DisplayName)
                ? RailroaderStarterDefinitions.DisplayName(prefabName) + " Load"
                : options.DisplayName.Trim();

            JObject definition = new JObject
            {
                ["kind"] = options.Kind.ToString(),
                ["loadIdentifiers"] = new JArray(loadIds),
                ["carTypeFilter"] = options.CarTypeFilter.Trim(),
                ["size"] = Vector(options.Size),
                ["minimumSize"] = Vector(options.MinimumSize),
                ["maximumSize"] = Vector(options.MaximumSize),
                ["scaleMode"] = "None"
            };

            string modelReference = "./" + prefabName;
            if (options.Kind == RailroaderLoadModelKind.StaticLoadModel)
            {
                definition["models"] = new JArray(modelReference);
                definition["instances"] = new JArray(new JObject
                {
                    ["position"] = new JArray(0, 0, 0),
                    ["rotation"] = new JArray(0, 0, 0, 1),
                    ["scale"] = new JArray(1, 1, 1)
                });
            }
            else
            {
                definition["models"] = new JArray(new JObject
                {
                    ["reference"] = modelReference,
                    ["amount"] = options.LinearAmount,
                    ["length"] = options.LinearLength
                });
                definition["spacing"] = options.LinearSpacing;
            }

            return new JObject
            {
                ["identifier"] = RailroaderStarterDefinitions.DefinitionId(pack, options.IdentifierName.Trim()),
                ["metadata"] = new JObject { ["name"] = name },
                ["definition"] = definition
            };
        }

        internal static string CreateIfMissing(string pack, string prefabName,
            RailroaderLoadModelDefinitionOptions options)
        {
            JObject draft = BuildDraft(pack, prefabName, options);
            string id = (string)draft["identifier"];
            string relativePath = pack + "/Definitions.json";
            string absolutePath = RailroaderAssetPackTools.Absolute(relativePath);

            JToken root;
            JArray entries = RailroaderStarterDefinitions.LoadEntries(absolutePath, out root);
            if (CheckExisting(entries, id))
            {
                return "Already exists: " + id + ". Kept unchanged.";
            }

            string notes = "Verify model size, load identifiers and AAR car filter. " +
                "A single centered instance is supplied for Static loads; " +
                "Linear loads use one repeated prefab model. Fine-tune in game as needed.";
            if (!RailroaderDefinitionReview.Confirm(draft.ToString(Formatting.Indented), notes))
            {
                return "Load model creation canceled. No definitions changed.";
            }

            entries = RailroaderStarterDefinitions.LoadEntries(absolutePath, out root);
            if (CheckExisting(entries, id))
            {
                return "Definition appeared during review; existing entry preserved: " + id;
            }

            entries.Add(draft);
            File.WriteAllText(absolutePath, root.ToString(Formatting.Indented) + "\n",
                new UTF8Encoding(false));
            AssetDatabase.ImportAsset(relativePath, ImportAssetOptions.ForceSynchronousImport);
            return "Created " + options.Kind + " definition " + id + ".";
        }

        private static bool CheckExisting(JArray entries, string id)
        {
            int matches = entries.OfType<JObject>().Count(entry =>
                string.Equals((string)entry["identifier"], id, StringComparison.OrdinalIgnoreCase));
            if (matches > 1)
            {
                throw new InvalidOperationException("Duplicate definition identifier: " + id);
            }
            return matches == 1;
        }

        private static JArray Vector(Vector3 value)
        {
            return new JArray(value.x, value.y, value.z);
        }

        // Used by Asset Importer before copying an FBX: the root prefab will be
        // created by the import and therefore cannot be required at this point.
        internal static void ValidateForImport(string pack, string prefabName,
            RailroaderLoadModelDefinitionOptions options)
        {
            Validate(pack, prefabName, options, false);
        }

        private static string[] Validate(string pack, string prefabName,
            RailroaderLoadModelDefinitionOptions options, bool requireExistingPrefab)
        {
            if (!RailroaderAssetPackTools.ValidPack(pack) ||
                !RailroaderAssetPackTools.ValidAssetName(prefabName))
            {
                throw new InvalidOperationException("Select a valid pack and existing root prefab.");
            }
            string prefabPath = pack + "/" + prefabName + ".prefab";
            if (requireExistingPrefab && AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) == null)
            {
                throw new InvalidOperationException("Missing root prefab: " + prefabPath);
            }
            if (options == null || string.IsNullOrWhiteSpace(options.IdentifierName) ||
                !Regex.IsMatch(options.IdentifierName.Trim(), @"^[A-Za-z0-9][A-Za-z0-9._-]*$"))
            {
                throw new InvalidOperationException("Enter a valid load model definition ID (no spaces/slashes).");
            }
            string[] loadIds = (options.LoadIdentifiers ?? "")
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (loadIds.Length == 0 || loadIds.Any(id =>
                !Regex.IsMatch(id, @"^(\./|[A-Za-z0-9._-]+/)[A-Za-z0-9._-]+$")))
            {
                throw new InvalidOperationException("Enter at least one valid load identifier " +
                    "(for example rr/ties or ./custom-load), one per line.");
            }
            if (string.IsNullOrWhiteSpace(options.CarTypeFilter))
            {
                throw new InvalidOperationException("Enter a car type filter (use '*' for any).");
            }
            ValidateSize(options.Size, "Size");
            ValidateSize(options.MinimumSize, "Minimum size");
            ValidateSize(options.MaximumSize, "Maximum size");
            if (options.MinimumSize.x > options.MaximumSize.x ||
                options.MinimumSize.y > options.MaximumSize.y ||
                options.MinimumSize.z > options.MaximumSize.z)
            {
                throw new InvalidOperationException("Minimum size cannot exceed maximum size.");
            }
            if (options.Kind == RailroaderLoadModelKind.LinearLoadModel &&
                (!FinitePositive(options.LinearAmount) || !FinitePositive(options.LinearLength) ||
                 float.IsNaN(options.LinearSpacing) || float.IsInfinity(options.LinearSpacing) ||
                 options.LinearSpacing < 0.0f))
            {
                throw new InvalidOperationException("Linear model amount/length must be positive " +
                    "and spacing must be non-negative and finite.");
            }
            return loadIds;
        }

        private static void ValidateSize(Vector3 vector, string label)
        {
            if (!FinitePositive(vector.x) || !FinitePositive(vector.y) || !FinitePositive(vector.z))
            {
                throw new InvalidOperationException(label + " dimensions must be positive, finite numbers.");
            }
        }

        private static bool FinitePositive(float number)
        {
            return !float.IsNaN(number) && !float.IsInfinity(number) && number > 0.0f;
        }
    }
}
#endif
