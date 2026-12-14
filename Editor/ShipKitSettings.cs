using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public enum ShipKitPlatform
{
    Windows,
    Linux,
    Mac,
    WebGL
}

public enum ShipKitBump
{
    None,
    Patch,
    Minor,
    Major
}

[Serializable]
public class ShipKitTarget
{
    public ShipKitPlatform platform;
    public bool enabled;
    public string channel;

    public ShipKitTarget(ShipKitPlatform platform, bool enabled, string channel)
    {
        this.platform = platform;
        this.enabled = enabled;
        this.channel = channel;
    }
}

[FilePath("ProjectSettings/ShipKitSettings.asset", FilePathAttribute.Location.ProjectFolder)]
public class ShipKitSettings : ScriptableSingleton<ShipKitSettings>
{
    static readonly string[] DefaultChannels = { "windows", "linux", "mac", "html5" };

    public string itchUser = "";
    public string itchGame = "";
    public List<ShipKitTarget> targets = new List<ShipKitTarget>();
    public ShipKitBump bump = ShipKitBump.Patch;
    public string outputFolder = "Builds";
    public bool push = true;
    public bool zip;
    public bool development;
    public bool webGLDecompressionFallback = true;
    public string butlerPath = "";

    public bool HasItchTarget => !string.IsNullOrWhiteSpace(itchUser) && !string.IsNullOrWhiteSpace(itchGame);
    public string ItchTarget => $"{itchUser.Trim()}/{itchGame.Trim()}";
    public string PageUrl => $"https://{itchUser.Trim().ToLowerInvariant()}.itch.io/{itchGame.Trim()}";

    void OnEnable()
    {
        if (targets == null) targets = new List<ShipKitTarget>();
        foreach (ShipKitPlatform platform in Enum.GetValues(typeof(ShipKitPlatform)))
            if (targets.Find(t => t.platform == platform) == null)
                targets.Add(new ShipKitTarget(platform, platform == ShipKitPlatform.Windows, DefaultChannels[(int)platform]));
        targets.Sort((a, b) => a.platform.CompareTo(b.platform));
    }

    public void Save()
    {
        Save(true);
    }
}
