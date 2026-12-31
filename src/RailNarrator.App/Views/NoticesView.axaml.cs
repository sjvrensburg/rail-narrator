using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RailNarrator.App.ViewModels;
using RailNarrator.Infrastructure;

namespace RailNarrator.App.Views;

/// <summary>The message cards over the reading area. They never take the keyboard, and give it back when one that had it goes.</summary>
public partial class NoticesView : UserControl
{
    // At the default text size; it grows with the reader's, or large text would get two words a line.
    private const double CardWidthInEms = 27;

    private NoticeBoard? _board;

    public NoticesView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach((DataContext as MainViewModel)?.Notices);
    }

    /// <summary>A card that had the keyboard closed: it goes back to the page, or Space would no longer play.</summary>
    public event Action? FocusLeft;

    private void Attach(NoticeBoard? board)
    {
        if (_board is not null) _board.Shown.CollectionChanged -= OnShownChanged;
        _board = board;
        if (board is not null) board.Shown.CollectionChanged += OnShownChanged;
        ShowIfAny();
    }

    private void OnShownChanged(object? sender, NotifyCollectionChangedEventArgs e) => ShowIfAny();

    private void ShowIfAny()
    {
        bool hadFocus = IsKeyboardFocusWithin;
        Scroller.IsVisible = _board is { Shown.Count: > 0 };
        // After layout: the newest card is the one to see, and the closed one is gone from the tree.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Scroller.ScrollToEnd();
            if (hadFocus && !IsKeyboardFocusWithin) FocusLeft?.Invoke();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Cards is null || change.Property != FontSizeProperty && change.Property != BoundsProperty) return;
        // One width for all, so that a job's card does not change size with its numbers; less where
        // there is not the room (large text, a wide sidebar).
        Cards.Width = Math.Max(0, Math.Min(FontSize * CardWidthInEms, Bounds.Width - Cards.Margin.Left - Cards.Margin.Right));
    }

    private static Notice? Of(object? sender) => (sender as Control)?.DataContext as Notice;

    private void OnCardEntered(object? sender, PointerEventArgs e) { if (Of(sender) is { } n) _board?.Hold(n); }

    private void OnCardExited(object? sender, PointerEventArgs e) { if (Of(sender) is { } n) _board?.Release(n); }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) { if (Of(sender) is { } n) _board?.Dismiss(n); }

    private void OnActionClicked(object? sender, RoutedEventArgs e) { if (Of(sender) is { } n) _board?.Act(n); }
}
