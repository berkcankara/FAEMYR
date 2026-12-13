namespace Faemyr;
// Search matching that does not depend on the Windows display language.
// Culture-aware ignore-case comparison under Turkish treats I/ı and İ/i as
// different letters, so "egoist" missed "EGOIST". Here all four fold to "i";
// every other letter uses invariant lowercase.
public static class SearchText
{
    public static char Fold(char c) => c is 'I' or 'ı' or 'İ' ? 'i' : char.ToLowerInvariant(c);
    public static string Fold(string value) => string.Create(value.Length, value, static (span, source) => { for (int i = 0; i < source.Length; i++) span[i] = Fold(source[i]); });
    // foldedQuery must already be folded; the text is folded while scanning, so
    // filtering a large library allocates nothing per track.
    public static bool ContainsFolded(string text, string foldedQuery)
    {
        if (foldedQuery.Length == 0)
            return true;
        for (int start = 0, last = text.Length - foldedQuery.Length; start <= last; start++)
        {
            int i = 0;
            while (i < foldedQuery.Length && Fold(text[start + i]) == foldedQuery[i])
                i++;
            if (i == foldedQuery.Length)
                return true;
        }
        return false;
    }
    public static bool Contains(string text, string query) => ContainsFolded(text, Fold(query));
}
