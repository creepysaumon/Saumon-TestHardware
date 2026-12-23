// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Saumon.Core;
using Saumon.Core.Updates;

namespace Saumon;

/// Mises à jour, sans Internet, sans GitHub et sans toucher une vraie installation : horloge réglable, transport simulé,
/// paquets signés par des clés jetables et dossiers temporaires. « --selftest maj ».
internal static partial class UpdateSelfTest
{
    // ---- Outillage, partagé avec la partie fenêtre

    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    internal static byte[] ZipOf(params (string Name, byte[] Data)[] files)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var f in files) { using var s = z.CreateEntry(f.Name).Open(); s.Write(f.Data); }
        return m.ToArray();
    }

    /// Version publiée fictive : ZIP, manifeste et signature d'une clé jetable.
    internal sealed class Parcel
    {
        public readonly AppVersion V;
        public byte[] Zip, Manifest, Signature;
        public readonly byte[] Exe, License;
        public Parcel(string version, ECDsa key, byte[]? exe = null, byte[]? license = null)
        {
            V = AppVersion.Parse(version)!.Value;
            Exe = exe ?? Bytes(300_000, V.Patch);
            License = license ?? Encoding.UTF8.GetBytes("Licence " + version);
            Zip = ZipOf((Package.License, License), (Package.Exe, Exe));
            Manifest = Describe().ToBytes();
            Signature = ManifestSignature.Sign(Manifest, key);
        }
        public PackageManifest Describe() => new()
        {
            Schema = 1, Product = Package.Product, Version = V.ToString(), Platform = Package.Platform,
            Archive = new() { Name = Package.ZipName(V), Size = Zip.Length, Sha256 = Package.Hash(Zip) },
            Files = [Of(Package.License, License), Of(Package.Exe, Exe)],
        };
        public static PackageFile Of(string n, byte[] b) => new() { Name = n, Size = b.Length, Sha256 = Package.Hash(b) };
    }

    /// GitHub simulé : répond d'après un paquet, note chaque demande, et peut répondre de travers.
    internal sealed class GitHub : HttpMessageHandler
    {
        public readonly List<(string Url, string Headers)> Asked = [];
        public Parcel? Latest;

        public bool Draft, Pre;
        public string Notes = "## Nouveautés\n- **Première** ligne";
        /// Empreinte annoncée par GitHub ; null : absente.
        public string? Digest;
        /// Taille annoncée pour le ZIP, à la place de la vraie : images seulement.
        public long? Size;
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Odd;
        /// Remplace le flux du ZIP.
        public Func<byte[], Stream>? Body;
        public int Count(string part) { lock (Asked) return Asked.Count(a => a.Url.Contains(part, StringComparison.Ordinal)); }

        public static HttpResponseMessage Json(string text, int code = 200) => new((HttpStatusCode)code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken stop)
        {
            lock (Asked) Asked.Add((q.RequestUri!.AbsoluteUri, q.Headers.ToString()));
            stop.ThrowIfCancellationRequested();
            if (Odd?.Invoke(q, stop) is { } odd) return await odd;
            var p = Latest;
            if (p == null) return Json("{}", 404);
            (string Name, byte[] Data)[] files = [(Package.ZipName(p.V), p.Zip), (Package.ManifestName(p.V), p.Manifest), (Package.SignatureName(p.V), p.Signature)];
            string path = q.RequestUri!.AbsolutePath;
            if (path.EndsWith("/releases/latest", StringComparison.Ordinal)) return Json(JsonSerializer.Serialize(new
            {
                tag_name = "v" + p.V, draft = Draft, prerelease = Pre, body = Notes,
                assets = files.Select((f, i) => new { id = i + 1, name = f.Name, size = i == 0 && Size is { } z ? z : f.Data.Length, state = "uploaded", digest = i == 0 ? Digest : null }),
            }));
            if (q.RequestUri.Host == "api.github.com")
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found) { Content = new ByteArrayContent([]) };
                r.Headers.Location = new Uri($"https://release-assets.githubusercontent.com/fichier/{path.Split('/')[^1]}?sig=SECRET");
                return r;
            }
            int n = int.Parse(path.Split('/')[^1]) - 1;
            return new(HttpStatusCode.OK) { Content = n == 0 && Body != null ? new StreamContent(Body(files[0].Data)) : new ByteArrayContent(files[n].Data) };
        }
    }

    /// Donne le début du paquet, puis attend : le transfert est « en cours » jusqu'à l'annulation, une coupure ou le feu vert.
    internal sealed class Slow(byte[] data, int first, bool cut = false) : Stream
    {
        int _at;
        public readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously), Go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Closed;
        public override async ValueTask<int> ReadAsync(Memory<byte> to, CancellationToken stop = default)
        {
            if (_at >= first && !Go.Task.IsCompleted) { Reached.TrySetResult(); if (cut) throw new HttpIOException(HttpRequestError.ResponseEnded); await Go.Task.WaitAsync(stop); }
            int n = Math.Min(to.Length, (Go.Task.IsCompleted ? data.Length : first) - _at);
            data.AsMemory(_at, n).CopyTo(to);
            _at += n;
            return n;
        }
        protected override void Dispose(bool d) { Closed = true; base.Dispose(d); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => ReadAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
        public override long Seek(long o, SeekOrigin r) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    /// Installation jetable dans un dossier de téléchargements déjà plein d'autres choses, avec ses données et d'anciens résultats.
    internal sealed class Site
    {
        public readonly string Dir, Data;
        public readonly byte[] OldExe = Bytes(250_000, 1), OldLicense = Encoding.UTF8.GetBytes("Licence 0.2.1");
        public readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public readonly Clock Clock = new();
        public readonly GitHub Net = new();
        public readonly UpdateGate Gate;
        public int Helpers;
        public bool HelperAnswers = true;
        public long Room = 50L << 30;
        public string Obstacle = "";
        readonly Dictionary<string, string> _before;

        public Site(string root)
        {
            Dir = Directory.CreateDirectory(Path.Combine(root, "Téléchargements d'été", "Saumon v0.2.1")).FullName;
            Data = Directory.CreateDirectory(Path.Combine(root, "donnees")).FullName;
            Environment.SetEnvironmentVariable("SAUMON_DATA", Data);
            File.WriteAllBytes(Path.Combine(Dir, Package.Exe), OldExe);
            File.WriteAllBytes(Path.Combine(Dir, Package.License), OldLicense);
            Directory.CreateDirectory(Path.Combine(Dir, "Photos (2019)"));
            foreach (var n in new[] { @"Photos (2019)\plage.jpg", "déclaration.pdf", "Saumon-TestHardware.txt", "Saumon-TestHardware.exe.bak", "paquet.zip", "journal.json" }) File.WriteAllText(Path.Combine(Dir, n), "à moi : " + n);
            Store.SaveResults([new() { Id = "ram", Key = "ram", Title = "Mémoire", Status = TestStatus.Ok, Seconds = 60 }, new() { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Stopped }]);
            File.WriteAllText(Path.Combine(Data, "periode.json"), "{}");
            File.WriteAllText(Path.Combine(Data, "mon rapport.html"), "<p>rapport</p>");
            Gate = UpdateGate.For(Dir);
            _before = Others();
        }

        public string Work => Path.Combine(Dir, UpdateTransaction.FolderName);
        public byte[] Exe => File.ReadAllBytes(Path.Combine(Dir, Package.Exe));
        public TrustedKeys Keys => Trust(Key);
        public Parcel New(string v = "0.2.2") => Net.Latest = new Parcel(v, Key);

        Dictionary<string, string> Others() => new[] { Dir, Data }.SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
            .Where(f => !f.StartsWith(Work + @"\", StringComparison.Ordinal) && f != Path.Combine(Dir, Package.Exe) && f != Path.Combine(Dir, Package.License) && !Path.GetFileName(f).StartsWith("mises-a-jour", StringComparison.Ordinal))
            .ToDictionary(f => f, f => Package.Hash(f) + File.GetLastWriteTimeUtc(f).Ticks);
        /// Fichiers personnels, résultats, période et rapport : ni modifiés, ni supprimés, ni ajoutés.
        public bool Untouched { get { var now = Others(); return now.Count == _before.Count && now.All(p => _before.GetValueOrDefault(p.Key) == p.Value); } }
        public bool IsOld => Same(OldExe, OldLicense);
        public bool IsNew(Parcel p) => Same(p.Exe, p.License);
        bool Same(byte[] exe, byte[] lic) => File.Exists(Path.Combine(Dir, Package.Exe)) && Exe.AsSpan().SequenceEqual(exe) && File.ReadAllBytes(Path.Combine(Dir, Package.License)).AsSpan().SequenceEqual(lic);

        public UpdateService Service(TrustedKeys? keys = null, string local = "0.2.1", bool open = true)
        {
            var v = AppVersion.Parse(local)!.Value;
            var s = new UpdateService(new UpdateContext
            {
                Client = new ReleaseClient(Net, v, Clock) { MetadataTimeout = TimeSpan.FromSeconds(5), StallTimeout = TimeSpan.FromSeconds(5) }, Gate = Gate, Dir = Dir, Keys = keys ?? Keys, Local = v, Clock = Clock,
                Obstacle = () => Obstacle, License = Package.Hash(OldLicense), Free = _ => Room, StartHelper = (_, _) => { Helpers++; return Task.FromResult(HelperAnswers); },
            });
            if (open) s.Open(); // sinon laissé à la fenêtre
            return s;
        }

        /// Paquet téléchargé et vérifié, par la transaction seule.
        public UpdateTransaction Staged(Parcel p, Action<string>? cut = null)
        {
            var tx = UpdateTransaction.Begin(Dir, new(0, 2, 1), p.V);
            tx.Cut = cut;
            using var zip = tx.CreateZip();
            zip.Write(p.Zip);
            if (tx.Prepare(zip, p.Manifest, p.Signature, Keys, default) is { Length: > 0 } why) throw new InvalidOperationException(why);
            return tx;
        }

        public UpdateTransaction Engaged(Parcel p, Action<string>? cut = null)
        {
            var tx = Staged(p, cut);
            tx.Engage(Package.Hash(OldLicense), 2, 4242, DateTime.UtcNow);
            return tx;
        }

        public UpdateHelper Helper(Machine m, Action<string>? cut = null, Action<string, string>? fault = null) =>
            new(m, Keys, m.Said.Add) { Cut = cut, Opened = t => (t.Fault, t.Tries, t.Pause) = (fault, 3, TimeSpan.Zero) };
        /// Reprise d'une transaction après une coupure ou un échec.
        public UpdateTransaction Again(Action<string>? cut = null, Action<string, string>? fault = null)
        {
            var tx = UpdateTransaction.Open(Dir).Tx!;
            (tx.Cut, tx.Fault, tx.Tries, tx.Pause) = (cut, fault, 3, TimeSpan.Zero);
            return tx;
        }
    }

    internal static TrustedKeys Trust(params ECDsa[] keys) => TrustedKeys.Parse("Clés d'essai\n" + string.Join("\n", keys.Select(k => k.ExportSubjectPublicKeyInfoPem())));

    /// Windows vu par l'auxiliaire : temps simulé, aucun processus lancé.
    internal sealed class Machine : UpdateSystem
    {
        TimeSpan _t;
        public readonly List<string> Said = [], Launched = [];
        public bool ParentGone = true;
        public Func<TimeSpan, bool> Used = _ => false;
        /// Ce que fait la version lancée ; reçoit l'exécutable.
        public Action<Child> Run = _ => { };
        public override bool WaitExit(int pid, DateTime startUtc, TimeSpan max) { if (!ParentGone) _t += max; return ParentGone; }
        public override bool InUse(string file) => Used(_t);
        public override void Pause(TimeSpan t) { _t += t; }
       
        public override TimeSpan Elapsed => _t;
        public override IUpdateChild Launch(string exe, params string[] args) { Launched.Add(string.Join(" ", args)); var c = new Child(); Run(c); return c; }
        public sealed class Child : IUpdateChild
        {
            public int Pid { get; set; } = Environment.ProcessId;
            public bool Exited { get; set; }
            public bool Asked, Obeys = true;
            public void AskClose() { Asked = true; if (Obeys) Exited = true; }
        }
    }

    // ---- Recette

    public static void Run(Action<string, bool> check, Action<string> note)
    {
        void C(string name, bool ok) => check("Mise à jour : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string root = Path.Combine(Path.GetTempPath(), "saumon-maj-" + Guid.NewGuid().ToString("N")[..8]);
        int n = 0;
        Site Fresh() => new(Directory.CreateDirectory(Path.Combine(root, $"cas-{++n}")).FullName);
        try
        {
            Versions(C);
            Network(C);
            Cadence(C, Fresh);
            Offers(C, Fresh);
            Trusts(C);
            Archives(C);
            Downloads(C, Fresh);
            Exclusion(C, Fresh);
            Places(C, Fresh);
            Replacing(C, Fresh);
            Cuts(C, Fresh);
            Failures(C, Fresh);
            C("aucun transport réel créé pendant la recette", ReleaseClient.RealTransports == 0);
        }
        finally
        {
            Store.Fault = null;
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        note(TrustedKeys.Embedded.Problem != "" ? "Clés publiques embarquées : " + TrustedKeys.Embedded.Problem + "." : TrustedKeys.Embedded.Any ? "Clés publiques embarquées : " + string.Join(", ", TrustedKeys.Embedded.Spki.Select(TrustedKeys.Fingerprint)) + "."
            : "Aucune clé publique embarquée : cette compilation annonce les versions, mais ne peut pas les installer elle-même. À corriger avant une publication (docs/livraison/publier.md).");
    }

    static void Versions(Action<string, bool> C)
    {
        AppVersion V(string s) => AppVersion.Parse(s)!.Value;
        C("0.2.10 est après 0.2.9, 0.10.0 après 0.9.9, 1.0.0 après 0.99.99", V("v0.2.10") > V("0.2.9") && V("0.10.0") > V("0.9.9") && V("1.0.0") > V("0.99.99") && !(V("0.2.1") > V("v0.2.1")));
        string?[] bad = [null, "", "0.2", "0.2.1.0", "v0.2.1-beta", "0.2.1+2", "V0.2.1", "vv0.2.1", "0.02.1", " 0.2.1", "0.2.1\n", "0.2.x", "-0.2.1", "0.2.٣", "9999999.0.0", "latest"];
        C($"étiquettes ambiguës refusées ({bad.Length} formes)", bad.All(b => AppVersion.Parse(b) == null));
        C("notes en texte simple : ni commande, ni inversion de lecture, longueur bornée", ReleaseClient.Plain("## Titre\r\n- **un**\u202E\u0007\n<script>x</script>") == "Titre\n• un\n<script>x</script>" && ReleaseClient.Plain(new string('a', 50_000)).Length < 12_100);
    }

    static ReleaseException? Fail(Func<Task> run) { try { run().GetAwaiter().GetResult(); return null; } catch (ReleaseException e) { return e; } }

    static void Network(Action<string, bool> C)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var clock = new Clock();
        var p = new Parcel("0.2.2", key);
        ReleaseClient With(GitHub g, double seconds = 5) => new(g, new(0, 2, 1), clock) { MetadataTimeout = TimeSpan.FromSeconds(seconds), StallTimeout = TimeSpan.FromSeconds(seconds) };
        NetFail? Kind(GitHub g, double seconds = 5) { using var c = With(g, seconds); return Fail(() => c.LatestAsync(default))?.Kind; }
        GitHub Odd(Func<HttpResponseMessage> r) => new() { Latest = p, Odd = (_, _) => Task.FromResult(r()) };

        var net = new GitHub { Latest = p, Digest = "sha256:" + Package.Hash(p.Zip) };
        using (var c = With(net))
        {
            var r = c.LatestAsync(default).GetAwaiter().GetResult();
            C("dernière version, taille réelle, empreinte et notes lues", r.Version == p.V && r.Installable && r.Zip!.Size == p.Zip.Length && r.Zip.Sha256 == Package.Hash(p.Zip) && r.Notes == "Nouveautés\n• Première ligne");
            var (url, headers) = net.Asked.Single();
            C("une seule demande, vers l'adresse officielle", url == $"https://api.github.com/repos/{ReleaseClient.Repository}/releases/latest");
            C("produit, format et version d'API annoncés ; ni compte, ni jeton, ni nom du PC", headers.Contains("Saumon-TestHardware/0.2.1") && headers.Contains("application/vnd.github+json") && headers.Contains("X-GitHub-Api-Version") && !headers.Contains("Authorization") && !headers.Contains("Cookie") && !headers.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase));
            using var to = new MemoryStream();
            C("fichier suivi par sa redirection attendue, empreinte calculée au passage", c.DownloadAsync(r.Zip!, to, null, default).GetAwaiter().GetResult() == Package.Hash(p.Zip) && to.ToArray().AsSpan().SequenceEqual(p.Zip) && net.Count("release-assets.githubusercontent.com") == 1);
        }
        var direct = new GitHub { Latest = p };
        direct.Odd = (q, _) => q.RequestUri!.AbsolutePath.Contains("/assets/") ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(p.Zip) }) : null;
        using (var c = With(direct)) { using var to = new MemoryStream(); C("réponse directe, sans redirection, acceptée", c.DownloadAsync(c.LatestAsync(default).GetAwaiter().GetResult().Zip!, to, null, default).GetAwaiter().GetResult() == Package.Hash(p.Zip)); }

        // Redirections
        foreach (var (where, name) in new[] { ("http://release-assets.githubusercontent.com/1", "sans HTTPS"), ("https://exemple.test/1", "autre site"), ("https://release-assets.githubusercontent.com.exemple.test/1", "nom ressemblant"), ("https://qui@release-assets.githubusercontent.com/1", "avec identifiant"), ("https://release-assets.githubusercontent.com:8443/1", "autre port"), ("file:///C:/Windows/win.ini", "fichier local") })
        {
            var g = new GitHub { Latest = p };
            g.Odd = (q, _) => { if (!q.RequestUri!.AbsolutePath.Contains("/assets/")) return null; var r = new HttpResponseMessage(HttpStatusCode.Found) { Content = new ByteArrayContent([]) }; r.Headers.Location = new Uri(where); return Task.FromResult(r); };
            using var c = With(g);
            var zip = c.LatestAsync(default).GetAwaiter().GetResult().Zip!;
            var e = Fail(() => c.DownloadAsync(zip, new MemoryStream(), null, default));
            C($"redirection refusée : {name}", e?.Kind == NetFail.Redirect && g.Asked.Count == 2 && !e.Message.Contains("://"));
        }
        var loop = new GitHub { Latest = p, Odd = (q, _) => { var r = new HttpResponseMessage(HttpStatusCode.Found) { Content = new ByteArrayContent([]) }; r.Headers.Location = q.RequestUri; return Task.FromResult(r); } };
        C("boucle de redirections bornée", Kind(loop) == NetFail.Redirect && loop.Asked.Count <= 4);

        // Pannes
        C("404 : aucune version", Kind(Odd(() => GitHub.Json("{}", 404))) == NetFail.Missing);
        C("403 sans délai : accès refusé", Kind(Odd(() => GitHub.Json("{}", 403))) == NetFail.Denied);
        C("410 : version d'API retirée, expliquée", Kind(Odd(() => GitHub.Json("{}", 410))) == NetFail.Retired);
        C("500 et 503 : panne de GitHub", Kind(Odd(() => GitHub.Json("{}", 500))) == NetFail.Server && Kind(Odd(() => GitHub.Json("{}", 503))) == NetFail.Server);
        ReleaseException? Limited(int code, params (string, string)[] h) { using var c = With(Odd(() => { var r = GitHub.Json("{}", code); foreach (var (k, v) in h) r.Headers.TryAddWithoutValidation(k, v); return r; })); return Fail(() => c.LatestAsync(default)); }
        var now = clock.Now.UtcDateTime;
        C("429 avec Retry-After : attente exacte", Limited(429, ("Retry-After", "600")) is { Kind: NetFail.Limited } a && a.NotBeforeUtc == now.AddMinutes(10));
        C("403 quota épuisé : heure de remise à zéro respectée", Limited(403, ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", clock.Now.AddMinutes(30).ToUnixTimeSeconds().ToString())) is { Kind: NetFail.Limited } b && b.NotBeforeUtc == now.AddMinutes(30));
        C("429 sans délai : une minute au moins ; délai aberrant : un jour au plus", Limited(429)?.NotBeforeUtc == now.AddMinutes(1) && Limited(429, ("Retry-After", "99999999"))?.NotBeforeUtc == now.AddDays(1));
        NetFail? Broken(HttpRequestError e) => Kind(new GitHub { Odd = (_, _) => throw new HttpRequestException(e, "https://exemple.test/?sig=SECRET") });
        C("sans réseau, DNS, TLS et proxy distingués", Broken(HttpRequestError.ConnectionError) == NetFail.Offline && Broken(HttpRequestError.NameResolutionError) == NetFail.Dns && Broken(HttpRequestError.SecureConnectionError) == NetFail.Tls && Broken(HttpRequestError.ProxyTunnelError) == NetFail.Proxy);
        C("silence de GitHub : délai dépassé, une seule demande", Kind(new GitHub { Odd = async (_, s) => { await Task.Delay(Timeout.Infinite, s); return null!; } }, 0.2) == NetFail.Timeout);
        string[] junk = ["", "pas du JSON", "[]", "{}", "{\"tag_name\":\"v0.2.2\"}", "{\"tag_name\":\"v0.2.2\",\"draft\":\"non\",\"prerelease\":false,\"assets\":[]}", "{\"tag_name\":\"v0.2.2-rc1\",\"draft\":false,\"prerelease\":false,\"assets\":[]}", new string('[', 500)];
        C($"réponses illisibles ou incomplètes refusées ({junk.Length} formes)", junk.All(j => Kind(Odd(() => GitHub.Json(j))) == NetFail.Invalid));
        C("réponse démesurée interrompue", Kind(Odd(() => GitHub.Json(new string(' ', 2 << 20)))) == NetFail.Invalid);
        C("brouillon et préversion écartés", Kind(new GitHub { Latest = p, Draft = true }) == NetFail.Invalid && Kind(new GitHub { Latest = p, Pre = true }) == NetFail.Invalid);

        // Fichiers joints
        string Problem(params string[] names)
        {
            using var c = With(Odd(() => GitHub.Json(JsonSerializer.Serialize(new { tag_name = "v0.2.2", draft = false, prerelease = false, body = (string?)null, assets = names.Select((n, i) => new { id = i + 1, name = n, size = 64, state = "uploaded" }) }))));
            return c.LatestAsync(default).GetAwaiter().GetResult().Problem;
        }
        string z = Package.ZipName(p.V), m = Package.ManifestName(p.V), s = Package.SignatureName(p.V);
        C("les trois fichiers exacts sont exigés, chacun une seule fois", Problem(z, m, s) == "" && Problem(m, s).Contains("absent") && Problem(z, s).Contains("manifeste") && Problem(z, m).Contains("signature") && Problem(z, z, m, s).Contains("ambigu") && Problem(z, z.ToUpperInvariant(), m, s).Contains("ambigu") && Problem("Saumon-TestHardware-v0.2.3-win-x64.zip", m, s).Contains("absent"));
    }

    static void Cadence(Action<string, bool> C, Func<Site> fresh)
    {
        var s = fresh();
        s.New();
        void Auto(UpdateService u) => u.AutoAsync().GetAwaiter().GetResult();
        using (var u = s.Service())
        {
            C("premier lancement : aucune demande, question sans réponse", u.Prefs.Automatic == null && u.State == CheckState.Never);
            Auto(u); Auto(u);
            u.SetAutomatic(false);
            Auto(u);
        }
        using (var u = s.Service()) { Auto(u); C("refus mémorisé après redémarrage, toujours aucune demande", u.Prefs.Automatic == false && s.Net.Asked.Count == 0); u.SetAutomatic(true); Auto(u); C("accord : une demande, métadonnées seules", s.Net.Asked.Count == 1 && s.Net.Count("latest") == 1 && u.State == CheckState.Newer && !Directory.Exists(s.Work)); }
        s.Clock.Now += new TimeSpan(23, 59, 0);
        using (var u = s.Service()) { Auto(u); C("23 h 59 plus tard : rien", s.Net.Asked.Count == 1); C("version connue rappelée sans nouvelle demande", u.Known == new AppVersion(0, 2, 2) && u.KnownSize == s.Net.Latest!.Zip.Length); }
        s.Clock.Now += TimeSpan.FromMinutes(1);
        using (var u = s.Service()) using (var v = s.Service())
        {
            Task.WaitAll(Task.Run(() => Auto(u)), Task.Run(() => Auto(v)));
            C("24 h : une seule demande pour deux fenêtres ouvertes ensemble", s.Net.Asked.Count == 2);
        }
        int won = 0;
        s.Clock.Now += TimeSpan.FromDays(2);
        Parallel.For(0, 16, _ => { if (UpdatePrefs.TryReserve(s.Clock.Now.UtcDateTime)) Interlocked.Increment(ref won); });
        C("16 réservations simultanées : une seule gagne", won == 1);

        s.Clock.Now += TimeSpan.FromDays(2);
        s.Net.Odd = (_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError);
        using (var u = s.Service())
        {
            int before = s.Net.Asked.Count;
            var last = u.Prefs.LastSuccess;
            Auto(u);
            C("échec automatique : discret, jamais « à jour », dernier succès conservé", u.Message == "" && u.State == CheckState.Failed && u.Failure != "" && u.Prefs.LastSuccess == last && s.Net.Asked.Count == before + 1);
            Auto(u);
            s.Clock.Now += TimeSpan.FromHours(23);
            Auto(u);
            C("échec compté dans la cadence : aucune nouvelle tentative avant 24 h", s.Net.Asked.Count == before + 1);
            u.CheckAsync().GetAwaiter().GetResult();
            C("recherche demandée : possible avant 24 h, échec expliqué", s.Net.Asked.Count == before + 2 && u.Message.StartsWith("Vérification impossible", StringComparison.Ordinal) && u.Alert);
        }
        s.Net.Odd = (_, _) => { var r = GitHub.Json("{}", 429); r.Headers.TryAddWithoutValidation("Retry-After", "3600"); return Task.FromResult(r); };
        using (var u = s.Service())
        {
            u.CheckAsync().GetAwaiter().GetResult();
            int at = s.Net.Asked.Count;
            u.CheckAsync().GetAwaiter().GetResult();
            C("délai exigé par GitHub : respecté même sur demande", s.Net.Asked.Count == at && u.Message.Contains("Réessayez après"));
            s.Clock.Now += TimeSpan.FromHours(1.1);
            s.Net.Odd = null;
            u.CheckAsync().GetAwaiter().GetResult();
            C("délai passé : nouvelle recherche acceptée", s.Net.Asked.Count == at + 1 && u.State == CheckState.Newer);
        }
        // Horloge
        s.Clock.Now -= TimeSpan.FromDays(400);
        using (var u = s.Service())
        {
            int at = s.Net.Asked.Count;
            Auto(u);
            s.Clock.Now += TimeSpan.FromHours(23.9);
            Auto(u);
            bool quiet = s.Net.Asked.Count == at;
            s.Clock.Now += TimeSpan.FromHours(0.2);
            Auto(u);
            C("horloge reculée : pas de rafale, reprise un jour plus tard", quiet && s.Net.Asked.Count == at + 1);
        }
        // Réglages abîmés
        string prefs = Path.Combine(s.Data, "mises-a-jour.json");
        File.WriteAllText(prefs, "{ abîmé");
        s.Clock.Now += TimeSpan.FromDays(3);
        using (var u = s.Service())
        {
            int at = s.Net.Asked.Count;
            Auto(u);
            C("réglages illisibles : hors ligne, fichier laissé tel quel", !u.PrefsReadable && s.Net.Asked.Count == at && File.ReadAllText(prefs) == "{ abîmé");
            u.SetAutomatic(true);
            C("nouveau choix : enregistré, l'ancien fichier gardé en copie", u.PrefsReadable && u.Prefs.Automatic == true && Directory.GetFiles(s.Data, "mises-a-jour.illisible-*").Length == 1);
            Store.Fault = (_, f) => { if (Path.GetFileName(f) == "mises-a-jour.json") throw new IOException("Disque plein."); };
            Auto(u);
            C("tentative impossible à noter : aucune demande", s.Net.Asked.Count == at);
            Store.Fault = null;
        }
        // Deux demandes à la fois
        var gate = new TaskCompletionSource();
        s.Net.Odd = (_, stop) => Late(gate.Task, stop);
        static async Task<HttpResponseMessage> Late(Task t, CancellationToken stop) { await t.WaitAsync(stop); return GitHub.Json("{}", 404); }
        using (var u = s.Service())
        {
            int at = s.Net.Asked.Count;
            var (a, b) = (u.CheckAsync(), u.CheckAsync());
            gate.SetResult();
            Task.WaitAll(a, b);
            C("deux demandes simultanées n'en font qu'une", s.Net.Asked.Count == at + 1);
        }
        C("données et fichiers voisins intacts après les recherches", s.Untouched && s.IsOld);
    }

    static void Offers(Action<string, bool> C, Func<Site> fresh)
    {
        var s = fresh();
        void Find(UpdateService u, string v) { s.New(v); u.CheckAsync().GetAwaiter().GetResult(); }
        using (var u = s.Service())
        {
            Find(u, "0.2.1");
            C("version identique : à jour, rien n'est proposé", u.State == CheckState.Current && u.Offer == null);
            Find(u, "0.2.0");
            u.DownloadAsync().GetAwaiter().GetResult();
            C("version plus ancienne : jamais proposée ni téléchargée", u.Offer == null && u.Known == null && s.Net.Count("/assets/") == 0);
            Find(u, "0.2.10");
            C("0.2.10 proposée depuis 0.2.1", u.Offer == new AppVersion(0, 2, 10));
            Find(u, "0.2.2");
            u.Postpone();
            C("« Plus tard » : l'annonce disparaît", u.Offer == null);
            u.CheckAsync().GetAwaiter().GetResult();
            C("version reportée retrouvée par une recherche demandée", u.Found?.Version == new AppVersion(0, 2, 2) && u.State == CheckState.Newer);
        }
        using (var u = s.Service()) C("report mémorisé après redémarrage", u.Offer == null);
        s.Clock.Now += TimeSpan.FromDays(7.1);
        using (var u = s.Service())
        {
            C("une semaine plus tard : annoncée de nouveau", u.Offer == new AppVersion(0, 2, 2));
            u.Ignore();
            C("« Ignorer cette version » : plus annoncée", u.Offer == null);
        }
        s.Clock.Now += TimeSpan.FromDays(60);
        using (var u = s.Service())
        {
            C("version ignorée : le reste après redémarrage", u.Offer == null);
            u.CheckAsync().GetAwaiter().GetResult();
            C("version ignorée retrouvée par une recherche demandée", u.Found?.Version == new AppVersion(0, 2, 2));
            Find(u, "0.2.3");
            C("la version suivante est de nouveau annoncée", u.Offer == new AppVersion(0, 2, 3));
        }
    }

    static void Trusts(Action<string, bool> C)
    {
        using var a = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var b = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var big = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var p = new Parcel("0.2.2", a);
        C("signature valable acceptée, 64 octets", p.Signature.Length == 64 && ManifestSignature.Verify(p.Manifest, p.Signature, Trust(a)));
        C("rotation : deux clés publiques acceptées ensemble", ManifestSignature.Verify(p.Manifest, p.Signature, Trust(b, a)));
        C("autre clé, ou aucune : refus", !ManifestSignature.Verify(p.Manifest, p.Signature, Trust(b)) && !ManifestSignature.Verify(p.Manifest, p.Signature, TrustedKeys.None));
        C("un octet changé, une fin de ligne convertie ou une marque d'encodage ajoutée : refus", !ManifestSignature.Verify([.. p.Manifest, 10], p.Signature, Trust(a)) && !ManifestSignature.Verify(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(p.Manifest).Replace("\n", "\r\n")), p.Signature, Trust(a)) && !ManifestSignature.Verify([0xEF, 0xBB, 0xBF, .. p.Manifest], p.Signature, Trust(a)));
        C("autre format de signature refusé", !ManifestSignature.Verify(p.Manifest, a.SignData(p.Manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), Trust(a)) && !ManifestSignature.Verify(p.Manifest, new byte[64], Trust(a)) && !ManifestSignature.Verify(p.Manifest, [], Trust(a)));
        C("fichier de clés contenant une clé privée, une autre courbe ou un bloc abîmé : aucune clé retenue", new[] { a.ExportPkcs8PrivateKeyPem() + "\n" + a.ExportSubjectPublicKeyInfoPem(), big.ExportSubjectPublicKeyInfoPem(), a.ExportSubjectPublicKeyInfoPem()[..80] }.All(t => TrustedKeys.Parse(t) is { Any: false, Problem.Length: > 0 }));
        C("fichier de clés sans clé : reconnu comme vide", TrustedKeys.Parse("Aucune clé pour l'instant.") is { Any: false, Problem: "" });

        string text = Encoding.UTF8.GetString(p.Manifest);
        C("manifeste relu à l'identique", PackageManifest.Read(p.Manifest).Manifest is { } m && m.ToBytes().AsSpan().SequenceEqual(p.Manifest));
        string exe = Package.Hash(p.Exe);
        (string From, string To)[] bad =
        [
            ("\"schema\": 1", "\"schema\": 2"), ("\"product\": \"Saumon", "\"product\": \"Autre"), ("win-x64\"", "win-arm64\""), ("\"version\": \"0.2.2\"", "\"version\": \"v0.2.2\""), ("\"version\": \"0.2.2\"", "\"version\": \"0.2.3\""),
            ("\"schema\"", "\"commande\": \"x\", \"schema\""), ($"\"size\": {p.Exe.Length}", "\"size\": -1"), ($"\"size\": {p.Exe.Length}", "\"size\": 99999999999"), (exe, exe.ToUpperInvariant()), (exe, "abc"), ("\"Saumon-TestHardware.exe\"", "\"..\\\\Saumon-TestHardware.exe\""), ("\"LICENSE\"", "\"autre.dll\""), ("\"LICENSE\"", "\"saumon-testhardware.EXE\""), ("\"files\"", "\"fichiers\""),
        ];
        C($"manifestes faux refusés ({bad.Length} formes)", bad.All(x => text.Contains(x.From) && PackageManifest.Read(Encoding.UTF8.GetBytes(text.Replace(x.From, x.To))).Manifest == null) && PackageManifest.Read([]).Manifest == null && PackageManifest.Read(new byte[70_000]).Manifest == null && PackageManifest.Read("null"u8.ToArray()).Manifest == null);
        string[] names = ["", ".", "..", "a/b", @"a\b", @"C:\a", "C:a", "/a", @"\\serveur\a", "a:flux", "a.", "a ", "CON", "nul.txt", "com1.exe", "a\0b", "é.exe", "a*b", new string('a', 65)];
        C($"noms de fichier dangereux refusés ({names.Length} formes)", names.All(n => !Package.SafeName(n)) && Package.Names.All(Package.SafeName));
    }

    static void Archives(Action<string, bool> C)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = new Parcel("0.2.2", key);
        var m = p.Describe();
        string Try(byte[] zip) => PackageArchive.Extract(new MemoryStream(zip), m, null);
        (string, byte[]) L = (Package.License, p.License), E = (Package.Exe, p.Exe);
        C("archive conforme acceptée", Try(p.Zip) == "");
        foreach (var (name, extra) in new[] { ("fichier de trop", "script.ps1"), ("chemin qui remonte", "../../Saumon-TestHardware.exe"), ("chemin absolu", @"C:\Windows\a.dll"), ("flux alternatif", "LICENSE:cache"), ("dossier", "sous-dossier/"), ("même nom en majuscules", "SAUMON-TESTHARDWARE.EXE"), ("même nom avec un point final", "LICENSE.") })
            C($"refusée : {name}", Try(ZipOf(L, E, (extra, [1]))) != "" && Try(ZipOf((extra, p.License), E)) != "");
        C("refusée : même fichier deux fois, fichier absent, vide", Try(ZipOf(E, E)) != "" && Try(ZipOf(E)) != "" && Try(ZipOf()) != "");
        C("refusée : contenu changé à taille égale, plus court, plus long", Try(ZipOf(L, (Package.Exe, Bytes(p.Exe.Length, 99)))) != "" && Try(ZipOf(L, (Package.Exe, p.Exe[..^1]))) != "" && Try(ZipOf(L, (Package.Exe, [.. p.Exe, 0]))) != "");
        C("refusée : archive tronquée ou qui n'en est pas une", Try(p.Zip[..(p.Zip.Length / 2)]) != "" && Try(new byte[1000]) != "");
        byte[] link;
        using (var s = new MemoryStream())
        {
            using (var z = new ZipArchive(s, ZipArchiveMode.Create, true))
                foreach (var (n, d) in new[] { L, E }) { var e = z.CreateEntry(n); if (n == Package.License) e.ExternalAttributes = unchecked((int)0xA1FF0000); using var o = e.Open(); o.Write(d); }
            link = s.ToArray();
        }
        C("refusée : lien symbolique", Try(link).Contains("ordinaire"));
        // Taille annoncée fausse : l'en-tête ment, le contenu réel est compté.
        var bomb = ZipOf(L, (Package.Exe, new byte[5_000_000]));
        for (int i = 0; i < bomb.Length - 4; i++) if (BitConverter.ToInt32(bomb, i) == 5_000_000) BitConverter.TryWriteBytes(bomb.AsSpan(i), p.Exe.Length);
        C("refusée : contenu plus grand que la taille annoncée", Try(bomb) != "");
    }

    static void Downloads(Action<string, bool> C, Func<Site> fresh)
    {
        static void Get(UpdateService u) { u.CheckAsync().GetAwaiter().GetResult(); u.DownloadAsync().GetAwaiter().GetResult(); }
        const string Kept = "Votre version actuelle est conservée.";
        bool Refused(Site s, UpdateService u) => u.Staged == null && u.Phase == UpdatePhase.Idle && u.Alert && u.Message.EndsWith(Kept, StringComparison.Ordinal) && !Directory.Exists(s.Work) && s.IsOld && s.Untouched && s.Helpers == 0;

        var s = fresh();
        var p = s.New();
        s.Net.Digest = "sha256:" + Package.Hash(p.Zip);
        using (var u = s.Service())
        {
            double last = 0; bool grew = true;
            u.Changed += () => { if (u.Phase == UpdatePhase.Downloading) { grew &= u.Progress >= last; last = u.Progress; } };
            u.CheckAsync().GetAwaiter().GetResult();
            C("la recherche ne demande aucun fichier", s.Net.Count("/assets/") == 0);
            u.DownloadAsync().GetAwaiter().GetResult();
            C("téléchargement accepté : vérifié, prêt, avancement croissant jusqu'au bout", u.Staged == p.V && u.Phase == UpdatePhase.Ready && grew && last == 1 && s.IsOld && s.Untouched);
            C("signature et manifeste demandés avant le paquet", s.Net.Asked.Where(a => a.Url.Contains("/releases/assets/")).Select(a => a.Url[^1]).SequenceEqual("321"));
            C("aucun fichier installé, l'auxiliaire n'est pas lancé", s.Helpers == 0);
        }
        var acl = new DirectoryInfo(s.Work).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference).ToList();
        C("dossier de travail réservé à ce compte, à Windows et aux administrateurs", acl.Count == 3 && acl.Contains(WindowsIdentity.GetCurrent().User!));
        using (var u = s.Service())
        {
            C("paquet reporté : retrouvé après redémarrage, toujours pas installé", u.Staged == p.V && s.IsOld && s.Helpers == 0);
            using (var f = File.OpenWrite(Path.Combine(s.Work, "nouveau", Package.Exe))) f.WriteByte(0xFF);
            bool ok = u.InstallAsync(2).GetAwaiter().GetResult();
            C("paquet modifié après report : installation refusée, version conservée", !ok && u.Message.StartsWith("Le fichier reçu n'a pas pu être vérifié", StringComparison.Ordinal) && Refused(s, u));
        }

        s = fresh(); p = s.New();
        using (var u = s.Service(TrustedKeys.None))
        {
            Get(u);
            C("clé publique absente : version annoncée, installation indisponible et expliquée, rien n'est demandé", u.Offer == p.V && u.Message.Contains("clé publique") && s.Net.Count("/assets/") == 0 && !Directory.Exists(s.Work));
        }
        using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256)) using (var u = s.Service(Trust(other))) { Get(u); C("signature d'une autre clé : refus avant même de demander le paquet", Refused(s, u) && u.Message.Contains("signature") && s.Net.Count("/assets/1") == 0); }

        void Bad(string name, Action<Site, Parcel> spoil, string word)
        {
            var t = fresh(); var q = t.New(); spoil(t, q);
            using var u = t.Service();
            Get(u);
            C(name, Refused(t, u) && u.Message.Contains(word, StringComparison.Ordinal));
        }
        Bad("manifeste changé après signature", (_, q) => q.Manifest = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(q.Manifest).Replace("0.2.2", "0.2.2 ")), "signature");
        Bad("paquet tronqué, tailles différentes", (_, q) => q.Zip = q.Zip[..^100], "manifeste");
        Bad("paquet remplacé à taille égale : empreinte refusée", (_, q) => q.Zip = [.. q.Zip[..^30], .. new byte[30]], "empreinte");
        Bad("empreinte de GitHub différente du manifeste", (t, _) => t.Net.Digest = "sha256:" + new string('0', 64), "GitHub");
        Bad("manifeste signé d'une autre version", (t, q) => { var old = new Parcel("0.2.1", t.Key, q.Exe, q.License); (q.Manifest, q.Signature) = (old.Manifest, old.Signature); }, "manifeste");
        Bad("paquet signé contenant un fichier de trop", (t, q) => { q.Zip = ZipOf((Package.License, q.License), (Package.Exe, q.Exe), ("installer.cmd", [1])); q.Manifest = q.Describe().ToBytes(); q.Signature = ManifestSignature.Sign(q.Manifest, t.Key); }, "nombre de fichiers");
        Bad("connexion coupée pendant le transfert", (t, _) => t.Net.Body = d => new Slow(d, d.Length / 2, cut: true), "coupée");
        Bad("transfert plus court que prévu", (t, _) => t.Net.Body = d => new MemoryStream(d[..^1]), "taille reçue");
        Bad("transfert fini trop tôt sans taille annoncée", (t, _) => t.Net.Body = d => { var b = new Slow(d[..^1], 1); b.Go.SetResult(); return b; }, "coupée");
        Bad("transfert plus long qu'annoncé", (t, q) => t.Net.Body = d => new Slow([.. d, 0], d.Length + 1), "plus grand");
        Bad("disque presque plein", (t, _) => t.Room = 1 << 20, "libres sur ce disque");

        // Annulation au milieu, puis réponse tardive.
        s = fresh(); p = s.New();
        Slow? body = null;
        s.Net.Body = d => body = new Slow(d, d.Length / 3);
        using (var u = s.Service())
        {
            u.CheckAsync().GetAwaiter().GetResult();
            var run = u.DownloadAsync();
            SpinWait.SpinUntil(() => body?.Reached.Task.IsCompleted == true, 5000);
            bool partial = File.Exists(Path.Combine(s.Work, "paquet.zip"));
            u.Cancel();
            run.GetAwaiter().GetResult();
            body!.Go.TrySetResult();
            C("annulation au milieu : flux fermé, fichiers partiels supprimés, version conservée", partial && body.Closed && !Directory.Exists(s.Work) && u.Phase == UpdatePhase.Idle && u.Staged == null && u.Message.Contains("annulé") && s.IsOld && s.Untouched);
            s.Net.Body = null;
            u.DownloadAsync().GetAwaiter().GetResult();
            C("nouvel essai possible aussitôt", u.Staged == p.V);
            u.Discard();
            C("« Supprimer le téléchargement » : dossier de travail supprimé", !Directory.Exists(s.Work) && u.Staged == null && s.Untouched);
        }
    }

    static void Exclusion(Action<string, bool> C, Func<Site> fresh)
    {
        var s = fresh(); var p = s.New();
        var other = UpdateGate.For(s.Dir.ToUpperInvariant() + @"\"); // même dossier, écrit autrement
        using (var u = s.Service())
        {
            using (other.EnterTest())
            {
                u.CheckAsync().GetAwaiter().GetResult();
                C("test en cours dans une autre fenêtre : recherche refusée et expliquée", s.Net.Asked.Count == 0 && u.Message == "Disponible après le diagnostic." && u.Waiting == UpdateService.AfterTest);
                u.SetAutomatic(true);
                u.AutoAsync().GetAwaiter().GetResult();
                C("test en cours : recherche automatique différée sans consommer la tentative", s.Net.Asked.Count == 0 && u.Prefs.LastAttempt == null);
            }
            Store.SaveRunning(new RunningTest { Run = "x", Id = "ram", Key = "ram", Title = "Mémoire", Start = DateTime.Now });
            u.CheckAsync().GetAwaiter().GetResult();
            C("essai interrompu pas encore rangé : recherche différée", s.Net.Asked.Count == 0 && u.Waiting == UpdateService.AfterTest);
            Store.ClearRunning();

            // Réponse arrivée après l'annulation demandée par un test.
            var late = new TaskCompletionSource<HttpResponseMessage>();
            s.Net.Odd = (_, _) => late.Task; // ignore l'annulation
            var check = u.CheckAsync();
            var yield = u.YieldAsync();
            late.SetResult(GitHub.Json("{\"tag_name\":\"v0.2.2\",\"draft\":false,\"prerelease\":false,\"assets\":[]}"));
            Task.WaitAll(check, yield);
            C("réponse tardive après la demande d'un test : écartée", u.Found == null && u.Phase == UpdatePhase.Idle && u.Prefs.LastSuccess == null);
            s.Net.Odd = null;

            Slow? body = null;
            s.Net.Body = d => body = new Slow(d, d.Length / 2);
            u.CheckAsync().GetAwaiter().GetResult();
            var run = u.DownloadAsync();
            SpinWait.SpinUntil(() => body?.Reached.Task.IsCompleted == true, 5000);
            u.YieldAsync().GetAwaiter().GetResult();
            C("test demandé pendant un téléchargement : tout est fermé et supprimé avant qu'il commence", run.IsCompleted && body!.Closed && !Directory.Exists(s.Work) && !u.Working && u.Message.Contains("diagnostic"));
            body = null;
            run = u.DownloadAsync();
            SpinWait.SpinUntil(() => body?.Reached.Task.IsCompleted == true, 5000);
            using (other.EnterTest()) C("test lancé ailleurs pendant un téléchargement : il s'interrompt de lui-même", run.Wait(5000) && !Directory.Exists(s.Work));
            s.Net.Body = null;
            using (other.EnterWork()) { u.DownloadAsync().GetAwaiter().GetResult(); C("autre fenêtre déjà occupée à une mise à jour : refus", u.Staged == null && u.Message.Contains("Une autre fenêtre")); }
            u.DownloadAsync().GetAwaiter().GetResult();

            using (other.EnterTest()) C("installation refusée pendant un test", !u.InstallAsync(2).GetAwaiter().GetResult() && s.Helpers == 0 && u.Staged == p.V && s.IsOld);
            // Fenêtre voisine qui voudrait tester entre l'accord et la relance.
            s.HelperAnswers = false;
            C("auxiliaire muet : installation abandonnée, paquet toujours prêt, essais de nouveau permis", !u.InstallAsync(2).GetAwaiter().GetResult() && s.Helpers == 1 && u.Staged == p.V && Free(other) && s.IsOld);
            s.HelperAnswers = true;
            C("installation acceptée : l'auxiliaire est lancé une fois", u.InstallAsync(2).GetAwaiter().GetResult() && s.Helpers == 2);
            C("de l'accord à la relance, aucune autre fenêtre ne peut lancer un test", other.EnterTest() == null && other.EnterUpdate() == null);
            using var second = s.Service();
            second.CheckAsync().GetAwaiter().GetResult();
            second.SetAutomatic(true);
            C("l'application rouverte pendant l'installation attend", UpdateStart.Decide(s.Dir, other, null).Action == StartAction.Wait);
        }
        C("fenêtre fermée sans auxiliaire : la place est rendue", Free(other));
        static bool Free(UpdateGate g) { using var h = g.EnterTest(); return h != null; }
        using (var a = other.EnterTest()) using (var b = s.Gate.EnterTest()) C("deux tests peuvent coexister, un remplacement non", a != null && b != null && other.EnterUpdate() == null);
        var elsewhere = UpdateGate.For(Path.GetTempPath());
        using (elsewhere.EnterUpdate()) C("une autre installation n'est pas concernée", Free(other));

        // Vrai processus de test, refusé avant toute charge : l'installation est réservée. Le type inconnu ne lancerait rien de toute façon.
        using (UpdateGate.For(Installation.Current.Dir).EnterUpdate())
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in new[] { "--worker", "aucun" }) psi.ArgumentList.Add(a);
            using var w = Process.Start(psi)!;
            string said = w.StandardOutput.ReadToEnd();
            C("processus de test lancé à la main pendant un remplacement : refusé", w.WaitForExit(20_000) && w.ExitCode == 3 && said.Contains("mise à jour"));
        }
    }

    static void Places(Action<string, bool> C, Func<Site> fresh)
    {
        var s = fresh();
        var here = new Installation(s.Dir);
        string temp = Path.Combine(s.Data, "temporaire");
        string Why(Installation? i = null, string? exe = null, bool published = true, bool admin = false, string? t = null) => (i ?? here).Obstacle(exe ?? (i ?? here).Exe, published, admin, t ?? temp);
        C("dossier avec espaces, accents et autres fichiers : accepté, rien n'y reste", Why() == "" && s.Untouched);
        C("compilation de développement, administrateur, exécutable renommé : refusés", Why(published: false) != "" && Why(admin: true).Contains("administrateur") && Why(exe: Path.Combine(s.Dir, "Saumon.exe")).Contains("renommé"));
        C("ouvert depuis le ZIP ou un dossier temporaire : refusé", Why(t: Path.GetTempPath()).Contains(".zip"));
        C("emplacement réseau : refusé sans y accéder", Why(new Installation(@"\\serveur\partage")).Contains("réseau"));
        File.SetAttributes(here.Exe, FileAttributes.ReadOnly);
        C("exécutable en lecture seule : refusé", Why().Contains("lecture seule"));
        File.SetAttributes(here.Exe, FileAttributes.Normal);
        // Refus posé seulement sur le dossier jetable, retiré aussitôt.
        var d = new DirectoryInfo(s.Dir);
        var acl = d.GetAccessControl();
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories, AccessControlType.Deny);
        acl.AddAccessRule(deny);
        d.SetAccessControl(acl);
        C("dossier protégé en écriture : refusé, expliqué", Why().Contains("modifiable"));
        using (var u = s.Service()) { s.New(); s.Obstacle = Why(); u.CheckAsync().GetAwaiter().GetResult(); u.DownloadAsync().GetAwaiter().GetResult(); C("dossier protégé : la version reste annoncée, rien n'est téléchargé", u.Offer != null && u.Staged == null && s.Net.Count("/assets/") == 0); }
        acl.RemoveAccessRule(deny);
        d.SetAccessControl(acl);
        Directory.CreateDirectory(s.Work);
        File.WriteAllText(Path.Combine(s.Work, "vacances.txt"), "à moi");
        C("dossier de travail déjà pris par autre chose : refusé, laissé intact", Why().Contains(UpdateTransaction.FolderName) && File.ReadAllText(Path.Combine(s.Work, "vacances.txt")) == "à moi");
        File.WriteAllText(Path.Combine(s.Work, "journal.json"), "{ abîmé");
        using (var u = s.Service()) C("journal illisible : signalé, rien n'est supprimé", UpdateTransaction.Open(s.Dir).State == FolderState.Unreadable && Why().Contains("illisible") && File.Exists(Path.Combine(s.Work, "journal.json")) && u.Staged == null && UpdateStart.Decide(s.Dir, s.Gate, null).Action == StartAction.Open);
        C("l'auxiliaire n'agit que depuis le dossier de travail", UpdateHelper.Home(s.Dir) == null && UpdateHelper.Home(Path.Combine(s.Work, "ancien") + @"\") == s.Dir && UpdateHelper.Home(Path.Combine(s.Dir, "ancien")) == null);
    }

    /// La version lancée est utilisable et le dit, avec les mêmes résultats.
    static Action<Machine.Child> Confirms(Site s, string version = "0.2.2", int results = 2, int? pid = null) => c =>
    {
        if (UpdateTransaction.Open(s.Dir).Tx is not { Journal.Stage: Stage.Relaunched } tx) return;
        tx.Confirm(AppVersion.Parse(version)!.Value, results);
        if (pid is { } n) c.Pid = n;
    };

    static void Replacing(Action<string, bool> C, Func<Site> fresh)
    {
        var s = fresh(); var p = s.New();
        var born = File.GetCreationTimeUtc(Path.Combine(s.Dir, Package.Exe));
        var tx = s.Engaged(p);
        C("accord donné : sauvegarde vérifiée, rien n'a encore changé", s.IsOld && File.ReadAllBytes(tx.BackupExe).AsSpan().SequenceEqual(s.OldExe) && File.Exists(Path.Combine(s.Work, "LISEZ-MOI.txt")));
        C("journal sans chemin ni commande", !File.ReadAllText(Path.Combine(s.Work, "journal.json")).Contains('\\'));
        var m = new Machine { Run = Confirms(s) };
        bool ready = false;
        var end = s.Helper(m).RunApply(s.Dir, tx.Journal.Id, () => ready = true);
        C("0.2.1 vers 0.2.2 : remplacée, relancée une fois, confirmée", end == HelperEnd.Confirmed && ready && s.IsNew(p) && m.Launched.Count == 1 && m.Launched[0] == $"--apres-maj {tx.Journal.Id}");
        using (var u = s.Service(local: "0.2.2"))
        {
            SpinWait.SpinUntil(() => !Directory.Exists(s.Work), 5000);
            C("nouvelle version ouverte : dossier de travail supprimé, fichiers personnels et résultats identiques", !Directory.Exists(s.Work) && s.Untouched && s.IsNew(p) && Store.CountResults() == 2);
        }

        s = fresh(); p = s.New();
        File.WriteAllText(Path.Combine(s.Dir, Package.License), "Licence d'un autre logiciel");
        tx = s.Engaged(p);
        s.Helper(new Machine { Run = Confirms(s) }).RunApply(s.Dir, tx.Journal.Id, () => { });
        C("LICENSE d'un autre logiciel : jamais remplacé", File.ReadAllText(Path.Combine(s.Dir, Package.License)) == "Licence d'un autre logiciel" && s.Exe.AsSpan().SequenceEqual(p.Exe) && tx.Journal.Files.Count == 1);
        s = fresh(); p = s.New();
        File.Delete(Path.Combine(s.Dir, Package.License));
        s.Helper(new Machine { Run = Confirms(s) }).RunApply(s.Dir, s.Engaged(p).Journal.Id, () => { });
        C("LICENSE absent : pas créé", !File.Exists(Path.Combine(s.Dir, Package.License)) && s.Exe.AsSpan().SequenceEqual(p.Exe));
    }

    /// Coupure simulée juste après une étape durable. Ce n'est pas une erreur de disque : aucun rattrapage ne doit la voir.
    sealed class PowerCut : Exception;

    static void Cuts(Action<string, bool> C, Func<Site> fresh)
    {
        // Liste des étapes d'un déroulé complet, puis une coupure après chacune.
        List<string> Steps(Action<Site, Parcel, Action<string>> run) { var l = new List<string>(); var s = fresh(); run(s, s.New(), l.Add); return l; }
        static Action<string> At(int k) { int n = 0; return _ => { if (n++ == k) throw new PowerCut(); }; }
        void Whole(Site s, Parcel p, Action<string> cut) => s.Helper(new Machine { Run = Confirms(s) }, cut).RunApply(s.Dir, s.Engaged(p, cut).Journal.Id, () => { });
        // Réouverture après une coupure : ce que ferait Program, sans fenêtre.
        StartAction Reopen(Site s, Action<string>? cut = null)
        {
            var (what, tx) = UpdateStart.Decide(s.Dir, s.Gate, null);
            if (what == StartAction.Restore) { (tx!.Cut, tx.Tries, tx.Pause) = (cut, 3, TimeSpan.Zero); s.Helper(new Machine()).RunRestore(tx, "Interrompue.", false); }
            return what;
        }
        bool Settled(Site s, Parcel p)
        {
            bool isNew = s.IsNew(p);
            using var u = s.Service(local: isNew ? "0.2.2" : "0.2.1");
            if (u.Staged != null) u.Discard();
            SpinWait.SpinUntil(() => !Directory.Exists(s.Work), 5000);
            return (isNew || s.IsOld) && !Directory.Exists(s.Work) && s.Untouched && Store.CountResults() == 2;
        }

        var steps = Steps(Whole);
        var bad = new List<string>();
        var restores = new List<int>();
        for (int k = 0; k < steps.Count; k++)
        {
            var s = fresh(); var p = s.New();
            bool cut = false;
            try { Whole(s, p, At(k)); } catch (PowerCut) { cut = true; }
            if (cut && Reopen(s) == StartAction.Restore) restores.Add(k);
            if (!cut || !Settled(s, p)) bad.Add(steps[k]);
        }
        C($"coupure après chacune des {steps.Count} étapes ({string.Join(", ", steps)}) : version entière, données intactes" + (bad.Count > 0 ? " — en défaut : " + string.Join(", ", bad) : ""), steps.Count >= 8 && bad.Count == 0);
        C("coupure pendant le remplacement : l'ancienne version est rétablie", restores.Count >= 3);

        bad.Clear();
        int pairs = 0;
        foreach (int k in restores)
        {
            List<string> back = [];
            { var s = fresh(); var p = s.New(); try { Whole(s, p, At(k)); } catch (PowerCut) { } Reopen(s, back.Add); }
            for (int j = 0; j < back.Count; j++, pairs++)
            {
                var s = fresh(); var p = s.New();
                try { Whole(s, p, At(k)); } catch (PowerCut) { }
                bool cut = false;
                try { Reopen(s, At(j)); } catch (PowerCut) { cut = true; }
                Reopen(s);
                if (!cut || !s.IsOld || !Settled(s, p)) bad.Add($"{steps[k]} puis {back[j]}");
            }
        }
        C($"deuxième coupure pendant la restauration ({pairs} combinaisons) : l'ancienne version est rétablie" + (bad.Count > 0 ? " — en défaut : " + string.Join(", ", bad) : ""), pairs >= 6 && bad.Count == 0);

        // Remplacement interrompu par Windows entre ses deux renommages : la cible a disparu, l'ancien fichier est de côté.
        foreach (var name in Package.Names)
        {
            var s = fresh(); var p = s.New();
            var tx = s.Engaged(p);
            tx.Move(Stage.Replacing);
            File.Move(Path.Combine(s.Dir, name), Path.Combine(Directory.CreateDirectory(Path.Combine(s.Work, "retire")).FullName, name + ".1"));
            C($"{name} absent après une coupure : rétabli depuis la sauvegarde", Reopen(s) == StartAction.Restore && s.IsOld && Settled(s, p));
        }
        {
            var s = fresh(); var p = s.New();
            try { Whole(s, p, At(steps.IndexOf("état Relaunched"))); } catch (PowerCut) { }
            UpdateTransaction.Open(s.Dir).Tx!.Confirm(new(0, 2, 2), 2);
            C("coupure juste après la confirmation : la nouvelle version est gardée", Reopen(s) == StartAction.Open && s.IsNew(p) && Settled(s, p));
        }
    }

    static void Failures(Action<string, bool> C, Func<Site> fresh)
    {
        (Site S, Parcel P, HelperEnd End, Machine M, UpdateTransaction? Tx) Go(Action<Machine, Site> set, Action<string, string>? fault = null, Action<Site, UpdateTransaction>? before = null)
        {
            var s = fresh(); var p = s.New(); var tx = s.Engaged(p);
            var m = new Machine { Run = Confirms(s) };
            set(m, s);
            before?.Invoke(s, tx);
            var end = s.Helper(m, null, fault).RunApply(s.Dir, tx.Journal.Id, () => { });
            return (s, p, end, m, UpdateTransaction.Open(s.Dir).Tx);
        }
        bool Back((Site S, Parcel P, HelperEnd End, Machine M, UpdateTransaction? Tx) r, bool faulty) => r.End == HelperEnd.Restored && r.S.IsOld && r.S.Untouched && r.Tx!.Journal is { Stage: Stage.Restored } j && j.Faulty == faulty;

        var r = Go((m, _) => m.Run = c => c.Exited = true);
        C("fermeture avant confirmation : ancienne version rétablie et rouverte une seule fois", Back(r, true) && r.M.Launched.Count == 2);
        using (var u = r.S.Service())
        {
            C("version défaillante : plus proposée d'elle-même", u.Prefs.Faulty == "0.2.2");
            u.CheckAsync().GetAwaiter().GetResult();
            C("version défaillante : retrouvée sur demande, sans annonce", u.Offer == null && u.Found != null && u.State == CheckState.Newer);
            r.S.New("0.2.3"); u.CheckAsync().GetAwaiter().GetResult();
            C("version suivante : annoncée", u.Offer == new AppVersion(0, 2, 3));
        }
        r = Go((m, _) => m.Run = _ => { });
        C("délai de confirmation dépassé : fermeture demandée comme avec la croix, puis retour", Back(r, true) && r.M.Elapsed >= TimeSpan.FromMinutes(3));
        r = Go((m, s) => m.Run = c => c.Obeys = false);
        C("version figée qui ne se ferme pas : rien n'est forcé, sauvegarde et journal gardés, marche à suivre donnée", r.End == HelperEnd.Blocked && r.S.IsNew(r.P) && r.Tx!.Journal.Stage == Stage.Restoring && File.Exists(r.Tx.BackupExe) && r.M.Launched.Count == 1 && UpdateHelper.Procedure(r.S.Dir).Contains(r.Tx.BackupExe));
        { var again = r.S.Again(); C("… puis réouverture une fois libre : ancienne version rétablie", UpdateStart.Decide(r.S.Dir, r.S.Gate, null).Action == StartAction.Restore && r.S.Helper(new Machine()).RunRestore(again, "x", true) == HelperEnd.Restored && r.S.IsOld && r.S.Untouched); }
        C("confirmation d'une autre instance, d'une autre version ou avec des résultats perdus : non retenue", Back(Go((m, s) => m.Run = c => { Confirms(s, pid: 1)(c); }), true) && Back(Go((m, s) => m.Run = Confirms(s, "0.2.3")), true) && Back(Go((m, s) => m.Run = Confirms(s, results: 1)), true));
        r = Go((m, _) => m.Run = _ => throw new System.ComponentModel.Win32Exception(5));
        C("nouvelle version impossible à lancer : retour", Back(r, true));

        r = Go((m, _) => m.ParentGone = false);
        C("fenêtre qui ne se ferme pas : rien n'est remplacé, paquet gardé", r.End == HelperEnd.Unchanged && r.S.IsOld && r.Tx!.Journal.Stage == Stage.Ready && r.M.Launched.Count == 0);
        r = Go((m, _) => m.Used = _ => true);
        C("autre instance sur ces fichiers : différé, aucune fermeture forcée", r.End == HelperEnd.Unchanged && r.S.IsOld && r.Tx!.Journal is { Stage: Stage.Ready, Reason.Length: > 0 });
        r = Go((m, _) => m.Used = t => t < TimeSpan.FromSeconds(10));
        C("fichiers libérés à temps : l'installation se poursuit", r.End == HelperEnd.Confirmed && r.S.IsNew(r.P));
        r = Go((_, _) => { }, before: (s, _) => { using var f = File.OpenWrite(Path.Combine(s.Work, "nouveau", Package.Exe)); f.WriteByte(1); });
        C("paquet modifié juste avant le remplacement : refus, version conservée", r.End == HelperEnd.Unchanged && r.S.IsOld && r.Tx!.Journal.Stage == Stage.Restored && r.Tx.Journal.Reason.Contains("vérifié"));
        r = Go((_, _) => { }, before: (s, tx) => tx.Move(Stage.Ready, ""));
        C("accord retiré avant l'arrivée de l'auxiliaire : il ne fait rien", r.End == HelperEnd.Unchanged && r.S.IsOld && r.M.Launched.Count == 0);
        r = Go((_, _) => { }, before: (s, _) => File.WriteAllText(Path.Combine(s.Dir, Package.Exe), "version posée à la main"));
        C("exécutable changé entre-temps : conservé tel quel", r.End == HelperEnd.Unchanged && File.ReadAllText(Path.Combine(r.S.Dir, Package.Exe)) == "version posée à la main");

        int times = 0;
        r = Go((_, _) => { }, (_, _) => { if (times++ < 2) throw new UnauthorizedAccessException("antivirus"); });
        C("antivirus qui tient un fichier un instant : réessayé, réussi", r.End == HelperEnd.Confirmed && r.S.IsNew(r.P));
        r = Go((_, _) => { }, (_, n) => { if (n == Package.Exe) throw new IOException("Espace insuffisant sur le disque."); });
        C("remplacement partiel impossible à finir : ancienne version entière, sans accuser la nouvelle", Back(r, false) && r.Tx!.Journal.Reason.Contains("Espace insuffisant"));
        // Vrai verrou de Windows sur l'exécutable, comme un antivirus.
        {
            var s = fresh(); var p = s.New(); var tx = s.Engaged(p); HelperEnd end;
            using (new FileStream(Path.Combine(s.Dir, Package.Exe), FileMode.Open, FileAccess.Read, FileShare.Read)) end = s.Helper(new Machine { Run = Confirms(s) }).RunApply(s.Dir, tx.Journal.Id, () => { });
            C("fichier réellement verrouillé : aucune version mélangée", end == HelperEnd.Restored && s.IsOld && s.Untouched);
        }
        // Retour impossible : rien n'est écrasé.
        foreach (bool foreign in new[] { true, false })
        {
            r = Go((m, s) => m.Run = c => { c.Exited = true; if (foreign) File.WriteAllText(Path.Combine(s.Dir, Package.Exe), "fichier inconnu"); else File.WriteAllText(Path.Combine(s.Work, "ancien", Package.Exe), "sauvegarde abîmée"); });
            byte[] there = r.S.Exe;
            bool stays = r.End == HelperEnd.Blocked && r.Tx!.Journal.Stage == Stage.Blocked && (foreign ? Encoding.UTF8.GetString(there) == "fichier inconnu" : there.AsSpan().SequenceEqual(r.P.Exe));
            using var u = r.S.Service(local: foreign ? "0.2.1" : "0.2.2");
            C(foreign ? "fichier inconnu à la place de l'exécutable : conservé, retour bloqué et expliqué" : "sauvegarde abîmée : nouvelle version laissée en place, retour bloqué et expliqué", stays && u.Blocked && UpdateStart.Decide(r.S.Dir, r.S.Gate, null).Action == StartAction.Open && r.S.Untouched && Directory.Exists(r.S.Work));
        }
        // Journal devenu impossible à écrire pendant le retour.
        {
            var s = fresh(); var p = s.New(); var tx = s.Engaged(p);
            var m = new Machine { Run = c => { c.Exited = true; File.SetAttributes(Path.Combine(s.Work, "journal.json"), FileAttributes.ReadOnly); } };
            var end = s.Helper(m).RunApply(s.Dir, tx.Journal.Id, () => { });
            File.SetAttributes(Path.Combine(s.Work, "journal.json"), FileAttributes.Normal);
            C("journal impossible à écrire : l'ancienne version est quand même rétablie, puis reconnue", end == HelperEnd.Restored && s.IsOld && UpdateStart.Decide(s.Dir, s.Gate, null).Action == StartAction.Open && UpdateTransaction.Open(s.Dir).Tx!.Journal.Stage == Stage.Restored);
        }
        // Un fichier de l'utilisateur posé dans le dossier de travail survit au nettoyage.
        {
            var s = fresh(); var p = s.New(); s.Staged(p);
            File.WriteAllText(Path.Combine(s.Work, "nouveau", "à garder.txt"), "x");
            File.WriteAllText(Path.Combine(s.Work, "notes.txt"), "x");
            using var u = s.Service();
            u.Discard();
            C("nettoyage : seuls les fichiers de la mise à jour sont supprimés", File.Exists(Path.Combine(s.Work, "nouveau", "à garder.txt")) && File.Exists(Path.Combine(s.Work, "notes.txt")) && !File.Exists(Path.Combine(s.Work, "journal.json")) && !File.Exists(Path.Combine(s.Work, "nouveau", Package.Exe)));
        }
    }
}
