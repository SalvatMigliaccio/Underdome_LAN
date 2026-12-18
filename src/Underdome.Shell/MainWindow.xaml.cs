using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Underdome.Contracts.Shell;
using Underdome.Shell.Bridge;
using Underdome.Shell.Configuration;
using Underdome.Shell.Foreground;
using Underdome.Shell.Hosting;
using Underdome.Shell.Interop;
using Underdome.Shell.Pipes;

namespace Underdome.Shell;

/// <summary>
/// Finestra della shell (piano 042, par. 5.2-5.7): ospita <c>web/client-ui</c> in WebView2, collega il ponte alla pipe
/// dell'agente, legge la finestra in primo piano e si sospende quando c'è un gioco davanti. Non resta mai sopra le altre
/// finestre e non intercetta tasti: Alt+F4 annulla solo l'evento <c>Closing</c> della propria finestra (AG-11, AG-13).
/// </summary>
// Req: AG-06, AG-08, AG-11, AG-13, SC-11, SC-12, FE-04
public sealed partial class MainWindow : Window, IFrontendPort, IDisposable
{
    private readonly ShellOptions _options;
    private readonly bool _isDevelopment;
    private readonly ILogger _logger;
    private readonly NavigationPolicy _policy;
    private readonly ShellWebViewSettings _settings;
    private readonly AgentPipeClient _agent;
    private readonly WebBridge _bridge;
    private readonly ForegroundWatcher _foreground;
    private readonly DispatcherTimer _foregroundTimer;
    /// <summary>Messaggi per il frontend tenuti da parte mentre WebView2 è sospeso (al massimo <see cref="MaxPendingWhileSuspended"/>).</summary>
    private const int MaxPendingWhileSuspended = 256;

    private readonly LinkedList<ShellMessage> _pendingWhileSuspended = new();
    private CoreWebView2? _core;
    private bool _pageReady;
    private bool _renderReloaded;
    private bool _suspended;

    internal MainWindow(ShellOptions options, bool isDevelopment, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggers);
        InitializeComponent();

        // Testi da Properties/Resources.resx (NF-10).
        Title = Properties.Resources.AppTitle;
        StatusText.Text = Properties.Resources.StatusLoading;

        _options = options;
        _isDevelopment = isDevelopment;
        _logger = loggers.CreateLogger("Underdome.Shell");
        _policy = new NavigationPolicy(options, isDevelopment);
        if (!string.IsNullOrWhiteSpace(options.DevServerUrl) && _policy.DevServer is null)
        {
            ShellLog.DevServerIgnored(_logger);
        }

        _settings = ShellWebViewSettings.For(isDevelopment);

        var windows = new NativeWindowSystem();
        var shellPid = Environment.ProcessId;
        var closer = new WindowCloser(windows, shellPid, NativeProcesses.TryGetSessionId(shellPid));
        var verifier = new PipeServerVerifier(new NativePipeServerIdentity(), options.ExpandedAgentExecutablePath, isDevelopment);
        _agent = new AgentPipeClient(
            options.Pipe.Name,
            TimeSpan.FromMilliseconds(options.Pipe.ReconnectMilliseconds),
            new NativePipeServerIdentity(),
            verifier,
            ShellVersion(),
            _logger);
        _bridge = new WebBridge(_agent, this, _policy, closer, options.MediaBaseUrl, _logger);
        _bridge.ForegroundChanged += (_, message) => Dispatcher.BeginInvoke(() => OnForegroundChanged(message));
        _agent.MessageReceived += (_, message) => _ = _bridge.OnAgentMessageAsync(message);
        _agent.ConnectionChanged += (_, connected) => Dispatcher.BeginInvoke(() => OnAgentConnectionChanged(connected));

