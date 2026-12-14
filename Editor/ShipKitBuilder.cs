using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[Serializable]
public class ShipKitResult
{
    public ShipKitPlatform platform;
    public string channel;
    public string folder;
    public string zip;
    public bool built;
    public bool pushed;
    public string error = "";
    public long bytes;
    public float buildSeconds;
    public float pushSeconds;
}

[Serializable]
public class ShipKitRun
{
    public string version;
    public bool push;
    public List<ShipKitResult> results = new List<ShipKitResult>();
}

public static class ShipKitBuilder
{
    const string LastRunKey = "ShipKit.LastRun";

    static readonly string[] DoNotShip = { "_BurstDebugInformation_DoNotShip", "_BackUpThisFolder_ButDontShipItWithYourGame" };

    public static string Version => PlayerSettings.bundleVersion;
    public static string ProjectFolder => Path.GetDirectoryName(Application.dataPath);

    public static ShipKitRun LastRun
    {
        get
        {
            var json = SessionState.GetString(LastRunKey, "");
            return string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<ShipKitRun>(json);
        }
    }

    public static string Bumped(string version, ShipKitBump bump)
    {
        if (bump == ShipKitBump.None) return version;
        version = string.IsNullOrWhiteSpace(version) ? "0.0.0" : version.Trim();
        var parts = version.Split('.');
        if (parts.Length > 3) return null;
        var numbers = new int[3];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out numbers[i]) || numbers[i] < 0) return null;
        if (bump == ShipKitBump.Major) return $"{numbers[0] + 1}.0.0";
        if (bump == ShipKitBump.Minor) return $"{numbers[0]}.{numbers[1] + 1}.0";
        return $"{numbers[0]}.{numbers[1]}.{numbers[2] + 1}";
    }

    public static BuildTarget Target(ShipKitPlatform platform)
    {
        switch (platform)
        {
            case ShipKitPlatform.Windows: return BuildTarget.StandaloneWindows64;
            case ShipKitPlatform.Linux: return BuildTarget.StandaloneLinux64;
            case ShipKitPlatform.Mac: return BuildTarget.StandaloneOSX;
            default: return BuildTarget.WebGL;
        }
    }

    public static bool Supported(ShipKitPlatform platform)
    {
        var target = Target(platform);
        return BuildPipeline.IsBuildTargetSupported(BuildPipeline.GetBuildTargetGroup(target), target);
    }

    public static string VersionFolder(ShipKitSettings settings, string version)
    {
        var output = string.IsNullOrWhiteSpace(settings.outputFolder) ? "Builds" : settings.outputFolder.Trim();
        return Path.GetFullPath(Path.Combine(ProjectFolder, output, version));
    }

    public static string Folder(ShipKitSettings settings, string version, ShipKitPlatform platform)
    {
        return Path.Combine(VersionFolder(settings, version), platform.ToString().ToLowerInvariant());
    }

    public static string[] Scenes()
    {
        return EditorBuildSettings.scenes.Where(s => s.enabled && !string.IsNullOrEmpty(s.path)).Select(s => s.path).ToArray();
    }

    // Builds every ticked platform and pushes each one to its itch.io channel, the editor waits until it's done
    public static ShipKitRun Run(ShipKitSettings settings, bool build, bool push)
    {
        var run = new ShipKitRun { push = push };
        var targets = settings.targets.Where(t => t.enabled).ToList();
        if (targets.Count == 0) return Fail(run, "Tick at least one platform");
        if (push && !settings.HasItchTarget) return Fail(run, "Fill in the itch.io user and game to push");

        string butler = null;
        if (push)
        {
            butler = ShipKitButler.Find(settings.butlerPath);
            if (butler == null) return Fail(run, "butler wasn't found, press Get butler in the Ship Kit window");
        }

        var scenes = Scenes();
        if (build)
        {
            if (scenes.Length == 0) return Fail(run, "Add the game's scenes to the build (File -> Build Profiles) first");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return run;
            if (settings.bump != ShipKitBump.None)
            {
                var next = Bumped(Version, settings.bump);
                if (next == null) return Fail(run, $"Can't bump the version \"{Version}\", use numbers like 1.2.3");
                PlayerSettings.bundleVersion = next;
                AssetDatabase.SaveAssets();
            }
        }
        run.version = Version;

        var original = EditorUserBuildSettings.activeBuildTarget;
        // the platform the editor is on goes first, so it switches as few times as possible
        targets = targets.OrderByDescending(t => Target(t.platform) == original).ToList();

        foreach (var target in targets)
        {
            var result = new ShipKitResult
            {
                platform = target.platform,
                channel = Channel(target),
                folder = Folder(settings, run.version, target.platform)
            };
            run.results.Add(result);
            if (build) Build(settings, target.platform, result, scenes, run.version);
            else if (Directory.Exists(result.folder))
            {
                result.built = true;
                result.bytes = FolderSize(result.folder);
            }
            else result.error = $"There's no {run.version} build to push yet";
        }

        if (build && EditorUserBuildSettings.activeBuildTarget != original)
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildPipeline.GetBuildTargetGroup(original), original);

        if (push)
            for (int i = 0; i < run.results.Count; i++)
                if (run.results[i].built) Push(settings, butler, run.results[i], run.version);

        Save(run);
        Report(settings, run);
        return run;
    }

    static ShipKitRun Fail(ShipKitRun run, string error)
    {
        Debug.LogWarning($"Ship Kit: {error}");
        run.results.Add(new ShipKitResult { error = error, channel = "" });
        Save(run);
        return run;
    }

    static string Channel(ShipKitTarget target)
    {
        var channel = string.IsNullOrWhiteSpace(target.channel) ? target.platform.ToString().ToLowerInvariant() : target.channel.Trim().ToLowerInvariant();
        return channel.Replace(' ', '-');
    }

    static void Build(ShipKitSettings settings, ShipKitPlatform platform, ShipKitResult result, string[] scenes, string version)
    {
        var target = Target(platform);
        var group = BuildPipeline.GetBuildTargetGroup(target);
        if (!BuildPipeline.IsBuildTargetSupported(group, target))
        {
            result.error = $"{platform} Build Support isn't installed, add the module in Unity Hub";
            return;
        }

        if (Directory.Exists(result.folder)) Directory.Delete(result.folder, true);
        Directory.CreateDirectory(result.folder);

        bool fallback = PlayerSettings.WebGL.decompressionFallback;
        if (platform == ShipKitPlatform.WebGL && settings.webGLDecompressionFallback) PlayerSettings.WebGL.decompressionFallback = true;
        try
        {
            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                target = target,
                targetGroup = group,
                locationPathName = Location(result.folder, platform),
                options = settings.development ? BuildOptions.Development : BuildOptions.None
            };
            var report = BuildPipeline.BuildPlayer(options);
            result.buildSeconds = (float)report.summary.totalTime.TotalSeconds;
            if (report.summary.result != BuildResult.Succeeded)
            {
                result.error = report.summary.result == BuildResult.Cancelled ? "Cancelled" : $"Build failed with {report.summary.totalErrors} errors, see the Console";
                return;
            }
        }
        finally
        {
            PlayerSettings.WebGL.decompressionFallback = fallback;
        }

        MoveDoNotShip(result.folder, Path.Combine(VersionFolder(settings, version), "DoNotShip", platform.ToString().ToLowerInvariant()));
        result.bytes = FolderSize(result.folder);
        result.built = true;

        if (settings.zip)
        {
            result.zip = Path.Combine(VersionFolder(settings, version), $"{FileName(PlayerSettings.productName)}-{version}-{platform.ToString().ToLowerInvariant()}.zip");
            ShipKitZip.Create(result.folder, result.zip);
        }
    }

    static string Location(string folder, ShipKitPlatform platform)
    {
        var name = FileName(PlayerSettings.productName);
        switch (platform)
        {
            case ShipKitPlatform.Windows: return Path.Combine(folder, name + ".exe");
            case ShipKitPlatform.Linux: return Path.Combine(folder, name + ".x86_64");
            case ShipKitPlatform.Mac: return Path.Combine(folder, name + ".app");
            default: return folder;
        }
    }

    static string FileName(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name ?? "")
            builder.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        var clean = builder.ToString().Trim().TrimEnd('.');
        return clean.Length > 0 ? clean : "Game";
    }

    // Burst and IL2CPP leave debug folders next to the game that shouldn't be uploaded, they're kept beside the build instead
    static void MoveDoNotShip(string folder, string destination)
    {
        foreach (var directory in Directory.GetDirectories(folder))
        {
            var name = Path.GetFileName(directory);
            if (!DoNotShip.Any(name.EndsWith)) continue;
            Directory.CreateDirectory(destination);
            var to = Path.Combine(destination, name);
            if (Directory.Exists(to)) Directory.Delete(to, true);
            Directory.Move(directory, to);
        }
    }

    static long FolderSize(string folder)
    {
        return Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
    }

    static void Push(ShipKitSettings settings, string butler, ShipKitResult result, string version)
    {
        var target = $"{settings.ItchTarget}:{result.channel}";
        var started = DateTime.UtcNow;
        var job = ShipKitButler.Push(butler, result.folder, target, version);
        try
        {
            while (!job.Done)
            {
                job.Pump();
                float progress = Mathf.Max(0f, job.Progress);
                if (EditorUtility.DisplayCancelableProgressBar("Ship Kit", $"Pushing {result.platform} to {target}   {progress:P0}", progress)) job.Kill();
                Thread.Sleep(50);
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
        result.pushSeconds = (float)(DateTime.UtcNow - started).TotalSeconds;
        result.pushed = job.Ok;
        if (!job.Ok) result.error = job.Error;
        if (job.Log.Count > 0) Debug.Log($"Ship Kit: butler push {target}\n{string.Join("\n", job.Log)}");
    }

    static void Save(ShipKitRun run)
    {
        SessionState.SetString(LastRunKey, JsonUtility.ToJson(run));
    }

    static void Report(ShipKitSettings settings, ShipKitRun run)
    {
        var lines = run.results.Select(r => $"{r.platform}: {Describe(r, run.push)}");
        bool ok = run.results.All(r => r.built && (!run.push || r.pushed));
        var text = $"Ship Kit {run.version}\n{string.Join("\n", lines)}";
        if (run.push && run.results.Any(r => r.pushed)) text += $"\n{settings.PageUrl}";
        if (ok) Debug.Log(text);
        else Debug.LogWarning(text);
    }

    public static string Describe(ShipKitResult result, bool push)
    {
        var parts = new List<string>();
        if (result.built && result.buildSeconds > 0) parts.Add($"built {Size(result.bytes)} in {Seconds(result.buildSeconds)}");
        else if (result.built) parts.Add($"{Size(result.bytes)}");
        if (result.pushed) parts.Add($"pushed to {result.channel} in {Seconds(result.pushSeconds)}");
        if (!string.IsNullOrEmpty(result.error)) parts.Add(result.error);
        else if (push && result.built && !result.pushed) parts.Add("not pushed");
        return string.Join(", ", parts);
    }

    public static string Size(long bytes)
    {
        if (bytes >= 1024L * 1024L) return $"{bytes / (1024f * 1024f):0.0} MB";
        return $"{bytes / 1024f:0} KB";
    }

    static string Seconds(float seconds)
    {
        return seconds >= 90f ? $"{seconds / 60f:0.0} min" : $"{seconds:0} s";
    }

    // Unity -batchmode -quit -projectPath <project> -executeMethod ShipKitBuilder.CommandLine [-shipkit-nopush] [-shipkit-nobump]
    public static void CommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        var settings = ShipKitSettings.instance;
        var bump = settings.bump;
        if (args.Contains("-shipkit-nobump")) settings.bump = ShipKitBump.None;
        bool push = settings.push && !args.Contains("-shipkit-nopush");
        var run = Run(settings, true, push);
        settings.bump = bump;
        bool ok = run.results.Count > 0 && run.results.All(r => r.built && (!push || r.pushed));
        EditorApplication.Exit(ok ? 0 : 1);
    }
}

public static class ShipKitZip
{
    public static void Create(string folder, string zip)
    {
        if (File.Exists(zip)) File.Delete(zip);
        using (var stream = File.Create(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                var name = file.Substring(folder.Length).TrimStart('/', '\\').Replace('\\', '/');
                var entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
                using (var to = entry.Open())
                using (var from = File.OpenRead(file)) from.CopyTo(to);
            }
        }
    }

    public static void Extract(string zip, string folder)
    {
        var root = Path.GetFullPath(folder).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        using (var stream = File.OpenRead(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!path.StartsWith(root, StringComparison.Ordinal)) continue;
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(path);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var from = entry.Open())
                using (var to = File.Create(path)) from.CopyTo(to);
            }
        }
    }
}
