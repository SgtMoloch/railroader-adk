using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AssetPack.Common
{
    public enum IdentifierKind
    {
        /// <summary>A pack's <c>domain/name</c> identifier, from its Info.json.</summary>
        Pack,

        /// <summary>A definition's <c>domain/name</c> identifier, or a reference naming one.</summary>
        Definition,

        /// <summary>A reference to an asset: <c>domain/asset</c>, or <c>./asset</c> within the same pack.</summary>
        AssetReference,
    }

    /// <summary>
    /// The string rules for pack identifiers, definition identifiers and asset references, checked by the editor fields.
    /// The loader also applies the pack rule and the definition rule for a map's references.
    /// </summary>
    public static class IdentifierRules
    {
        private static readonly Regex PartRegex = new(@"\A[a-z0-9][a-z0-9.-]*\z", RegexOptions.Compiled);

        /// <summary>
        /// Why <paramref name="text"/> breaks the rule for <paramref name="kind"/>, or null if it doesn't. An empty asset
        /// reference is valid (it means no reference); an empty pack or definition identifier is not.
        /// </summary>
        /// <remarks>
        /// An asset's name is free-form ("./Headlight MountT", "rr/passenger_seat06" ship as model names), so only an
        /// asset reference's structure and domain are checked. A definition name may start with a digit because shipped
        /// content does ("rr/1860s-farm-house"); pack parts must start with a letter.
        /// </remarks>
        public static string DescribeProblem(IdentifierKind kind, string text)
        {
            if (string.IsNullOrEmpty(text))
                return kind == IdentifierKind.AssetReference ? null : $"Enter an identifier, like {Example(kind)}.";

            var trimmed = text.Trim();
            if (trimmed != text)
            {
                var trimmedProblem = trimmed.Length > 0 ? DescribeProblem(kind, trimmed) : null;
                return trimmedProblem ?? "Remove the spaces at the start or end.";
            }

            return kind == IdentifierKind.AssetReference ? DescribeAssetReferenceProblem(text) : DescribeIdProblem(kind, text);
        }

        private static string DescribeIdProblem(IdentifierKind kind, string text)
        {
            if (!Utilities.TryParseDomainAsset(text, out var domain, out var name) || domain.Length == 0 || domain == ".")
            {
                var bare = domain == null ? text : name;
                var slug = Slugify(bare);
                return $"Needs a domain, like yourname/{(slug.Length > 0 ? slug : "name")}.";
            }

            if (name.Length == 0)
                return "Needs a name after the slash.";

            if (IsWellFormedPart(kind, domain) && IsWellFormedPart(kind, name))
                return null;

            return kind == IdentifierKind.Pack
                ? "Use lowercase letters, digits, hyphens and dots, and start each part with a letter."
                : "Use lowercase letters, digits, hyphens and dots.";
        }

        private static string DescribeAssetReferenceProblem(string text)
        {
            if (!Utilities.TryParseDomainAsset(text, out var domain, out var name))
                return "Needs a domain, or ./ for this pack.";

            if (domain.Length == 0)
                return "Needs a domain before the slash, or ./ for this pack.";

            if (name.Length == 0)
                return "Needs a name after the slash.";

            if (domain == "." || PartRegex.IsMatch(domain))
                return null;

            return "Use lowercase letters, digits, hyphens and dots in the domain.";
        }

        private static bool IsWellFormedPart(IdentifierKind kind, string part)
        {
            return PartRegex.IsMatch(part) && (kind != IdentifierKind.Pack || (part[0] >= 'a' && part[0] <= 'z'));
        }

        private static string Example(IdentifierKind kind) => kind == IdentifierKind.Pack ? "yourname/my-pack" : "yourname/my-definition";

        /// <summary>
        /// A lowercase kebab-case ASCII slug of <paramref name="text"/>, e.g. <c>"Schöner Wagen"</c> to
        /// <c>"schoner-wagen"</c>. Accents are stripped and other non-ASCII letters dropped; empty if nothing is left.
        /// </summary>
        public static string Slugify(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            // FormD splits accents into combining marks, which are dropped below.
            var decomposed = text.Normalize(NormalizationForm.FormD);

            var builder = new StringBuilder(decomposed.Length);
            var pendingHyphen = false;
            foreach (var ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    continue;

                if (ch >= 'A' && ch <= 'Z')
                {
                    if (pendingHyphen && builder.Length > 0) builder.Append('-');
                    builder.Append((char)(ch + ('a' - 'A')));
                    pendingHyphen = false;
                }
                else if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    if (pendingHyphen && builder.Length > 0) builder.Append('-');
                    builder.Append(ch);
                    pendingHyphen = false;
                }
                else
                {
                    pendingHyphen = builder.Length > 0;
                }
            }
            return builder.ToString();
        }
    }
}
