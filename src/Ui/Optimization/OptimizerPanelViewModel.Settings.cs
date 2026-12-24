// ================================================================
//  OptimizerPanelViewModel.Settings.cs  —  the settings changed most
//  often, on the panel itself: Max iterations, how EM is used, and the
//  most EM solves. Each is an edit of the schematic's optimize line,
//  one undo step, made as the box is left. The rest are behind ⚙.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CircuitRF.Core.Design;

namespace CircuitRF.Ui.Optimization;

/// <summary>One way to use EM. <paramref name="Name"/> is the word the file and the <c>.cnl</c> use.</summary>
public sealed record EmModeChoice(OptimizerEmMode? Mode, string Name, string Summary)
{
    public static IReadOnlyList<EmModeChoice> All { get; } =
    [
        new(null,                    "Auto",    "Uses Correct when a goal runs by EM, else Off"),
        new(OptimizerEmMode.Direct,  "Direct",  "Parts set to EM are solved at every step"),
        new(OptimizerEmMode.Correct, "Correct", "Circuit models search, a few EM solves correct them"),
        new(OptimizerEmMode.Off,     "Off",     "Every part on its circuit model"),
    ];

    public override string ToString() => Name;
}

public sealed partial class OptimizerPanelViewModel
{
    public string MaxIterationsText
    {
        get => Settings?.MaxIterations?.ToString(CultureInfo.InvariantCulture) ?? "";
        set => EditNumber(value, s => s.MaxIterations, (s, n) => s.MaxIterations = n, "Set the optimizer's max iterations");
    }

    public IReadOnlyList<EmModeChoice> EmModes => EmModeChoice.All;

    public EmModeChoice? EmMode
    {
        get => EmModeChoice.All.First(c => c.Mode == Settings?.Em);
        set
        {
            if (value is null || value.Mode == Settings?.Em) return;
            // Direct with an algorithm that needs many evaluations is a run that is refused: Auto is one that is not.
            var alg = OptimizerAlgorithms.Find(Settings?.Algorithm ?? OptimizerAlgorithms.Auto);
            bool auto = value.Mode == OptimizerEmMode.Direct && !ForDirect(alg?.Id);
            EditPanelSetting(s =>
            {
                s.Em = value.Mode;
                if (auto) s.Algorithm = OptimizerAlgorithms.Auto;
            }, $"Optimize with EM: {value.Name}");
            if (auto) StatusText = $"Algorithm set to Auto: {alg?.Label} needs too many EM solves";
        }
    }

    public string EmBudgetText
    {
        get => Settings?.EmBudget?.ToString(CultureInfo.InvariantCulture) ?? "";
        set => EditNumber(value, s => s.EmBudget, (s, n) => s.EmBudget = n, "Set the most EM solves");
    }

    public bool UsesEmBudget => Settings?.Em != OptimizerEmMode.Off;

    /// <summary>Whether <paramref name="algorithm"/> runs with every evaluation an EM solve.</summary>
    private static bool ForDirect(string? algorithm)
        => algorithm is null or OptimizerAlgorithms.Auto || OptimizerAlgorithms.ForEmDirect.Contains(algorithm);

    /// <summary>An empty box is the default; one that holds no whole number keeps what was set.</summary>
    private void EditNumber(string? text, Func<OptimizerSettings, int?> get, Action<OptimizerSettings, int?> set, string description)
    {
        text = text?.Trim() ?? "";
        int? n = OptimizerSettingsViewModel.Int(text);
        if (text.Length > 0 && n is null || n == (Settings is { } now ? get(now) : null)) { NotifyPanelSettings(); return; }
        EditPanelSetting(s => set(s, n), description);
    }

    private void EditPanelSetting(Action<OptimizerSettings> change, string description)
    {
        var s = Settings?.Clone() ?? new OptimizerSettings();
        change(s);
        EditSettings(s, description);
        NotifyPanelSettings();
    }

    private void NotifyPanelSettings()
    {
        OnPropertyChanged(nameof(MaxIterationsText));
        OnPropertyChanged(nameof(EmMode));
        OnPropertyChanged(nameof(EmBudgetText));
        OnPropertyChanged(nameof(UsesEmBudget));
    }
}
