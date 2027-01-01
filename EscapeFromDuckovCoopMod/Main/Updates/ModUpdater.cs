using System.IO;
using Duckov.Modding;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

namespace EscapeFromDuckovCoopMod;

internal static class ModUpdater
{
    private const string Pref = "DuckovCoop.Unofficial.Update.";
    private const string Helper = "DuckovCoop.Update.exe";
    private enum State { Idle, Checking, Current, Available, Downloading, Ready, Restarting, Failed, Invalid, Unsupported }
    private static State _state;
    private static bool _auto, _autoDownload, _automaticTransfer, _github, _scheduled, _requestQuit, _quitting;
    private static string _modDirectory, _cache;
    private static float _nextTick, _deadline;
    private static ReleaseDownload _download;
    private static CancellationTokenSource _cancel;
    private static Task _work;
    private static Process _installer;

    internal static bool AutoCheck
    {
        get => _auto;
        set
        {
            if (_auto == value || Restarting) return;
            SavePreference("Auto", _auto = value);
            if (!value && _state == State.Checking) ResetCheck();
            _scheduled = value && !Available && !Ready && !Busy && _modDirectory != null;
        }
    }

    internal static bool AutoDownload
    {
        get => _autoDownload;
        set
        {
            if (_autoDownload == value || Restarting) return;
            SavePreference("AutoDownload", _autoDownload = value);
            if (value && Available) DownloadNow(automatic: true);
            else if (!value && _state == State.Downloading && _automaticTransfer)
            {
                ResetCheck();
                _scheduled = _auto;
            }
        }
    }

    internal static bool UseGitHub
    {
        get => _github;
        set
        {
            if (_github == value || Restarting) return;
            SavePreference("GitHub", _github = value);
            ResetCheck();
            _scheduled = _auto && _modDirectory != null;
        }
    }

    private static void SavePreference(string name, bool enabled)
    {
        PlayerPrefs.SetInt(Pref + name, enabled ? 1 : 0);
        PlayerPrefs.Save();
    }

    internal static bool Restarting => _state == State.Restarting;
    internal static bool Busy => _state is State.Checking or State.Downloading or State.Restarting;
    internal static bool Available => _state == State.Available;
    internal static bool Ready => _state == State.Ready;
    internal static bool ShowInPanel => Busy || Available || Ready || _state is State.Failed or State.Invalid;
    internal static bool CanRestart => Ready && SafeToExit;
    private static bool SafeToExit => CoopSessionSave.OfflineAtMenu && SharedHomeEntry.AtMainMenu;

    internal static string StatusText => _state switch
    {
        State.Checking => CoopLocalization.Get("update.checking"),
        State.Available => CoopLocalization.Get("update.available", _download.Version),
        State.Downloading when _download.Percent == 100 => CoopLocalization.Get("update.verifying", _download.Version),
        State.Downloading => CoopLocalization.Get("update.downloading", _download.Version, Math.Max(0, _download.Percent)),
        State.Ready => CoopLocalization.Get(CanRestart ? "update.ready" : "update.away", _download.Version),
        State.Current => CoopLocalization.Get("update.current"),
        State.Restarting => CoopLocalization.Get("update.restarting"),
        State.Invalid => CoopLocalization.Get("update.invalid"),
        State.Failed => CoopLocalization.Get("update.failed"),
        State.Unsupported => CoopLocalization.Get("update.unsupported"),
        _ => CoopLocalization.Get("update.idle")
    };

    internal static void Initialize(ModInfo info)
    {
        _modDirectory = null;
        _auto = PlayerPrefs.GetInt(Pref + "Auto", 1) != 0;
        // Existing users may have enabled startup checks. Download consent is separate.
        _autoDownload = PlayerPrefs.GetInt(Pref + "AutoDownload", 0) == 1;
        _github = PlayerPrefs.GetInt(Pref + "GitHub", 0) != 0;
        _state = State.Unsupported;
        try
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer || info.isSteamItem) return;
            var mod = new DirectoryInfo(info.path);
            var assembly = typeof(ModUpdater).Assembly;
            if (!string.Equals(mod.Parent?.FullName, Path.GetFullPath(Path.Combine(Application.dataPath, "Mods")), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.Combine(mod.FullName, BuildInfo.Name + ".dll"), Path.GetFullPath(assembly.Location), StringComparison.OrdinalIgnoreCase) ||
                assembly.GetManifestResourceInfo(Helper) == null) return;

