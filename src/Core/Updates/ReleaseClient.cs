// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;

namespace Saumon.Core.Updates;

public enum NetFail { Offline, Dns, Tls, Proxy, Timeout, Limited, Denied, Missing, Server, Retired, Invalid, Redirect }

/// Échec expliqué, prêt à afficher. Le texte ne contient jamais d'adresse : celles des fichiers sont temporaires et signées.
public sealed class ReleaseException(NetFail kind, string message, DateTime? notBeforeUtc = null) : Exception(message)
{
    public NetFail Kind => kind;
    /// GitHub demande de ne pas revenir avant cette date.
    public DateTime? NotBeforeUtc => notBeforeUtc;
}

public sealed record ReleaseAsset(long Id, string Name, long Size, string? Sha256);

/// Dernière version stable publiée. Problem : elle peut être annoncée, mais pas installée d'ici, et pourquoi.
public sealed record Release(AppVersion Version, string Notes, ReleaseAsset? Zip, ReleaseAsset? Manifest, ReleaseAsset? Signature, string Problem)
{
    public bool Installable => Problem == "";
    public string Page => $"https://github.com/{ReleaseClient.Repository}/releases/tag/v{Version}";
}

/// Seul endroit de l'application qui parle à Internet, et seulement à GitHub, sans compte, jeton ni cookie.
/// Le réseau réel n'est créé que par Program, pour la fenêtre ordinaire : la recette fournit son propre transport.
public sealed class ReleaseClient(HttpMessageHandler transport, AppVersion local, TimeProvider? clock = null) : IDisposable
{
    public const string Repository = "creepysaumon/Saumon-TestHardware";
    const string Api = "api.github.com";
    /// Où GitHub envoie chercher ses fichiers publiés. Toute autre destination est refusée.
    static readonly string[] Files = ["release-assets.githubusercontent.com", "objects.githubusercontent.com"];
    const int MaxHops = 3, MaxMetadata = 1 << 20, MaxNotes = 12_000;

    readonly HttpClient _http = new(transport) { Timeout = Timeout.InfiniteTimeSpan };
    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public TimeSpan MetadataTimeout { get; init; } = TimeSpan.FromSeconds(20);
    /// Aucun octet reçu pendant ce délai : le transfert est abandonné.
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan TransferTimeout { get; init; } = TimeSpan.FromMinutes(60);

