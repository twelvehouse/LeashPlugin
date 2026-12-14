using Dalamud.Configuration;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Leash;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 5;

    public int Version { get; set; } = CurrentVersion;

    public List<ChainPreset> Presets { get; set; } = [];
    public string PresetDefault { get; set; } = string.Empty;

    public PhysicsSettings Physics { get; set; } = new();

    public EndSettings StartDefaults { get; set; } = new() { Bone = "j_kubi", Offset = new Vector3(0.03f, 0.05f, 0) };
    public EndSettings EndDefaults { get; set; } = new() { Bone = "j_te_l", Offset = new Vector3(0.05f, 0.035f, 0) };
    public float LengthDefault { get; set; } = 1.5f;
    public float HideDistanceDefault { get; set; } = 5f;

    public ChainPreset Preset(string name) => Presets.FirstOrDefault(p => p.Name == name) ?? Presets[0];

    public void Migrate()
    {
        if(Version < 4)
        {
            var fresh = new Configuration();
            (Presets, PresetDefault, Physics, StartDefaults, EndDefaults) = (fresh.Presets, fresh.PresetDefault, fresh.Physics, fresh.StartDefaults, fresh.EndDefaults);
        }
        Version = CurrentVersion;
        if(Presets.Count == 0)
            Presets = ChainPreset.Bundled();
    }
}

[Serializable]
public sealed class ChainPreset
{
    public string Name { get; set; } = "New preset";
    public uint ModelChara { get; set; }
    public string Links { get; set; } = string.Empty;
    public string Hidden { get; set; } = string.Empty;

    // Switched on in Penumbra's default collection while a chain is out: a draw object with no
    // game object resolves its files there.
    public List<ModEntry> Mods { get; set; } = [];

    public static List<ChainPreset> Bundled()
    {
        var assembly = typeof(ChainPreset).Assembly;
        return [.. assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Presets.") && n.EndsWith(".json"))
            .Order()
            .Select(n =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(n)!);
                return JsonConvert.DeserializeObject<ChainPreset>(reader.ReadToEnd())!;
            })];
    }
}

[Serializable]
public sealed class ModEntry
{
    public string Directory { get; set; } = string.Empty;
    public Dictionary<string, List<string>> Options { get; set; } = [];
}

[Serializable]
public sealed class PhysicsSettings
{
    public bool Enabled { get; set; } = true;
    public float Gravity { get; set; } = 16f;
    public float Damping { get; set; } = 0.08f;
    public int Iterations { get; set; } = 20;
    public bool Collide { get; set; }
    public float BodyScale { get; set; } = 1.15f;
}

[Serializable]
public sealed class EndSettings
{
    public string Bone { get; set; } = "j_kubi";
    public Vector3 Offset { get; set; }
    public Vector3 TiltDegrees { get; set; }
    public float Radius { get; set; }

    public EndSettings Clone() => (EndSettings)MemberwiseClone();
}

public static class BonePattern
{
    public static List<string> Expand(string pattern) =>
        [.. pattern.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).SelectMany(ExpandOne)];

    private static IEnumerable<string> ExpandOne(string item)
    {
        var match = Regex.Match(item, @"\{(\d+)-(\d+)\}");
        if(!match.Success)
            return [item];
        var (from, to) = (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value));
        var step = from <= to ? 1 : -1;
        return Enumerable.Range(0, Math.Abs(to - from) + 1)
            .Select(i => item[..match.Index] + (from + i * step) + item[(match.Index + match.Length)..])
            .SelectMany(ExpandOne);
    }
}
