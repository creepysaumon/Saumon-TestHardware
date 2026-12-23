// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using Microsoft.Win32.SafeHandles;
using Saumon.Core;

namespace Saumon.Workers;

/// Paramètres validés du test disque, avant toute création de fichier. Toute valeur hors bornes, ambiguë ou incompatible est refusée.
public sealed record DiskArgs(string Root, string? Folder, long Size, long Budget, string Mode, string Pattern, ulong Seed, int Depth, double Rest, bool Inject, string Support = "")
{
    /// Même plafond absolu que les profils de l'application.
    public const double MaxGb = 24;
    static readonly HashSet<string> Known = ["path", "folder", "sizegb", "maxgb", "mode", "pattern", "seed", "depth", "rest", "seconds", "standalone", "inject", "support"];

    public static DiskArgs Parse(WorkerContext ctx)
    {
        if (ctx.Keys.FirstOrDefault(k => !Known.Contains(k)) is { } unknown) throw new ArgumentException($"Paramètre inconnu pour le test disque : {unknown}");
        string root = ctx.Arg("path", "");
        string? folder = ctx.Keys.Contains("folder") ? ctx.Arg("folder", "") : null;
        if (DiskSession.CheckForm(root, folder) is { } why) throw new ArgumentException(why);
        double gb = ctx.Number("sizegb", 2), max = ctx.Number("maxgb", gb);
        if (gb is <= 0 or > MaxGb) throw new ArgumentException($"Taille refusée : sizegb={gb} (entre 0 et {MaxGb})");
        if (max is <= 0 or > MaxGb) throw new ArgumentException($"Budget refusé : maxgb={max} (entre 0 et {MaxGb})");
        string mode = ctx.Arg("mode", "full");
        if (mode is not ("full" or "serve" or "replay")) throw new ArgumentException($"Mode refusé : {mode} (full, serve ou replay)");
        bool inject = ctx.Inject;
        if (inject && mode != "full") throw new ArgumentException("L'injection n'existe qu'en mode full");
        string pattern = ctx.Arg("pattern", DiskPattern.V2);
        if (pattern is not (DiskPattern.V1 or DiskPattern.V2)) throw new ArgumentException($"Motif refusé : {pattern} (v1 ou v2)");
        string s = ctx.Arg("seed", "");
        bool hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        ulong seed = s == "" ? (ulong)DateTime.UtcNow.Ticks * 0x9E3779B97F4A7C15
            : ulong.TryParse(hex ? s[2..] : s, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : throw new ArgumentException($"Graine illisible : {s}");
        double d = ctx.Number("depth", 1);
        if (d is not (1 or 4)) throw new ArgumentException($"Profondeur refusée : {d} (1 ou 4)");
        double rest = ctx.Number("rest", 0);
        if (rest is < 0 or > 600) throw new ArgumentException($"Repos refusé : {rest} s (entre 0 et 600)");
        // Plafond du profil de cette durée : le même en ligne de commande et dans la fenêtre.
        long cap = DiskProfile.For((int)Math.Min(ctx.Seconds, 3600)).Cap;
        return new DiskArgs(root, folder, (long)(gb * (1L << 30)), Math.Min(cap, (long)(max * (1L << 30))), mode, pattern, seed, (int)d, rest, inject, ctx.Arg("support", ""));
    }

    /// Réserve d'espace libre à ne jamais entamer : 5 Gio, plus 10 Gio sur le volume de Windows.
    public static long ReserveFor(string root) => (5L << 30) + (string.Equals(Path.GetPathRoot(Environment.SystemDirectory), root, StringComparison.OrdinalIgnoreCase) ? 10L << 30 : 0);

    /// Plafond lié à l'espace libre : la moitié de ce qui reste au-delà de la réserve.
    public static long SpaceCap(long free, long reserve) => Math.Max(0, (free - reserve) / 2);
}

/// Écrit un fichier temporaire sans cache Windows, le relit et le compare, puis fait des lectures aléatoires.
/// Ne touche jamais aux fichiers existants, n'écrit jamais en dehors du fichier qu'il vient de créer.
public static class DiskTest
{
    public const string FolderName = DiskSession.FolderName;
    public const long MinBytes = 256L << 20;