    /// Nombre de transports réels créés par ce processus : la recette vérifie qu'il reste à zéro.
    public static int RealTransports { get; private set; }
    /// Transport réel : certificats contrôlés normalement, proxy de Windows, redirections suivies à la main.
    public static HttpMessageHandler Network()
    {
        RealTransports++;
        return new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxResponseHeadersLength = 64, AutomaticDecompression = DecompressionMethods.None };
    }

    public void Dispose() => _http.Dispose();

    /// Métadonnées de la dernière version stable, et rien d'autre.
    public async Task<Release> LatestAsync(CancellationToken stop)
    {
        var bytes = await Bounded(new Uri($"https://{Api}/repos/{Repository}/releases/latest"), "application/vnd.github+json", MaxMetadata, null, stop).ConfigureAwait(false);
        return Parse(bytes);
    }

    /// Manifeste ou signature : petit fichier, taille exacte exigée.
    public Task<byte[]> SmallAsync(ReleaseAsset a, int max, CancellationToken stop) =>
        a.Size <= 0 || a.Size > max ? throw new ReleaseException(NetFail.Invalid, $"{a.Name} n'a pas une taille plausible.") : Bounded(Address(a), "application/octet-stream", max, a.Size, stop);

    static Uri Address(ReleaseAsset a) => new($"https://{Api}/repos/{Repository}/releases/assets/{a.Id.ToString(CultureInfo.InvariantCulture)}");

    /// Transfert en flux. Compte les octets, s'arrête au premier de trop et renvoie l'empreinte SHA-256 de ce qui a été écrit.
    public async Task<string> DownloadAsync(ReleaseAsset a, Stream to, Action<long>? progress, CancellationToken stop)
    {
        if (a.Size is <= 0 or > Package.MaxZip) throw new ReleaseException(NetFail.Invalid, "La taille annoncée du paquet est hors limites.");
        using var all = CancellationTokenSource.CreateLinkedTokenSource(stop);
        all.CancelAfter(TransferTimeout);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
        stall.CancelAfter(StallTimeout);
        return await Explain(async () =>
        {
            using var r = await Send(Address(a), "application/octet-stream", stall.Token).ConfigureAwait(false);
            if (r.Content.Headers.ContentLength is { } n && n != a.Size) throw new ReleaseException(NetFail.Invalid, "La taille reçue ne correspond pas à celle annoncée.");
            using var from = await r.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            long total = 0;
            for (int read; (read = await from.ReadAsync(buf, stall.Token).ConfigureAwait(false)) > 0;)
            {
                stall.CancelAfter(StallTimeout);
                if ((total += read) > a.Size) throw new ReleaseException(NetFail.Invalid, "Le paquet reçu est plus grand qu'annoncé.");
                sha.AppendData(buf, 0, read);
                await to.WriteAsync(buf.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                progress?.Invoke(total);
            }
            if (total != a.Size) throw new ReleaseException(NetFail.Offline, "La connexion s'est coupée avant la fin du téléchargement.");
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }, stop).ConfigureAwait(false);
    }

    async Task<byte[]> Bounded(Uri uri, string accept, int max, long? exact, CancellationToken stop)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
        t.CancelAfter(MetadataTimeout);
        return await Explain(async () =>
        {
            using var r = await Send(uri, accept, t.Token).ConfigureAwait(false);
            using var from = await r.Content.ReadAsStreamAsync(t.Token).ConfigureAwait(false);
            using var all = new MemoryStream();
            var buf = new byte[1 << 14];
            for (int n; (n = await from.ReadAsync(buf, t.Token).ConfigureAwait(false)) > 0;)
            {
                if (all.Length + n > (exact ?? max)) throw new ReleaseException(NetFail.Invalid, "La réponse de GitHub est plus grande que prévu.");
                all.Write(buf, 0, n);
            }
            if (exact is { } e && all.Length != e) throw new ReleaseException(NetFail.Invalid, "La réponse de GitHub est incomplète.");
            return all.ToArray();
        }, stop).ConfigureAwait(false);
    }

    /// Une requête et ses redirections, chacune contrôlée avant d'être suivie. Aucune nouvelle tentative.
    async Task<HttpResponseMessage> Send(Uri uri, string accept, CancellationToken stop)
    {
        bool file = accept == "application/octet-stream";
        for (int hop = 0; ; hop++)
        {
            using var q = new HttpRequestMessage(HttpMethod.Get, uri);
            q.Headers.UserAgent.Add(new ProductInfoHeaderValue(Package.Product, local.ToString()));
            q.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            if (uri.Host == Api) q.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
            var r = await _http.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            int code = (int)r.StatusCode;
            if (code == 200) return r;
            using (r)
            {
                if (code is not (301 or 302 or 303 or 307 or 308)) throw Refusal(r);
                var next = r.Headers.Location is { } l ? new Uri(uri, l) : null;
                if (hop >= MaxHops || next == null || !Allowed(next, file)) throw new ReleaseException(NetFail.Redirect, "GitHub renvoie vers une adresse non reconnue. Rien n'a été téléchargé.");
                uri = next;
            }
        }
    }

    static bool Allowed(Uri u, bool file) => u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo == "" && (u.Host == Api || file && Files.Contains(u.Host));

    ReleaseException Refusal(HttpResponseMessage r)
    {
        int code = (int)r.StatusCode;
        var now = _clock.GetUtcNow().UtcDateTime;
        string? H(string n) => r.Headers.TryGetValues(n, out var v) ? v.FirstOrDefault() : null;
        if (code is 403 or 429)
        {
            // Ordre documenté par GitHub : Retry-After, puis l'heure de remise à zéro si le quota est épuisé, sinon une minute au moins.
            DateTime? wait = r.Headers.RetryAfter is { Delta: { } d } ? now + d : r.Headers.RetryAfter is { Date: { } at } ? at.UtcDateTime
                : H("X-RateLimit-Remaining") == "0" && long.TryParse(H("X-RateLimit-Reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime
                : code == 429 ? now.AddMinutes(1) : null;
            if (wait is { } w)
            {
                // Une date aberrante ne doit pas bloquer l'application pour toujours.
                w = w < now ? now.AddMinutes(1) : w > now.AddDays(1) ? now.AddDays(1) : w;
                return new(NetFail.Limited, $"GitHub reçoit trop de demandes depuis votre connexion. Réessayez après {w.ToLocalTime():HH:mm}.", w);
            }
            return new(NetFail.Denied, "GitHub refuse la demande (403). Votre réseau filtre peut-être cette adresse.");
        }
        return code switch
        {
            404 => new(NetFail.Missing, "Aucune version publiée n'a été trouvée sur GitHub (404)."),
            407 => new(NetFail.Proxy, "Le proxy de votre réseau demande une identification (407)."),
            410 => new(NetFail.Retired, "Cette version de l'application ne sait plus interroger GitHub (410). Téléchargez la dernière version depuis la page du projet."),
            >= 500 => new(NetFail.Server, $"GitHub a un problème en ce moment ({code}). Réessayez plus tard."),
            _ => new(NetFail.Invalid, $"Réponse inattendue de GitHub ({code})."),
        };
    }

    /// Traduit les pannes de réseau. L'annulation demandée par l'application reste une annulation.
    static async Task<T> Explain<T>(Func<Task<T>> run, CancellationToken stop)
    {
        try { return await run().ConfigureAwait(false); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new ReleaseException(NetFail.Timeout, "GitHub n'a pas répondu à temps. Réessayez plus tard."); }
        catch (HttpRequestException) when (stop.IsCancellationRequested) { throw new OperationCanceledException(stop); }
        catch (HttpRequestException e)
        {
            throw e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => new ReleaseException(NetFail.Dns, "GitHub est introuvable : pas de connexion Internet, ou un problème de DNS."),
                HttpRequestError.SecureConnectionError => new ReleaseException(NetFail.Tls, "La connexion sécurisée avec GitHub a échoué. Vérifiez la date du PC ; un antivirus ou un réseau d'entreprise peut aussi intercepter la connexion."),
                HttpRequestError.ProxyTunnelError => new ReleaseException(NetFail.Proxy, "Le proxy de votre réseau n'a pas laissé passer la demande."),
                _ when e.InnerException is AuthenticationException => new ReleaseException(NetFail.Tls, "La connexion sécurisée avec GitHub a échoué. Vérifiez la date du PC ; un antivirus ou un réseau d'entreprise peut aussi intercepter la connexion."),
                _ => new ReleaseException(NetFail.Offline, "Impossible de joindre GitHub. Vérifiez votre connexion Internet."),
            };
        }
        catch (HttpIOException) { throw new ReleaseException(NetFail.Offline, "La connexion s'est coupée avant la fin."); }
    }

    static Release Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var o = doc.RootElement;
            // Champ absent : le doute vaut refus.
            if (o.GetProperty("draft").GetBoolean() || o.GetProperty("prerelease").GetBoolean()) throw new ReleaseException(NetFail.Invalid, "GitHub ne présente pas une version stable.");
            if (AppVersion.Parse(o.GetProperty("tag_name").GetString()) is not { } v) throw new ReleaseException(NetFail.Invalid, "Le numéro de la dernière version publiée n'est pas reconnu.");
            var all = new List<ReleaseAsset>();
            foreach (var a in o.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() is not { } name || a.GetProperty("state").GetString() != "uploaded") continue;
                string? digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                all.Add(new(a.GetProperty("id").GetInt64(), name, a.GetProperty("size").GetInt64(), digest?.StartsWith("sha256:", StringComparison.Ordinal) == true ? digest[7..].ToLowerInvariant() : null));
            }
            string problem = "";
            ReleaseAsset? One(string name, string what)
            {
                var same = all.Where(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (same is [var one] && one.Name == name && one.Id > 0 && one.Size > 0) return one;
                if (problem == "") problem = same.Count == 0 ? $"{what} est absent de cette version" : $"{what} est ambigu dans cette version";
                return null;
            }
            var zip = One(Package.ZipName(v), "le paquet pour Windows 64 bits");
            if (zip?.Size > Package.MaxZip) problem = "le paquet dépasse la taille acceptée";
            return new(v, Plain(o.TryGetProperty("body", out var b) ? b.GetString() : ""), zip, One(Package.ManifestName(v), "le manifeste"), One(Package.SignatureName(v), "la signature du mainteneur"), problem);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new ReleaseException(NetFail.Invalid, "La réponse de GitHub est illisible."); }
    }

    /// Notes en texte simple et borné : ni caractère de commande, ni inversion du sens de lecture. Le balisage léger est retiré, les adresses restent du texte.
    public static string Plain(string? notes)
    {
        var s = new System.Text.StringBuilder();
        foreach (char c in (notes ?? "").Replace("\r\n", "\n"))
        {
            if (s.Length >= MaxNotes) { s.Append("\n…"); break; }
            var k = char.GetUnicodeCategory(c);
            if (c == '\n' || k is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)) s.Append(c);
        }
        var lines = s.ToString().Split('\n').Select(l => l.TrimEnd()).Select(l => l.StartsWith('#') ? l.TrimStart('#').Trim() : l.TrimStart() is ['-' or '*', ' ', ..] t ? "• " + t[2..] : l);
        return string.Join("\n", lines).Replace("**", "").Replace("`", "").Trim();
    }
}
