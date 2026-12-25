// Export Picture… of a layout or schematic (docs/briefs/brief-vector-picture-data.md VPD-3): the part of the drawing the editor
// shows, as SVG, PDF or PNG, in the colours Settings gives a copied picture.

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.WBond;
using SkiaSharp;

namespace CircuitRF.Ui.Clipboard;

/// <param name="Name">The file name offered, without an extension.</param>
internal sealed record PictureExport(string Name, PagePlacement Page, Action<SKCanvas> Draw, Func<PictureMetadata, PictureDataBlock> Data)
{
    public const string Header = "Export Picture…";

    /// <summary>What <paramref name="vp"/> shows of <paramref name="view"/>, on a page of its size. <paramref name="context"/> has
    /// what is drawn with it; <paramref name="wires"/> draws the bond wires, which are not part of a layout.</summary>
    public static PictureExport OfLayout(string name, LayoutView view, LayoutViewport vp, LayoutClipboard.ExportContext context,
                                         WBondLayoutOverlay? wires = null)
        => new(name, new((float)vp.Width, (float)vp.Height, 0),
               canvas => LayoutClipboard.DrawView(canvas, view, vp, context, wires),
               m => LayoutPictureData.Build(view, context.Tech, context.BaseDir, vp, includeStackup: m.Stackup,
                                            wires: wires?.PictureWires, limitBytes: m.LimitBytes));

    /// <summary>What a page of <paramref name="width"/> by <paramref name="height"/> shows of <paramref name="model"/>.</summary>
    public static PictureExport OfSchematic(string name, SchematicEditModel model, double panX, double panY, double zoom,
                                            double width, double height, SchematicRenderTheme theme, bool transparent)
    {
        var (drawn, index) = model.BuildRenderModel();
        return new(name, new((float)width, (float)height, 0),
                   canvas => SchematicRenderer.Draw(canvas, (width, height), drawn, index, panX, panY, zoom, theme,
                                                    useTransparentBackground: transparent, excludeGrid: true),
                   m => SchematicPictureData.Build(model, drawn, panX, panY, zoom, width, height, m.HiddenParameters, m.LimitBytes));
    }

    /// <summary>The file for <paramref name="extension"/>. <paramref name="omitted"/>: its data was over the limit. A PNG has none.</summary>
    public byte[] Encode(string extension, PictureMetadata? metadata, out bool omitted)
    {
        omitted = false;
        if (extension == ".png")
            return PlotDocumentWriter.BuildPngBytes(c => { c.Clear(SKColors.Transparent); Draw(c); }, Page, 2)
                   ?? throw new InvalidOperationException("The view has no size.");
        if (extension is not (".svg" or ".pdf")) throw new InvalidOperationException("Choose SVG, PDF or PNG.");

        var block = metadata is null ? null : Data(metadata);
        omitted = block?.Omitted ?? false;
        if (extension == ".pdf")
        {
            byte[] pdf = PlotDocumentWriter.BuildPdfBytes(Draw, Page);
            return block is null ? pdf : PictureDataCarrier.AddToPdf(pdf, block.Json);
        }
        string svg = PlotDocumentWriter.BuildSvgString(Draw, Page);
        return Encoding.UTF8.GetBytes(block is null ? svg : PictureDataCarrier.AddToSvg(svg, block.Json));
    }

    /// <summary>Asks for the file and writes it, saying in Messages what was written.</summary>
    public async Task SaveAsync(Window owner, IMessageSink? messages)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Picture", SuggestedFileName = Name, DefaultExtension = "svg",
            FileTypeChoices =
            [
                new FilePickerFileType("SVG Image")    { Patterns = ["*.svg"] },
                new FilePickerFileType("PDF Document") { Patterns = ["*.pdf"] },
                new FilePickerFileType("PNG Image")    { Patterns = ["*.png"] },
            ],
        });
        if (file?.Path.LocalPath is not { Length: > 0 } path) return;
        Write(path, PictureMetadata.ForFile(), messages);
    }

    internal void Write(string path, PictureMetadata? metadata, IMessageSink? messages)
    {
        try
        {
            byte[] bytes = Encode(Path.GetExtension(path).ToLowerInvariant(), metadata, out bool omitted);
            CircuitRF.Design.Cells.AtomicFile.WriteAllBytes(path, bytes);
            messages?.Success("Exported picture.", path);
            if (omitted)
                messages?.Warning($"The picture's metadata is over {metadata!.LimitBytes / 1_000_000} MB and was left out, so the drawing cannot be rebuilt from this file.");
        }
        catch (Exception ex) { messages?.Error($"Export Picture: {ex.Message}"); }
    }
}
