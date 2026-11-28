using System.Text;

namespace CodexUsage.Pricing;

// Port of keys.rs. The Rust works on UTF-8 bytes; every byte-level predicate used there is ASCII-only,
// so this port works on UTF-16 chars (lengths and indices are in chars). Results differ from the Rust
// only for non-ASCII model ids when a byte length / byte offset itself matters.
internal static class PricingKeys
{
    private const int ModelDateSuffixDigits = 8;

    private static bool IsAsciiAlphanumeric(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

    // Port of keys.rs: with_names (reference-type results)
    public static T? WithNames<T>(string model, Func<string, T?> choose) where T : class
    {
        T? Spelled(string name)
        {
            T? first = choose(name);
            if (first != null)
            {
                return first;
            }
            foreach (string spelling in AlternateSpellings(name))
            {
                T? found = choose(spelling);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        T? result = Spelled(model);
        if (result != null)
        {
            return result;
        }
        string alias = ModelAliases.ResolveModelName(model);
        if (string.Equals(alias, model, StringComparison.Ordinal))
        {
            return null;
        }
        return Spelled(alias);
    }

    // Port of keys.rs: with_names (value-type results)
    public static T? WithNamesValue<T>(string model, Func<string, T?> choose) where T : struct
    {
        T? Spelled(string name)
        {
            T? first = choose(name);
            if (first.HasValue)
            {
                return first;
            }
            foreach (string spelling in AlternateSpellings(name))
            {
                T? found = choose(spelling);
                if (found.HasValue)
                {
                    return found;
                }
            }
            return null;
        }

        T? result = Spelled(model);
        if (result.HasValue)
        {
            return result;
        }
        string alias = ModelAliases.ResolveModelName(model);
        if (string.Equals(alias, model, StringComparison.Ordinal))
        {
            return null;
        }
        return Spelled(alias);
    }

    // NOTE(2026-11-21, #2226): Every lookup tries the same other spellings in the same order: the vendor's own spelling, then the built-in alias.
    // Port of keys.rs: alternate_spellings
    public static IEnumerable<string> AlternateSpellings(string model)
    {
        string? vendor = VendorSpelling(model);
        if (vendor != null)
        {
            yield return vendor;
        }
        string? alias = PricingAlias(model);
        if (alias != null)
        {
            yield return alias;
        }
    }

    // Port of keys.rs: unlabeled_model
    public static string UnlabeledModel(string label)
    {
        if (label.Length == 0 || label[0] != '[')
        {
            return label;
        }
        string rest = label.Substring(1);
        int index = rest.IndexOf("] ", StringComparison.Ordinal);
        return index < 0 ? label : rest.Substring(index + 2);
    }

    // Port of keys.rs: last_segment
    public static string LastSegment(string key)
    {
        int index = key.LastIndexOf('/');
        return index < 0 ? key : key.Substring(index + 1);
    }

    // Port of keys.rs: pricing_key_matches
    public static bool PricingKeyMatches(string candidate, string model, string normalizedModel) =>
        NamesSameModel(false, model, model, candidate)
        || NamesSameModel(true, normalizedModel, model, candidate);

    // Port of keys.rs: names_pricing_key
    public static bool NamesPricingKey(string candidate, string model, string normalizedModel) =>
        ContainsPricingKey(false, model, model, candidate)
        || ContainsPricingKey(true, normalizedModel, model, candidate);

    // NOTE(2026-11-20, #2236): Either id may carry only a host or provider qualifier in front of the other.
    // Port of keys.rs: names_same_model::<NORMALIZE>
    internal static bool NamesSameModel(bool normalize, string model, string rawModel, string key)
    {
        if (model.Length >= key.Length)
        {
            return ContainsPricingKey(normalize, model, rawModel, key);
        }
        int start = key.Length - model.Length;
        return IsQualifierEnd(key[start - 1])
            && KeyBytesMatch(normalize, key.Substring(start), model);
    }

    // Port of keys.rs: contains_pricing_key::<NORMALIZE>
    internal static bool ContainsPricingKey(bool normalize, string value, string rawValue, string key)
    {
        foreach (int index in KeyPositions(normalize, value, key))
        {
            // `raw_value.as_bytes().get(before)` is None when out of range, and is_none_or(..) is then true.
            bool beforeOk = index == 0
                || index - 1 >= rawValue.Length
                || IsQualifierEnd(rawValue[index - 1]);
            if (beforeOk && IsPriceNeutralSuffix(value.Substring(index + key.Length), FamilyWords(key)))
            {
                return true;
            }
        }
        return false;
    }

    // Port of keys.rs: key_bytes_match::<NORMALIZE>
    private static bool KeyBytesMatch(bool normalize, string key, string identity)
    {
        if (normalize)
        {
            if (key.Length != identity.Length)
            {
                return false;
            }
            for (int i = 0; i < key.Length; i++)
            {
                if (NormalizeKeyChar(key[i]) != identity[i])
                {
                    return false;
                }
            }
            return true;
        }
        return string.Equals(key, identity, StringComparison.Ordinal);
    }

    // NOTE(2026-11-21, #2226): finds the same non-overlapping positions as `str::match_indices`.
    // Port of keys.rs: key_positions::<NORMALIZE>
    internal static IEnumerable<int> KeyPositions(bool normalize, string text, string key)
    {
        int start = 0;
        if (key.Length == 0)
        {
            // Empty key: every char boundary, including text.len().
            while (true)
            {
                int index = start;
                if (index > text.Length)
                {
                    yield break;
                }
                yield return index;
                if (index >= text.Length)
                {
                    start = text.Length + 1;
                }
                else
                {
                    start = index + (char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1);
                }
            }
        }
        char first = normalize ? NormalizeKeyChar(key[0]) : key[0];
        while (start + key.Length <= text.Length)
        {
            int found = text.IndexOf(first, start, text.Length - key.Length - start + 1);
            if (found < 0)
            {
                yield break;
            }
            bool matched;
            if (normalize)
            {
                matched = true;
                for (int i = 0; i < key.Length; i++)
                {
                    if (NormalizeKeyChar(key[i]) != text[found + i])
                    {
                        matched = false;
                        break;
                    }
                }
            }
            else
            {
                matched = string.CompareOrdinal(text, found, key, 0, key.Length) == 0;
            }
            if (matched)
            {
                start = found + key.Length;
                yield return found;
                continue;
            }
            start = found + 1;
        }
    }

    // Port of keys.rs: is_qualifier_end
    public static bool IsQualifierEnd(char c) => !IsAsciiAlphanumeric(c) && c != '-' && c != '_';

    // Port of keys.rs: starts_price_neutral_suffix
    public static bool StartsPriceNeutralSuffix(char c) =>
        c == '[' || c == '-' || c == '.' || c == '_' || c == ':' || c == '@';

    // Port of keys.rs: is_price_neutral_suffix
    private static bool IsPriceNeutralSuffix(string suffix, string[] family)
    {
        string rest = suffix;
        while (rest.Length > 0)
        {
            char separator = rest[0];
            if (separator == '[')
            {
                int end = rest.IndexOf(']');
                if (end < 0)
                {
                    return false;
                }
                rest = rest.Substring(end + 1);
                continue;
            }
            if (!StartsPriceNeutralSuffix(separator))
            {
                return false;
            }
            int wordLen = 0;
            while (1 + wordLen < rest.Length && IsAsciiAlphanumeric(rest[1 + wordLen]))
            {
                wordLen++;
            }
            string word = rest.Substring(1, wordLen);
            string after = rest.Substring(1 + wordLen);
            string? next;
            if ((next = DateSuffixEnd(word, after)) != null)
            {
                rest = next;
            }
            else if ((next = DeploymentRevisionEnd(word, after)) != null)
            {
                rest = next;
            }
            else if ((next = PriceNeutralWordEnd(rest.Substring(1), family)) != null)
            {
                rest = next;
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    // Port of keys.rs: family_words
    private static string[] FamilyWords(string key)
    {
        string segment = LastSegment(key);
        var names = new List<string> { segment };
        for (int i = 0; i < segment.Length; i++)
        {
            if (segment[i] == '.')
            {
                names.Add(segment.Substring(i + 1));
            }
        }
        foreach ((string family, string[] words) in PricingData.FamilyPriceNeutralSuffixWords)
        {
            foreach (string name in names)
            {
                if (NamesFamily(name, family))
                {
                    return words;
                }
            }
        }
        return [];
    }

    // NOTE(2026-11-20): Lookup treats `.` and `@` in a key as `-`, so a `.` in a family name must also match `-`.
    // Port of keys.rs: names_family
    private static bool NamesFamily(string name, string family)
    {
        if (name.Length < family.Length)
        {
            return false;
        }
        for (int i = 0; i < family.Length; i++)
        {
            char c = name[i];
            char expected = family[i];
            if (!(c == expected || (expected == '.' && (c == '-' || IsPricingKeySeparator(c)))))
            {
                return false;
            }
        }
        return true;
    }

    // Port of keys.rs: price_neutral_word_end
    private static string? PriceNeutralWordEnd(string rest, string[] family)
    {
        foreach (string word in PricingData.PriceNeutralSuffixWords.Concat(family))
        {
            if (rest.StartsWith(word, StringComparison.Ordinal))
            {
                string after = rest.Substring(word.Length);
                if (!(after.Length > 0 && IsAsciiAlphanumeric(after[0])))
                {
                    return after;
                }
            }
        }
        return null;
    }

    // Port of keys.rs: date_suffix_end
    private static string? DateSuffixEnd(string word, string after)
    {
        if (IsDigits(word, ModelDateSuffixDigits))
        {
            return after;
        }
        if (after.Length < 1 || after[0] != '-')
        {
            return null;
        }
        string stripped = after.Substring(1);
        if (stripped.Length < 2)
        {
            return null;
        }
        string month = stripped.Substring(0, 2);
        if (after.Length < 3)
        {
            return null;
        }
        string afterDay = after.Substring(3);
        if (afterDay.Length < 1 || afterDay[0] != '-')
        {
            return null;
        }
        string dayStripped = afterDay.Substring(1);
        if (dayStripped.Length < 2)
        {
            return null;
        }
        string day = dayStripped.Substring(0, 2);
        if (after.Length < 6)
        {
            return null;
        }
        string rest = after.Substring(6);
        if (IsDigits(word, 4)
            && IsDigits(month, 2)
            && IsDigits(day, 2)
            && !(rest.Length > 0 && IsAsciiAlphanumeric(rest[0])))
        {
            return rest;
        }
        return null;
    }

    // Port of keys.rs: deployment_revision_end
    private static string? DeploymentRevisionEnd(string word, string after)
    {
        if (word.Length == 0 || word[0] != 'v')
        {
            return null;
        }
        string revision = word.Substring(1);
        if (after.Length == 0 || after[0] != ':')
        {
            return null;
        }
        string minor = after.Substring(1);
        int minorLen = 0;
        while (minorLen < minor.Length && IsAsciiDigit(minor[minorLen]))
        {
            minorLen++;
        }
        if (IsDigits(revision, Math.Max(revision.Length, 1)) && minorLen > 0)
        {
            return minor.Substring(minorLen);
        }
        return null;
    }

    // Port of keys.rs: is_digits
    private static bool IsDigits(string value, int len)
    {
        if (value.Length != len)
        {
            return false;
        }
        foreach (char c in value)
        {
            if (!IsAsciiDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    // Port of keys.rs: is_pricing_key_separator
    public static bool IsPricingKeySeparator(char c) => c == '.' || c == '@';

    // Port of keys.rs: normalize_key_byte
    internal static char NormalizeKeyChar(char c) => IsPricingKeySeparator(c) ? '-' : c;

    // Port of keys.rs: dash_pricing_key_separators
    public static string DashPricingKeySeparators(IEnumerable<char> chars)
    {
        var builder = new StringBuilder();
        foreach (char c in chars)
        {
            builder.Append(c == '.' || c == '@' ? '-' : c);
        }
        return builder.ToString();
    }

    // Port of keys.rs: normalized_pricing_key
    public static string NormalizedPricingKey(string value)
    {
        if (value.IndexOfAny(['.', '@']) < 0)
        {
            return value;
        }
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            builder.Append(NormalizeKeyChar(c));
        }
        return builder.ToString();
    }

    // Port of keys.rs: model_without_date_suffix
    public static string ModelWithoutDateSuffix(string model)
    {
        if (model.Length > 11)
        {
            int s = model.Length - 11;
            if (model[s] == '-'
                && AllDigits(model, s + 1, 4)
                && model[s + 5] == '-'
                && AllDigits(model, s + 6, 2)
                && model[s + 8] == '-'
                && AllDigits(model, s + 9, 2))
            {
                return model.Substring(0, model.Length - 11);
            }
        }
        if (model.Length > 9)
        {
            int s = model.Length - 9;
            if (model[s] == '-' && AllDigits(model, s + 1, 8))
            {
                return model.Substring(0, model.Length - 9);
            }
        }
        return model;
    }

    private static bool AllDigits(string value, int start, int count)
    {
        for (int i = start; i < start + count; i++)
        {
            if (!IsAsciiDigit(value[i]))
            {
                return false;
            }
        }
        return true;
    }

    // Port of keys.rs: vendor_spelling
    private static string? VendorSpelling(string model)
    {
        foreach ((string spelling, string vendor) in PricingData.VendorSpellings)
        {
            if (model.StartsWith(spelling, StringComparison.Ordinal)
                && model.Length > spelling.Length
                && model[spelling.Length] == '/')
            {
                string id = model.Substring(spelling.Length + 1);
                return vendor + "/" + id;
            }
        }
        return null;
    }

    // Port of keys.rs: pricing_alias
    public static string? PricingAlias(string model)
    {
        foreach ((string key, string alias) in PricingData.Aliases)
        {
            if (key.Length != model.Length)
            {
                continue;
            }
            bool same = true;
            for (int i = 0; i < key.Length; i++)
            {
                if (NormalizeKeyChar(key[i]) != NormalizeKeyChar(model[i]))
                {
                    same = false;
                    break;
                }
            }
            if (same)
            {
                return alias;
            }
        }
        return null;
    }

    // Port of keys.rs: matches_model_suffix
    public static bool MatchesModelSuffix(string part, string baseName)
    {
        if (baseName.Length == 0)
        {
            return true;
        }
        int index = part.LastIndexOf(baseName, StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }
        bool previousOk = true;
        if (index > 0)
        {
            string head = part.Substring(0, index);
            Rune previous = Rune.GetRuneAt(head, char.IsLowSurrogate(head[^1]) && head.Length >= 2 ? head.Length - 2 : head.Length - 1);
            previousOk = !IsRustAlphanumeric(previous);
        }
        int next = index + baseName.Length;
        return previousOk && (next >= part.Length || part[next] == '-');
    }

    // Rust char::is_alphanumeric: Alphabetic or Numeric (Nd, Nl, No).
    private static bool IsRustAlphanumeric(Rune rune)
    {
        switch (Rune.GetUnicodeCategory(rune))
        {
            case System.Globalization.UnicodeCategory.UppercaseLetter:
            case System.Globalization.UnicodeCategory.LowercaseLetter:
            case System.Globalization.UnicodeCategory.TitlecaseLetter:
            case System.Globalization.UnicodeCategory.ModifierLetter:
            case System.Globalization.UnicodeCategory.OtherLetter:
            case System.Globalization.UnicodeCategory.DecimalDigitNumber:
            case System.Globalization.UnicodeCategory.LetterNumber:
            case System.Globalization.UnicodeCategory.OtherNumber:
                return true;
            default:
                return false;
        }
    }
}
