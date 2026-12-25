using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using CircuitRF.Design.PictureData;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>Which of a document's pictures to rebuild. A document names its pictures image1, image2, …, so each row also says what is in it.</summary>
public partial class PictureChooserDialog : Window
{
    private sealed record Row(PictureWithData Picture)
    {
        public string Name => Picture.Name;
        public string Summary => Picture.Summary;
    }

    public PictureChooserDialog() => InitializeComponent();

    public PictureChooserDialog(IReadOnlyList<PictureWithData> pictures) : this()
    {
        ChoiceList.ItemsSource = pictures.Select(p => new Row(p)).ToList();
        ChoiceList.SelectedIndex = 0;
        CancelButton.Click += (_, _) => Close(null);
        OkButton.Click += (_, _) => Close((ChoiceList.SelectedItem as Row)?.Picture);
        ChoiceList.DoubleTapped += (_, _) => { if (ChoiceList.SelectedItem is Row r) Close(r.Picture); };
    }

    public static Task<PictureWithData?> ShowAsync(Window owner, IReadOnlyList<PictureWithData> pictures)
        => new PictureChooserDialog(pictures).ShowDialog<PictureWithData?>(owner);
}
