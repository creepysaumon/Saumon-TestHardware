// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Budget d'écriture d'une campagne, par support physique (deux partitions d'un même SSD partagent le même budget).
/// Les octets sont réservés avant d'être soumis ; une écriture d'issue inconnue n'est jamais remboursée.
/// Le premier plafond fixé pour un support vaut pour toute la campagne : un second parcours n'ouvre pas un second budget.
public sealed class WriteBudget
{
    public const long Block = 8L << 20;
    readonly object _gate = new();
    readonly Dictionary<string, long> _cap = [], _used = [];

    /// Fixe le plafond d'un support, s'il ne l'est pas déjà. Renvoie le plafond en vigueur.
    public long Cap(string disk, long cap)
    {
        lock (_gate)
        {
            if (!_cap.TryGetValue(disk, out long c)) _cap[disk] = c = Math.Max(0, cap);
            return c;
        }
    }

    /// Réserve au plus want octets (en blocs entiers) ; renvoie ce qui est accordé, 0 si le budget est épuisé ou le support sans plafond.
    public long Reserve(string disk, long want)
    {
        lock (_gate)
        {
            if (!_cap.TryGetValue(disk, out long cap) || want <= 0) return 0;
            long grant = Math.Min(want, cap - _used.GetValueOrDefault(disk)) / Block * Block;
            if (grant <= 0) return 0;
            _used[disk] = _used.GetValueOrDefault(disk) + grant;
            return grant;
        }
    }

    /// Solde une réservation. sent : octets réellement soumis d'après le bilan, ou null si l'issue est inconnue (rien n'est rendu).
    public void Settle(string disk, long granted, long? sent)
    {
        // Un bilan qui avoue plus que l'accord est compté en entier : la suite de la campagne aura d'autant moins.
        lock (_gate)
            if (sent is { } s && s >= 0) _used[disk] = Math.Max(0, _used.GetValueOrDefault(disk) - granted + s);
    }

    public long CapOf(string disk) { lock (_gate) return _cap.GetValueOrDefault(disk); }
    public long Used(string disk) { lock (_gate) return _used.GetValueOrDefault(disk); }
    public long Remaining(string disk) { lock (_gate) return _cap.TryGetValue(disk, out long c) ? c - _used.GetValueOrDefault(disk) : 0; }
}