        _foreground = new ForegroundWatcher(windows, message => _agent.SendAsync(message, CancellationToken.None));
        _foregroundTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(options.Foreground.PollMilliseconds),
        };
        _foregroundTimer.Tick += async (_, _) => await _foreground.PollAsync().ConfigureAwait(true);

        Loaded += OnLoaded;
        Activated += (_, _) => ResumeWebView();
    }

    /// <summary>Vero solo quando la chiusura è voluta (fine della sessione di Windows, uscita per errore).</summary>
    internal bool AllowClose { get; set; }

    /// <summary>
    /// Inoltro al frontend sul thread della finestra. Con WebView2 sospeso i messaggi si tengono da parte e si consegnano
    /// alla ripresa, così un <c>sessionTick</c> al secondo non risveglia il browser durante il gioco (FE-04, NF-03): dei
    /// tick si tiene solo l'ultimo.
    /// </summary>
    void IFrontendPort.Post(ShellMessage message) => Dispatcher.BeginInvoke(() =>
    {
        if (_suspended)
        {
            if (message is SessionTickNotification)
            {
                for (var node = _pendingWhileSuspended.First; node is not null; node = node.Next)
                {
                    if (node.Value is SessionTickNotification)
                    {
                        _pendingWhileSuspended.Remove(node);
                        break;
                    }
                }
            }

            _pendingWhileSuspended.AddLast(message);
            if (_pendingWhileSuspended.Count > MaxPendingWhileSuspended)
            {
                _pendingWhileSuspended.RemoveFirst();
            }

            return;
        }

        PostNow(message);
    });

    /// <summary>Alt+F4 o chiusura dalla barra: annullate, salvo fine della sessione di Windows o uscita voluta (AG-08).</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!AllowClose)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Dispose();
        base.OnClosed(e);
    }

    /// <summary>Ferma la lettura del primo piano e chiude la pipe con l'agente.</summary>
    public void Dispose()
    {
        _foregroundTimer.Stop();
        _ = _agent.DisposeAsync().AsTask();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _agent.Start();
        _foregroundTimer.Start();
        try
        {
            var environment = await WebViewConfigurator.CreateEnvironmentAsync(_options, _settings, _logger).ConfigureAwait(true);
            await WebView.EnsureCoreWebView2Async(environment).ConfigureAwait(true);
            // Piano 051, par. 5.4: nessun file trascinato dall'esterno (proprieta' del controllo WPF, applicata al controller).
            WebView.AllowExternalDrop = _settings.AllowExternalDrop;
            _core = WebView.CoreWebView2;
            WebViewConfigurator.Configure(_core, _options, _settings, _policy);
            _core.NavigationStarting += (_, args) =>
            {
                if (args.Cancel && Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
                {
                    ShellLog.NavigationBlocked(_logger, uri.Scheme, uri.Host);
                }
            };
            _core.NavigationCompleted += OnNavigationCompleted;
            _core.WebMessageReceived += (_, args) => _ = _bridge.OnWebMessageAsync(args.Source, args.WebMessageAsJson);
            _core.ProcessFailed += OnProcessFailed;
            _core.Navigate(_policy.StartPage(_options));
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or IOException)
        {
            ShellLog.WebViewUnavailable(_logger, ex);
            ShowUnavailable();
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            _pageReady = false;
            ShellLog.NavigationFailed(_logger, e.WebErrorStatus.ToString());
            ShowUnavailable();
            return;
        }

        _pageReady = true;
        StatusText.Visibility = Visibility.Collapsed;
        WebView.Visibility = Visibility.Visible;
        _bridge.SendShellInfo();
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                // La shell esce e l'agente la riavvia (piano 040, AG-08).
                ShellLog.BrowserProcessFailed(_logger, e.ProcessFailedKind.ToString());
                ExitWithCode(1);
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited when !_renderReloaded:
                _renderReloaded = true;
                ShellLog.RenderProcessReload(_logger);
                _pageReady = false;
                _core?.Reload();
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                ShellLog.BrowserProcessFailed(_logger, e.ProcessFailedKind.ToString());
                ExitWithCode(1);
                break;
            default:
                break;
        }
    }

    private void OnAgentConnectionChanged(bool connected)
    {
        if (!connected)
        {
            return;
        }

        // Nuova connessione: il primo piano si rimanda e si chiede una fotografia per conto del frontend (par. 5.4).
        _foreground.Reset();
        _ = _bridge.OnAgentConnectedAsync();
    }

    /// <summary>Gioco in primo piano e shell dietro: WebView2 nascosto e sospeso (FE-04, NF-03).</summary>
    private async void OnForegroundChanged(ForegroundChanged message)
    {
        if (message.ShellInForeground || !message.GameInForeground || _suspended || _core is not { } core || !_pageReady)
        {
            return;
        }

        _suspended = true;
        WebView.Visibility = Visibility.Collapsed;
        try
        {
            await core.TrySuspendAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            ShellLog.SuspendFailed(_logger, ex);
        }
    }

    private void ResumeWebView()
    {
        if (!_suspended)
        {
            return;
        }

        _suspended = false;
        WebView.Visibility = Visibility.Visible;
        try
        {
            _core?.Resume();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            ShellLog.SuspendFailed(_logger, ex);
        }

        while (_pendingWhileSuspended.First is { } first)
        {
            _pendingWhileSuspended.RemoveFirst();
            PostNow(first.Value);
        }
    }

    private void PostNow(ShellMessage message)
    {
        if (_pageReady && _core is { } core)
        {
            core.PostWebMessageAsJson(ShellMessageCodec.EncodeToString(message));
        }
    }

    private void ShowUnavailable()
    {
        WebView.Visibility = Visibility.Hidden;
        StatusText.Text = Properties.Resources.StatusUnavailable;
        StatusText.Visibility = Visibility.Visible;
    }

    private void ExitWithCode(int code)
    {
        AllowClose = true;
        Application.Current.Shutdown(code);
    }

    private static string ShellVersion() =>
        typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
