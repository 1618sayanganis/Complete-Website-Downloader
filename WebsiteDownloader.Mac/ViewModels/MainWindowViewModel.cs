using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WebsiteDownloader.Helpers;
using WebsiteDownloader.Models;
using WebsiteDownloader.Resources;
using WebsiteDownloader.Services;

namespace WebsiteDownloader.Mac.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    // Error detection patterns from wget output
    private static readonly Regex ErrorPatterns = new(
        @"(^ERROR[:\s]|HTTP request sent.*\b(404|403|500|502|503|504)\b|Connection refused|Connection timed out|Name or service not known|No route to host|failed:\s|FAILED)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WarningPatterns = new(
        @"(^WARNING[:\s]|Unable to establish|certificate|unlink:|Skipping)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex IgnorePatterns = new(
        @"(^\s*\d+K[\s\.]+|saved \[|Saving to:|Length:|Converting links|saved$|\d+%\s+\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private AppSettings _settings;
    private readonly DownloadHistory _history;
    private readonly IAppLogger _logger;
    private IWebsiteDownloader? _downloader;
    private CancellationTokenSource? _cts;
    private int _errorCount;
    private int _warningCount;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private string _outputFolder = string.Empty;

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private string _statusColor = "#2E7D32";

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private bool _canStartDownload = true;

    [ObservableProperty]
    private string _logOutput = string.Empty;

    [ObservableProperty]
    private string _issuesOutput = string.Empty;

    [ObservableProperty]
    private int _issuesCount;

    [ObservableProperty]
    private string _issuesTabHeader = "Issues (0)";

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private bool _showProgress;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isHistoryOpen;

    // Settings properties
    [ObservableProperty]
    private string _settingsUserAgent = string.Empty;

    [ObservableProperty]
    private bool _settingsConvertLinks = true;

    [ObservableProperty]
    private bool _settingsAdjustExtensions = true;

    [ObservableProperty]
    private int _settingsMaxDepth;

    [ObservableProperty]
    private int _settingsWaitBetweenRequests;

    [ObservableProperty]
    private string _settingsRateLimit = string.Empty;

    [ObservableProperty]
    private int _settingsResumeMode = 2; // Timestamping default

    [ObservableProperty]
    private bool _settingsIgnoreSsl;

    [ObservableProperty]
    private int _settingsConnectionTimeout = 30;

    [ObservableProperty]
    private int _settingsReadTimeout = 60;

    [ObservableProperty]
    private int _settingsRetryCount = 3;

    [ObservableProperty]
    private bool _settingsExportToZip;

    [ObservableProperty]
    private bool _settingsDeleteAfterZip;

    [ObservableProperty]
    private bool _settingsCheckForUpdates = true;

    [ObservableProperty]
    private bool _settingsRandomWait;

    [ObservableProperty]
    private bool _settingsContentDisposition;

    [ObservableProperty]
    private int _settingsDirectoryStructure;

    [ObservableProperty]
    private bool _settingsNoParent;

    [ObservableProperty]
    private bool _settingsSpanHosts;

    [ObservableProperty]
    private string _settingsDomains = string.Empty;

    [ObservableProperty]
    private string _settingsAcceptTypes = string.Empty;

    [ObservableProperty]
    private string _settingsRejectTypes = string.Empty;

    [ObservableProperty]
    private string _settingsIncludeDirs = string.Empty;

    [ObservableProperty]
    private string _settingsExcludeDirs = string.Empty;

    // History
    public ObservableCollection<HistoryEntryViewModel> History { get; } = new();

    public MainWindowViewModel()
    {
        _logger = new FileAppLogger();
        _settings = AppSettings.Load();
        _history = new DownloadHistory();

        _logger.Info("Application started (Mac version)");

        // Apply settings
        OutputFolder = _settings.DefaultOutputFolder;
        LoadSettingsToUI();
        InitializeDownloader();
        LoadHistory();

        // Wire up settings save events
        AppSettings.SaveFailed += (_, e) =>
        {
            _logger.Error($"Settings save failed: {e.Message}");
        };
    }

    private void InitializeDownloader()
    {
        try
        {
            if (_settings.Engine == DownloadEngine.Playwright)
            {
                _downloader = new PlaywrightDownloader(_logger)
                {
                    StripAnalyticsScripts = _settings.StripAnalyticsScripts
                };
            }
            else
            {
                // On macOS, use system wget
                string wgetPath = FindSystemWget();
                _downloader = new WgetDownloader(wgetPath, _logger);
            }

            _downloader.ProgressChanged += Downloader_ProgressChanged;
            _downloader.DownloadCompleted += Downloader_DownloadCompleted;
        }
        catch (Exception ex)
        {
            StatusText = $"Initialization error: {ex.Message}";
            StatusColor = "#C62828";
            _logger.Error($"Failed to initialize downloader: {ex.Message}", ex);
        }
    }

    private static string FindSystemWget()
    {
        // Try common macOS wget locations
        string[] paths = new[]
        {
            "/opt/homebrew/bin/wget",
            "/usr/local/bin/wget",
            "/usr/bin/wget",
            "/opt/local/bin/wget"
        };

        foreach (string path in paths)
        {
            if (File.Exists(path))
                return path;
        }

        // Try to find via which
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = "which",
                Arguments = "wget",
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });

            if (process != null)
            {
                string result = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                if (!string.IsNullOrEmpty(result) && File.Exists(result))
                    return result;
            }
        }
        catch { }

        throw new FileNotFoundException(
            "wget not found. Please install wget:\n" +
            "  brew install wget\n" +
            "or\n" +
            "  port install wget");
    }

    private void LoadSettingsToUI()
    {
        SettingsUserAgent = _settings.UserAgent;
        SettingsConvertLinks = _settings.ConvertLinksForOffline;
        SettingsAdjustExtensions = _settings.AdjustExtensions;
        SettingsMaxDepth = _settings.MaxDepth;
        SettingsWaitBetweenRequests = _settings.WaitBetweenRequests;
        SettingsRateLimit = _settings.RateLimit;
        SettingsResumeMode = (int)_settings.ResumeMode;
        SettingsIgnoreSsl = _settings.IgnoreSslErrors;
        SettingsConnectionTimeout = _settings.ConnectionTimeout;
        SettingsReadTimeout = _settings.ReadTimeout;
        SettingsRetryCount = _settings.RetryCount;
        SettingsExportToZip = _settings.ExportToZip;
        SettingsDeleteAfterZip = _settings.DeleteAfterZip;
        SettingsCheckForUpdates = _settings.CheckForUpdates;
        SettingsRandomWait = _settings.RandomWait;
        SettingsContentDisposition = _settings.ContentDisposition;
        SettingsDirectoryStructure = (int)_settings.DirectoryStructure;
        SettingsNoParent = _settings.NoParent;
        SettingsSpanHosts = _settings.SpanHosts;
        SettingsDomains = _settings.DomainList;
        SettingsAcceptTypes = _settings.AcceptFileTypes;
        SettingsRejectTypes = _settings.RejectFileTypes;
        SettingsIncludeDirs = _settings.IncludeDirectories;
        SettingsExcludeDirs = _settings.ExcludeDirectories;
    }

    private void SaveSettingsFromUI()
    {
        _settings.UserAgent = SettingsUserAgent;
        _settings.ConvertLinksForOffline = SettingsConvertLinks;
        _settings.AdjustExtensions = SettingsAdjustExtensions;
        _settings.MaxDepth = SettingsMaxDepth;
        _settings.WaitBetweenRequests = SettingsWaitBetweenRequests;
        _settings.RateLimit = SettingsRateLimit;
        _settings.ResumeMode = (ResumeMode)SettingsResumeMode;
        _settings.IgnoreSslErrors = SettingsIgnoreSsl;
        _settings.ConnectionTimeout = SettingsConnectionTimeout;
        _settings.ReadTimeout = SettingsReadTimeout;
        _settings.RetryCount = SettingsRetryCount;
        _settings.ExportToZip = SettingsExportToZip;
        _settings.DeleteAfterZip = SettingsDeleteAfterZip;
        _settings.CheckForUpdates = SettingsCheckForUpdates;
        _settings.RandomWait = SettingsRandomWait;
        _settings.ContentDisposition = SettingsContentDisposition;
        _settings.DirectoryStructure = (DirectoryStructure)SettingsDirectoryStructure;
        _settings.NoParent = SettingsNoParent;
        _settings.SpanHosts = SettingsSpanHosts;
        _settings.DomainList = SettingsDomains;
        _settings.AcceptFileTypes = SettingsAcceptTypes;
        _settings.RejectFileTypes = SettingsRejectTypes;
        _settings.IncludeDirectories = SettingsIncludeDirs;
        _settings.ExcludeDirectories = SettingsExcludeDirs;
        _settings.DefaultOutputFolder = OutputFolder;

        _settings.Save();
    }

    private void LoadHistory()
    {
        History.Clear();
        foreach (var item in _history.Items)
        {
            History.Add(new HistoryEntryViewModel
            {
                Url = item.Url,
                Date = item.DownloadDate.ToString("yyyy-MM-dd HH:mm"),
                Status = item.Success ? "✓ Success" : "✗ Failed",
                Duration = item.Duration.ToString(@"mm\:ss"),
                IsSuccess = item.Success
            });
        }
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        // On macOS, we'll use a simple folder picker via a dialog
        // For now, use the desktop as default
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = "osascript",
                Arguments = "-e 'tell application \"Finder\" to set folderPath to POSIX path of (choose folder with prompt \"Select output folder for downloaded websites\")'",
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });

            if (process != null)
            {
                string result = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                if (!string.IsNullOrEmpty(result))
                {
                    OutputFolder = result;
                    _settings.DefaultOutputFolder = result;
                    _settings.Save();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"Failed to open folder picker: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task StartDownloadAsync()
    {
        // Validate URL
        if (string.IsNullOrWhiteSpace(Url))
        {
            StatusText = Strings.ValidationEnterUrl;
            StatusColor = "#C62828";
            return;
        }

        if (!ValidationPatterns.HttpUrl.IsMatch(Url))
        {
            StatusText = Strings.ValidationInvalidUrl;
            StatusColor = "#C62828";
            return;
        }

        if (!Uri.TryCreate(Url, UriKind.Absolute, out Uri? url) ||
            (url.Scheme != "http" && url.Scheme != "https"))
        {
            StatusText = Strings.ValidationInvalidUrl;
            StatusColor = "#C62828";
            return;
        }

        if (string.IsNullOrWhiteSpace(OutputFolder) || !Directory.Exists(OutputFolder))
        {
            StatusText = Strings.ValidationSelectFolder;
            StatusColor = "#C62828";
            return;
        }

        if (_downloader == null)
        {
            StatusText = "Downloader not initialized. Check if wget is installed.";
            StatusColor = "#C62828";
            return;
        }

        // Save settings
        SaveSettingsFromUI();

        // Reset state
        _errorCount = 0;
        _warningCount = 0;
        LogOutput = string.Empty;
        IssuesOutput = string.Empty;
        IssuesCount = 0;
        IssuesTabHeader = "Issues (0)";
        ProgressValue = 0;
        ProgressText = string.Empty;
        ShowProgress = true;

        IsDownloading = true;
        CanStartDownload = false;
        StatusText = string.Format(Strings.DownloadStarting, Url);
        StatusColor = "#1565C0";

        _cts = new CancellationTokenSource();

        try
        {
            // Get rate limit from bandwidth scheduler
            var bandwidthScheduler = new BandwidthScheduler(_settings);
            string rateLimit = bandwidthScheduler.GetCurrentRateLimit();

            var options = new DownloadOptions(
                url: url,
                outputFolder: OutputFolder,
                userAgent: _settings.UserAgent,
                convertLinks: _settings.ConvertLinksForOffline,
                adjustExtensions: _settings.AdjustExtensions,
                maxDepth: _settings.MaxDepth,
                waitBetweenRequests: _settings.WaitBetweenRequests,
                rateLimit: rateLimit,
                resumeMode: _settings.ResumeMode,
                ignoreSslErrors: _settings.IgnoreSslErrors,
                connectionTimeout: _settings.ConnectionTimeout,
                readTimeout: _settings.ReadTimeout,
                retryCount: _settings.RetryCount,
                noParent: _settings.NoParent,
                spanHosts: _settings.SpanHosts,
                domainList: _settings.DomainList,
                acceptFileTypes: _settings.AcceptFileTypes,
                rejectFileTypes: _settings.RejectFileTypes,
                includeDirectories: _settings.IncludeDirectories,
                excludeDirectories: _settings.ExcludeDirectories,
                ignoreFilterCase: _settings.IgnoreFilterCase,
                downloadQuota: _settings.DownloadQuota,
                maxRedirect: _settings.MaxRedirect,
                httpUser: _settings.HttpUser,
                httpPassword: _settings.HttpPassword,
                cookiesFilePath: _settings.CookiesFilePath,
                keepSessionCookies: _settings.KeepSessionCookies,
                customHeaders: _settings.CustomHeaders,
                referer: _settings.Referer,
                randomWait: _settings.RandomWait,
                contentDisposition: _settings.ContentDisposition,
                directoryStructure: _settings.DirectoryStructure
            );

            AppendLog($"Starting download: {Url}");
            AppendLog($"Output folder: {Path.Combine(OutputFolder, url.Host)}");
            AppendLog($"Engine: {_settings.Engine}");

            if (_settings.Engine == DownloadEngine.Playwright)
            {
                await _downloader.DownloadAsync(options, _cts.Token);
            }
            else if (_settings.EnableMultiThreaded)
            {
                var multiThreaded = new MultiThreadedDownloader(
                    FindSystemWget(), _logger);

                multiThreaded.ProgressChanged += (_, e) =>
                {
                    AppendLog(e.CurrentMessage);
                };

                var result = await multiThreaded.DownloadAsync(
                    options, _settings.ThreadCount, _cts.Token);

                OnDownloadCompleted(new DownloadCompletedEventArgs
                {
                    Success = result.Success,
                    OutputFolder = result.OutputFolder,
                    Url = url,
                    Duration = result.Duration,
                    Cancelled = false,
                    ExitCode = result.FailedUrls
                });
            }
            else
            {
                await _downloader.DownloadAsync(options, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = Strings.DownloadCancelled;
            StatusColor = "#E65100";
            AppendLog(Strings.DownloadCancelled);
            IsDownloading = false;
            CanStartDownload = true;
            ShowProgress = false;
        }
        catch (Exception ex)
        {
            StatusText = string.Format(Strings.ErrorDownloadFailed, ex.Message);
            StatusColor = "#C62828";
            AppendLog($"Error: {ex.Message}");
            _logger.Error($"Download failed: {ex.Message}", ex);
            IsDownloading = false;
            CanStartDownload = true;
            ShowProgress = false;
        }
    }

    [RelayCommand]
    private void CancelDownload()
    {
        if (_cts != null && !_cts.IsCancellationRequested)
        {
            StatusText = Strings.DownloadCancelling;
            StatusColor = "#E65100";
            _cts.Cancel();
            _downloader?.CancelDownload();
        }
    }

    private void Downloader_ProgressChanged(object? sender, DownloadProgressEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Message)) return;

        // Check patterns on UI thread
        if (IgnorePatterns.IsMatch(e.Message))
        {
            // Progress indicator - update progress text
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                ProgressText = e.Message.Trim();
            });
            return;
        }

        if (ErrorPatterns.IsMatch(e.Message))
        {
            Interlocked.Increment(ref _errorCount);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                AppendIssue($"ERROR: {e.Message}");
                UpdateIssuesHeader();
            });
        }
        else if (WarningPatterns.IsMatch(e.Message))
        {
            Interlocked.Increment(ref _warningCount);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                AppendIssue($"WARNING: {e.Message}");
                UpdateIssuesHeader();
            });
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            AppendLog(e.Message);
        });
    }

    private void Downloader_DownloadCompleted(object? sender, DownloadCompletedEventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            OnDownloadCompleted(e);
        });
    }

    private void OnDownloadCompleted(DownloadCompletedEventArgs e)
    {
        IsDownloading = false;
        CanStartDownload = true;
        ShowProgress = false;

        // Record history
        _history.Add(new DownloadHistoryItem
        {
            Url = e.Url?.ToString() ?? Url,
            OutputFolder = e.OutputFolder,
            DownloadDate = DateTime.Now,
            Duration = e.Duration,
            Success = e.Success,
            ErrorMessage = e.Cancelled ? "Cancelled" : null
        });

        LoadHistory();

        if (e.Cancelled)
        {
            StatusText = Strings.DownloadCancelledShort;
            StatusColor = "#E65100";
            AppendLog(Strings.DownloadCancelled);
        }
        else if (e.Success)
        {
            string message = string.Format(Strings.DownloadCompleteSuccess, e.Duration.ToString(@"mm\:ss"));

            if (_errorCount > 0 || _warningCount > 0)
            {
                message += "\n" + string.Format(Strings.DownloadCompleteWithIssues, _errorCount, _warningCount);
            }

            StatusText = message;
            StatusColor = "#2E7D32";
            AppendLog(message);

            // Open folder if setting enabled
            if (_settings.OpenFolderAfterDownload && !string.IsNullOrEmpty(e.OutputFolder) && Directory.Exists(e.OutputFolder))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "open",
                        Arguments = $"\"{e.OutputFolder}\"",
                        UseShellExecute = false
                    });
                }
                catch { }
            }
        }
        else
        {
            string message = string.Format(Strings.DownloadFailed, e.ExitCode);
            if (_errorCount > 0 || _warningCount > 0)
            {
                message += "\n" + string.Format(Strings.DownloadFailedCheckIssues, _errorCount, _warningCount);
            }

            StatusText = message;
            StatusColor = "#C62828";
            AppendLog(message);
        }

        // ZIP export
        if (_settings.ExportToZip && e.Success && !string.IsNullOrEmpty(e.OutputFolder))
        {
            _ = CreateZipAsync(e.OutputFolder);
        }
    }

    private async Task CreateZipAsync(string folder)
    {
        AppendLog(Strings.ZipCreatingMessage);
        var result = await ZipHelper.CreateZipAsync(
            folder,
            deleteSourceAfterZip: _settings.DeleteAfterZip);

        if (result.Success)
        {
            AppendLog(string.Format(Strings.ZipCompleteMessage, result.ZipFilePath, result.FormattedSize));
        }
        else
        {
            AppendLog(string.Format(Strings.ZipFailedMessage, result.ErrorMessage));
        }
    }

    private void AppendLog(string message)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss");
        LogOutput += $"[{timestamp}] {message}{Environment.NewLine}";
    }

    private void AppendIssue(string message)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss");
        IssuesOutput += $"[{timestamp}] {message}{Environment.NewLine}";
    }

    private void UpdateIssuesHeader()
    {
        IssuesCount = _errorCount + _warningCount;
        IssuesTabHeader = $"Issues ({IssuesCount})";
    }

    [RelayCommand]
    private void OpenSettings()
    {
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseSettings()
    {
        SaveSettingsFromUI();
        IsSettingsOpen = false;

        // Reinitialize downloader in case engine changed
        _downloader?.Dispose();
        InitializeDownloader();
    }

    [RelayCommand]
    private void ResetSettings()
    {
        _settings = new AppSettings();
        _settings.Save();
        LoadSettingsToUI();
    }

    [RelayCommand]
    private void OpenHistory()
    {
        IsHistoryOpen = true;
    }

    [RelayCommand]
    private void CloseHistory()
    {
        IsHistoryOpen = false;
    }

    [RelayCommand]
    private void ClearHistory()
    {
        _history.Clear();
        History.Clear();
    }

    [RelayCommand]
    private void UseHistoryUrl(string? url)
    {
        if (!string.IsNullOrEmpty(url))
        {
            Url = url;
            IsHistoryOpen = false;
        }
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (!string.IsNullOrEmpty(OutputFolder) && Directory.Exists(OutputFolder))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "open",
                    Arguments = $"\"{OutputFolder}\"",
                    UseShellExecute = false
                });
            }
            catch { }
        }
    }

    public void Dispose()
    {
        _downloader?.Dispose();
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}

public class HistoryEntryViewModel
{
    public string Url { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Duration { get; set; } = string.Empty;
    public bool IsSuccess { get; set; }
}
