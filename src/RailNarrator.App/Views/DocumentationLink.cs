using Avalonia.Controls;

namespace RailNarrator.App.Views;

/// <summary>
/// A link to a page of the documentation: a button whose <c>Tag</c> is the address, opened in the
/// reader's browser. An installed copy carries no docs folder, so the pages are read where the
/// project keeps them (<see cref="RailNarrator.Infrastructure.ProjectLinks"/>).
/// </summary>
internal static class DocumentationLink
{
    public static async void Open(object? sender)
    {
        if (sender is not Button { Tag: string address } button
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || TopLevel.GetTopLevel(button) is not { } window) return;
        try { await window.Launcher.LaunchUriAsync(uri); }
        catch (Exception) { /* no browser to hand it to: the address is the button's tooltip */ }
    }
}
