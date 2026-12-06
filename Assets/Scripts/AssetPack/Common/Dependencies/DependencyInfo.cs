using System;
using System.Collections.Generic;
using System.Linq;
using AssetPack.Common.Versioning;

namespace AssetPack.Common.Dependencies
{
    /// <summary>
    /// Represents a parsed dependency with version constraints.
    /// Format: "domain/identifier [constraint1] [constraint2] ..."
    /// Example: "rr/game >=0.6.0 <0.7.0"
    /// </summary>
    public class DependencyInfo
    {
        public enum DependencyType
        {
            Required,
            Optional,
            Incompatible
        }

        public string Identifier { get; }
        public DependencyType Type { get; }
        public IReadOnlyList<VersionConstraint> Constraints { get; }

        public DependencyInfo(string identifier, DependencyType type, IReadOnlyList<VersionConstraint> constraints)
        {
            Identifier = identifier ?? throw new ArgumentNullException(nameof(identifier));
            Type = type;
            Constraints = constraints ?? throw new ArgumentNullException(nameof(constraints));
        }

        /// <summary>
        /// Parses a dependency string like "rr/game >=0.6.0 <0.7.0" into DependencyInfo.
        /// </summary>
        public static DependencyInfo Parse(string dependencyString, DependencyType type)
        {
            if (string.IsNullOrWhiteSpace(dependencyString))
                throw new ArgumentException("Dependency string cannot be null or empty", nameof(dependencyString));

            var identifier = Tokenize(dependencyString, out var constraintStrings);
            var constraints = new List<VersionConstraint>();
            foreach (var constraintString in constraintStrings)
            {
                try
                {
                    constraints.Add(VersionConstraint.Parse(constraintString));
                }
                catch (Exception ex)
                {
                    throw new ArgumentException($"Failed to parse version constraint '{constraintString}' in dependency '{dependencyString}'", ex);
                }
            }

            return new DependencyInfo(identifier, type, constraints);
        }

        /// <summary>
        /// Why <paramref name="dependencyString"/> would not load, or null if <see cref="Parse"/> accepts it and its
        /// identifier is a well-formed pack identifier.
        /// </summary>
        public static string DescribeProblem(string dependencyString)
        {
            var identifier = Tokenize(dependencyString ?? "", out var constraintStrings);
            var identifierProblem = IdentifierRules.DescribeProblem(IdentifierKind.Pack, identifier);
            if (identifierProblem != null)
                return identifierProblem;

            foreach (var constraintString in constraintStrings)
            {
                try
                {
                    VersionConstraint.Parse(constraintString);
                }
                catch (Exception)
                {
                    return $"'{constraintString}' is not a version constraint. Use e.g. '>=0.6.0', '<0.7.0', '~0.6.0' or '^0.6.0'";
                }
            }

            return null;
        }

        /// <returns>The identifier, or null if <paramref name="dependencyString"/> has no tokens.</returns>
        private static string Tokenize(string dependencyString, out List<string> constraintStrings)
        {
            var parts = dependencyString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            constraintStrings = new List<string>();
            if (parts.Length == 0)
                return null;

            for (int i = 1; i < parts.Length; i++)
            {
                var constraintString = parts[i];
                if (IsBareOperator(constraintString) && i + 1 < parts.Length)
                    constraintString += parts[++i];
                constraintStrings.Add(constraintString);
            }

            return parts[0];
        }

        private static bool IsBareOperator(string s) =>
            s is ">=" or "<=" or "==" or ">" or "<" or "~" or "^";

        /// <summary>
        /// Checks if the given version satisfies all constraints.
        /// If no constraints are specified, any version is acceptable.
        /// </summary>
        public bool IsSatisfiedBy(PackVersion version)
        {
            if (Constraints.Count == 0)
                return true;

            return Constraints.All(constraint => constraint.IsSatisfiedBy(version));
        }

        public override string ToString()
        {
            var typeStr = Type switch
            {
                DependencyType.Required => "required",
                DependencyType.Optional => "optional",
                DependencyType.Incompatible => "incompatible",
                _ => "unknown"
            };

            if (Constraints.Count == 0)
                return $"{Identifier} ({typeStr})";

            var constraintsStr = string.Join(" ", Constraints.Select(c => c.ToString()));
            return $"{Identifier} {constraintsStr} ({typeStr})";
        }
    }
}
