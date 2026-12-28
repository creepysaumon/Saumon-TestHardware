// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using Saumon.Workers;

namespace Saumon.Core;

/// Test prévu dans une campagne, tel que la trace le garde pour dire après une coupure ce qui n'a pas été lancé.
public sealed record PlannedTest(string Id, string Title, string? Profile, double Seconds);

/// Trace vivante d'un essai : elle garde sur le disque ce qui est déjà connu, pour qu'un arrêt brutal ne l'emporte pas.
/// Une seule copie à écrire, toujours la plus récente : rien ne s'accumule. Un écart part aussitôt, l'avancement ordinaire attend.
/// Un seul fil écrit : la lecture des messages et la fenêtre n'attendent jamais le disque.
public sealed class RunTrace : IDisposable
{
    /// Délai entre deux écritures d'avancement ordinaire, en secondes. Rien n'est écrit si aucun travail n'a avancé.
    public static double Every { get; internal set; } = 5;
    /// Délai laissé à une preuve pour atteindre le disque avant d'arrêter l'essai : au-delà, la mémoire en a la seule copie.
    public static double Grace { get; internal set; } = 5;
    /// Preuves gardées en détail, comme dans un processus de test ; Extra : places réservées aux premières preuves d'une autre sorte.
    public const int MaxErrors = 200, Extra = 40, MaxNotes = 40;

    readonly object _gate = new();
    readonly RunningTest _t;
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly Dictionary<string, long> _beats = [];
    readonly HashSet<string> _sorts = [];
    readonly Thread _writer;
    long _durable, _proof;
    double _last, _retry, _failing = -1, _since = -1;
    bool _dirty, _urgent, _lost;
    volatile bool _closed;

    /// La première écriture se fait ici, avant toute charge : refusée, l'essai ne doit pas partir.
    public string? Refused { get; }
    /// Dernière version durable, pour la recette et les événements de la ligne de commande.
    public event Action<RunningTest>? Saved;
    /// L'écriture ne fonctionne plus, ou de nouveau (texte vide).
    public event Action<string>? Degraded;
    /// Une preuve n'a pas pu être protégée dans le délai : l'essai doit s'arrêter proprement.
    public event Action<string>? ProofLost;
    /// Écritures faites, pour mesurer le coût de la trace.
    public int Writes { get; private set; }
    public string LastProblem { get; private set; } = "";

    public RunTrace(RunningTest t)
    {
        _t = t;
        t.StartUtc ??= Period.ToUtc(t.Start);
        t.StepUtc = t.StartUtc;
        lock (_gate) Refused = Store.SaveTrace(Snapshot(), () => true);
        if (Refused == null) (Writes, _durable) = (1, _t.Seq);
        _writer = new Thread(Loop) { IsBackground = true, Name = "trace de l'essai" };
        if (Refused == null) _writer.Start(); else _closed = true;
    }

    double Now => _sw.Elapsed.TotalSeconds;
    public string Step { get { lock (_gate) return _t.Step; } }
    public DateTime Start => _t.Start;
    /// Preuves connues à cet instant : elles restent exportables même si le disque refuse tout.
    public List<TestError> Errors { get { lock (_gate) return [.. _t.Errors.Select(e => e with { })]; } }

    /// Changement d'étape. finished : étape qui vient de finir. sure : attend l'écriture, pour une étape qui peut faire tomber le PC.
    public void Enter(string step, string? finished = null, bool sure = false)
    {
        lock (_gate)
        {
            if (finished != null) _t.Done = [.. _t.Done.TakeLast(19), finished];
            if (step != _t.Step) (_t.Step, _t.StepUtc) = (step, DateTime.UtcNow);
            Hurry();
        }
        if (sure) Flush(2);
    }

