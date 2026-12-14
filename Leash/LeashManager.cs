using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Leash;

// A character as the object table holds it. The slot, id and name must all still match: GPose actors
// can share an id, and a slot is reused when its character leaves.
public sealed record ActorRef(int Index, ulong Id, string Name)
{
    public static ActorRef Of(IGameObject actor) => new(actor.ObjectIndex, actor.GameObjectId, actor.Name.TextValue);

    public IGameObject? Resolve(IObjectTable objects) =>
        objects[Index] is { } actor && actor.GameObjectId == Id && actor.Name.TextValue == Name ? actor : null;

    public bool Is(IGameObject actor) => actor.ObjectIndex == Index && actor.GameObjectId == Id;
}

public sealed class Chain(ActorRef start, ActorRef end, ChainPreset preset, EndSettings startSettings, EndSettings endSettings, float length, float hideDistance)
{
    public ActorRef Start { get; } = start;
    public ActorRef End { get; } = end;
    public ChainPreset Preset { get; set; } = preset;
    public EndSettings StartSettings { get; } = startSettings;
    public EndSettings EndSettings { get; } = endSettings;
    public float SlackLength { get; set; } = length;
    public float HideDistance { get; set; } = hideDistance;
    public bool Hidden { get; set; }
    public float? Length { get; set; }
    public List<ChainBody> Bodies { get; } = [];
    public ChainSim? Sim { get; set; }

    public string? Error => Bodies.Select(b => b.Error).FirstOrDefault(e => e != null);

    public bool Holds(IGameObject actor) => Start.Is(actor) || End.Is(actor);
}

public sealed unsafe class LeashManager(IDalamudPluginInterface pluginInterface, IObjectTable objects, Configuration config, IPluginLog log) : IDisposable
{
    private const string TempSource = "Leash";
    private const int TempKey = 0x1EA5;
    private const int TempPriority = 99;
    private const int MaxLinks = 600;
    private const float FloorClearance = 0.01f;
    private const float LengthEaseSeconds = 0.25f;

    private readonly List<Chain> _chains = [];
    private readonly List<Sphere> _colliders = [];
    private readonly Dictionary<string, int> _modUsers = [];
    private Guid? _modCollection;

    public IReadOnlyList<Chain> Chains => _chains;

    public string? Error { get; private set; }

    public Chain? Find(IGameObject actor) => _chains.FirstOrDefault(c => c.Holds(actor));

    public Chain? Add(IGameObject start, IGameObject end, ChainPreset preset, EndSettings startSettings, EndSettings endSettings, float length, float hideDistance)
    {
        var chain = new Chain(ActorRef.Of(start), ActorRef.Of(end), preset, startSettings, endSettings, length, hideDistance);
        UseMods(preset);
        if(!Grow(chain, (start.Position + end.Position) / 2))
        {
            ReleaseMods(preset);
            return null;
        }
        _chains.Add(chain);
        return chain;
    }

    public void ChangePreset(Chain chain, ChainPreset preset)
    {
        if(chain.Preset == preset)
            return;
        DisposeBodies(chain);
        ReleaseMods(chain.Preset);
        chain.Preset = preset;
        chain.Sim = null;
        UseMods(preset);
    }

    private static void DisposeBodies(Chain chain)
    {
        foreach(var body in chain.Bodies)
            body.Dispose();
        chain.Bodies.Clear();
    }

    private bool Grow(Chain chain, Vector3 at)
    {
        var body = ChainBody.Spawn(chain.Preset.ModelChara, at);
        if(body == null)
        {
            Error = $"Could not create model {chain.Preset.ModelChara}.";
            return false;
        }
        Error = null;
        chain.Bodies.Add(body);
        return true;
    }

    public void Remove(Chain chain)
    {
        if(!_chains.Remove(chain))
            return;
        DisposeBodies(chain);
        ReleaseMods(chain.Preset);
    }

    public void Clear()
    {
        foreach(var chain in _chains.ToList())
            Remove(chain);
    }

