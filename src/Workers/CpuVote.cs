// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Workers;

/// Arbitrage d'une référence du processeur contestée : les deux premiers calculs ont donné deux valeurs différentes.
/// Les deux comptent, et au plus cinq calculs de plus sont faits. Une valeur est retenue dès qu'elle a obtenu 4 voix sur les 7 possibles,
/// même si une autre paraît majoritaire avant ; l'arbitrage s'arrête dès qu'aucune valeur ne peut plus atteindre 4 voix.
/// Le résultat de la carte ne vote jamais. Une majorité mesure la répétabilité du processeur : elle ne prouve ni l'exactitude du calcul, ni une panne précise.
public static class CpuVote
{
    public const int Initial = 2, Extra = 5, Max = Initial + Extra, Needed = 4;

    public enum Decision { Agreed, Majority, Impossible, Stopped }

    /// Value : valeur retenue, valable seulement si Decided. Score : voix de la valeur la mieux placée. Evaluations : calculs faits, les deux premiers compris.
    public readonly record struct Outcome<T>(Decision Decision, T Value, int Score, int Evaluations) where T : struct
    {
        public bool Decided => Decision is Decision.Agreed or Decision.Majority;
    }

    /// again refait le calcul ; halted est consulté avant chaque nouveau calcul, pour qu'un arrêt reste un arrêt.
    public static Outcome<T> Decide<T>(T first, T second, Func<T> again, Func<bool> halted) where T : unmanaged, IEquatable<T>
    {
        if (first.Equals(second)) return new(Decision.Agreed, first, Initial, Initial);
        Span<T> values = stackalloc T[Max];
        Span<int> votes = stackalloc int[Max];
        values[0] = first; values[1] = second; votes[0] = votes[1] = 1;
        int kinds = 2, best = 0, n = Initial;
        while (votes[best] + (Max - n) >= Needed)
        {
            if (halted()) return new(Decision.Stopped, values[best], votes[best], n);
            T v = again();
            n++;
            int k = 0;
            while (k < kinds && !values[k].Equals(v)) k++;
            if (k == kinds) { values[k] = v; votes[k] = 0; kinds++; }
            if (++votes[k] > votes[best]) best = k;
            if (votes[best] >= Needed) return new(Decision.Majority, values[best], votes[best], n);
        }
        return new(Decision.Impossible, values[best], votes[best], n);
    }
}
