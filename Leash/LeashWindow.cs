using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Leash;

public sealed class LeashWindow : Window
{
    private const int FirstGPoseIndex = 200;

    private readonly Plugin _plugin;
    private readonly End _start = new();
    private readonly End _end = new();
    private Chain? _editing;
    private float _length;
    private float _hideDistance;
    private ChainPreset? _preset;

    private sealed class End
    {
        public ActorRef? Actor;
        public bool Locked;
        public EndSettings Settings = new();
        public string BoneFilter = string.Empty;
    }

    public LeashWindow(Plugin plugin) : base("Leash###leash_main")
    {
        _plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(560, 260), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public void OpenFor(IGameObject target)
    {
        if(_plugin.Manager.Find(target) is { } chain)
        {
            Edit(chain);
            return;
        }
        _editing = null;
        Reset(_start, _plugin.Objects.LocalPlayer, false, _plugin.Config.StartDefaults);
        Reset(_end, target, true, _plugin.Config.EndDefaults);
        (_length, _hideDistance) = (_plugin.Config.LengthDefault, _plugin.Config.HideDistanceDefault);
        _preset = _plugin.Config.Preset(_plugin.Config.PresetDefault);
        IsOpen = true;
    }

    public void OpenNew()
    {
        _editing = null;
        var player = _plugin.Objects.LocalPlayer;
        var target = _plugin.Targets.Target is { } t && Skeletons.IsHumanoid(t) ? t : null;
        Reset(_start, _plugin.IsGPosing ? null : player, false, _plugin.Config.StartDefaults);
        Reset(_end, target, false, _plugin.Config.EndDefaults);
        (_length, _hideDistance) = (_plugin.Config.LengthDefault, _plugin.Config.HideDistanceDefault);
        _preset = _plugin.Config.Preset(_plugin.Config.PresetDefault);
        IsOpen = true;
    }

    private void Edit(Chain chain)
    {
        _editing = chain;
        (_start.Actor, _start.Locked, _start.Settings) = (chain.Start, true, chain.StartSettings);
        (_end.Actor, _end.Locked, _end.Settings) = (chain.End, true, chain.EndSettings);
        (_length, _hideDistance) = (chain.SlackLength, chain.HideDistance);
        _preset = chain.Preset;
        IsOpen = true;
    }

    private static void Reset(End end, IGameObject? actor, bool locked, EndSettings defaults)
    {
        end.Actor = actor == null ? null : ActorRef.Of(actor);
        end.Locked = locked;
        end.Settings = defaults.Clone();
        end.BoneFilter = string.Empty;
    }

    public override void Draw()
    {
        if(_editing != null && !_plugin.Manager.Chains.Contains(_editing))
            _editing = null;

        DrawChainList();

        using(var table = ImRaii.Table("ends", 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.BordersInnerV))
        {
            if(table)
            {
                ImGui.TableNextColumn();
                DrawEnd("Start", _start);
                ImGui.TableNextColumn();
                DrawEnd("End", _end);
            }
        }

        ImGui.Spacing();
        DrawPreset();
        DrawLength();
        ImGui.Spacing();
        DrawActions();
    }

    private void DrawChainList()
    {
        var chains = _plugin.Manager.Chains;
        if(chains.Count == 0)
            return;
        foreach(var chain in chains)
        {
            using var id = ImRaii.PushId(chain.GetHashCode());
            if(ImGui.Selectable($"{chain.Start.Name}  -  {chain.End.Name}", chain == _editing))
                Edit(chain);
        }
        if(ImGui.Selectable("+ New leash", _editing == null))
            OpenNew();
        ImGui.Separator();
    }

    private void DrawEnd(string label, End end)
    {
        using var id = ImRaii.PushId(label);
        ImGui.TextDisabled(label);
        var width = ImGui.GetContentRegionAvail().X;

        ImGui.SetNextItemWidth(width);
        using(ImRaii.Disabled(end.Locked))
        {
            if(ImGui.BeginCombo("##actor", end.Actor?.Name ?? "Choose an actor"))
            {
                foreach(var actor in Candidates())
                    if(ImGui.Selectable($"{actor.Name.TextValue}##{actor.ObjectIndex}", end.Actor?.Is(actor) == true))
                        end.Actor = ActorRef.Of(actor);
                ImGui.EndCombo();
            }
        }

        var settings = end.Settings;
        var changed = false;
        ImGui.SetNextItemWidth(width);
        if(ImGui.BeginCombo("##bone", settings.Bone, ImGuiComboFlags.HeightLarge))
        {
            if(ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##filter", "Search", ref end.BoneFilter, 64);
            var actor = end.Actor?.Resolve(_plugin.Objects);
            foreach(var bone in Skeletons.BoneNames(actor).Where(b => b.Contains(end.BoneFilter, StringComparison.OrdinalIgnoreCase)))
            {
                if(ImGui.Selectable(bone, bone == settings.Bone))
                {
                    settings.Bone = bone;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        changed |= Drag3("Offset", settings.Offset, 0.001f, "%.3f", v => settings.Offset = v, width);
        changed |= Drag3("Tilt", settings.TiltDegrees, 0.5f, "%.1f°", v => settings.TiltDegrees = v, width);
        var radius = settings.Radius;
        ImGui.SetNextItemWidth(width - LabelWidth());
        if(ImGui.DragFloat("Radius", ref radius, 0.001f, 0, 1, "%.3f"))
        {
            settings.Radius = Math.Max(0, radius);
            changed = true;
        }

        if(changed && _editing != null)
            _plugin.RememberDefaults(_editing);
    }

    private void DrawLength()
    {
        var width = 360f;
        var x = (ImGui.GetWindowContentRegionMax().X - width) / 2;
        var field = width - ImGui.CalcTextSize("Hide distance").X - ImGui.GetStyle().ItemInnerSpacing.X;
        ImGui.SetCursorPosX(x);
        ImGui.SetNextItemWidth(field);
        var length = _length;
        var changed = ImGui.DragFloat("Chain length", ref length, 0.01f, 0.1f, 30, "%.2f m");
        ImGui.SetCursorPosX(x);
        ImGui.SetNextItemWidth(field);
        var hideDistance = _hideDistance;
        changed |= ImGui.DragFloat("Hide distance", ref hideDistance, 0.01f, 0.1f, 50, "%.2f m");
        if(!changed)
            return;
        _length = Math.Clamp(length, 0.1f, 30);
        _hideDistance = Math.Clamp(hideDistance, 0.1f, 50);
        if(_editing == null)
            return;
        (_editing.SlackLength, _editing.HideDistance) = (_length, _hideDistance);
        _plugin.RememberDefaults(_editing);
    }

    private void DrawPreset()
    {
        var presets = _plugin.Config.Presets;
        if(_preset == null || !presets.Contains(_preset))
            _preset = _plugin.Config.Preset(_plugin.Config.PresetDefault);
        var width = 360f;
        ImGui.SetCursorPosX((ImGui.GetWindowContentRegionMax().X - width) / 2);
        ImGui.SetNextItemWidth(width - ImGui.CalcTextSize("Hide distance").X - ImGui.GetStyle().ItemInnerSpacing.X);
        if(!ImGui.BeginCombo("Preset", _preset.Name))
            return;
        foreach(var preset in presets)
        {
            if(!ImGui.Selectable(preset.Name, preset == _preset))
                continue;
            _preset = preset;
            if(_editing != null)
            {
                _plugin.Manager.ChangePreset(_editing, preset);
                _plugin.RememberDefaults(_editing);
            }
        }
        ImGui.EndCombo();
    }

    private static bool Drag3(string label, Vector3 value, float speed, string format, Action<Vector3> set, float width)
    {
        ImGui.SetNextItemWidth(width - LabelWidth());
        if(!ImGui.DragFloat3(label, ref value, speed, 0, 0, format))
            return false;
        set(value);
        return true;
    }

    private static float LabelWidth() => ImGui.CalcTextSize("Offset").X + ImGui.GetStyle().ItemInnerSpacing.X * 2;

    private void DrawActions()
    {
        var buttonWidth = 160f;
        ImGui.SetCursorPosX((ImGui.GetWindowContentRegionMax().X - buttonWidth) / 2);
        if(_editing != null)
        {
            if(ImGui.Button("Unleash", new Vector2(buttonWidth, 0)))
            {
                _plugin.Manager.Remove(_editing);
                _editing = null;
                IsOpen = false;
            }
            else if(_editing.Error is { } bodyError)
                ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), bodyError);
            return;
        }

        var start = _start.Actor?.Resolve(_plugin.Objects);
        var end = _end.Actor?.Resolve(_plugin.Objects);
        using(ImRaii.Disabled(start == null || end == null))
        {
            if(ImGui.Button("Leash", new Vector2(buttonWidth, 0)) && start != null && end != null)
            {
                var chain = _plugin.Manager.Add(start, end, _preset!, _start.Settings.Clone(), _end.Settings.Clone(), _length, _hideDistance);
                if(chain != null)
                {
                    _plugin.RememberDefaults(chain);
                    Edit(chain);
                }
            }
        }
        if(_plugin.Manager.Error is { } error)
            ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), error);
    }

    private IEnumerable<IGameObject> Candidates() =>
        _plugin.Objects.Where(o => (!_plugin.IsGPosing || o.ObjectIndex >= FirstGPoseIndex) && Skeletons.IsHumanoid(o));
}
