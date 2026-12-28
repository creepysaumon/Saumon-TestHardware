// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Saumon.Core.Reports;

/// Ce qui peut sortir du PC. Un seul passage, avant les deux formats : la page et le JSON partent de la même copie nettoyée.
/// Retirés : numéros de série, repères de matériel, noms du compte et du PC, chemins personnels, arguments de commande, identifiants uniques.
/// Un même composant garde le même repère dans tout le rapport (« disk:d1 », « gpu:c1 »), et ce repère ne vaut que là.
public sealed class Shareable
{
    const string Private = "[chemin masqué]", Account = "[compte]", Unique = "[identifiant masqué]";
    readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);
    readonly Regex? _ids, _names;

    /// Noms à masquer, remplacés par la recette. Un nom qui est un mot ordinaire ne désigne personne et rendrait les phrases illisibles.
    internal static Func<IEnumerable<string>> Names = () =>
        [Environment.UserName, Environment.MachineName, Environment.UserDomainName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))];
    static readonly HashSet<string> Ordinary = new(StringComparer.OrdinalIgnoreCase)
    {
        "pc", "test", "tests", "user", "users", "utilisateur", "utilisateurs", "admin", "administrateur", "administrator", "windows", "public", "default", "home", "maison", "bureau", "desktop", "ordinateur", "computer",
        "client", "invité", "guest", "workgroup", "système", "system", "carte", "disque", "mémoire", "processeur", "rapport", "local", "gamer", "saumon",
    };

    public Shareable(SystemInfo sys, IEnumerable<TestResult> results)
    {
        int disks = 0, cards = 0, volumes = 0, places = 0;
        void Disk(string key) { if (key.StartsWith("disk:", StringComparison.Ordinal) && !_known.ContainsKey(key)) _known[key] = $"disk:d{++disks}"; }
        void Card(string id) { if (id.Length > 0 && !_known.ContainsKey(id)) { string alias = $"c{++cards}"; _known[id] = alias; if (Regex.IsMatch(id, "^[un][0-9a-f]{10}$")) _known.TryAdd(id[..5], alias); } }
        void Key(string? key) { if (key == null) return; Disk(key); if (key.StartsWith("gpu:", StringComparison.Ordinal)) Card(key[4..]); }
        foreach (var d in sys.Disks)
        {
            Disk(d.Key);
            _known.TryAdd(Identity.Tag(d), _known[d.Key][5..]);
            // Le numéro peut aussi traîner seul dans un texte ou un identifiant de Windows, avec ou sans ses séparateurs.
            if (d.Serial.Length >= 4 && !Identity.Filler(d.Serial)) { _known.TryAdd(d.Serial, "[numéro de série masqué]"); if (Regex.Replace(d.Serial, @"[\s._\-]", "") is { Length: >= 6 } bare) _known.TryAdd(bare, "[numéro de série masqué]"); }
        }
        foreach (var c in sys.GpuCards ?? []) Card(c.Id);
        foreach (var r in results)
        {
            foreach (var k in r.Errors.Select(e => e.Key).Concat((r.Windows ?? []).SelectMany(w => (w.Candidates ?? []).Append(w.Key))).Prepend(r.Key).Prepend(r.Id)) Key(k);
            foreach (var g in r.Gpus ?? []) Card(g.Target.Id);
            foreach (var id in (r.Load?.Expected ?? []).Concat(r.Load?.Seen ?? [])) Card(id);
            foreach (var e in r.Errors) if (e.Gpu is { Target.Length: > 0 } g) Card(g.Target.StartsWith("gpu:", StringComparison.Ordinal) ? g.Target[4..] : g.Target);
            if (r.Disk is { } s) { if (s.Volume != "") _known.TryAdd(s.Volume, $"v{++volumes}"); if (s.Path != "") _known.TryAdd(s.Path, $"p{++places}"); }
            foreach (var p in r.Machine?.Disks ?? []) if (p.Tag != "" && !_known.ContainsKey(p.Tag)) _known[p.Tag] = $"d{++disks}";
        }
        // Numéro de série d'un disque absent aujourd'hui, connu seulement par la clé d'un ancien essai.
        foreach (var k in _known.Keys.Where(k => k.StartsWith("disk:", StringComparison.Ordinal) && k.Length >= 11 && !Identity.Filler(k[5..])).ToList()) _known.TryAdd(k[5..], "[numéro de série masqué]");
        _ids = Any(_known.Keys);
        _names = Any(Names().Where(n => n is { Length: >= 3 } && !Ordinary.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    static Regex? Any(IEnumerable<string> words) => words.OrderByDescending(w => w.Length).Select(Regex.Escape).ToList() is { Count: > 0 } l
        ? new($@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', l)})(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) : null;

    const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    /// Suite d'un chemin : dossiers avec leurs espaces, puis un nom de fichier, avec ses espaces seulement s'il porte une extension.
    const string Tail = """(?:[^\\/:*?"<>|\r\n;,«»]*?\.[a-z][a-z0-9]{0,4}(?![\p{L}\p{N}])|[^:*?"<>|\s;,«»)]*)""", Rest = """(?:[^\\/:*?"<>|\r\n;,«»]+\\+)*""" + Tail, Slashed = """(?:[^\\/:*?"<>|\r\n;,«»]+/+)*""" + Tail;
    static readonly Regex Command = new("""(?<exe>\.(?:exe|bat|cmd|ps1|com)"?)[ \t]+(?:--?|/)[^\s].*$""", Loose | RegexOptions.Multiline),
        Sid = new(@"\bS-1-(?:\d+-){2,}\d+\b", Loose), Mail = new(@"[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)+", Loose),
        Guid = new(@"\{?\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b\}?", Loose), Mac = new(@"\b(?:[0-9a-f]{2}[:\-]){5}[0-9a-f]{2}\b", Loose),
        Share = new($$"""(?<![\\\p{L}\p{N}:])\\\\(?!\.\\PhysicalDrive\d)[^\\\s"]+\\+{{Rest}}""", Loose),
        Drive = new($$"""(?<![\p{L}\p{N}])(?:(?<root>[A-Z]:\\{1,2}){{Kept}}{{Rest}}|(?<root>[A-Z]:/+){{Kept}}{{Slashed}})""", Loose),
        Home = new($$"""(?<root>\\+(?:Users|Utilisateurs|Documents and Settings)\\+)(?=[^\s\\/]){{Rest}}|(?<root>/+(?:Users|home)/+)(?=[^\s\\/]){{Slashed}}""", Loose);
    /// Dossiers de Windows et des programmes installés : ils disent quel pilote ou quel module est en cause, pas à qui est le PC.
    const string Kept = """(?!(?:Windows|Program Files(?: \(x86\))?)(?:[\\/]|\b(?![^\\/\s])))(?=[^\s\\/:*?"<>|;,«»)])""";

    /// Texte partageable. Rien n'est ajouté ni deviné : ce qui est retiré est remplacé par une mention lisible.
    public string Text(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        s = Sound(s);
        if (_ids != null) s = _ids.Replace(s, m => _known[m.Value]);
        if (s.Contains('.')) s = Command.Replace(s, "${exe} [arguments masqués]");
        if (s.Contains('\\') || s.Contains('/')) s = Home.Replace(Drive.Replace(Share.Replace(s, @"\\" + Private), "${root}" + Private), "${root}" + Private);
        if (_names != null) s = _names.Replace(s, Account);
        if (s.Contains('@')) s = Mail.Replace(s, "[adresse masquée]");
        return Mac.Replace(Guid.Replace(Sid.Replace(s, Account), Unique), Unique);
    }

    /// Texte que les deux formats savent écrire : ni moitié de caractère, ni caractère de contrôle.
    static string Sound(string s)
    {
        bool fine = true;
        for (int i = 0; i < s.Length && fine; i++) fine = !char.IsSurrogate(s[i]) && (!char.IsControl(s[i]) || s[i] is '\n' or '\t');
        if (fine) return s;
        var b = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes()) if (!Rune.IsControl(r) || r.Value is '\n' or '\t') b.Append(r.ToString()); // une moitié isolée devient « � »
        return b.ToString();
    }

    // ---- Copie

    readonly Dictionary<object, object> _copies = new(ReferenceEqualityComparer.Instance);

    /// Copie indépendante, dont tous les textes sont passés par Text. L'original n'est jamais modifié, et rien n'y reste lié.
    public T Copy<T>(T value) where T : class => (T)Clone(value)!;

    object? Clone(object? o)
    {
        if (o == null) return null;
        if (o is string s) return Text(s);
        var type = o.GetType();
        if (type.IsPrimitive || type.IsEnum || o is Delegate or Type) return o;
        bool value = type.IsValueType;
        if (!value && _copies.TryGetValue(o, out var done)) return done;
        if (o is Array a)
        {
            if (type.GetElementType()!.IsPrimitive) return a.Clone();
            var copy = Array.CreateInstance(type.GetElementType()!, a.Length);
            _copies[o] = copy;
            for (int i = 0; i < a.Length; i++) copy.SetValue(Clone(a.GetValue(i)), i);
            return copy;
        }
        if (o is IDictionary d && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            var copy = (IDictionary)Activator.CreateInstance(type)!;
            _copies[o] = copy;
            foreach (DictionaryEntry e in d) copy[Clone(e.Key)!] = Clone(e.Value);
            return copy;
        }
        if (o is IList l && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var copy = (IList)Activator.CreateInstance(type)!;
            _copies[o] = copy;
            foreach (var x in l) copy.Add(Clone(x));
            return copy;
        }
        // Types de l'application et paires : champ par champ. Le reste (dates, versions) ne porte pas de texte et ne change jamais.
        if (type.Assembly != typeof(Shareable).Assembly && !(value && o is ITuple)) return o;
        var twin = value ? RuntimeHelpers.GetObjectValue(o) : RuntimeHelpers.GetUninitializedObject(type);
        if (!value) _copies[o] = twin;
        foreach (var f in Fields(type)) f.SetValue(twin, Clone(f.GetValue(o)));
        // La clé d'un disque se calcule sur son numéro de série : le repère du rapport le remplace, pour que ses essais et ses incidents le retrouvent.
        if (o is DiskInfo disk) SerialField.SetValue(twin, _known[disk.Key][5..]);
        return twin;
    }

    static FieldInfo SerialField => Fields(typeof(DiskInfo)).Single(f => f.Name.Contains($"<{nameof(DiskInfo.Serial)}>", StringComparison.Ordinal));
    /// Repère de ce composant dans le rapport, à partir de sa vraie clé.
    public string Alias(string key) => Text(key);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, FieldInfo[]> Cache = new();
    static FieldInfo[] Fields(Type type) => Cache.GetOrAdd(type, t =>
    {
        var l = new List<FieldInfo>();
        for (var x = t; x != null && x != typeof(object) && x != typeof(ValueType); x = x.BaseType) l.AddRange(x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        return [.. l];
    });
}
