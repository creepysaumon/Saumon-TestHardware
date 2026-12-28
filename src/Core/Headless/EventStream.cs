// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Saumon.Core.Headless;

/// Sortie d'une campagne sans interface : un événement JSON par ligne d'un côté, des phrases de l'autre.
/// Les écritures se font sur deux fils à part : un script qui ne lit pas ne ralentit jamais un test. L'avancement n'attend pas en file, seul le plus récent est envoyé.
public sealed class EventStream
{
    static readonly JsonSerializerOptions Opt = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// Au-delà, les événements ordinaires sont comptés, pas gardés. Le dernier événement passe toujours.
    const int Most = 5000;
    readonly object _gate = new();
    readonly Queue<JsonObject> _events = new();
    readonly Queue<string> _words = new();
    JsonObject? _progress;
    bool _closing;
    int _dropped, _seq;
    readonly Thread _out, _err;

    public EventStream(Stream events, Stream words, Encoding? eventsAs = null, Encoding? wordsAs = null)
    {
        _out = new Thread(() => Pump(events, eventsAs ?? Encoding.UTF8, NextEvent, true)) { IsBackground = true, Name = "événements" };
        _err = new Thread(() => Pump(words, wordsAs ?? Encoding.UTF8, NextWords, false)) { IsBackground = true, Name = "messages" };
        _out.Start(); _err.Start();
    }

    static JsonObject Dated(string type, JsonObject o)
    {
        var e = new JsonObject { ["type"] = type, ["atUtc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
        foreach (var (k, v) in o.ToList()) { o.Remove(k); e[k] = v; }
        return e;
    }

    public void Event(string type, JsonObject o) { var e = Dated(type, o); lock (_gate) { if (_closing) return; if (_events.Count >= Most) _dropped++; else _events.Enqueue(e); Monitor.PulseAll(_gate); } }
    public void Progress(JsonObject o) { var e = Dated("progress", o); lock (_gate) { if (_closing) return; _progress = e; Monitor.PulseAll(_gate); } }
    public void Say(string text) { lock (_gate) { if (_closing) return; if (_words.Count < Most) _words.Enqueue(text); Monitor.PulseAll(_gate); } }

    /// Dernier événement, le seul de ce type. Attend que tout soit écrit, dans une limite : un lecteur bloqué n'empêche pas la fin du programme.
    public bool Finish(JsonObject last, string words, double seconds = 20)
    {
        var e = Dated("final", last);
        lock (_gate)
        {
            if (_closing) return false;
            if (_dropped > 0) e["droppedEvents"] = _dropped;
            _progress = null;
            _events.Enqueue(e);
            if (words != "") _words.Enqueue(words);
            _closing = true;
            Monitor.PulseAll(_gate);
        }
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        TimeSpan Left() => limit > DateTime.UtcNow ? limit - DateTime.UtcNow : TimeSpan.Zero;
        return _out.Join(Left()) & _err.Join(Left());
    }

    /// Vide : plus rien ne viendra.
    string NextEvent()
    {
        lock (_gate)
        {
            while (_events.Count == 0 && _progress == null && !_closing) Monitor.Wait(_gate);
            JsonObject? e = _events.Count > 0 ? _events.Dequeue() : _progress;
            if (e == null) return "";
            if (ReferenceEquals(e, _progress)) _progress = null;
            e.Insert(0, "seq", ++_seq); // rang d'envoi, sans trou
            return e.ToJsonString(Opt);
        }
    }

    string NextWords() { lock (_gate) { while (_words.Count == 0 && !_closing) Monitor.Wait(_gate); return _words.Count > 0 ? _words.Dequeue() : ""; } }

    static void Pump(Stream to, Encoding encoding, Func<string> next, bool single)
    {
        bool open = true;
        while (next() is { Length: > 0 } line)
        {
            if (!open) continue;
            try { to.Write(encoding.GetBytes((single ? line.ReplaceLineEndings(" ") : line) + "\n")); to.Flush(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException or NotSupportedException) { open = false; } // le lecteur est parti : la campagne continue
        }
    }
}
