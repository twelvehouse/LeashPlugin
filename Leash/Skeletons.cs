using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Leash;

public static unsafe class Skeletons
{
    private static readonly Dictionary<nint, Dictionary<string, int>> Indices = [];

    private static readonly (string Bone, float Radius)[] Volumes =
    [
        ("j_kao", 0.11f), ("j_sebo_c", 0.16f), ("j_sebo_b", 0.15f), ("j_sebo_a", 0.13f), ("j_kosi", 0.15f),
        ("j_mune_l", 0.09f), ("j_mune_r", 0.09f), ("j_sako_l", 0.08f), ("j_sako_r", 0.08f),
        ("j_ude_a_l", 0.07f), ("j_ude_a_r", 0.07f), ("j_ude_b_l", 0.05f), ("j_ude_b_r", 0.05f),
        ("j_asi_a_l", 0.09f), ("j_asi_a_r", 0.09f), ("j_asi_b_l", 0.07f), ("j_asi_b_r", 0.07f),
        ("j_asi_c_l", 0.06f), ("j_asi_c_r", 0.06f),
    ];

    public static CharacterBase* Body(IGameObject? actor)
    {
        if(actor == null || actor.Address == 0)
            return null;
        return (CharacterBase*)((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)actor.Address)->DrawObject;
    }

    public static bool IsHumanoid(IGameObject? actor)
    {
        var body = Body(actor);
        return body != null && body->GetModelType() == CharacterBase.ModelType.Human;
    }

    public static IReadOnlyList<string> BoneNames(IGameObject? actor)
    {
        var map = Map(Body(actor));
        return map == null ? [] : [.. map.OrderBy(p => p.Value).Select(p => p.Key)];
    }

    public static (Vector3 Position, Quaternion Rotation, float Scale)? World(CharacterBase* body, string bone)
    {
        var pose = Pose(body);
        var map = Map(body);
        if(pose == null || map == null || !map.TryGetValue(bone, out var index))
            return null;

        var t = pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.DontPropagate);
        var root = body->Skeleton->Transform;
        var rotation = new Quaternion(root.Rotation.X, root.Rotation.Y, root.Rotation.Z, root.Rotation.W);
        var scale = new Vector3(root.Scale.X, root.Scale.Y, root.Scale.Z);
        var position = new Vector3(root.Position.X, root.Position.Y, root.Position.Z)
            + Vector3.Transform(new Vector3(t->Translation.X, t->Translation.Y, t->Translation.Z) * scale, rotation);
        return (position, rotation * new Quaternion(t->Rotation.X, t->Rotation.Y, t->Rotation.Z, t->Rotation.W), root.Scale.X);
    }

    public static void AddColliders(CharacterBase* body, float scale, List<Sphere> into)
    {
        foreach(var (bone, radius) in Volumes)
            if(World(body, bone) is { } at)
                into.Add(new Sphere(at.Position, radius * at.Scale * scale));
    }

    private static hkaPose* Pose(CharacterBase* body)
    {
        if(body == null || body->Skeleton == null || body->Skeleton->PartialSkeletonCount == 0)
            return null;
        return body->Skeleton->PartialSkeletons[0].GetHavokPose(0);
    }

    private static Dictionary<string, int>? Map(CharacterBase* body)
    {
        var pose = Pose(body);
        if(pose == null || pose->Skeleton == null)
            return null;
        var key = (nint)pose->Skeleton;
        if(Indices.TryGetValue(key, out var map))
            return map;
        if(Indices.Count > 64)
            Indices.Clear();
        map = [];
        for(var i = 0; i < pose->Skeleton->Bones.Length; i++)
            map.TryAdd(pose->Skeleton->Bones[i].Name.String ?? string.Empty, i);
        Indices[key] = map;
        return map;
    }
}