    static bool _paused = true;

    public static DiskSummary Run(WorkerContext ctx)
    {
        var a = DiskArgs.Parse(ctx);
        // Mêmes garde-fous que dans la fenêtre, relus ici juste avant d'écrire : support unique et attendu, santé, aucun autre essai en cours.
        var id = Native.DiskOfVolume(a.Root[0]) ?? throw new NotSupportedException($"{a.Root} : support physique non identifiable, essai refusé");
        if (Native.Extents(a.Root[0])?.Select(e => e.Disk).Distinct().Count() > 1) throw new NotSupportedException($"{a.Root} est réparti sur plusieurs disques : cible ambiguë, essai refusé");
        string tag = DiskSafety.Tag(id);
        if (a.Support != "" && a.Support != tag) throw new NotSupportedException($"{a.Root} ne désigne plus le disque choisi : essai refusé, rien n'a été écrit");
        var state = new DiskInfo(id.Number, id.Model, id.Firmware, 0, a.Root[..1], a.Root, -1, SystemInfo.HealthNow(id.Number), null, id.Serial);
        if (DiskSafety.WriteBlock(state, Native.ReadNvmeHealth(id.Number), null) is { } danger) throw new NotSupportedException($"{a.Root} : {danger}. Aucune écriture de test");
        using var claim = DiskSession.Claim(tag) ?? throw new NotSupportedException($"{a.Root} : un autre essai est déjà en cours sur ce disque. Attendez sa fin");
        // Espace contrôlé avant la création du fichier : plan annulé plutôt qu'un disque rempli.
        long free = new DriveInfo(a.Root).AvailableFreeSpace, reserve = DiskArgs.ReserveFor(a.Root);
        long size = Math.Min(Math.Min(a.Size, a.Budget), DiskArgs.SpaceCap(free, reserve)) / DiskEngine.Block * DiskEngine.Block;
        if (size < MinBytes) throw new NotSupportedException($"{a.Root} : pas assez d'espace libre pour un essai sûr ({DiskSummary.Size(free)} libres, réserve de {DiskSummary.Size(reserve)} gardée). Aucun fichier créé");
        var align = Native.Alignment(a.Root[0]);
        DiskSession session;
        try { session = DiskSession.Create(a.Root, a.Folder); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Rien n'a été écrit : ni une panne du disque, ni un plantage. Aucune bascule vers un autre disque, aucune demande de droits.
            bool denied = e is UnauthorizedAccessException || (e.HResult & 0xFFFF) == 5;
            return new DiskSummary
            {
                Target = a.Root, Mode = a.Mode, End = denied ? DiskSummary.Denied : DiskSummary.Refused, Budget = a.Budget,
                Missing = [denied ? $"Windows refuse la création du fichier d'essai dans {a.Folder ?? a.Root}. Choisissez un dossier accessible sur ce même disque" : $"fichier d'essai non créé ({e.Message})"],
            };
        }
        using var opened = session;
        var io = new FileIo(session, align);
        if (align is { Offset: not 0 } al) ctx.Note($"{a.Root} : partition décalée de {al.Offset} octets par rapport au secteur physique");
        if (a.Size > a.Budget) ctx.Note($"{a.Root} : taille ramenée au plafond de {DiskSummary.Size(a.Budget)} prévu pour cette durée");
        ctx.Note($"{a.Root} : fichier d'essai créé sur le volume vérifié ({session.Volume.FileSystem}), secteurs logique {io.LogicalSector} et physique {io.PhysicalSector} octets"
            + (align == null ? " (taille physique inconnue : alignement prudent sur 4 Kio)" : ""));
        var o = new DiskOptions
        {
            Target = a.Root, Size = size, Min = MinBytes, Seconds = ctx.Seconds, Seed = a.Seed, Pattern = a.Pattern, Inject = a.Inject, Budget = a.Budget,
            Reserve = reserve, Depth = a.Depth, Rest = a.Rest, Profile = $"{ctx.Seconds / 60:0.#} min",
        };
        if (a.Mode == "serve")
        {
            // Commandes du coordinateur, une par ligne : read, rest, stop. Fin de l'entrée = arrêt : jamais de processus orphelin.
            o.Paused = () => Volatile.Read(ref _paused);
            new Thread(() =>
            {
                using var r = new StreamReader(Console.OpenStandardInput());
                while (r.ReadLine() is { } line)
                    switch (line.Trim())
                    {
                        case "read": Volatile.Write(ref _paused, false); break;
                        case "rest": Volatile.Write(ref _paused, true); break;
                        case "stop": ctx.Stop = true; return;
                    }
                ctx.Stop = true;
            }) { IsBackground = true }.Start();
        }
        var sum = DiskEngine.Run(io, o, new CtxClock(ctx), new CtxSink(ctx, a.Root));
        sum.Volume = session.Volume.Digest;
        sum.Mode = a.Mode;
        ctx.Note($"{a.Root} : {sum.Coverage}. Voie : {io.Mode}");
        return sum;
    }

