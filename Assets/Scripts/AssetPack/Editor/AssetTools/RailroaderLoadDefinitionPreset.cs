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
    // A Load is a freight commodity definition, not a visual load model.
    // It has no prefab or modelIdentifier and can be authored in an otherwise empty pack.
    internal enum RailroaderLoadUnits
    {
        Pounds,
        Gallons,
        Quantity
    }

    [Serializable]
    internal sealed class RailroaderLoadDefinitionOptions
    {
        internal string IdentifierName = "";
        internal string DisplayName = "";
        internal string Description = "";
        internal RailroaderLoadUnits Units = RailroaderLoadUnits.Pounds;
        internal string CarTypeFilter = "*";
        internal float Density = 62.4f;
        internal float UnitWeightInPounds = 1.0f;
        internal float CostPerUnit = 0.0f;
        internal float PayPerQuantity = 0.0f;
        internal bool Importable = true;
    }

    internal static class RailroaderLoadDefinitionPreset
    {
        internal static void DrawOptions(RailroaderLoadDefinitionOptions options)
        {
            EditorGUILayout.LabelField("Freight Load", EditorStyles.boldLabel);
            options.IdentifierName = EditorGUILayout.TextField("Load ID (name)", options.IdentifierName);
            options.DisplayName = EditorGUILayout.TextField("Display Name", options.DisplayName);
            options.Description = EditorGUILayout.TextField("Description", options.Description);
            options.Units = (RailroaderLoadUnits)EditorGUILayout.EnumPopup("Units", options.Units);
            options.CarTypeFilter = EditorGUILayout.TextField("AAR car type filter", options.CarTypeFilter);
            options.Importable = EditorGUILayout.Toggle("Importable", options.Importable);
            options.Density = EditorGUILayout.FloatField("Density (lb / ft³)", options.Density);
            if (options.Units == RailroaderLoadUnits.Quantity)
            {
                options.UnitWeightInPounds = EditorGUILayout.FloatField(
                    "Weight per item (lb)", options.UnitWeightInPounds);
            }
            options.CostPerUnit = EditorGUILayout.FloatField("Cost per unit", options.CostPerUnit);
            options.PayPerQuantity = EditorGUILayout.FloatField("Payment per quantity", options.PayPerQuantity);

            EditorGUILayout.HelpBox("Creates a freight commodity (kind: Load), not a StaticLoadModel " +
                "or LinearLoadModel. Use '*' to allow any AAR car type. Set the car type filter " +
                "and economic values for your intended commodity; no FBX or prefab is needed.",
                MessageType.Info);
        }

        internal static JObject BuildDraft(string pack, RailroaderLoadDefinitionOptions options)
        {
            Validate(pack, options);

            string name = string.IsNullOrWhiteSpace(options.DisplayName)
                ? RailroaderStarterDefinitions.DisplayName(options.IdentifierName.Trim())
                : options.DisplayName.Trim();
            string description = string.IsNullOrWhiteSpace(options.Description)
                ? name : options.Description.Trim();

            JObject definition = new JObject
            {
                ["kind"] = "Load",
                ["description"] = description,
                ["units"] = options.Units.ToString(),
                ["carTypeFilter"] = options.CarTypeFilter.Trim(),
                ["importable"] = options.Importable,
                ["density"] = options.Density,
                ["costPerUnit"] = options.CostPerUnit,
                ["payPerQuantity"] = options.PayPerQuantity
            };

            if (options.Units == RailroaderLoadUnits.Quantity)
            {
                definition["unitWeightInPounds"] = options.UnitWeightInPounds;
            }

            return new JObject
            {
                ["identifier"] = RailroaderStarterDefinitions.DefinitionId(pack, options.IdentifierName.Trim()),
                ["metadata"] = new JObject
                {
                    ["name"] = name
                },
                ["definition"] = definition
            };
        }

        internal static string CreateIfMissing(string pack, RailroaderLoadDefinitionOptions options)
        {
            JObject draft = BuildDraft(pack, options);
            string id = (string)draft["identifier"];
            string relativePath = pack + "/Definitions.json";
            string absolutePath = RailroaderAssetPackTools.Absolute(relativePath);

            JToken root;
            JArray entries = RailroaderStarterDefinitions.LoadEntries(absolutePath, out root);
            AssertNoDuplicate(entries, id);
            if (HasDefinition(entries, id))
            {
                return "Already exists: " + id + ". Kept unchanged.";
            }

            string notes = "Confirm the car type filter, weight/density, and payment values " +
                "before using this load in-game. Visual load models are separate definitions.";
            if (!RailroaderDefinitionReview.Confirm(draft.ToString(Formatting.Indented), notes))
            {
                return "Load definition creation canceled. No definitions changed.";
            }

            // Re-read the JSON after the modal window, so edits made during review
            // are not silently overwritten. This mirrors the existing starter workflow.
            entries = RailroaderStarterDefinitions.LoadEntries(absolutePath, out root);
            AssertNoDuplicate(entries, id);
            if (HasDefinition(entries, id))
            {
                return "Definition appeared during review; existing entry preserved: " + id;
            }

            entries.Add(draft);
            File.WriteAllText(absolutePath, root.ToString(Formatting.Indented) + "\n",
                new UTF8Encoding(false));
            AssetDatabase.ImportAsset(relativePath, ImportAssetOptions.ForceSynchronousImport);
            return "Created Load definition " + id + " (no prefab required).";
        }

        private static bool HasDefinition(JArray entries, string identifier)
        {
            return entries.OfType<JObject>().Any(entry =>
                string.Equals((string)entry["identifier"], identifier,
                    StringComparison.OrdinalIgnoreCase));
        }

        private static void AssertNoDuplicate(JArray entries, string identifier)
        {
            int matches = entries.OfType<JObject>().Count(entry =>
                string.Equals((string)entry["identifier"], identifier,
                    StringComparison.OrdinalIgnoreCase));
            if (matches > 1)
            {
                throw new InvalidOperationException("Duplicate definition identifier: " + identifier);
            }
        }

        private static void Validate(string pack, RailroaderLoadDefinitionOptions options)
        {
            if (!RailroaderAssetPackTools.ValidPack(pack))
            {
                throw new InvalidOperationException("Choose an existing ADK asset pack first.");
            }
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }
            string name = options.IdentifierName == null ? "" : options.IdentifierName.Trim();
            if (!Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._-]*$"))
            {
                throw new InvalidOperationException("Load ID must use letters, numbers, dots, " +
                    "underscores, or hyphens, and cannot contain spaces or slashes.");
            }
            if (string.IsNullOrWhiteSpace(options.CarTypeFilter))
            {
                throw new InvalidOperationException("Enter a car type filter, or '*' for any car type.");
            }
            if (!FiniteNonnegative(options.Density) || options.Density <= 0.0f)
            {
                throw new InvalidOperationException("Density must be a positive, finite number.");
            }
            if (!FiniteNonnegative(options.CostPerUnit) || !FiniteNonnegative(options.PayPerQuantity))
            {
                throw new InvalidOperationException("Cost and payment must be finite non-negative numbers.");
            }
            if (options.Units == RailroaderLoadUnits.Quantity &&
                (!FiniteNonnegative(options.UnitWeightInPounds) || options.UnitWeightInPounds <= 0.0f))
            {
                throw new InvalidOperationException("Quantity loads need a positive weight per item.");
            }
        }

        private static bool FiniteNonnegative(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0.0f;
        }
    }
}
#endif
