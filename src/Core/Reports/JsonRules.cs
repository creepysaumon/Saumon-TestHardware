// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Saumon.Core.Reports;

/// Erreur dans un fichier JSON : où, et quoi. Path suit l'écriture « $.tests[0].profile ».
public sealed record JsonProblem(string Path, string Text) { public override string ToString() => $"{Path} : {Text}"; }

/// Contrôle d'un document par le schéma livré avec l'application : un seul texte de règles pour la documentation, la lecture et la recette.
/// Partie de JSON Schema 2020-12 dont ces schémas se servent. Un mot-clé inconnu fait échouer le chargement : aucune règle ne peut être ignorée en silence.
public sealed class JsonRules
{
    readonly JsonElement _root;
    static readonly HashSet<string> Known = ["$schema", "$id", "$defs", "$ref", "$comment", "title", "description", "default", "examples", "type", "enum", "const", "properties", "required", "additionalProperties", "items", "minItems", "maxItems", "uniqueItems",
        "minLength", "maxLength", "pattern", "minimum", "maximum", "exclusiveMinimum", "anyOf", "format"];

    public const string Report = "report.schema.json", Config = "config.schema.json";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonRules> Cache = new();
    /// Schéma embarqué dans l'exécutable, identique au fichier du dépôt.
    public static JsonRules Of(string name) => Cache.GetOrAdd(name, n => new JsonRules(Text(n)));
    public static string Text(string name)
    {
        using var s = typeof(JsonRules).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Schéma absent de l'exécutable : {name}");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    public JsonRules(string schema)
    {
        _root = JsonDocument.Parse(schema).RootElement.Clone();
        Audit(_root, "#");
    }

    /// Chaque règle du schéma doit être comprise ici, et chaque renvoi doit aboutir.
    void Audit(JsonElement s, string at)
    {
        if (s.ValueKind is JsonValueKind.True or JsonValueKind.False) return;
        foreach (var p in s.EnumerateObject())
        {
            if (!Known.Contains(p.Name)) throw new InvalidOperationException($"Schéma : mot-clé non pris en charge « {p.Name} » dans {at}");
            switch (p.Name)
            {
                case "$defs" or "properties": foreach (var x in p.Value.EnumerateObject()) Audit(x.Value, $"{at}/{p.Name}/{x.Name}"); break;
                case "items" or "additionalProperties": Audit(p.Value, $"{at}/{p.Name}"); break;
                case "anyOf": foreach (var x in p.Value.EnumerateArray()) Audit(x, $"{at}/anyOf"); break;
                case "$ref": _ = Follow(p.Value.GetString()!); break;
            }
        }
    }

    JsonElement Follow(string target)
    {
        var e = _root;
        if (!target.StartsWith("#/", StringComparison.Ordinal)) throw new InvalidOperationException($"Schéma : renvoi refusé « {target} »");
        foreach (var part in target[2..].Split('/')) if (!e.TryGetProperty(part, out e)) throw new InvalidOperationException($"Schéma : renvoi introuvable « {target} »");
        return e;
    }

    /// Lecture stricte : UTF-8 valide, ni commentaire, ni virgule en trop, ni clé répétée. Une marque d'ordre en tête est acceptée, car certains éditeurs de Windows l'ajoutent.
    public static (JsonDocument? Doc, List<JsonProblem> Problems) Read(ReadOnlyMemory<byte> bytes, int depth = 64)
    {
        if (bytes.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        try { _ = new UTF8Encoding(false, true).GetCharCount(bytes.Span); }
        catch (DecoderFallbackException) { return (null, [new("$", "le fichier n'est pas en UTF-8. Enregistrez-le avec l'encodage UTF-8")]); }
        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = depth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException e) { return (null, [new(string.IsNullOrEmpty(e.Path) ? "$" : e.Path, $"JSON illisible à la ligne {e.LineNumber + 1}, caractère {e.BytePositionInLine + 1}")]); }
        var twice = new List<JsonProblem>();
        Doubles(doc.RootElement, "$", twice);
        return (doc, twice);
    }

    static void Doubles(JsonElement e, string at, List<JsonProblem> found)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject()) { if (!seen.Add(p.Name)) found.Add(new(Step(at, p.Name), "clé écrite deux fois")); Doubles(p.Value, Step(at, p.Name), found); }
        }
        else if (e.ValueKind == JsonValueKind.Array) { int i = 0; foreach (var x in e.EnumerateArray()) Doubles(x, $"{at}[{i++}]", found); }
    }

    static string Step(string at, string name) => Regex.IsMatch(name, @"^[A-Za-z_$][\w$]*$") ? $"{at}.{name}" : $"{at}['{(name.Length > 60 ? name[..60] + "…" : name)}']";

    /// Vide : le document respecte le schéma.
    public List<JsonProblem> Check(JsonElement value) { var l = new List<JsonProblem>(); Check(_root, value, "$", l); return l; }

    void Check(JsonElement s, JsonElement v, string at, List<JsonProblem> l)
    {
        if (s.ValueKind == JsonValueKind.True) return;
        if (s.ValueKind == JsonValueKind.False) { l.Add(new(at, "champ inconnu")); return; }
        if (s.TryGetProperty("$ref", out var to)) Check(Follow(to.GetString()!), v, at, l);
        if (s.TryGetProperty("type", out var type) && !(type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Any(t => Is(v, t.GetString()!)) : Is(v, type.GetString()!)))
        {
            l.Add(new(at, $"type attendu : {(type.ValueKind == JsonValueKind.Array ? string.Join(" ou ", type.EnumerateArray().Select(t => French(t.GetString()!))) : French(type.GetString()!))}"));
            return;
        }
        if (s.TryGetProperty("const", out var one) && !JsonElement.DeepEquals(one, v)) l.Add(new(at, $"valeur attendue : {one.GetRawText()}"));
        if (s.TryGetProperty("enum", out var many) && !many.EnumerateArray().Any(x => JsonElement.DeepEquals(x, v))) l.Add(new(at, $"valeur inconnue {Short(v)} ; valeurs acceptées : {string.Join(", ", many.EnumerateArray().Select(x => x.GetRawText()))}"));
        if (s.TryGetProperty("anyOf", out var any)) Any(any, v, at, l);
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                double n = v.GetDouble();
                double? min = s.TryGetProperty("minimum", out var a) ? a.GetDouble() : null, max = s.TryGetProperty("maximum", out var b) ? b.GetDouble() : null;
                if (n < min || n > max || !double.IsFinite(n)) l.Add(new(at, $"valeur {Short(v)} hors limites ({(min, max) switch { ({ } x, { } y) => $"de {x:0.###} à {y:0.###}", ({ } x, null) => $"{x:0.###} au moins", _ => $"{max:0.###} au plus" }})"));
                if (s.TryGetProperty("exclusiveMinimum", out var above) && n <= above.GetDouble()) l.Add(new(at, $"valeur attendue : plus de {above.GetRawText()}"));
                break;
            case JsonValueKind.String:
                string t = v.GetString()!;
                if (s.TryGetProperty("minLength", out var least) && t.Length < least.GetInt32()) l.Add(new(at, "texte vide ou trop court"));
                if (s.TryGetProperty("maxLength", out var most) && t.Length > most.GetInt32()) l.Add(new(at, $"texte trop long ({most.GetInt32()} caractères au plus)"));
                if (s.TryGetProperty("pattern", out var form) && !Regex.IsMatch(t, Whole(form.GetString()!), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) l.Add(new(at, $"forme inattendue {Short(v)}"));
                break;
            case JsonValueKind.Array:
                int count = v.GetArrayLength();
                if (s.TryGetProperty("minItems", out var few) && count < few.GetInt32()) l.Add(new(at, few.GetInt32() == 1 ? "liste vide : un élément au moins est attendu" : $"{few.GetInt32()} éléments au moins sont attendus"));
                if (s.TryGetProperty("maxItems", out var lot) && count > lot.GetInt32()) l.Add(new(at, $"{lot.GetInt32()} éléments au plus"));
                if (s.TryGetProperty("uniqueItems", out var single) && single.GetBoolean())
                {
                    var all = v.EnumerateArray().ToList();
                    for (int i = 1; i < all.Count; i++) if (all.Take(i).Any(x => JsonElement.DeepEquals(x, all[i]))) l.Add(new($"{at}[{i}]", "élément répété"));
                }
                if (s.TryGetProperty("items", out var item)) { int i = 0; foreach (var x in v.EnumerateArray()) Check(item, x, $"{at}[{i++}]", l); }
                break;
            case JsonValueKind.Object:
                s.TryGetProperty("properties", out var props);
                if (s.TryGetProperty("required", out var need)) foreach (var x in need.EnumerateArray()) if (!v.TryGetProperty(x.GetString()!, out _)) l.Add(new(Step(at, x.GetString()!), "champ obligatoire absent"));
                foreach (var p in v.EnumerateObject())
                    if (props.ValueKind == JsonValueKind.Object && props.TryGetProperty(p.Name, out var rule)) Check(rule, p.Value, Step(at, p.Name), l);
                    else if (s.TryGetProperty("additionalProperties", out var other))
                    {
                        if (other.ValueKind != JsonValueKind.False) Check(other, p.Value, Step(at, p.Name), l);
                        else l.Add(new(Step(at, p.Name), "champ inconnu" + (props.ValueKind == JsonValueKind.Object && props.EnumerateObject().Any() ? $" ; champs acceptés : {string.Join(", ", props.EnumerateObject().Select(x => x.Name))}" : "")));
                    }
                break;
        }
    }

    /// Plusieurs formes possibles : les erreurs montrées sont celles de la forme que le champ « kind » désigne, sinon une seule phrase.
    void Any(JsonElement forms, JsonElement v, string at, List<JsonProblem> l)
    {
        List<JsonProblem>? best = null;
        var kinds = new List<string>();
        foreach (var f in forms.EnumerateArray())
        {
            var tried = new List<JsonProblem>();
            Check(f, v, at, tried);
            if (tried.Count == 0) return;
            var full = f.TryGetProperty("$ref", out var to) ? Follow(to.GetString()!) : f;
            if (full.ValueKind != JsonValueKind.Object || !full.TryGetProperty("properties", out var p) || !p.TryGetProperty("kind", out var k) || !k.TryGetProperty("const", out var name)) continue;
            kinds.Add(name.GetRawText());
            if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("kind", out var mine) && JsonElement.DeepEquals(mine, name)) best = tried;
        }
        if (best != null) l.AddRange(best);
        else if (kinds.Count > 0 && v.ValueKind == JsonValueKind.Object) l.Add(new(Step(at, "kind"), v.TryGetProperty("kind", out var got) ? $"valeur inconnue {Short(got)} ; valeurs acceptées : {string.Join(", ", kinds)}" : $"champ obligatoire absent ; valeurs acceptées : {string.Join(", ", kinds)}"));
        else l.Add(new(at, $"valeur {Short(v)} : aucune des formes acceptées"));
    }

    /// Dans un schéma, « $ » veut dire la vraie fin ; ici il accepterait un retour à la ligne de trop.
    static string Whole(string pattern) => pattern.EndsWith('$') ? pattern[..^1] + @"\z" : pattern;

    static bool Is(JsonElement v, string type) => type switch
    {
        "object" => v.ValueKind == JsonValueKind.Object, "array" => v.ValueKind == JsonValueKind.Array, "string" => v.ValueKind == JsonValueKind.String, "null" => v.ValueKind == JsonValueKind.Null, "boolean" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "number" => v.ValueKind == JsonValueKind.Number, "integer" => v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) && d == decimal.Truncate(d), _ => false,
    };
    static string French(string type) => type switch { "object" => "objet", "array" => "liste", "string" => "texte", "null" => "null", "boolean" => "vrai ou faux (true, false)", "integer" => "nombre entier", _ => "nombre" };
    static string Short(JsonElement v) => v.GetRawText() is var t && t.Length > 80 ? t[..80] + "…" : t;
}
