using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System.Runtime.InteropServices;
using RailNarrator.App.Composition;
using RailNarrator.App.ViewModels;
using RailNarrator.Infrastructure;
using RailNarrator.App.Views;

namespace RailNarrator.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // As RailReader2: a splash while the services are put together (the speech model, the
            // aligner and the GPU take seconds), off the UI thread so the splash is drawn, and a
            // window that says why if they cannot be. Until the main window exists, closing the
            // splash must not end the application.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // The reader's theme before the first window: a dark-mode reader got a light splash at
            // every launch. A settings file that cannot be read leaves the default; the registry
            // reads it again and says why.
            try { RequestedThemeVariant = new SettingsStore().Load().DarkMode ? ThemeVariant.Dark : ThemeVariant.Light; }
            catch (Exception) { /* the light default */ }
            var splash = new SplashWindow();
            splash.Show();
            _ = StartAsync(desktop, splash);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop, SplashWindow splash)
    {
        splash = await OfferSetupAsync(splash);
        ServiceRegistry services;
        try
        {
            services = await Task.Run(ServiceRegistry.Create);
        }
        catch (Exception ex)
        {
            var error = new StartupErrorWindow(ex);
            error.Closed += (_, _) => desktop.Shutdown(1);
            error.Show();
            splash.Close();
            return;
        }

        RequestedThemeVariant = services.CurrentSettings.DarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
        var window = new MainWindow(services) { FontSize = FontSizeFor(services.CurrentSettings.UiFontScale) };
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.Exit += (_, _) => DisposeServices(services);
        HandleTerminationSignals(window);
        window.Show();
        splash.Close();
        Views.StallProbe.Start();
    }

    /// <summary>
    /// Shows the set-up window while nothing can speak, before the engines are built: what the
    /// reader installs there is then found by <see cref="ServiceRegistry.Create"/> and used at
    /// once, where a download from the menu needs a restart. Returns the splash to go on with.
    /// </summary>
    /// <remarks>
    /// Set-up must never keep the application from starting. Whatever goes wrong here is left to
    /// the registry, which reads the same settings and folders and says why in its own window.
    /// </remarks>
    private async Task<SplashWindow> OfferSetupAsync(SplashWindow splash)
    {
        try
        {
            var (store, settings, offer) = await Task.Run(() =>
            {
                XdgPaths.EnsureCreated();
                var store = new SettingsStore();
                var settings = store.Load();
                var (library, model) = ServiceRegistry.PhononPaths(settings);
                var state = FirstRunSetup.Read(settings, library, model);
                return (store, settings, FirstRunSetup.ShouldOffer(settings, state, Environment.GetEnvironmentVariable(FirstRunSetup.SkipVariable)));
            });
            if (!offer) return splash;

            RequestedThemeVariant = settings.DarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
            var setup = new SetupWindow(new SetupViewModel(settings, atStart: true, update => store.Update(update), store.LastError),
                FontSizeFor(settings.UiFontScale));
            setup.Show();
            splash.Close();
            await setup.Completion;
            splash = new SplashWindow();
            splash.Show();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"Set-up was not offered: {ex}");
        }
        return splash;
    }

    /// <summary>
    /// Releases the object graph at exit without deadlocking the thread that is exiting.
    /// </summary>
    /// <remarks>
    /// Exit is raised on the UI thread. Blocking that thread on an async disposal whose awaits
    /// resume on the UI thread waits for itself, so File &gt; Exit left the window up and the process
    /// running forever. Disposal therefore runs on the thread pool, where there is no
    /// synchronisation context to resume on, and the wait is bounded: a speech runtime or alignment
    /// worker that will not stop must not be able to keep a closed application alive.
    /// </remarks>
    private static void DisposeServices(ServiceRegistry services)
    {
        try
        {
            Task.Run(() => services.DisposeAsync().AsTask()).Wait(ShutdownTimeout);
        }
        catch (AggregateException) { /* exiting anyway; a failed disposal must not crash the exit */ }
    }

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Text size at a scale of 1, as RailReader2.</summary>
    public const double BaseFontSize = 14;

    /// <summary>The window font size for a text-size setting, clamped to RailReader2's 0.75 to 2.</summary>
    public static double FontSizeFor(double scale) => BaseFontSize * Math.Clamp(double.IsFinite(scale) ? scale : 1, 0.75, 2.0);

    /// <summary>
    /// Applies the theme and the text size to every open window at once. Icons follow the text
    /// size (they are sized from the inherited font size), and menus and pop-ups inherit it.
    /// </summary>
    public static void ApplyAppearance(bool dark, double fontScale)
    {
        if (Current is not { } app) return;
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (Window window in desktop.Windows) window.FontSize = FontSizeFor(fontScale);
    }

    /// <summary>
    /// Turns SIGTERM, SIGINT and SIGHUP — a session logout, <c>kill</c>, Ctrl+C in a terminal —
    /// into an ordinary window close, so the reading position is saved and the speech runtime and
    /// alignment worker are stopped. Without this the runtime's default handling ended the process
    /// with neither.
    /// </summary>
    private static void HandleTerminationSignals(MainWindow window)
    {
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
        {
            SignalRegistrations.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;   // the close below ends the process once disposal is done
                Dispatcher.UIThread.Post(window.Close);
            }));
        }
    }

    // Kept alive for the life of the process: a collected registration stops handling its signal.
    private static readonly List<PosixSignalRegistration> SignalRegistrations = [];
}
