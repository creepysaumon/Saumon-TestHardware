// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Workers;

namespace Saumon;

public static class Program
{
    /// Un seul exécutable : interface par défaut, ou processus de test isolé avec « --worker ».
    /// Isoler chaque test permet de survivre à un plantage (accès invalide, instruction illégale)
    /// provoqué par un matériel défectueux, et de savoir ce qui tournait à ce moment.
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--worker") return WorkerHost.Run(args[1], args[2..]);
        if (args.Length >= 1 && args[0] == "--selftest") return SelfTest.Run(args.Length > 1 ? args[1] : "");
        if (args.Length >= 2 && args[0] == "--report") return SelfTest.WriteReport(args[1]);
        if (args.Length >= 2 && args[0] == "--demo") return DemoReports.Write(args[1]);

        using var mutex = new Mutex(true, "Saumon-TestHardware-UI", out bool first);
        if (!first && !args.Contains("--restart")) return 0;
        var app = new App();
        app.InitializeComponent();
        return app.Run(new MainWindow());
    }
}
