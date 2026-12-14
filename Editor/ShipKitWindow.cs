using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public class ShipKitWindow : EditorWindow
{
    Vector2 scroll;
    string butler;
    string butlerVersion;
    ShipKitJob login;
    GUIStyle noteStyle;

    [MenuItem("Window/Ship Kit")]
    static void Open()
    {
        GetWindow<ShipKitWindow>("Ship Kit");
    }

    void OnEnable()
    {
        EditorApplication.update += Tick;
        FindButler();
    }

    void OnDisable()
    {
        EditorApplication.update -= Tick;
    }

    void OnFocus()
    {
        FindButler();
    }

    void FindButler()
    {
        butler = ShipKitButler.Find(ShipKitSettings.instance.butlerPath);
        butlerVersion = ShipKitButler.Version(butler);
    }

    void Tick()
    {
        if (login == null || login.Done) return;
        login.Pump();
        Repaint();
    }

    void OnGUI()
    {
        if (noteStyle == null) noteStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
        var settings = ShipKitSettings.instance;
        scroll = EditorGUILayout.BeginScrollView(scroll);
        EditorGUI.BeginChangeCheck();
        VersionGUI(settings);
        PlatformsGUI(settings);
        OutputGUI(settings);
        ItchGUI(settings);
        if (EditorGUI.EndChangeCheck()) settings.Save();
        ActionsGUI(settings);
        LastRunGUI();
        EditorGUILayout.EndScrollView();
    }

    void VersionGUI(ShipKitSettings settings)
    {
        Header("Version");
        var version = EditorGUILayout.DelayedTextField("Version", PlayerSettings.bundleVersion);
        if (version != PlayerSettings.bundleVersion) PlayerSettings.bundleVersion = version.Trim();
        settings.bump = (ShipKitBump)EditorGUILayout.EnumPopup("Bump before build", settings.bump);
        if (settings.bump == ShipKitBump.None) return;
        var next = ShipKitBuilder.Bumped(PlayerSettings.bundleVersion, settings.bump);
        Note(next != null ? $"The next build will be {next}" : "Can't bump this version, use numbers like 1.2.3");
    }

    void PlatformsGUI(ShipKitSettings settings)
    {
        Header("Platforms");
        foreach (var target in settings.targets)
        {
            EditorGUILayout.BeginHorizontal();
            target.enabled = EditorGUILayout.ToggleLeft(Label(target.platform), target.enabled, GUILayout.Width(EditorGUIUtility.labelWidth - 4f));
            using (new EditorGUI.DisabledScope(!target.enabled || !settings.push))
                target.channel = EditorGUILayout.TextField(target.channel);
            EditorGUILayout.EndHorizontal();
            if (target.enabled && !ShipKitBuilder.Supported(target.platform))
                EditorGUILayout.HelpBox($"{Label(target.platform)} Build Support isn't installed for this Unity version, add the module in Unity Hub", MessageType.Warning);
        }
        if (settings.push) Note("The field next to each platform is the itch.io channel it's pushed to");
    }

    void OutputGUI(ShipKitSettings settings)
    {
        Header("Output");
        settings.outputFolder = EditorGUILayout.TextField("Folder", settings.outputFolder);
        Note($"Builds go to {settings.outputFolder}/<version>/<platform> in the project folder");
        settings.development = EditorGUILayout.Toggle("Development build", settings.development);
        settings.zip = EditorGUILayout.Toggle(new GUIContent("Zip each build", "Also saves a zip of every build next to it, for uploading somewhere by hand"), settings.zip);
        if (settings.targets.Any(t => t.platform == ShipKitPlatform.WebGL && t.enabled))
            settings.webGLDecompressionFallback = EditorGUILayout.Toggle(
                new GUIContent("WebGL fallback", "Builds WebGL with Decompression Fallback on, so the compressed build loads on any host including itch.io. Your Player Settings are put back afterwards"),
                settings.webGLDecompressionFallback);
    }

    void ItchGUI(ShipKitSettings settings)
    {
        Header("itch.io");
        settings.push = EditorGUILayout.Toggle("Push with butler", settings.push);
        if (!settings.push) return;

        settings.itchUser = EditorGUILayout.TextField("User", settings.itchUser);
        settings.itchGame = EditorGUILayout.TextField("Game", settings.itchGame);
        Note(settings.HasItchTarget ? settings.PageUrl : "Both are in the game's page address: user.itch.io/game");

        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.PrefixLabel("butler");
        GUILayout.Label(butler == null ? "Not found" : string.IsNullOrEmpty(butlerVersion) ? "Found" : butlerVersion);
        if (GUILayout.Button(butler == null ? "Get butler" : "Update", GUILayout.Width(80f)))
            Later(() =>
            {
                ShipKitButler.Download();
                FindButler();
            });
        if (GUILayout.Button("Locate...", GUILayout.Width(70f)))
        {
            var path = EditorUtility.OpenFilePanel("Find butler", "", Application.platform == RuntimePlatform.WindowsEditor ? "exe" : "");
            if (!string.IsNullOrEmpty(path))
            {
                settings.butlerPath = path;
                settings.Save();
                FindButler();
            }
            GUIUtility.ExitGUI();
        }
        EditorGUILayout.EndHorizontal();
        if (butler != null) Note(butler);
        else Note("Get butler downloads it from itch.io, or point Locate at one you already have");

        bool waiting = login != null && !login.Done;
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.PrefixLabel("Account");
        GUILayout.Label(waiting ? "Waiting for the browser..." : ShipKitButler.LoggedIn ? "Logged in" : "Not logged in");
        using (new EditorGUI.DisabledScope(butler == null))
        {
            if (waiting)
            {
                if (GUILayout.Button("Cancel", GUILayout.Width(80f))) login.Kill();
            }
            else if (ShipKitButler.LoggedIn)
            {
                if (GUILayout.Button("Log out", GUILayout.Width(80f))) ShipKitButler.Logout(butler);
            }
            else if (GUILayout.Button("Log in", GUILayout.Width(80f)))
            {
                login = ShipKitButler.Login(butler);
            }
        }
        EditorGUILayout.EndHorizontal();
        if (login != null && (waiting || !login.Ok) && login.Log.Count > 0)
            EditorGUILayout.HelpBox(string.Join("\n", login.Log.Skip(Mathf.Max(0, login.Log.Count - 6))), waiting ? MessageType.Info : MessageType.Warning);
        if (settings.targets.Any(t => t.platform == ShipKitPlatform.WebGL && t.enabled))
            Note("After the first WebGL push, tick \"This file will be played in the browser\" on the game's itch.io edit page");
    }

    void ActionsGUI(ShipKitSettings settings)
    {
        EditorGUILayout.Space(10f);
        bool blocked = EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer;
        using (new EditorGUI.DisabledScope(blocked))
        {
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(settings.push ? "Build and push" : "Build", GUILayout.Height(32f)))
                Later(() => ShipKitBuilder.Run(settings, true, settings.push));
            if (settings.push && GUILayout.Button(new GUIContent("Push only", $"Pushes the {PlayerSettings.bundleVersion} builds already in the output folder"), GUILayout.Width(90f), GUILayout.Height(32f)))
                Later(() => ShipKitBuilder.Run(settings, false, true));
            EditorGUILayout.EndHorizontal();
        }
        if (EditorApplication.isPlayingOrWillChangePlaymode) Note("Leave play mode to build");

        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Open builds folder"))
        {
            var folder = Path.GetDirectoryName(ShipKitBuilder.VersionFolder(settings, "x"));
            Directory.CreateDirectory(folder);
            EditorUtility.OpenWithDefaultApp(folder);
        }
        using (new EditorGUI.DisabledScope(!settings.push || !settings.HasItchTarget))
            if (GUILayout.Button("Open itch.io page")) Application.OpenURL(settings.PageUrl);
        EditorGUILayout.EndHorizontal();
    }

    void LastRunGUI()
    {
        var run = ShipKitBuilder.LastRun;
        if (run == null || run.results.Count == 0) return;
        Header(string.IsNullOrEmpty(run.version) ? "Last run" : $"Last run, {run.version}");
        foreach (var result in run.results)
        {
            bool general = string.IsNullOrEmpty(result.channel);
            bool ok = !general && result.built && (!run.push || result.pushed) && string.IsNullOrEmpty(result.error);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(EditorGUIUtility.IconContent(ok ? "console.infoicon.sml" : "console.erroricon.sml"), GUILayout.Width(18f), GUILayout.Height(18f));
            GUILayout.Label(general ? result.error : $"{Label(result.platform)}: {ShipKitBuilder.Describe(result, run.push)}", EditorStyles.wordWrappedLabel);
            if (result.built && Directory.Exists(result.folder) && GUILayout.Button("Show", GUILayout.Width(50f)))
                EditorUtility.RevealInFinder(result.folder);
            EditorGUILayout.EndHorizontal();
        }
    }

    void Later(Action action)
    {
        EditorApplication.delayCall += () =>
        {
            action();
            Repaint();
        };
    }

    static void Header(string title)
    {
        EditorGUILayout.Space(6f);
        EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
    }

    void Note(string text)
    {
        EditorGUILayout.BeginHorizontal();
        GUILayout.Space(EditorGUIUtility.labelWidth + 2f);
        GUILayout.Label(text, noteStyle);
        EditorGUILayout.EndHorizontal();
    }

    static string Label(ShipKitPlatform platform)
    {
        return platform == ShipKitPlatform.Mac ? "macOS" : platform.ToString();
    }
}
