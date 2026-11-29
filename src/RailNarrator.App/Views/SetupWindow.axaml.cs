using Avalonia.Controls;
using Avalonia.Interactivity;
using RailNarrator.App.ViewModels;

namespace RailNarrator.App.Views;

/// <summary>
/// The set-up window (<see cref="SetupViewModel"/>). <see cref="Completion"/> ends when the reader
/// finishes, skips or closes it, with whether anything was installed or changed.
/// </summary>
public partial class SetupWindow : Window
{
    private readonly TaskCompletionSource<bool> _completion = new();

    /// <summary>For the XAML previewer only.</summary>
    public SetupWindow() => InitializeComponent();

    /// <param name="fontSize">The window's text size (the reader's setting); the window grows with it.</param>
    public SetupWindow(SetupViewModel viewModel, double fontSize)
    {
        InitializeComponent();
        DataContext = viewModel;
        FontSize = fontSize;
        // Larger text needs a larger window, or the last choices of a step are below the fold;
        // never larger than the screen, where the steps scroll instead.
        double scale = Math.Max(1, fontSize / App.BaseFontSize);
        var area = Screens.Primary is { } screen ? screen.WorkingArea.Size.ToSize(screen.Scaling) : (Avalonia.Size?)null;
        Width = Math.Min(Width * scale, area is { } a ? a.Width * 0.95 : double.PositiveInfinity);
        Height = Math.Min(Height * scale, area is { } b ? b.Height * 0.92 : double.PositiveInfinity);
        viewModel.Done += changed =>
        {
            _completion.TrySetResult(changed);
            Close();
        };
        // Closed by its own button: as Skip. A download under way is stopped; what arrived whole is kept.
        Closing += (_, _) => viewModel.CancelDownload.Execute(null);
        Closed += (_, _) => _completion.TrySetResult(false);
    }

    /// <summary>True when something was installed or an engine setting changed.</summary>
    public Task<bool> Completion => _completion.Task;

    private void OnLinkClicked(object? sender, RoutedEventArgs e) => DocumentationLink.Open(sender);
}
