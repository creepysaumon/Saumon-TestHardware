// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

static partial class BoardSelfTest
{
    /// Fins de processus, en temps simulé : à quel moment, avec quel code, avec ou sans bilan.
    static void Exits(Action<string, bool> C)
    {
        const int av = unchecked((int)0xC0000005);
        // La phase « processeur et mémoire » dure 20 s dans le parcours de 2 min ; la carte graphique et le SSD aussi.
        foreach (string kind in new[] { "cpu", "ram", "gpu", "disk" })
            foreach (double left in new[] { 5, 1.1, 0.9, 0.1 })
            {
                double at = kind == "disk" ? 1 + 10 + 20 + 20 + 20 - left : 20 - left; // le processus du SSD est lancé une seconde de préparation avant les phases
                var r = Run(120, k => k == kind ? new Script(ExitAt: at) : new Script());
                C($"régression : {kind} disparu {left} s avant la fin de sa phase, après un travail valide : jamais au vert, code gardé", r.Sum is { Complete: false, Anomaly: true, Orphans: 0 } && r.Sum.Verdict != BoardSummary.Best
                    && r.Sum.Exits.Any(e => e.Kind == BoardCampaign.Crashed && e.Code == av) && r.Sum.Verdict.Contains("ne prouve aucune panne de composant") && r.Sum.Phases.Any(p => p.Detail.Contains("C0000005")));
            }
        var dying = Run(120, k => k == "gpu" ? new Script(Code: av) : new Script());
        C("régression : carte graphique qui plante pendant son arrêt demandé : jamais au vert", dying.Sum is { Complete: false, Anomaly: true } && dying.Sum.Exits.Any(e => e.Kind == BoardCampaign.Crashed && e.Why.Contains("pendant son arrêt")));
        foreach (int code in new[] { 0, 2, 3 })
        {
            var tidy = Run(120, k => k is "cpu" or "gpu" ? new Script(Code: code, Errors: code == 2 ? [(1, Err(g: new GpuFault { Origin = CpuFault.Injection }))] : null) : new Script());
            C($"arrêt demandé puis code {code} : normal, même si le profil du processus restait inachevé", tidy.Sum is { Complete: true, Exits.Count: 0 });
        }
        var early = Run(120, k => k == "gpu" ? new Script(ExitAt: 19.9, Code: 0) : new Script());
        C("fin spontanée avec le code 0 juste avant la fin de la phase : pas au vert, pas un plantage non plus", !early.Sum.Complete && early.Sum.Exits.Any(e => e.Kind == BoardCampaign.Early) && early.Sum.Exits.All(e => e.Kind != BoardCampaign.Crashed));
        var mute = Run(120, k => k == "ram" ? new Script(Mute: true) : new Script());
        C("arrêt demandé, mais bilan jamais envoyé : couverture partielle, sans anomalie", mute.Sum is { Complete: false, Anomaly: false, Verdict: BoardSummary.Partial } && mute.Sum.Phases.Single(p => p.Key == "cpu").State == "terminée avec réserve");
        var cut = Run(120, k => k == "gpu" ? new Script(Broken: "IOException") : new Script());
        C("messages coupés : couverture partielle", !cut.Sum.Complete && cut.Sum.Phases.Any(p => p.Detail.Contains("illisibles")));
        var lost = Run(120, k => k == "cpu" ? new Script(Code: 2) : new Script());
        C("code 2 sans aucun détail reçu : couverture partielle", !lost.Sum.Complete && lost.Sum.Phases.Any(p => p.Detail.Contains("détail n'est pas arrivé")));
        var forced = Run(120, k => k == "gpu" ? new Script(IgnoresStop: true, KillLag: 1) : new Script());
        C("processus sourd à la demande d'arrêt : arrêté de force, dit comme tel, ni au vert ni pris pour un plantage", forced.Sum is { Complete: false, Anomaly: false, Orphans: 0 } && forced.Sum.Exits.All(e => e.Kind == BoardCampaign.Forced));
        var refused = Run(120, k => k == "ram" ? new Script(ExitAt: 1, Refusal: "Pas assez de mémoire libre") : new Script());
        C("refus motivé : classé comme refus", refused.Sum.Exits.All(e => e is { Kind: BoardCampaign.Refused, Code: 3 }) && refused.Sum.Exits.Count > 0);
        var after = Run(120, k => k == "ram" ? new Script(ExitAt: 1, Refusal: "Pas assez de mémoire libre", Code: av) : new Script());
        C("refus suivi d'un plantage : c'est le plantage qui compte", after.Sum.Exits.Any(e => e.Kind == BoardCampaign.Crashed));
        var first = Run(120, k => k == "gpu" ? new Script(Errors: [(19, Err(g: new GpuFault { Count = 1 }))], ExitAt: 19.2) : new Script());
        C("vrai écart puis plantage : le premier écart est gardé et reste une anomalie de calcul", first.Camp.Errors.Count == 1 && first.Sum.Halt.Contains("carte graphique") && !first.Sum.Verdict.Contains("ne prouve aucune panne"));
        var disk = Run(120, k => k == "disk" ? new Script(Code: av) : new Script());
        C("SSD qui plante pendant l'arrêt final : le meilleur constat n'est pas donné", disk.Sum is { Complete: false, Anomaly: true } && disk.Sum.Limits.Any(l => l.Contains("C0000005")));
        var stopped = Run(120, k => k == "gpu" ? new Script(Code: 3) : new Script(), stopAt: now => now >= 40);
        C("arrêt par l'utilisateur : fins normales, aucune anomalie", stopped.Sum is { Stopped: true, Anomaly: false, Exits.Count: 0 });

        var res = new TestResult { Id = "board", Key = "platform", Title = "Carte mère", Start = DateTime.Now.AddMinutes(-3), Board = dying.Sum };
        TestRunner.BoardConclude(res, dying.Camp.Errors, null, new EventHistory(), DateTime.Now);
        C("plantage d'un processus du parcours : aucun composant accusé, campagne arrêtée ensuite", res.Status == TestStatus.Skipped && res.Errors.Count == 0 && TestRunner.SafetyStop(res, [new("ram", "ram", "Mémoire", "", 60, [("ram", "")])])?.Contains("brutalement") == true
            && Diagnosis.Build(new SystemInfo(), new(), [res], null, DateTime.Now).Components.All(c => c.Verdict is Verdict.Untested));
        var back = Store.Decode(Store.Encode([res]))[0].Board!;
        C("fins de processus enregistrées et relues ; ancien bilan sans ce champ toujours lisible", back.Exits.Count == dying.Sum.Exits.Count && Store.Decode("""[{"Id":"board","Key":"platform","Board":{"Verdict":"x"}}]""")[0].Board!.Exits.Count == 0);
    }
}