            _modDirectory = mod.FullName;
            _cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), BuildInfo.Name, "Updates");
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
            _state = State.Idle;
            ReadLastResult();
            _scheduled = _auto && _state == State.Idle;
            _nextTick = Time.unscaledTime + 2f;
        }
        catch (Exception error) { Fail(error); }
    }

    internal static void Tick()
    {
        if (_quitting || (!_scheduled && !Busy) || Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + (Busy ? .15f : 1f);
        try
        {
            if (Restarting) PollInstaller();
            else if (_state is State.Checking or State.Downloading)
            {
                if (!_work.IsCompleted) return;
                _work.GetAwaiter().GetResult();
                _work = null;
                _cancel.Dispose();
                _cancel = null;
                if (_state == State.Downloading) _state = State.Ready;
                else
                {
                    _state = _download.HasUpdate ? State.Available : State.Current;
                    if (Available && _autoDownload) DownloadNow(automatic: true);
                }
            }
            else if (_scheduled && CoopSessionSave.OfflineAtMenu) CheckNow();
        }
        catch (Exception error) { Fail(error); }
    }

    internal static void CheckNow()
    {
        if (Busy || _state == State.Unsupported || _modDirectory == null) return;
        ResetCheck();
        _scheduled = false;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        var path = Path.Combine(_cache, Guid.NewGuid().ToString("N"));
        var download = _download = new ReleaseDownload(_github, BuildInfo.UnofficialVersion, path);
        _work = Task.Run(() => download.CheckAsync(token), token);
        _state = State.Checking;
    }

    internal static void DownloadNow(bool automatic = false)
    {
        if (!Available || (automatic && !_autoDownload)) return;
        _automaticTransfer = automatic;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        var download = _download;
        _work = Task.Run(() => download.DownloadAsync(token), token);
        _state = State.Downloading;
    }

    private static void ResetCheck()
    {
        if (_state == State.Unsupported) { _scheduled = false; return; }
        var download = _download;
        if (_work != null)
        {
            var cancel = _cancel;
            cancel.Cancel();
            _ = _work.ContinueWith(task =>
            {
                _ = task.Exception;
                download.Discard();
                cancel.Dispose();
            }, TaskScheduler.Default);
        }
        else if (download != null && !Restarting) download.Discard();
        _download = null;
        _work = null;
        _cancel = null;
        _state = State.Idle;
    }

    internal static void RestartNow()
    {
        if (!CanRestart) return;
        try
        {
            var path = _download.DirectoryPath;
            var exe = Path.Combine(path, Helper);
            using (var resource = typeof(ModUpdater).Assembly.GetManifestResourceStream(Helper))
            using (var output = new FileStream(exe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                resource.CopyTo(output);

            using var game = Process.GetCurrentProcess();
            var args = FormattableString.Invariant($"{game.Id} {game.StartTime.ToUniversalTime().Ticks} \"{_modDirectory}\" {_download.Digest} {_download.Version}");
            _installer = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = path
            }) ?? throw new IOException("Failed to start the installer.");

            _state = State.Restarting;
            _deadline = Time.unscaledTime + 45f;
        }
        catch (Exception error) { Fail(error); }
    }

    private static string Marker(string name) => Path.Combine(_download.DirectoryPath, name);

    private static void PollInstaller()
    {
        if (_installer.HasExited || Time.unscaledTime > _deadline || !SafeToExit)
            throw new IOException("Installer stopped, timed out, or game left the idle main menu.");
        if (_requestQuit || !File.Exists(Marker("ready"))) return;

        // The helper holds a verified package and has checked write permissions.
        // Only Unity's actual quitting event gives permission to install it.
        PlayerPrefs.SetString(Pref + "Session", Path.GetFileName(_download.DirectoryPath));
        PlayerPrefs.Save();
        _requestQuit = true;
        Application.Quit();
    }

    private static void OnQuitting()
    {
        _quitting = true;
        if (!_requestQuit || !Restarting) return;
        try { File.WriteAllText(Marker("quit"), ""); }
        catch (Exception error) { Log(error.Message); }
    }

    internal static void Stop()
    {
        _scheduled = false;
        if (_quitting && _requestQuit) return;
        Application.quitting -= OnQuitting;
        if (Restarting) CancelInstaller();
        ResetCheck();
    }

    private static void CancelInstaller()
    {
        if (_requestQuit)
        {
            PlayerPrefs.DeleteKey(Pref + "Session");
            PlayerPrefs.Save();
        }
        _requestQuit = false;
        try { File.WriteAllText(Marker("cancel"), ""); }
        catch (Exception error) { Log(error.Message); }
        var installer = _installer;
        var path = _download.DirectoryPath;
        _installer = null;
        Log("Update cancelled. Installer diagnostics: " + Path.Combine(path, "result.txt"));
        _ = Task.Run(() =>
        {
            using (installer)
            {
                if (installer.WaitForExit(10000)) CleanSession(path, keepResult: true);
            }
        });
    }

    private static void ReadLastResult()
    {
        var session = PlayerPrefs.GetString(Pref + "Session", "");
        if (!Guid.TryParseExact(session, "N", out _)) return;
        PlayerPrefs.DeleteKey(Pref + "Session");
        PlayerPrefs.Save();
        var dir = Path.Combine(_cache, session);
        var result = Path.Combine(dir, "result.txt");
        if (!File.Exists(result) || File.ReadLines(result).FirstOrDefault() != "ok")
        {
            _state = State.Failed;
            Log("Installation did not complete. Check " + result);
            CleanSession(dir, keepResult: true);
            return;
        }
        Log("Update installed.");
        CleanSession(dir, keepResult: false);
    }

    private static void CleanSession(string dir, bool keepResult)
    {
        try
        {
            if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var name in new[] { Helper, "update.zip", "quit", "ready", "cancel" })
                File.Delete(Path.Combine(dir, name));
            if (keepResult && File.Exists(Path.Combine(dir, "result.txt"))) return;
            File.Delete(Path.Combine(dir, "result.txt"));
            Directory.Delete(dir, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Fail(Exception error)
    {
        _scheduled = false;
        if (Restarting) CancelInstaller();
        else if (_download != null && _state == State.Ready) CleanSession(_download.DirectoryPath, keepResult: true);
        ResetCheck();
        _state = error is InvalidDataException ? State.Invalid : State.Failed;
        Log(error.GetType().Name + ": " + error.Message);
    }

    private static void Log(string message) => CoopSessionLog.Write("Update", message);
}
