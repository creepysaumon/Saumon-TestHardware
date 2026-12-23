// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saumon.Core.Updates;

/// Avancement d'une mise à jour. Il n'avance qu'après une écriture durable ; à la réouverture, lui et les empreintes des fichiers disent quoi faire.
public enum Stage
{
    /// Téléchargement ou extraction : rien n'est utilisable, tout se jette.
    Download,
    /// Paquet vérifié, en attente de l'accord de l'utilisateur.
    Ready,
    /// Accord donné, sauvegarde vérifiée, l'auxiliaire peut agir. Aucun fichier de l'application n'a encore changé.
    Engaged,
    /// Fichiers en cours de remplacement.
    Replacing,
    /// Nouvelle version lancée, confirmation attendue.
    Relaunched,
    Confirmed,
    Restoring,
    Restored,
    /// Ni confirmée ni restaurable sans risque : rien n'est écrasé, l'utilisateur est guidé.
    Blocked,
}

public sealed class JournalFile
{
    public string Name { get; set; } = "";
    public string Old { get; set; } = "";
    public string New { get; set; } = "";
}

/// Journal d'une mise à jour. Il ne contient aucun chemin ni aucune commande : la cible se déduit de l'emplacement du dossier de travail.
public sealed class Journal
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public Stage Stage { get; set; }
    public List<JournalFile> Files { get; set; } = [];
    /// Fenêtre qui a donné l'accord : l'auxiliaire attend la fin de celle-ci et d'aucune autre.
    public int Parent { get; set; }
    public DateTime ParentStart { get; set; }
    /// Résultats lisibles avant la mise à jour ; -1 : historique illisible.
    public int Results { get; set; }
    /// La nouvelle version a été lancée et n'a pas confirmé.
    public bool Faulty { get; set; }
    public string Reason { get; set; } = "";
}

/// Preuve que la nouvelle version est utilisable, écrite par elle. Contrat entre versions : ne pas renommer ces champs.
public sealed class Confirmation
{
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public int Pid { get; set; }
    public int Results { get; set; }
}

public enum FolderState { None, Mine, Foreign, Unreadable }

