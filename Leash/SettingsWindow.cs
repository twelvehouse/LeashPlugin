using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Penumbra.Api.IpcSubscribers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Leash;

public sealed class SettingsWindow : Window
{
    private readonly Plugin _plugin;
    private Dictionary<string, string>? _modList;
    private ChainPreset? _selected;

    public SettingsWindow(Plugin plugin) : base("Leash Settings###leash_settings")
    {
        _plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(460, 300), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public override void OnOpen() => _modList = null;

    public override void Draw()
    {
        var config = _plugin.Config;
        var changed = false;

        if(ImGui.CollapsingHeader("Chain presets", ImGuiTreeNodeFlags.DefaultOpen))
            changed |= DrawPresets(config);

        if(ImGui.CollapsingHeader("Physics", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var p = config.Physics;
            var enabled = p.Enabled;
            if(ImGui.Checkbox("Simulate", ref enabled)) { p.Enabled = enabled; changed = true; }
            ImGui.SameLine();
            ImGui.TextDisabled("Off: the chain takes its resting shape every frame.");
            using(ImRaii.Disabled(!p.Enabled))
            {
                var gravity = p.Gravity;
                if(ImGui.DragFloat("Gravity", ref gravity, 0.1f, 0, 50, "%.1f")) { p.Gravity = gravity; changed = true; }
                var damping = p.Damping;
                if(ImGui.DragFloat("Damping", ref damping, 0.001f, 0, 1, "%.3f")) { p.Damping = damping; changed = true; }
                var iterations = p.Iterations;
                if(ImGui.DragInt("Stiffness", ref iterations, 0.2f, 1, 64)) { p.Iterations = iterations; changed = true; }
                var collide = p.Collide;
                if(ImGui.Checkbox("Avoid bodies", ref collide)) { p.Collide = collide; changed = true; }
                using(ImRaii.Disabled(!p.Collide))
                {
                    var scale = p.BodyScale;
                    if(ImGui.DragFloat("Body size", ref scale, 0.01f, 0.1f, 3, "%.2f")) { p.BodyScale = scale; changed = true; }
                }
            }
        }

        if(changed)
            _plugin.SaveConfig();
    }

    private bool DrawPresets(Configuration config)
    {
        var changed = false;
        if(_selected == null || !config.Presets.Contains(_selected))
            _selected = config.Preset(config.PresetDefault);

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 220);
        if(ImGui.BeginCombo("##preset", _selected.Name))
        {
            foreach(var option in config.Presets)
                if(ImGui.Selectable($"{option.Name}##{config.Presets.IndexOf(option)}", option == _selected))
                    _selected = option;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if(ImGui.Button("New"))
        {
            _selected = new ChainPreset { Name = UniqueName(config, "New preset") };
            config.Presets.Add(_selected);
            changed = true;
        }
        ImGui.SameLine();
        if(ImGui.Button("Duplicate"))
        {
            var copy = Copy(_selected);
            copy.Name = UniqueName(config, _selected.Name);
            config.Presets.Add(copy);
            _selected = copy;
            changed = true;
        }
        ImGui.SameLine();
        var inUse = _plugin.Manager.Chains.Any(c => c.Preset == _selected);
        using(ImRaii.Disabled(config.Presets.Count == 1 || inUse))
        {
            if(ImGui.Button("Delete"))
            {
                config.Presets.Remove(_selected);
                _selected = config.Presets[0];
                changed = true;
            }
        }

        var preset = _selected;
        var name = preset.Name;
        if(ImGui.InputText("Name", ref name, 64) && name.Length > 0 && config.Presets.All(p => p == preset || p.Name != name))
        {
            if(config.PresetDefault == preset.Name)
                config.PresetDefault = name;
            preset.Name = name;
            changed = true;
        }
        var model = (int)preset.ModelChara;
        if(ImGui.InputInt("ModelChara", ref model))
        {
            preset.ModelChara = (uint)Math.Max(0, model);
            changed = true;
        }
        var links = preset.Links;
        if(ImGui.InputText("Link bones", ref links, 512))
        {
            preset.Links = links;
            changed = true;
        }
        var hidden = preset.Hidden;
        if(ImGui.InputText("Hidden bones", ref hidden, 1024))
        {
            preset.Hidden = hidden;
            changed = true;
        }
        ImGui.TextDisabled("{1-45} expands to 1, 2, ... 45. Separate strands with ';'.");
        ImGui.TextDisabled("Mods are switched on temporarily in Penumbra's default collection while a chain is out.");
        changed |= DrawMods(preset.Mods);
        ImGui.TextDisabled("Changes apply to chains created after them.");
        return changed;
    }

    private static string UniqueName(Configuration config, string name)
    {
        var candidate = name;
        for(var i = 2; config.Presets.Any(p => p.Name == candidate); i++)
            candidate = $"{name} {i}";
        return candidate;
    }

    private static ChainPreset Copy(ChainPreset preset) => new()
    {
        Name = preset.Name,
        ModelChara = preset.ModelChara,
        Links = preset.Links,
        Hidden = preset.Hidden,
        Mods = [.. preset.Mods.Select(m => new ModEntry { Directory = m.Directory, Options = m.Options.ToDictionary(o => o.Key, o => o.Value.ToList()) })],
    };

    private bool DrawMods(List<ModEntry> mods)
    {
        var changed = false;
        try
        {
            _modList ??= new GetModList(_plugin.PluginInterface).Invoke();
        }
        catch(Exception)
        {
            ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "Penumbra is not available.");
            return false;
        }

        ModEntry? remove = null;
        foreach(var mod in mods)
        {
            using var id = ImRaii.PushId(mods.IndexOf(mod));
            var name = _modList.GetValueOrDefault(mod.Directory, mod.Directory);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 70);
            if(ImGui.BeginCombo("##mod", name.Length > 0 ? name : "Choose a mod", ImGuiComboFlags.HeightLarge))
            {
                foreach(var (directory, modName) in _modList.OrderBy(p => p.Value))
                {
                    if(ImGui.Selectable($"{modName}##{directory}", directory == mod.Directory))
                    {
                        mod.Directory = directory;
                        mod.Options.Clear();
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if(ImGui.Button("Remove"))
                remove = mod;

            changed |= DrawOptions(mod);
        }
        if(remove != null)
        {
            mods.Remove(remove);
            changed = true;
        }
        if(ImGui.Button("Add mod"))
        {
            mods.Add(new ModEntry());
            changed = true;
        }
        return changed;
    }

    private bool DrawOptions(ModEntry mod)
    {
        if(mod.Directory.Length == 0)
            return false;
        var groups = new GetAvailableModSettings(_plugin.PluginInterface).Invoke(mod.Directory, string.Empty);
        if(groups == null)
            return false;
        var changed = false;
        using var indent = ImRaii.PushIndent();
        foreach(var (group, (options, _)) in groups)
        {
            var current = mod.Options.GetValueOrDefault(group)?.FirstOrDefault() ?? "(mod default)";
            ImGui.SetNextItemWidth(220);
            if(ImGui.BeginCombo(group, current))
            {
                if(ImGui.Selectable("(mod default)", !mod.Options.ContainsKey(group)))
                {
                    mod.Options.Remove(group);
                    changed = true;
                }
                foreach(var option in options)
                {
                    if(ImGui.Selectable(option, option == current))
                    {
                        mod.Options[group] = [option];
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
        }
        return changed;
    }
}
