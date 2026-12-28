// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core.Updates;

namespace Saumon.Core;

/// Une seule campagne à la fois pour un même historique : fenêtre, ligne de commande et toutes les sessions de Windows.
/// La place disparaît avec le programme qui la tient, même après un plantage : une trace sans place prise est donc bien une coupure.
public static class CampaignPlace
{
    public const string Taken = "un autre programme utilise le même historique : une autre fenêtre, une autre session de Windows ou la ligne de commande";

    /// Null : place prise, ou impossible à garantir. Un simple regard d'un autre programme peut la faire paraître prise un instant : on réessaie.
    public static IDisposable? Enter()
    {
        try { Directory.CreateDirectory(Store.Dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var gate = UpdateGate.For(Store.Dir);
        for (int i = 0; i < 5; i++)
        {
            if (gate.EnterCampaign() is { } place) return place;
            Thread.Sleep(60);
        }
        return null;
    }

    /// Sans rien créer : un dossier absent n'a pas de campagne.
    public static bool Busy
    {
        get
        {
            if (!Directory.Exists(Store.Dir)) return false;
            var gate = UpdateGate.For(Store.Dir);
            // Deux regards : le premier peut tomber sur un autre regard.
            return gate.CampaignActive && Again(gate);
        }
    }

    static bool Again(UpdateGate gate) { Thread.Sleep(30); return gate.CampaignActive; }

    /// Fenêtre ouverte dans cette session de Windows, quelle que soit sa version.
    public static bool OldWindow
    {
        get
        {
            try { if (!Mutex.TryOpenExisting("Saumon-TestHardware-UI", out var m)) return false; m.Dispose(); return true; }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return true; }
        }
    }
}
