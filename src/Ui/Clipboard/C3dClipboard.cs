using Avalonia.Input.Platform;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.Design.ThreeD;

namespace CircuitRF.Ui.Clipboard;

/// <summary>
/// brief-em3d-95 — the system clipboard for a 3D copy: the <c>C3dFragment</c> JSON as text, so it pastes between two
/// windows, two workspaces and two running instances. Nothing rides alongside as a picture (a picture of a 3D view is the
/// pane's own Copy). Clipboard traffic ONLY — what a copy carries and what a paste means are <c>C3dFragment</c>'s, in
/// src/Design, which this file never duplicates (the <see cref="LayoutClipboard"/> / <c>LayoutFragment</c> split).
/// </summary>
public static class C3dClipboard
{
    public static async Task WriteAsync(IClipboard? clipboard, string text)
    {
        if (clipboard is null) return;
        try { await clipboard.SetTextAsync(text); }
        catch { /* a clipboard the platform refuses leaves the copy in the view model, where this window can still paste it */ }
    }

    /// <summary>The clipboard's text, or null when it holds none (or cannot be read).</summary>
    /// <summary>The clipboard's 3D copy. A picture that has 3D objects in its data (Copy as Vector, from any program that kept them) reads
    /// as the copy of them, for a view whose technology is <paramref name="tech"/>, with what there is to say about it.</summary>
    public static async Task<(string? Text, IReadOnlyList<string> Notes)> ReadAsync(IClipboard? clipboard, Technology? tech)
    {
        string? text = await ClipboardRead.TextAsync(clipboard);
        if (clipboard is null || C3dFragment.TryDeserialize(text, out _)) return (text, []);
        if (await PictureDrawingClipboard.ReadAsync(clipboard) is not { } drawing) return (text, []);
        if (!drawing.IsThreeD) return (text, [$"The copied picture is of a {drawing.Kind}: paste it into one."]);
        return await Task.Run(() =>
        {
            var (fragment, notes, warnings) = PictureThreeDImport.ToFragment(drawing, tech);
            return (C3dFragment.Serialize(fragment), (IReadOnlyList<string>)[.. notes, .. warnings]);
        });
    }
}
