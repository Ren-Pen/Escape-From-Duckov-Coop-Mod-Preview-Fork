using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace DuckovCoop.Update
{
    internal static class Program
    {
        private const string ModName = "EscapeFromDuckovCoopMod";
        private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
        private static readonly string Cache = AppDomain.CurrentDomain.BaseDirectory;

        private static string Local(string name) => Path.Combine(Cache, name);

        private static int Main(string[] args)
        {
            string work = null;
            bool installing = false, installed = false;
            try
            {
                if (args.Length != 5) throw new ArgumentException("Invalid updater arguments.");
                int pid = int.Parse(args[0], CultureInfo.InvariantCulture);
                long ticks = long.Parse(args[1], CultureInfo.InvariantCulture);
                string mod = Path.GetFullPath(args[2]).TrimEnd(Path.DirectorySeparatorChar);
                CheckPath(Cache);
                CheckPath(Local("update.zip"));
                CheckCancel();
                if (File.Exists(Local("quit")) || File.Exists(Local("ready")))
                    throw new IOException("This update session has already been used.");

                using (var game = Process.GetProcessById(pid))
                {
                    // Keep the original process handle through exit. Never wait on a name or a recycled PID.
                    _ = game.Handle;
                    if (game.StartTime.ToUniversalTime().Ticks != ticks || game.HasExited)
                        throw new InvalidOperationException("The game process changed.");
                    string exe = game.MainModule.FileName;
                    if (!string.Equals(Path.GetFileName(exe), "Duckov.exe", IgnoreCase))
                        throw new InvalidOperationException("Unexpected game executable.");
                    CheckPath(exe);
                    string data = Path.Combine(Path.GetDirectoryName(exe), "Duckov_Data");
                    if (!string.Equals(Path.GetDirectoryName(mod), Path.Combine(data, "Mods"), IgnoreCase))
                        throw new IOException("Expected a local mod directly below Duckov_Data/Mods.");
                    CheckMod(mod);

                    string root = Path.Combine(data, ".coop-update-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(root);
                    work = root;
                    string stage = Directory.CreateDirectory(Path.Combine(work, "new")).FullName;
                    string backup = Path.Combine(work, "old");
                    UpdatePackage.Extract(Local("update.zip"), args[3], args[4], stage);
                    CheckMod(stage);
                    var verified = FilesToInstall(mod, stage, probe: true);
                    // Keep verified files read-only through the shutdown wait. Never pick up additional files.
                    var handles = new List<FileStream>();
                    try
                    {
                        foreach (var name in verified) handles.Add(File.OpenRead(Path.Combine(stage, name)));
                        CheckCancel();
                        if (game.HasExited) throw new InvalidOperationException("Game closed before the update was ready.");
                        using (File.Open(Local("ready"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
                        WaitForQuit(game);
                    }
                    finally { foreach (var handle in handles) handle.Dispose(); }
                    CheckCancel();
                    if (AnotherInstanceRunning(pid))
                        throw new IOException("Another instance of Duckov is running.");
                    CheckMod(mod);
                    installing = true;
                    ReplaceFiles(mod, stage, backup, verified);
                    installed = true;
                }

                // Relaunch through Steam only after all replacement handles have closed.
                if (!AnotherInstanceRunning(pid))
                    Process.Start(new ProcessStartInfo("steam://rungameid/3167020") { UseShellExecute = true, ErrorDialog = false });
                Result("ok");
                return 0;
            }
            catch (Exception error)
            {
                string message = installed ? "Update installed. Restart Duckov manually from Steam." :
                    installing ? "Update failed. Recovery directory: " + work : "No update installed.";
                Result((installed ? "ok" : "failed") + Environment.NewLine + message + Environment.NewLine + error);
                return installed ? 0 : 1;
            }
            finally
            {
                // Keep the recovery tree if a move failed, even when rollback appeared to succeed.
                if (work != null && (!installing || installed))
                {
                    try { CheckPath(work); Directory.Delete(work, recursive: true); }
                    catch (Exception) { /* A stale folder outside Mods cannot be loaded by the game. */ }
                }
            }
        }

        private static bool AnotherInstanceRunning(int originalPid)
        {
            var games = Process.GetProcessesByName("Duckov");
            try { return games.Any(game => game.Id != originalPid && !game.HasExited); }
            finally { foreach (var game in games) game.Dispose(); }
        }

        private static void Result(string text)
        {
            try
            {
                CheckPath(Cache);
                using (var file = new FileStream(Local("result.tmp"), FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(file)) writer.WriteLine(text);
                File.Move(Local("result.tmp"), Local("result.txt"));
            }
            catch (Exception) { /* No dialogs during shutdown. */ }
        }

        private static void CheckCancel()
        {
            if (File.Exists(Local("cancel"))) throw new OperationCanceledException("Update cancelled.");
        }

        private static void WaitForQuit(Process game)
        {
            var timer = Stopwatch.StartNew();
            while (!File.Exists(Local("quit")))
            {
                CheckCancel();
                if (timer.ElapsedMilliseconds >= 30000 || game.HasExited && !File.Exists(Local("quit")))
                    throw new TimeoutException("Unity did not confirm a normal shutdown.");
                Thread.Sleep(100);
            }
            timer.Restart();
            while (!game.WaitForExit(200))
            {
                CheckCancel();
                if (timer.ElapsedMilliseconds >= 120000)
                    throw new TimeoutException("The game has not exited. No files were replaced.");
            }
            if (game.ExitCode != 0) throw new InvalidOperationException("Game exit code: " + game.ExitCode);
        }

        private static void CheckMod(string directory)
        {
            string dll = Path.Combine(directory, ModName + ".dll");
            string ini = Path.Combine(directory, "info.ini");
            CheckPath(dll);
            CheckPath(ini);
            var names = File.ReadLines(ini).Select(line => line.Split(new[] { '=' }, 2))
                .Where(parts => parts.Length == 2 && parts[0].Trim().Equals("name", IgnoreCase));
            if (!File.Exists(dll) || names.SingleOrDefault()?[1].Trim() != ModName)
                throw new IOException("Unexpected mod identity: " + directory);
        }

        // Validate each existing component, including parents above the game and a file symlink itself.
        private static void CheckPath(string path)
        {
            for (string part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing a reparse point: " + part);
        }

        private static List<string> FilesToInstall(string mod, string stage, bool probe)
        {
            CheckPath(mod);
            CheckPath(stage);
            var files = new List<string>();
            void Visit(string source, string relative)
            {
                string target = Path.Combine(mod, relative);
                if (File.Exists(target)) throw new IOException("Directory expected: " + target);
                if (Directory.Exists(target))
                {
                    CheckPath(target);
                    if (probe)
                    {
                        string test = Path.Combine(target, ".coop-write-" + Guid.NewGuid().ToString("N"));
                        using (new FileStream(test, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                            4096, FileOptions.DeleteOnClose)) { }
                    }
                }
                foreach (string path in Directory.GetFileSystemEntries(source))
                {
                    CheckPath(path);
                    string name = Path.Combine(relative, Path.GetFileName(path));
                    if (name.Equals("Config", IgnoreCase)) throw new IOException("Package may not replace user settings.");
                    if (Directory.Exists(path)) { Visit(path, name); continue; }
                    string dest = Path.Combine(mod, name);
                    if (Directory.Exists(dest)) throw new IOException("File expected: " + dest);
                    if (File.Exists(dest))
                    {
                        CheckPath(dest);
                        if ((File.GetAttributes(dest) & FileAttributes.ReadOnly) != 0)
                            throw new IOException("Read-only target: " + dest);
                    }
                    files.Add(name);
                }
            }
            Visit(stage, string.Empty);
            if (files.Count == 0) throw new IOException("Empty update.");
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        // Independent of Unity and the running process. All paths must be on one volume.
        internal static void Install(string modDirectory, string stageDirectory, string backupDirectory)
            => ReplaceFiles(modDirectory, stageDirectory, backupDirectory, FilesToInstall(modDirectory, stageDirectory, probe: false));

        private static void ReplaceFiles(string modDirectory, string stageDirectory, string backupDirectory, List<string> files)
        {
            if (Directory.Exists(backupDirectory) || File.Exists(backupDirectory))
                throw new IOException("Backup already exists.");
            CheckPath(Path.GetDirectoryName(Path.GetFullPath(backupDirectory)));
            Directory.CreateDirectory(backupDirectory);
            var undo = new Stack<Action>();
            void EnsureDirectory(string path)
            {
                if (Directory.Exists(path)) { CheckPath(path); return; }
                EnsureDirectory(Path.GetDirectoryName(path));
                Directory.CreateDirectory(path);
                undo.Push(() => Directory.Delete(path, recursive: false));
            }
            try
            {
                foreach (string name in files)
                {
                    string source = Path.Combine(stageDirectory, name);
                    string target = Path.Combine(modDirectory, name);
                    string old = Path.Combine(backupDirectory, name);
                    CheckPath(source);
                    EnsureDirectory(Path.GetDirectoryName(target));
                    if (File.Exists(target))
                    {
                        CheckPath(target);
                        Directory.CreateDirectory(Path.GetDirectoryName(old));
                        File.Move(target, old);
                        undo.Push(() => File.Move(old, target));
                    }
                    File.Move(source, target);
                    undo.Push(() => File.Move(target, source));
                }
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                while (undo.Count != 0)
                {
                    try { undo.Pop()(); }
                    catch (Exception rollback) { errors.Add(rollback); }
                }
                if (errors.Count > 1) throw new AggregateException("Rollback incomplete. Keep the backup.", errors);
                throw;
            }
        }
    }
}
