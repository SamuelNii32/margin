using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Margin.Api.Vocabulary;

internal static class VocabularyTargetMatcher
{
    private static readonly Regex WordPattern = new(
        @"[\p{L}\p{M}\p{Nd}]+(?:['’][\p{L}\p{M}\p{Nd}]+)*(?:-[\p{L}\p{M}\p{Nd}]+(?:['’][\p{L}\p{M}\p{Nd}]+)*)*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool ContainsTarget(string example, string selectedText)
    {
        var target = Words(selectedText);
        var candidate = Words(example);
        if (target.Count == 0 || candidate.Count < target.Count) return false;
        var accepted = target.Select(InflectedForms).ToArray();
        for (var start = 0; start <= candidate.Count - target.Count; start++)
        {
            var matches = true;
            for (var offset = 0; offset < target.Count; offset++)
                if (!accepted[offset].Contains(candidate[start + offset]))
                {
                    matches = false;
                    break;
                }
            if (matches) return true;
        }
        return false;
    }

    public static IReadOnlyList<string> Words(string value) => WordPattern.Matches(value)
        .Select(match => Normalize(match.Value))
        .Where(word => word.Length > 0)
        .ToArray();

    private static HashSet<string> InflectedForms(string word)
    {
        var forms = new HashSet<string>(StringComparer.Ordinal) { word };
        if (word.Length <= 3 || word.Contains('-') || word.Contains('\'')) return forms;
        if (Regex.IsMatch(word, @"(?:tion|sion|ment|ness|ity|ship|ance|ence|ism|ist)$", RegexOptions.CultureInvariant))
        {
            forms.Add(word.EndsWith('s') ? word : word + "s");
            return forms;
        }

        var bases = new HashSet<string>(StringComparer.Ordinal) { word };
        if (word.EndsWith("ies", StringComparison.Ordinal) && word.Length > 4) bases.Add(word[..^3] + "y");
        if (word.EndsWith("ied", StringComparison.Ordinal) && word.Length > 4) bases.Add(word[..^3] + "y");
        if (word.EndsWith("ing", StringComparison.Ordinal) && word.Length > 5)
        {
            var root = word[..^3];
            bases.Add(root);
            bases.Add(root + "e");
            AddWithoutDoubledFinal(root, bases);
        }
        if (word.EndsWith("ed", StringComparison.Ordinal) && word.Length > 4)
        {
            var root = word[..^2];
            bases.Add(root);
            bases.Add(root + "e");
            AddWithoutDoubledFinal(root, bases);
        }
        if (word.EndsWith("es", StringComparison.Ordinal) && word.Length > 4) bases.Add(word[..^2]);
        if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) && word.Length > 4) bases.Add(word[..^1]);

        foreach (var basis in bases.Where(value => value.Length > 2).ToArray()) AddRegularForms(basis, forms);
        return forms;
    }

    private static void AddRegularForms(string basis, ISet<string> forms)
    {
        forms.Add(basis);
        if (basis.EndsWith('y') && basis.Length > 2 && !IsVowel(basis[^2]))
        {
            forms.Add(basis[..^1] + "ies");
            forms.Add(basis[..^1] + "ied");
            forms.Add(basis + "ing");
            return;
        }
        forms.Add(basis + "s");
        forms.Add(basis + "es");
        if (basis.EndsWith('e'))
        {
            forms.Add(basis + "d");
            forms.Add(basis[..^1] + "ing");
        }
        else
        {
            forms.Add(basis + "ed");
            forms.Add(basis + "ing");
            if (IsConsonantVowelConsonant(basis))
            {
                forms.Add(basis + basis[^1] + "ed");
                forms.Add(basis + basis[^1] + "ing");
            }
        }
    }

    private static void AddWithoutDoubledFinal(string value, ISet<string> bases)
    {
        if (value.Length > 2 && value[^1] == value[^2]) bases.Add(value[..^1]);
    }

    private static bool IsConsonantVowelConsonant(string value) => value.Length >= 3
        && !IsVowel(value[^3]) && IsVowel(value[^2]) && !IsVowel(value[^1]) && value[^1] is not ('w' or 'x' or 'y');
    private static bool IsVowel(char value) => value is 'a' or 'e' or 'i' or 'o' or 'u';

    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC)
        .Replace('’', '\'')
        .ToLower(CultureInfo.InvariantCulture);
}