/// Une mise à jour, dans un dossier de travail privé placé à côté des fichiers de l'application (donc sur le même volume).
/// Seuls les noms de Package.Names sont touchés, un par un. Tout le reste du dossier de l'utilisateur est ignoré.
public sealed class UpdateTransaction
{
    public const string FolderName = "Saumon-TestHardware-mise-a-jour", Backup = "ancien";
    const string Fresh = "nouveau", Aside = "retire", Again = "repris", Rejected = "rejete";
    const string JournalFileName = "journal.json", Zip = "paquet.zip", ManifestFile = "manifeste.json", SignatureFile = "manifeste.sig", Proof = "confirmation.json", ReadMe = "LISEZ-MOI.txt";
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };

    /// Dossier de l'installation et dossier de travail.
    public string Dir { get; }
    public string Root { get; }
    public Journal Journal { get; private set; }

    /// Recette : appelé après chaque étape durable, pour simuler une coupure à cet instant.
    internal Action<string>? Cut;
    /// Recette : fait échouer une opération sur un fichier de l'application (antivirus, disque plein).
    internal Action<string, string>? Fault { get; set; }
    internal int Tries = 20;
    internal TimeSpan Pause = TimeSpan.FromMilliseconds(500);

    UpdateTransaction(string dir, Journal j) { Dir = dir; Root = Path.Combine(dir, FolderName); Journal = j; }

    string At(params string[] parts) => Path.Combine([Root, .. parts]);
    string Target(string name) => Path.Combine(Dir, name);
    public string BackupExe => At(Backup, Package.Exe);
    public string Exe => Target(Package.Exe);

    // ---- Ouverture

    static bool Link(string path) { var d = new DirectoryInfo(path); return d.LinkTarget != null || (d.Attributes & FileAttributes.ReparsePoint) != 0; }

    public static (FolderState State, UpdateTransaction? Tx) Open(string dir)
    {
        string root = Path.Combine(dir, FolderName), file = Path.Combine(root, JournalFileName);
        try
        {
            if (!Directory.Exists(root)) return (File.Exists(root) ? FolderState.Foreign : FolderState.None, null);
            if (Link(root)) return (FolderState.Foreign, null);
            if (!File.Exists(file)) return (Directory.EnumerateFileSystemEntries(root).All(e => Path.GetFileName(e) == JournalFileName + ".tmp") ? FolderState.None : FolderState.Foreign, null);
            var j = JsonSerializer.Deserialize<Journal>(File.ReadAllText(file), Opt);
            bool ok = j is { Schema: Journal.CurrentSchema } && Guid.TryParseExact(j.Id, "N", out _) && AppVersion.Parse(j.From) != null && AppVersion.Parse(j.To) != null && Enum.IsDefined(j.Stage)
                && j.Files.All(f => Package.Names.Contains(f.Name) && Package.IsHash(f.Old) && Package.IsHash(f.New)) && j.Files.Select(f => f.Name).Distinct().Count() == j.Files.Count
                && (j.Stage is Stage.Download or Stage.Ready or Stage.Confirmed or Stage.Restored || j.Files.Any(f => f.Name == Package.Exe))
                && new[] { Fresh, Backup, Aside, Again, Rejected }.All(d => !Directory.Exists(Path.Combine(root, d)) || !Link(Path.Combine(root, d)));
            return ok ? (FolderState.Mine, new(dir, j!)) : (FolderState.Unreadable, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException) { return (FolderState.Unreadable, null); }
    }

    /// Dossier de travail neuf, réservé à ce compte, à Windows et aux administrateurs.
    public static UpdateTransaction Begin(string dir, AppVersion from, AppVersion to)
    {
        string root = Path.Combine(dir, FolderName);
        if (Open(dir).State != FolderState.None) throw new IOException($"Le dossier « {FolderName} » existe déjà et n'est pas vide.");
        if (Directory.Exists(root)) { File.Delete(Path.Combine(root, JournalFileName + ".tmp")); Directory.Delete(root); }
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            acl.AddAccessRule(new(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(root).Create(acl);
        var tx = new UpdateTransaction(dir, new Journal { Id = Guid.NewGuid().ToString("N"), From = from.ToString(), To = to.ToString(), Stage = Stage.Download });
        tx.Save();
        return tx;
    }

    void Save() => WriteDurable(At(JournalFileName), Journal);

    static void WriteDurable<T>(string file, T value)
    {
        string tmp = file + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { JsonSerializer.Serialize(f, value, Opt); f.Flush(true); }
        for (int i = 0; ; i++)
        {
            try { File.Move(tmp, file, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 5) { Thread.Sleep(60); } // antivirus, ou lecture par l'autre processus
        }
    }

    /// Change d'état, durablement, puis seulement ensuite continue.
    public void Move(Stage to, string? reason = null, bool? faulty = null)
    {
        Journal.Stage = to;
        if (reason != null) Journal.Reason = reason;
        if (faulty is { } f) Journal.Faulty = f;
        Save();
        Cut?.Invoke("état " + to);
    }

    // ---- Paquet

    public FileStream CreateZip() => new(At(Zip), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16);

    /// Extrait le paquet déjà authentifié, le relit depuis le disque, puis jette le ZIP. Renvoie la raison du refus, ou une chaîne vide.
    public string Prepare(FileStream zip, byte[] manifest, byte[] signature, TrustedKeys keys, CancellationToken stop)
    {
        if (!ManifestSignature.Verify(manifest, signature, keys)) return "la signature du mainteneur n'est pas valable";
        if (PackageManifest.Read(manifest) is not ({ } m, _)) return "le manifeste est refusé";
        Directory.CreateDirectory(At(Fresh));
        zip.Position = 0;
        if (PackageArchive.Extract(zip, m, At(Fresh), stop) is { Length: > 0 } why) return why;
        File.WriteAllBytes(At(ManifestFile), manifest);
        File.WriteAllBytes(At(SignatureFile), signature);
        if (VerifyStaged(keys) is { Length: > 0 } again) return again;
        zip.Dispose();
        File.Delete(At(Zip));
        Move(Stage.Ready);
        return "";
    }

    /// Contrôle complet à partir du disque seul : signature, version, noms, tailles et empreintes. Refait avant chaque utilisation.
    public string VerifyStaged(TrustedKeys keys)
    {
        try
        {
            if (new FileInfo(At(ManifestFile)).Length > Package.MaxManifest || new FileInfo(At(SignatureFile)).Length != Package.SignatureBytes) return "le manifeste ou sa signature a changé";
            var bytes = File.ReadAllBytes(At(ManifestFile));
            if (!ManifestSignature.Verify(bytes, File.ReadAllBytes(At(SignatureFile)), keys)) return "la signature du mainteneur n'est pas valable";
            var (m, why) = PackageManifest.Read(bytes);
            if (m == null) return why;
            if (m.Version != Journal.To || !(m.Number > AppVersion.Parse(Journal.From)!.Value)) return "la version du paquet n'est pas celle attendue";
            if (!Directory.EnumerateFileSystemEntries(At(Fresh)).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(m.Files.Select(f => f.Name).Order(StringComparer.Ordinal))) return "le contenu préparé a changé";
            foreach (var f in m.Files) if (new FileInfo(At(Fresh, f.Name)).Length != f.Size || Package.Hash(At(Fresh, f.Name)) != f.Sha256) return $"{f.Name} a changé depuis le téléchargement";
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { return $"le paquet préparé est illisible ({e.Message.TrimEnd('.')})"; }
    }

    // ---- Accord donné

    /// Copie vérifiée de l'ancienne version, puis état « engagé ». license : empreinte de la licence distribuée avec la version en cours.
    /// Un fichier LICENSE différent appartient à autre chose : il n'est ni sauvegardé, ni remplacé. Absent, il n'est pas créé.
    public void Engage(string license, int results, int parent, DateTime parentStart)
    {
        var fresh = PackageManifest.Read(File.ReadAllBytes(At(ManifestFile))).Manifest ?? throw new IOException("Le manifeste a changé.");
        Directory.CreateDirectory(At(Backup));
        foreach (var n in Package.Names) File.Delete(At(Backup, n));
        File.Delete(At(Proof));
        var files = new List<JournalFile>();
        foreach (var f in fresh.Files.OrderBy(f => f.Name == Package.Exe)) // l'exécutable en dernier
        {
            string target = Target(f.Name);
            if (f.Name != Package.Exe && (!File.Exists(target) || Package.Hash(target) is var h && (h != license || h == f.Sha256))) continue;
            string old = Copy(target, At(Backup, f.Name));
            if (old == f.Sha256) throw new IOException("Cette version est déjà installée.");
            files.Add(new() { Name = f.Name, Old = old, New = f.Sha256 });
        }
        Cut?.Invoke("sauvegarde");
        File.WriteAllText(At(ReadMe), Instructions(), new System.Text.UTF8Encoding(true));
        (Journal.Files, Journal.Results, Journal.Parent, Journal.ParentStart, Journal.Faulty, Journal.Reason) = (files, results, parent, parentStart, false, "");
        Move(Stage.Engaged);
    }

    string Instructions() => $"""
        Mise à jour de Saumon-TestHardware : version {Journal.From} vers {Journal.To}
        Ce dossier est temporaire. L'application le supprime elle-même quand la mise à jour est terminée.

        L'APPLICATION NE S'OUVRE PLUS ?
        1. Fermez toutes les fenêtres de Saumon-TestHardware.
        2. Ouvrez le dossier « {Backup} », juste à côté de ce fichier, puis « {Package.Exe} ».
        3. Choisissez « Restaurer l'ancienne version ».

        Si cela ne suffit pas, copiez vous-même « {Package.Exe} » du dossier « {Backup} » vers le dossier parent,
        ou décompressez de nouveau le fichier .zip : https://github.com/{ReleaseClient.Repository}/releases

        Vos résultats, rapports et réglages ne sont pas ici : ils ne sont pas touchés par la mise à jour.

        """.ReplaceLineEndings("\r\n");

    /// Copie, écrit jusqu'au disque, relit et compare. Renvoie l'empreinte.
    static string Copy(string from, string to)
    {
        string sent;
        using (var a = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        using (var b = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buf = new byte[1 << 16];
            for (int n; (n = a.Read(buf)) > 0;) { sha.AppendData(buf, 0, n); b.Write(buf, 0, n); }
            b.Flush(true);
            sent = Convert.ToHexStringLower(sha.GetHashAndReset());
        }
        return Package.Hash(to) == sent ? sent : throw new IOException($"La copie de {Path.GetFileName(from)} ne correspond pas à l'original.");
    }

    // ---- Remplacement et restauration

    string? HashOf(string file) => File.Exists(file) ? Package.Hash(file) : null;

    /// Tous les fichiers de l'application sont ceux d'avant.
    public bool AllOld => Journal.Files.All(f => HashOf(Target(f.Name)) == f.Old);

    /// La sauvegarde est intacte et la place ne contient que l'ancienne version, la nouvelle, ou rien : rétablir n'écrase aucun fichier inconnu.
    public string RestoreObstacle()
    {
        foreach (var f in Journal.Files)
        {
            var now = HashOf(Target(f.Name));
            if (now == f.Old) continue;
            if (now != null && now != f.New) return $"{f.Name} a été remplacé par un fichier inconnu, qui est conservé";
            if (HashOf(At(Backup, f.Name)) != f.Old) return $"la sauvegarde de {f.Name} est absente ou abîmée";
        }
        return "";
    }

    /// Remplace les fichiers un par un. Toute exception laisse un état que Restore sait reprendre.
    public void Replace()
    {
        if (!AllOld) throw new IOException("Les fichiers de l'application ont changé depuis l'accord.");
        Move(Stage.Replacing);
        foreach (var f in Journal.Files)
        {
            Swap(At(Fresh, f.Name), f.Name, Aside, f.New);
            Cut?.Invoke("remplacé " + f.Name);
        }
    }

    /// Rétablit l'ancienne version. Peut être rejoué autant de fois que nécessaire : un fichier déjà rétabli n'est pas touché.
    public void Restore()
    {
        if (RestoreObstacle() is { Length: > 0 } why) throw new IOException(why);
        Directory.CreateDirectory(At(Again));
        foreach (var f in Journal.Files)
        {
            if (HashOf(Target(f.Name)) == f.Old) continue;
            string copy = At(Again, f.Name);
            File.Delete(copy);
            Copy(At(Backup, f.Name), copy);
            Swap(copy, f.Name, Rejected, f.Old);
            Cut?.Invoke("rétabli " + f.Name);
        }
    }

    /// Met un fichier neuf à la place de l'ancien, qui est mis de côté sous un nom libre. File.Replace garde les droits du fichier d'origine.
    void Swap(string fresh, string name, string aside, string expected)
    {
        string target = Target(name);
        Directory.CreateDirectory(At(aside));
        for (int i = 1; ; i++)
        {
            try
            {
                Fault?.Invoke("remplacer", name);
                int n = 1;
                while (File.Exists(At(aside, $"{name}.{n}"))) n++;
                // Absent : une tentative précédente a mis l'ancien de côté sans placer le nouveau (ERROR_UNABLE_TO_MOVE_REPLACEMENT_2), ou une coupure.
                if (File.Exists(target)) File.Replace(fresh, target, At(aside, $"{name}.{n}"));
                else File.Move(fresh, target);
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < Tries) { Thread.Sleep(Pause); }
        }
        if (Package.Hash(target) != expected) throw new IOException($"{name} n'a pas la bonne empreinte après son remplacement.");
    }

    // ---- Confirmation

    public void Confirm(AppVersion version, int results) => WriteDurable(At(Proof), new Confirmation { Id = Journal.Id, Version = version.ToString(), Pid = Environment.ProcessId, Results = results });

    /// La nouvelle version a dit être utilisable, avec au moins autant de résultats lisibles qu'avant. pid : instance exacte attendue, ou null à la réouverture.
    public bool Confirmed(int? pid)
    {
        try
        {
            return File.Exists(At(Proof)) && JsonSerializer.Deserialize<Confirmation>(File.ReadAllText(At(Proof)), Opt) is { } c
                && c.Id == Journal.Id && c.Version == Journal.To && (pid == null || c.Pid == pid) && c.Results >= Journal.Results;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    // ---- Nettoyage

    /// Supprime uniquement les fichiers créés par la mise à jour, nom par nom, une fois l'état cohérent. Un fichier étranger reste, avec son dossier.
    /// Faux : quelque chose est encore tenu (l'auxiliaire qui se termine, un antivirus) ; à refaire plus tard.
    public bool Clean()
    {
        if (Journal.Stage is not (Stage.Download or Stage.Ready or Stage.Confirmed or Stage.Restored)) return false;
        bool all = true;
        void Try(Action a) { try { a(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = false; } }
        foreach (var d in new[] { Fresh, Backup, Aside, Again, Rejected })
        {
            string sub = At(d);
            if (!Directory.Exists(sub) || Link(sub)) continue;
            foreach (var file in Directory.GetFiles(sub))
            {
                string n = Path.GetFileName(file);
                if (Package.Names.Any(p => n == p || n.StartsWith(p + ".", StringComparison.Ordinal) && n[(p.Length + 1)..].All(char.IsAsciiDigit))) Try(() => File.Delete(file));
            }
            Try(() => { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); });
        }
        if (!all) return false;
        foreach (var n in new[] { Zip, ManifestFile, SignatureFile, Proof, Proof + ".tmp", ReadMe, JournalFileName + ".tmp" }) Try(() => File.Delete(At(n)));
        if (!all) return false;
        Try(() => File.Delete(At(JournalFileName))); // en dernier : tant qu'il existe, le dossier est reconnu
        Try(() => { if (!Directory.EnumerateFileSystemEntries(Root).Any()) Directory.Delete(Root); });
        return all;
    }
}
