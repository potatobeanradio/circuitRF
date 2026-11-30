// brief-em3d-143 R-em3d143-5 — what one card of FrequencyPlanEditor binds. A frequency segment (FrequencySpecViewModel) and a
// 3D view's variable segment (VariableSegmentViewModel) are both one of these, so the plan has ONE editor, not a copy of it for
// each quantity. Only the unit list and the single-value wording differ between them.

using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ViewModels;

/// <summary>One segment card of a sweep plan: a single value, or a range by step or by point count, linear or logarithmic.</summary>
public interface ISweepSegmentRow : INotifyPropertyChanged
{
    string StartCoeff { get; set; }
    string StartUnit { get; set; }
    string StopCoeff { get; set; }
    string StopUnit { get; set; }
    string StepCoeff { get; set; }
    string StepUnit { get; set; }
    string NumPointsExpr { get; set; }

    string StartPreview { get; }
    string StopPreview { get; }
    string StepPreview { get; }

    bool IsSinglePoint { get; }
    bool IsStepMode { get; }
    bool IsPointsMode { get; }
    bool IsSweep { get; }
    bool IsLinear { get; }
    bool IsLog { get; }
    bool CanRemoveSelf { get; }

    IRelayCommand SetModeStepCommand { get; }
    IRelayCommand SetModePointsCommand { get; }
    IRelayCommand SetModeSingleCommand { get; }
    IRelayCommand SetKindLinearCommand { get; }
    IRelayCommand SetKindLogCommand { get; }
    IRelayCommand RemoveCommand { get; }

    /// <summary>The units the card's three unit pickers offer.</summary>
    IReadOnlyList<string> UnitChoices { get; }

    /// <summary>The Start column's heading when the card is a single value (<c>Frequency</c>, <c>Value</c>).</summary>
    string SingleLabel { get; }

    /// <summary>The Single button's tooltip.</summary>
    string SingleTip { get; }
}
