using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

public static class ShipKitButler
{
    static readonly Dictionary<string, string> versions = new Dictionary<string, string>();

    static bool Windows => Application.platform == RuntimePlatform.WindowsEditor;
    static bool Mac => Application.platform == RuntimePlatform.OSXEditor;
    static string Exe => Windows ? "butler.exe" : "butler";
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string BrothChannel => Windows ? "windows-amd64" : Mac ? "darwin-amd64" : "linux-amd64";

    public static string InstallFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShipKit", "butler");

    static string ItchFolder => Windows
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "itch")
        : Mac ? Path.Combine(Home, "Library", "Application Support", "itch") : Path.Combine(Home, ".config", "itch");

    public static string CredentialsFile => Mac
        ? Path.Combine(Home, "Library", "Application Support", "itch", "butler_creds")
        : Path.Combine(Home, ".config", "itch", "butler_creds");

    public static bool LoggedIn => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BUTLER_API_KEY")) || File.Exists(CredentialsFile);

    public static string Find(string custom)
    {
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;
        var own = Path.Combine(InstallFolder, Exe);
        if (File.Exists(own)) return own;
        var itch = FromItchApp();
        if (itch != null) return itch;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var folder in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            try
            {
                var candidate = Path.Combine(folder.Trim('"'), Exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    static string FromItchApp()
    {
        var root = Path.Combine(ItchFolder, "broth", "butler", "versions");
        if (!Directory.Exists(root)) return null;
        return new DirectoryInfo(root).GetDirectories()
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .Select(d => Path.Combine(d.FullName, Exe))
            .FirstOrDefault(File.Exists);
    }

    public static string Version(string butler)
    {
        if (string.IsNullOrEmpty(butler)) return null;
        if (versions.TryGetValue(butler, out var known)) return known;
        string version = "";
        try
        {
            var info = new ProcessStartInfo(butler, "--version")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(info))
            {
                var text = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit(5000);
                version = text.Trim().Split(',')[0].Trim();
            }
        }
        catch (Exception) { }
        versions[butler] = version;
        return version;
    }

    // Gets the latest butler from itch.io's own download server, the same one the itch app uses
    public static string Download()
    {
        var url = $"https://broth.itch.zone/butler/{BrothChannel}/LATEST/archive/default";
        var zip = Path.Combine(Path.GetTempPath(), "shipkit-butler.zip");
        float progress = 0f;
        var cancel = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            using (var client = new HttpClient())
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel.Token))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? -1;
                using (var source = await response.Content.ReadAsStreamAsync())
                using (var file = File.Create(zip))
                {
                    var buffer = new byte[81920];
                    long read = 0;
                    int n;
                    while ((n = await source.ReadAsync(buffer, 0, buffer.Length, cancel.Token)) > 0)
                    {
                        await file.WriteAsync(buffer, 0, n, cancel.Token);
                        read += n;
                        if (total > 0) progress = (float)read / total;
                    }
                }
            }
        });

        try
        {
            while (!task.IsCompleted)
            {
                if (EditorUtility.DisplayCancelableProgressBar("Ship Kit", "Downloading butler from itch.io", progress)) cancel.Cancel();
                Thread.Sleep(30);
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        if (task.Status != TaskStatus.RanToCompletion)
        {
            if (!cancel.IsCancellationRequested) Debug.LogError($"Ship Kit: couldn't download butler from {url}\n{task.Exception?.GetBaseException().Message}");
            if (File.Exists(zip)) File.Delete(zip);
            return null;
        }

        if (Directory.Exists(InstallFolder)) Directory.Delete(InstallFolder, true);
        ShipKitZip.Extract(zip, InstallFolder);
        File.Delete(zip);

        var exe = Path.Combine(InstallFolder, Exe);
        if (!Windows && File.Exists(exe))
            using (var chmod = Process.Start("chmod", $"+x \"{exe}\"")) chmod.WaitForExit();
        versions.Clear();
        return File.Exists(exe) ? exe : null;
    }

    // butler opens the browser and waits until you've allowed it on itch.io
    public static ShipKitJob Login(string butler)
    {
        return new ShipKitJob(butler, "login");
    }

    public static void Logout(string butler)
    {
        var job = new ShipKitJob(butler, "logout --assume-yes");
        job.Wait(10000);
    }

    public static ShipKitJob Push(string butler, string folder, string target, string version)
    {
        var args = $"--json push \"{folder}\" {target}";
        if (!string.IsNullOrEmpty(version)) args += $" --userversion \"{version}\"";
        return new ShipKitJob(butler, args);
    }
}

public class ShipKitJob
{
    [Serializable]
    class Line
    {
        public string type;
        public string level;
        public string message;
        public float progress;
    }

    readonly Process process;
    readonly ConcurrentQueue<string> queue = new ConcurrentQueue<string>();
    readonly List<string> log = new List<string>();

    public IReadOnlyList<string> Log => log;
    public float Progress { get; private set; } = -1f;
    public bool Done { get; private set; }
    public bool Ok { get; private set; }
    public string Error { get; private set; }

    public ShipKitJob(string exe, string args)
    {
        process = new Process
        {
            StartInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) queue.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) queue.Enqueue(e.Data); };
        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception e)
        {
            Error = e.Message;
            log.Add(e.Message);
            Done = true;
        }
    }

    public void Pump()
    {
        if (Done) return;
        bool exited = process.HasExited;
        if (exited) process.WaitForExit();
        while (queue.TryDequeue(out var line)) Read(line);
        if (!exited) return;
        Ok = process.ExitCode == 0;
        if (!Ok && Error == null) Error = log.Count > 0 ? log[log.Count - 1] : $"butler exited with code {process.ExitCode}";
        process.Dispose();
        Done = true;
    }

    public void Wait(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!Done && DateTime.UtcNow < until)
        {
            Pump();
            Thread.Sleep(20);
        }
        if (!Done) Kill();
    }

    public void Kill()
    {
        if (Done) return;
        try { process.Kill(); } catch (Exception) { }
        process.WaitForExit();
        while (queue.TryDequeue(out var line)) Read(line);
        Error = "Cancelled";
        Ok = false;
        process.Dispose();
        Done = true;
    }

    void Read(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (text[0] == '{')
        {
            Line line = null;
            try { line = JsonUtility.FromJson<Line>(text); } catch (Exception) { }
            if (line != null)
            {
                if (line.type == "progress")
                {
                    Progress = Mathf.Clamp01(line.progress);
                    return;
                }
                if (string.IsNullOrEmpty(line.message)) return;
                log.Add(line.message);
                if (line.type == "error" || line.level == "error") Error = line.message;
                return;
            }
        }
        log.Add(text);
    }
}
