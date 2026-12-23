// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Saumon.Workers;

/// Écrit un fichier temporaire sans cache Windows, le relit et le compare, puis fait des lectures aléatoires.
/// Ne touche jamais aux fichiers existants.
public static unsafe class DiskTest
{
    public const string FolderName = "Saumon-TestHardware.tmp";
    const int Block = 8 << 20;

    public static void Run(WorkerContext ctx)
    {
        string root = ctx.Arg("path", "");
        if (root == "") throw new NotSupportedException("Aucun disque indiqué.");
        long free = new DriveInfo(root).AvailableFreeSpace;
        long size = Math.Min((long)(ctx.Number("sizegb", 2) * (1L << 30)), (free - (5L << 30)) / 2) / Block * Block;
        if (size < 256L << 20) throw new NotSupportedException($"Pas assez d'espace libre sur {root}");

        string dir = Path.Combine(root, FolderName);
        byte* w = (byte*)NativeMemory.AlignedAlloc(Block, 4096), r = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
        double slowest = 0;
        int stalls = 0;
        var rnd = new Random(1);
        ulong seed = (ulong)DateTime.Now.Ticks;

        double Timed(Action io, string what)
        {
            var sw = Stopwatch.StartNew();
            io();
            double ms = sw.Elapsed.TotalMilliseconds;
            slowest = Math.Max(slowest, ms);
            if (ms > 3000 && ++stalls <= 20) ctx.Error("disk", $"{root} : le disque s'est figé {ms / 1000:F1} s pendant {what}", kind: "stall");
            return ms;
        }

        try
        {
            Directory.CreateDirectory(dir);
            const FileOptions noBuffering = (FileOptions)0x20000000;
            using var h = File.OpenHandle(Path.Combine(dir, $"test-{Environment.ProcessId}.bin"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                noBuffering | FileOptions.WriteThrough | FileOptions.DeleteOnClose);

            double Verify(long at, int len)
            {
                int got = 0;
                double ms = Timed(() => got = RandomAccess.Read(h, new Span<byte>(r, len), at), "une lecture");
                Fill(w, len, seed, at);
                if (got == len && new Span<byte>(r, len).SequenceEqual(new Span<byte>(w, len))) return ms;
                RandomAccess.Read(h, new Span<byte>(r, len), at);
                bool transient = new Span<byte>(r, len).SequenceEqual(new Span<byte>(w, len));
                ctx.Error("disk", $"{root} : données relues différentes à {at / 1e6:F0} Mo" + (transient ? " (correctes à la seconde lecture)" : " (erreur persistante)"), kind: "data");
                return ms;
            }

            ctx.Step($"{root} écriture de {size / (double)(1L << 30):F1} Go");
            double ioMs = 0;
            long done = 0;
            // L'écriture prend au plus 40 % du temps, la relecture doit suivre.
            for (; done < size && !ctx.Stop && ctx.Elapsed < ctx.Seconds * 0.4; done += Block)
            {
                Fill(w, Block, seed, done);
                if (ctx.Inject && done == Block) w[777] ^= 4;
                long at = done;
                ioMs += Timed(() => RandomAccess.Write(h, new ReadOnlySpan<byte>(w, Block), at), "une écriture");
            }
            if (done == 0) return;
            ctx.Note($"{root} écriture : {done / 1e9:F1} Go à {done / 1e6 / (ioMs / 1000):F0} Mo/s");

            for (int pass = 1; !ctx.Expired; pass++)
            {
                ctx.Step($"{root} relecture et comparaison, passe {pass}");
                ioMs = 0;
                long read = 0;
                for (long at = 0; at < done && !ctx.Expired; at += Block) { ioMs += Verify(at, Block); read += Block; }
                if (pass == 1 && read > 0) ctx.Note($"{root} lecture : {read / 1e6 / (ioMs / 1000):F0} Mo/s" + (read < done ? " (relecture incomplète, durée trop courte)" : ""));
                if (ctx.Expired) break;
                ctx.Step($"{root} lectures aléatoires");
                double until = Math.Min(ctx.Seconds, ctx.Elapsed + 15);
                while (!ctx.Stop && ctx.Elapsed < until)
                {
                    int len = 4096 << rnd.Next(0, 9);
                    Verify(rnd.NextInt64((done - len) / 4096 + 1) * 4096, len);
                }
            }
            ctx.Note($"{root} accès le plus lent : {slowest:F0} ms");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            int code = e.HResult & 0xFFFF;
            // 112 = disque plein, 5 = accès refusé : ce ne sont pas des pannes matérielles.
            if (code is 112 or 5 || e is UnauthorizedAccessException) throw new NotSupportedException($"{root} : {e.Message}");
            ctx.Error("disk", $"{root} : erreur d'entrée-sortie {code}, {e.Message}", kind: "io");
        }
        finally
        {
            NativeMemory.AlignedFree(w);
            NativeMemory.AlignedFree(r);
            try { Directory.Delete(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Fill(byte* p, int len, ulong seed, long offset)
    {
        ulong* q = (ulong*)p;
        ulong first = (ulong)offset / 8;
        for (int i = 0; i < len / 8; i++)
        {
            ulong v = seed + (first + (ulong)i) * 0x9E3779B97F4A7C15;
            v = (v ^ (v >> 30)) * 0xBF58476D1CE4E5B9;
            q[i] = v ^ (v >> 27);
        }
    }

    /// Supprime les fichiers laissés par un arrêt brutal pendant un test.
    public static void CleanLeftovers()
    {
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            try
            {
                string dir = Path.Combine(d.Name, FolderName);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "test-*.bin")) File.Delete(f);
                Directory.Delete(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
