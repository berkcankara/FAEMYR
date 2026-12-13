using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
namespace Faemyr;

public static class L
{
    public static string Current { get; private set; } = "tr";
    static readonly Dictionary<string, string> english = Read();
    static Dictionary<string, string> Read() { using var stream = typeof(L).Assembly.GetManifestResourceStream("Faemyr.Assets.en.json")!; return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!; }
    public static string T(string text) => Current == "en" && english.TryGetValue(text, out var translated) ? translated : text;
    public static string T(ref LocalizedStringHandler text) => text.ToString();
    // Whole-sentence translation with numbered holes, for sentences whose word
    // order differs between languages.
    public static string F(string format, params object?[] args)
    {
        string text = T(format);
        if (Current == "en")
            text = placeholderNoun.Replace(text, m => int.TryParse(m.Groups[1].Value, out int i) && i < args.Length && IsOne(args[i]) ? "{" + m.Groups[1].Value + m.Groups[2].Value + "}" + Singular(m.Groups[3].Value) : m.Value);
        return string.Format(CultureInfo.CurrentCulture, text, args);
    }
    // Turkish nouns stay singular after a number, so one Turkish phrase maps to
    // one English plural ("{0} parça" → "{0} tracks"). When the number is 1, only
    // the English noun right after it (and a verb right after that) becomes
    // singular ("1 track was"); names and other text are never touched.
    const string Plurals = "tracks|albums|artists|folders|plays|listens|channels|files|playlists|minutes|hours|days|seconds|songs|years|genres|composers|discs|items|results|entries|backups|changes|edits|matches|rows|covers|times|outputs|devices";
    static readonly System.Text.RegularExpressions.Regex leadingNoun = new(@"^ (" + Plurals + @")\b( (?:were|have|are)\b)?", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    static readonly System.Text.RegularExpressions.Regex placeholderNoun = new(@"\{(\d+)(:[^}]*)?\}( (?:" + Plurals + @")\b(?: (?:were|have|are)\b)?)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    internal static bool IsOne(object? value) => value switch { int i => i == 1, long l => l == 1, short s => s == 1, uint u => u == 1, ulong ul => ul == 1, byte b => b == 1, _ => false };
    // " tracks were…" → " track was…" for the text that directly follows a 1.
    internal static string Singular(string following) => leadingNoun.Replace(following, m =>
    {
        string noun = m.Groups[1].Value;
        noun = noun.EndsWith("ies") ? noun[..^3] + "y" : noun.EndsWith("ches") ? noun[..^2] : noun[..^1];
        string verb = m.Groups[2].Value.Trim() switch { "were" => " was", "have" => " has", "are" => " is", _ => "" };
        return " " + noun + verb;
    }, 1);
    public static string LanguagePath => Path.Combine(Paths.Data, "language.json");
    public static string ReadLanguage() { try { return JsonSerializer.Deserialize<string>(File.ReadAllText(LanguagePath)) == "en" ? "en" : "tr"; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return "tr"; } }
    public static void Save(string id) => PlayerJson.Write(LanguagePath, id == "en" ? "en" : "tr");
    public static void Load() => Apply(ReadLanguage());
    public static void Apply(string id)
    {
        Current = id == "en" ? "en" : "tr";
        var culture = CultureInfo.GetCultureInfo(Current == "en" ? "en-US" : "tr-TR");
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        foreach (var pair in english)
            Application.Current.Resources[ResourceKey(pair.Key)] = T(pair.Key);
    }
    public static string ResourceKey(string text) => "Loc_" + Paths.Hash(text)[..16];
    // Audio-engine diagnostics remain language-neutral internally. Only their
    // presentation is translated, so filtering and device logic stay unchanged.
    public static string Signal(string text)
    {
        if (Current != "en")
            return text;
        int arrow = text.IndexOf('→');
        if (arrow >= 0 && (text.StartsWith("Kaynak:") || text.StartsWith("DSD:")))
        { int end = text.IndexOf('\n', arrow); if (end < 0) end = text.Length; return Signal(text[..arrow]) + text[arrow..end] + (end < text.Length ? Signal(text[end..]) : ""); }
        foreach (var pair in SignalPhrases)
            if (text.Contains(pair.Key, StringComparison.Ordinal))
                text = text.Replace(pair.Key, pair.Value, StringComparison.Ordinal);
        return text;
    }
    // Longest phrases first, sorted once instead of on every signal update.
    static KeyValuePair<string, string>[]? signalPhrases;
    static KeyValuePair<string, string>[] SignalPhrases => signalPhrases ??= english.Where(p => p.Key.Length > 3).OrderByDescending(p => p.Key.Length).ToArray();
}
[InterpolatedStringHandler]
public ref struct LocalizedStringHandler
{
    StringBuilder builder;
    bool afterOne;
    public LocalizedStringHandler(int literalLength, int formattedCount) { builder = new(literalLength + formattedCount * 16); afterOne = false; }
    public void AppendLiteral(string value) { string text = L.T(value); if (afterOne && L.Current == "en") text = L.Singular(text); afterOne = false; builder.Append(text); }
    public void AppendFormatted<T>(T value) { builder.Append(value); afterOne = L.IsOne(value); }
    public void AppendFormatted<T>(T value, string? format) { builder.Append(value is IFormattable f ? f.ToString(format, L.Current == "en" ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.CurrentCulture) : value?.ToString()); afterOne = L.IsOne(value); }
    public override string ToString() => builder.ToString();
}
