// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace Saumon.Core;

/// Ce qu'une lecture a trouvé. Missing : première utilisation. Denied : accès refusé pour l'instant, le contenu est peut-être bon.
/// Partial : lu, sauf certains éléments. Blank : fichier vide. Cut : contenu incomplet. Foreign : contenu entier, mais dans un format que cette version ne connaît pas.
public enum FileState { Missing, Ok, Partial, Blank, Cut, Foreign, Denied }

/// Lecture prudente des fichiers de l'application : une donnée absente ou inconnue n'arrête rien et ne vaut jamais une réussite.
static class Saved
{
    /// Trois essais : un antivirus peut tenir le fichier un instant.
    public static (string Text, FileState State, string Why) Text(string file)
    {
        string why = "";
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(40);
            try { return File.ReadAllText(file) is var t && string.IsNullOrWhiteSpace(t) ? ("", FileState.Blank, "") : (t, FileState.Ok, ""); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return ("", FileState.Missing, ""); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { why = e.Message; }
        }
        return ("", FileState.Denied, why);
    }

    /// Liste lue élément par élément : un élément inutilisable n'emporte pas les autres.
    /// one rend l'élément, ou null s'il est inutilisable, et dit si une information a été perdue en route.
    public static (List<T> Items, FileState State, int Lost) Array<T>(string text, JsonSerializerOptions opt, Func<JsonElement, (T? Item, bool Lossy)> one) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Null) return ([], FileState.Blank, 0);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return ([], FileState.Foreign, 0);
            var items = new List<T>();
            int lost = 0;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var (item, lossy) = Try(e, one);
                if (item != null) items.Add(item);
                if (item == null || lossy) lost++;
            }
            return (items, lost > 0 ? FileState.Partial : FileState.Ok, lost);
        }
        catch (JsonException) { return ([], FileState.Cut, 0); }
    }

    public static (T?, bool) Try<T>(JsonElement e, Func<JsonElement, (T?, bool)> one) where T : class
    {
        try { return e.ValueKind == JsonValueKind.Object ? one(e) : (null, true); }
        catch (Exception x) when (x is JsonException or FormatException or InvalidOperationException or NotSupportedException or ArgumentException) { return (null, true); }
    }

    /// Trace coupée ou abîmée : les propriétés entières qui précèdent la coupure, et les preuves entières. Null : rien d'utilisable.
    public static System.Text.Json.Nodes.JsonObject? Salvage(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var kept = new System.Text.Json.Nodes.JsonObject();
        var r = new Utf8JsonReader(bytes, isFinalBlock: false, default);
        try
        {
            if (!r.Read() || r.TokenType != JsonTokenType.StartObject) return null;
            while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
            {
                string name = r.GetString()!;
                if (!r.Read()) break;
                if (name == nameof(RunningTest.Errors) && r.TokenType == JsonTokenType.StartArray)
                {
                    var list = new System.Text.Json.Nodes.JsonArray();
                    kept[name] = list;
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                    {
                        int from = (int)r.TokenStartIndex;
                        if (!r.TrySkip()) return kept;
                        list.Add(System.Text.Json.Nodes.JsonNode.Parse(bytes.AsSpan(from, (int)r.BytesConsumed - from)));
                    }
                    if (r.TokenType != JsonTokenType.EndArray) break;
                    continue;
                }
                int start = (int)r.TokenStartIndex;
                if (!r.TrySkip()) break;
                kept[name] = System.Text.Json.Nodes.JsonNode.Parse(bytes.AsSpan(start, (int)r.BytesConsumed - start));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return kept.Count > 0 ? kept : null;
    }

    /// Un résultat de l'historique. Sans nature ou sans pièce, il ne peut être rattaché à rien.
    public static (TestResult? Item, bool Lossy) Result(JsonElement e, JsonSerializerOptions opt)
    {
        if (e.ValueKind != JsonValueKind.Object || e.Deserialize<TestResult>(opt) is not { } r) return (null, true);
        Mend(r);
        if (r.Id == "" || r.Key == "") return (null, true);
        // Durée ou crédit impossibles : rien n'en est déduit.
        if (r.Seconds is < 0 or > 1e7) r.Seconds = 0;
        if (r.Credit is < 0 or > 1e7) r.Credit = 0;
        // Sans date, il reste visible avec ses erreurs, mais rien ne dit s'il est postérieur à un incident : aucune durée acquise.
        if (r.Start == default)
        {
            r.Credit = 0;
            const string undated = "La date de cet essai est absente du fichier : sa durée ne compte pas";
            if (!r.Notes.Contains(undated)) r.Notes.Add(undated);
        }
        // État absent ou inconnu : le numéro 0 veut dire « réussi », il ne sert donc jamais de valeur par défaut.
        if (e.TryGetProperty(nameof(TestResult.Status), out _) && Enum.IsDefined(r.Status)) return (r, false);
        (r.Status, r.Credit) = (TestStatus.Skipped, 0);
        r.Notes.Add("L'issue de cet essai est absente du fichier ou inconnue de cette version : rien n'en est conclu");
        return (r, true);
    }

    public static (NoteEntry? Item, bool Lossy) Note(JsonElement e, JsonSerializerOptions opt)
    {
        if (e.Deserialize<NoteEntry>(opt) is not { } n) return (null, true);
        Mend(n);
        if (n.Id == "") n.Id = Guid.NewGuid().ToString("N")[..12];
        // Sans date ni réponse connue, une note ne dit rien : surtout pas « aucun problème ».
        return e.TryGetProperty(nameof(NoteEntry.At), out _) && n.At != default && n.Subject != "" && n.Outcome is NoteEntry.Good or NoteEntry.Bad or NoteEntry.Absent ? (n, false) : (null, true);
    }

    public static (Dictionary<string, DateTime> Items, FileState State, int Lost) Dates(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Null) return ([], FileState.Blank, 0);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return ([], FileState.Foreign, 0);
            var items = new Dictionary<string, DateTime>();
            int lost = 0;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.TryGetDateTime(out var t) && t != default) items[p.Name] = t; else lost++;
            return (items, lost > 0 ? FileState.Partial : FileState.Ok, lost);
        }
        catch (JsonException) { return ([], FileState.Cut, 0); }
    }

    // ---- Valeurs nulles : une collection annoncée comme toujours présente redevient vide, un élément nul disparaît.

    sealed record Slot(PropertyInfo Prop, bool Nullable);
    static readonly ConcurrentDictionary<Type, Slot[]> Slots = new();

    static Slot[] Of(Type t) => Slots.GetOrAdd(t, static t =>
    {
        var ctx = new NullabilityInfoContext();
        return [.. t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.SetMethod != null && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() == null && (!p.PropertyType.IsValueType || Number(p.PropertyType)))
            .Select(p => new Slot(p, ctx.Create(p).ReadState == NullabilityState.Nullable))];
    });
    static bool Number(Type t) => (Nullable.GetUnderlyingType(t) ?? t) is var u && (u == typeof(double) || u == typeof(float) || u.IsEnum);
    static bool Own(Type t) => t.IsClass && t != typeof(string) && t.Namespace?.StartsWith("Saumon", StringComparison.Ordinal) == true;

    internal static void Mend(object o)
    {
        foreach (var (prop, nullable) in Of(o.GetType()))
        {
            var type = prop.PropertyType;
            object? v = prop.GetValue(o);
            if (v is double d) { if (!double.IsFinite(d)) prop.SetValue(o, nullable ? null : 0d); continue; }
            if (v is float f) { if (!float.IsFinite(f)) prop.SetValue(o, nullable ? null : 0f); continue; }
            // L'état d'un essai est jugé à part, avec le fichier sous les yeux.
            if (v is Enum e) { if (e is not TestStatus && !Enum.IsDefined(e.GetType(), e)) prop.SetValue(o, Enum.ToObject(e.GetType(), 0)); continue; }
            if (v == null)
            {
                if (nullable || type.IsValueType) continue;
                object fresh = type == typeof(string) ? "" : type.IsArray ? System.Array.CreateInstance(type.GetElementType()!, 0) : Activator.CreateInstance(type) ?? throw new JsonException($"{prop.Name} est vide");
                prop.SetValue(o, fresh);
                v = fresh;
            }
            if (v is System.Array a)
            {
                if (type.GetElementType()!.IsValueType) continue;
                var kept = a.Cast<object?>().OfType<object>().ToArray();
                foreach (var x in kept.Where(x => Own(x.GetType()))) Mend(x);
                if (kept.Length == a.Length) continue;
                var b = System.Array.CreateInstance(type.GetElementType()!, kept.Length);
                kept.CopyTo(b, 0);
                prop.SetValue(o, b);
            }
            else if (v is IDictionary) { }
            else if (v is IList list)
            {
                for (int i = list.Count - 1; i >= 0; i--) if (list[i] is not { } x) list.RemoveAt(i); else if (Own(x.GetType())) Mend(x);
            }
            else if (Own(v.GetType())) Mend(v);
        }
    }
}