    public void UpdateAfterSkeletons(float dt)
    {
        foreach(var chain in _chains.ToList())
        {
            var start = chain.Start.Resolve(objects);
            var end = chain.End.Resolve(objects);
            if(start == null || end == null)
            {
                Remove(chain);
                continue;
            }
            if(chain.Bodies.Count == 0)
            {
                Grow(chain, (start.Position + end.Position) / 2);
                continue;
            }
            if(!chain.Bodies.All(body => body.TryPrepare(chain.Preset.Links, chain.Preset.Hidden)))
                continue;
            var startBody = Skeletons.Body(start);
            var endBody = Skeletons.Body(end);
            if(Skeletons.World(startBody, chain.StartSettings.Bone) is not { } a || Skeletons.World(endBody, chain.EndSettings.Bone) is not { } b)
                continue;
            var from = Exit(a, chain.StartSettings, b.Position);
            var to = Exit(b, chain.EndSettings, a.Position);

            var spacing = chain.Bodies[0].Spacing;
            var capacity = chain.Bodies[0].Capacity;
            var distance = Vector3.Distance(from, to);
            var hidden = distance > chain.HideDistance;
            if(hidden != chain.Hidden)
            {
                chain.Hidden = hidden;
                chain.Sim = null;
                chain.Length = null;
                foreach(var body in chain.Bodies)
                    body.SetVisible(!hidden);
            }
            if(hidden)
                continue;
            var length = chain.Length ?? chain.SlackLength;
            length += (chain.SlackLength - length) * (1 - MathF.Exp(-dt / LengthEaseSeconds));
            chain.Length = length;
            var count = Math.Clamp((int)MathF.Ceiling(length / spacing) + 1, 2, MaxLinks);
            var needed = (count + capacity - 1) / capacity;
            if(chain.Bodies.Count < needed)
            {
                Grow(chain, (from + to) / 2);
                continue;
            }
            while(chain.Bodies.Count > needed)
            {
                chain.Bodies[^1].Dispose();
                chain.Bodies.RemoveAt(chain.Bodies.Count - 1);
            }

            var physics = config.Physics;
            IReadOnlyList<Vector3> points;
            if(!physics.Enabled)
            {
                points = ChainShape.Hang(from, to, count, spacing);
                chain.Sim = null;
            }
            else
            {
                if(chain.Sim == null || chain.Sim.NeedsReset(from, to))
                    chain.Sim = new ChainSim(ChainShape.Hang(from, to, count, spacing), spacing);
                else
                    chain.Sim.Resize(count);

                _colliders.Clear();
                if(physics.Collide)
                {
                    Skeletons.AddColliders(startBody, physics.BodyScale, _colliders);
                    if(endBody != startBody)
                        Skeletons.AddColliders(endBody, physics.BodyScale, _colliders);
                }
                chain.Sim.Step(dt, from, to, Math.Min(start.Position.Y, end.Position.Y) + FloorClearance, _colliders, physics);
                points = chain.Sim.Points;
            }
            for(var k = 0; k < chain.Bodies.Count; k++)
                chain.Bodies[k].Pose(points, k * capacity);
        }
    }

    private static Vector3 Exit((Vector3 Position, Quaternion Rotation, float Scale) bone, EndSettings ring, Vector3 toward) =>
        Ring.Exit(bone.Position, bone.Rotation, ring.Offset * bone.Scale, ring.TiltDegrees, ring.Radius * bone.Scale, toward);

    private void UseMods(ChainPreset preset)
    {
        foreach(var mod in preset.Mods.Where(m => m.Directory.Length > 0))
        {
            var users = _modUsers.GetValueOrDefault(mod.Directory);
            _modUsers[mod.Directory] = users + 1;
            if(users == 0)
                SetMod(mod);
        }
    }

    private void ReleaseMods(ChainPreset preset)
    {
        foreach(var mod in preset.Mods.Where(m => m.Directory.Length > 0))
        {
            if(!_modUsers.TryGetValue(mod.Directory, out var users))
                continue;
            if(users > 1)
            {
                _modUsers[mod.Directory] = users - 1;
                continue;
            }
            _modUsers.Remove(mod.Directory);
            UnsetMod(mod.Directory);
        }
    }

    private void SetMod(ModEntry mod)
    {
        try
        {
            _modCollection ??= new GetCollection(pluginInterface).Invoke(ApiCollectionType.Default)?.Id;
            if(_modCollection is not { } id)
                return;
            var options = mod.Options.ToDictionary(o => o.Key, o => (IReadOnlyList<string>)o.Value);
            var result = new SetTemporaryModSettings(pluginInterface).Invoke(id, mod.Directory, false, true, TempPriority, options, TempSource, TempKey, string.Empty);
            if(result != PenumbraApiEc.Success)
                log.Warning($"[Leash] Penumbra temporary settings for {mod.Directory}: {result}");
        }
        catch(Exception e)
        {
            log.Warning($"[Leash] Penumbra unavailable: {e.Message}");
        }
    }

    private void UnsetMod(string directory)
    {
        if(_modCollection is not { } id)
            return;
        try
        {
            new RemoveTemporaryModSettings(pluginInterface).Invoke(id, directory, TempKey, string.Empty);
        }
        catch(Exception e)
        {
            log.Warning($"[Leash] Penumbra unavailable: {e.Message}");
        }
    }

    public void Dispose() => Clear();
}
