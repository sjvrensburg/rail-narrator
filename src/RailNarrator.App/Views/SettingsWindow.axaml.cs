using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RailNarrator.App.ViewModels;

namespace RailNarrator.App.Views;

public partial class SettingsWindow : Window
{
    /// <summary>For the XAML previewer only.</summary>
    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(SettingsViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        // Every change is saved as it is made, so Escape only closes. Not Enter: there are text boxes.
        DialogKeyboard.EnableEscEnterClose<object?>(this, null, null);
    }

    /// <summary>Shows the page with this name in the list on the left; an unknown or null name changes nothing.</summary>
    public void ShowPage(string? page)
    {
        if (page is null) return;
        foreach (var item in Pages.Items)
            if (item is TabItem tab && tab.Header as string == page) { Pages.SelectedItem = tab; return; }
    }

    private void OnLinkClicked(object? sender, RoutedEventArgs e) => DocumentationLink.Open(sender);

    /// <summary>Chooses a voice file to add (Speech ▸ Voices you added to Phonon).</summary>
    private async void OnChooseVoiceFile(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        try
        {
            var files = await viewModel.InPicker(StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a voice made in Gradium Studio",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Phonon voices") { Patterns = ["*.safetensors"] },
                    new FilePickerFileType("All files") { Patterns = ["*"] },
                ],
            }));
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) viewModel.BeginAddVoice(path);
        }
        catch (Exception ex)
        {
            viewModel.BeginAddVoiceFailed($"The file could not be chosen: {ex.Message}");
        }
    }
}
