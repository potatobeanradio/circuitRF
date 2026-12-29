// render <x>.clay --drawing <sheet>: a package's assembly sheets or a board's, in place of the picture of its layers. The sheets are drawn by
// CircuitRF.Render; what is here is which of them a layout has, and reading the schematic beside it.
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drawings;
using CircuitRF.Render;
using SkiaSharp;

namespace CircuitRF.Cli;

internal static class RenderSheet
{
    /// <summary>The sheet's drawing, or a sentence saying why there is none.</summary>
    internal static (Action<SKCanvas>? Draw, string? Refusal) Of(string sheet, LayoutView view, string clayPath, Technology? tech, SheetUnit? unit, float w, float h, IReadOnlyList<(string Ref, string Label)>? planes = null)
    {
        var schematic = SchematicBeside(clayPath);
        if (BoardDrawing.Sheets.Contains(sheet))
        {
            var (board, why) = BoardPlan.Of(view, clayPath, tech, schematic is null ? null : CircuitSource.LoadSchematic(schematic).Model, unit);
            if (board is not null && planes is { Count: > 0 })
            {
                if (planes.FirstOrDefault(p => board.PlaneOf(p.Ref) is null).Ref is { } none) return (null, $"the board has no line '{none}' to put a plane on.");
                board = board with { Planes = planes };
            }
            return board is null ? (null, why) : (c => BoardDrawing.Draw(c, board, sheet, w, h), null);
        }
        if (!AssemblyDrawing.Sheets.Contains(sheet))
            return (null, $"there is no sheet '{sheet}'; a package has {string.Join(", ", AssemblyDrawing.Sheets)}, and a board has {string.Join(", ", BoardDrawing.Sheets)}.");
        var (plan, refusal) = AssemblyPlan.Of(view, clayPath, tech, What(schematic), unit);
        return plan is null ? (null, refusal) : (c => AssemblyDrawing.Draw(c, plan, sheet, w, h), null);
    }

    // the parts' values are read where they can be; a schematic that does not elaborate costs the drawing only its words
    private static Func<string, string?>? What(string? schematic)
    {
        if (schematic is null) return null;
        try
        {
            if (CircuitSource.Read(schematic, DocumentKind.Schematic, _ => { }) is not { } read) return null;
            using var netlist = new Elaborator(read.Lib) { BaseDirectory = CircuitSource.ReferenceBaseOf(schematic) }.Elaborate(read.Tb);
            var said = AssemblyPlan.WhatOf(read.Lib, read.Tb, netlist);
            return said.GetValueOrDefault;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"[circuitRF] the parts' values are left out: {ex.Message}");
            return null;
        }
    }

    // <cell>/layout/<cell>.clay and <cell>/schematic/<cell>.csch
    private static string? SchematicBeside(string clayPath)
    {
        string full = Path.GetFullPath(clayPath), cell = Path.GetDirectoryName(Path.GetDirectoryName(full)) ?? "";
        string at = Path.Combine(cell, "schematic", Path.GetFileNameWithoutExtension(full) + ".csch");
        return File.Exists(at) ? at : null;
    }
}
