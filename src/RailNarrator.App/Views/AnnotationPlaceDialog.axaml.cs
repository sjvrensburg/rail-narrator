using Avalonia.Controls;
using Avalonia.Interactivity;
using RailNarrator.Pdf.Annotations;

namespace RailNarrator.App.Views;

/// <summary>
/// Asks once for each document whether its annotations go into the PDF (ADR-0024). Closed without an
/// answer (Escape), it returns null: the PDF is left alone and the question comes again next time.
/// </summary>
public partial class AnnotationPlaceDialog : Window
{
    /// <summary>For the XAML previewer only.</summary>
    public AnnotationPlaceDialog() : this("document.pdf") { }

    public AnnotationPlaceDialog(string fileName)
    {
        InitializeComponent();
        Question.Text = $"Write your highlights and notes into {fileName}?";
        DialogKeyboard.EnableEscEnterClose<AnnotationPlace?>(this, null, null);
        // No button has the focus: Space plays and pauses in the window behind, and pressed as this opens
        // it must not be taken for permission to change the file.
    }

    private void OnInPdf(object? sender, RoutedEventArgs e) => Close((AnnotationPlace?)AnnotationPlace.InPdf);

    private void OnBeside(object? sender, RoutedEventArgs e) => Close((AnnotationPlace?)AnnotationPlace.Beside);
}