    /// Un message d'un processus de test. L'avancement ne compte que si son compteur de travail a changé : un minuteur qui tourne n'est pas du travail.
    /// key : composant sous lequel ranger un écart.
    public void See(string role, string key, Msg m)
    {
        string? stuck = null;
        lock (_gate)
        {
            if (_closed) return;
            // Une Ã©criture qui ne rend jamais la main n'Ã©choue pas : c'est ici, Ã  chaque message, que son retard se voit.
            if (_proof <= _durable) _since = -1;
            else if (_since >= 0 && !_lost && Now - _since >= Grace * 2) (_lost, stuck) = (true, LastProblem = "le disque ne rÃ©pond plus");
        }
        if (stuck != null) { Degraded?.Invoke(stuck); ProofLost?.Invoke(stuck); }
        lock (_gate)
        {
            if (_closed) return;
            if (m.T == "progress")
            {
                if (m.Beat == _beats.GetValueOrDefault(role)) return;
                _beats[role] = m.Beat;
            }
            (_t.ActiveUtc, _t.ActiveAt, _t.ActiveRole) = (DateTime.UtcNow, Math.Round(Now, 1), role);
            _dirty = true;
            switch (m.T)
            {
                case "error": Add(Proofs.Read(key, m)); break;
                case "replay" when Proofs.Complete(_t.Errors, key, m): Protect(); break;
                case "note" or "skip" when m.Text != "" && _t.Notes.Count < MaxNotes && !_t.Notes.Contains(m.Text): _t.Notes.Add(GpuText.Clean(m.Text, 500)); Hurry(); break;
            }
            Monitor.PulseAll(_gate);
        }
    }

    void Add(TestError e)
    {
        _t.Reported++;
        // La première preuve de chaque sorte passe toujours : une rafale d'écarts identiques ne doit pas en cacher un autre.
        bool fresh = _sorts.Add($"{e.Key}|{Proofs.Origin(e)}|{e.Kind}|{e.Fault?.Kernel}|{e.Gpu?.Kind}|{e.Disk?.Kind}|{e.Ram?.Motif}");
        if (_t.Errors.Count < MaxErrors || fresh && _t.Errors.Count < MaxErrors + Extra) _t.Errors.Add(e with { });
        else _t.Omitted++;
        Protect();
    }

    void Protect() { Hurry(); if (_proof <= _durable) _since = Now; _proof = _t.Seq + 1; }
    void Hurry() { _urgent = _dirty = true; Monitor.PulseAll(_gate); }

    /// Copie figée : ses listes et ses preuves ne changent plus pendant l'écriture.
    RunningTest Snapshot()
    {
        _t.Seq++;
        _t.Elapsed = Math.Round(Now, 1);
        _t.Uptime = Environment.TickCount64;
        var s = _t.Copy();
        s.Updated = DateTime.Now;
        return s;
    }

    void Loop()
    {
        while (true)
        {
            RunningTest shot;
            lock (_gate)
            {
                while (true)
                {
                    if (_closed) return;
                    double due = _urgent ? _retry : _dirty ? Math.Max(_retry, _last + Every) : double.PositiveInfinity, left = due - Now;
                    if (left <= 0) break;
                    if (double.IsInfinity(left)) Monitor.Wait(_gate); else Monitor.Wait(_gate, (int)Math.Clamp(Math.Ceiling(left * 1000), 1, 60_000));
                }
                shot = Snapshot();
                _urgent = _dirty = false;
            }
            // Fermée entre-temps : rien n'est écrit, un résultat final ou une trace retirée a déjà pris la place.
            string? why = Store.SaveTrace(shot, () => !_closed);
            Action? say = null;
            lock (_gate)
            {
                _last = Now;
                if (_closed) return;
                if (why == null)
                {
                    Writes++;
                    _durable = shot.Seq;
                    if (_failing >= 0) { _failing = -1; say = () => Degraded?.Invoke(""); }
                    say += () => Saved?.Invoke(shot);
                }
                else
                {
                    LastProblem = why;
                    _urgent = true;
                    _retry = Now + Math.Min(1, Grace / 4);
                    if (_failing < 0) { _failing = Now; say = () => Degraded?.Invoke(why); }
                    if (_proof > _durable && !_lost && Now - _failing >= Grace) { _lost = true; say += () => ProofLost?.Invoke(why); }
                }
                Monitor.PulseAll(_gate);
            }
            say?.Invoke();
        }
    }

    /// Attend que tout ce qui est connu soit sur le disque ; faux : délai dépassé.
    public bool Flush(double seconds)
    {
        lock (_gate)
        {
            if (_closed) return false;
            long want = _t.Seq + 1;
            Hurry();
            double end = Now + seconds;
            while (_durable < want && !_closed && end - Now is > 0 and var left) Monitor.Wait(_gate, (int)Math.Ceiling(left * 1000));
            return _durable >= want;
        }
    }

    /// Fin de l'essai : plus aucune mise à jour ne peut partir, même déjà commencée. À faire avant de poser le résultat final.
    public void Close()
    {
        lock (_gate) { _closed = true; Monitor.PulseAll(_gate); }
        if (_writer.IsAlive && Thread.CurrentThread != _writer) _writer.Join(2000);
    }
    public void Dispose() => Close();
}