    /// Supprime seulement les fichiers d'essai dont la propriété est établie (voir DiskSession.CleanLeftovers).
    public static DiskSession.CleanReport CleanLeftovers() => DiskSession.CleanLeftovers();

    sealed class CtxClock(WorkerContext ctx) : IDiskClock
    {
        public double Elapsed => ctx.Elapsed;
        public bool Stop => ctx.Stop;
        public void Wait(double until) => ctx.Wait(until);
    }

    sealed class CtxSink(WorkerContext ctx, string root) : IDiskSink
    {
        public void Step(string text) => ctx.Step(text);
        public void Note(string text) => ctx.Note(text);
        public void Error(string text, DiskFault fault) => ctx.Error("disk", text, kind: fault.Kind, disk: fault);
        public void Update(DiskFault fault) => ctx.Send(new Msg { T = "replay", DiskFault = fault, Text = root });
        public void Tick() => ctx.Tick();
        public void SequentialRead(long bytes, double seconds) => ctx.SequentialRead(bytes, seconds);
    }

    /// Accès réel, sans cache de Windows, au seul fichier de la session. Ne promet rien sur le cache interne du SSD.
    sealed class FileIo(DiskSession session, (int Logical, int Physical, int Offset)? align) : IDiskIo, IDiskQueue
    {
        readonly SafeFileHandle _h = session.Handle;
        int _checks;
        public int LogicalSector { get; } = align?.Logical is int l and >= 512 ? l : 512;
        public int PhysicalSector { get; } = align?.Physical is int p and >= 512 ? Math.Max(p, align.Value.Logical) : 4096;
        public string Mode => "sans cache de Windows, écriture immédiate ; le cache interne du SSD n'est pas contourné";
        public int Write(long at, ReadOnlySpan<byte> data) { RandomAccess.Write(_h, data, at); return data.Length; }
        public int Read(long at, Span<byte> data) => RandomAccess.Read(_h, data, at);
        public Task<int> ReadAsync(long at, Memory<byte> data) => RandomAccess.ReadAsync(_h, data, at).AsTask();
        // Contrôle de la cible tous les 4 blocs : un changement de support ou de montage arrête l'essai.
        public string? Check() => ++_checks % 4 == 1 ? session.Check() : null;
        public long? Free() { try { return new DriveInfo(session.Volume.Root).AvailableFreeSpace; } catch (IOException) { return null; } }
    }
}
