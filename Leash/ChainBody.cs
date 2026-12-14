using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.Quaternion;
using FFXIVClientStructs.Havok.Common.Base.Math.Vector;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Leash;

public sealed unsafe class ChainBody : IDisposable
{
    private readonly record struct Link(int Bone, Quaternion RestRotation, Vector3 RestDirection, Vector3 Scale);

    private CharacterBase* _chara;
    private Link[] _links = [];
    private int[] _hidden = [];

    private ChainBody(CharacterBase* chara) => _chara = chara;

    public bool Ready { get; private set; }

    public string? Error { get; private set; }

    public int Capacity => _links.Length;

    public void SetVisible(bool visible)
    {
        if(_chara != null)
            _chara->DrawObject.IsVisible = visible;
    }

    public float Spacing { get; private set; }

    public static ChainBody? Spawn(uint modelChara, Vector3 at)
    {
        var customize = default(CustomizeData);
        var equip = stackalloc EquipmentModelId[10];
        var chara = CharacterBase.Create(modelChara, &customize, equip, 0);
        if(chara == null)
            return null;

        chara->DrawObject.Object.Position = at;
        chara->DrawObject.Object.Rotation = Quaternion.Identity;
        chara->DrawObject.Object.Scale = Vector3.One;
        World.Instance()->AddChild(&chara->DrawObject.Object);
        chara->DrawObject.Object.OnAddedToWorld();
        chara->DrawObject.IsVisible = true;
        return new ChainBody(chara);
    }

    public bool TryPrepare(string strands, string hidden)
    {
        if(Ready)
            return true;
        if(Error != null)
            return false;
        var pose = Pose();
        if(pose == null)
            return false;

        var names = new Dictionary<string, int>();
        for(var i = 0; i < pose->Skeleton->Bones.Length; i++)
            names.TryAdd(pose->Skeleton->Bones[i].Name.String ?? string.Empty, i);

        var links = new List<Link>();
        var gaps = new List<float>();
        foreach(var strand in strands.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bones = BonePattern.Expand(strand);
            if(bones.Count < 2 || bones.Any(n => !names.ContainsKey(n)))
            {
                Error = $"Chain model lacks the link bones \"{strand}\" ({names.Count} bones). Is the mod in the settings installed?";
                return false;
            }
            var rest = bones.Select(n => Read(pose, names[n])).ToArray();
            for(var i = 0; i < rest.Length; i++)
            {
                var next = i < rest.Length - 1 ? rest[i + 1].Position - rest[i].Position : rest[i].Position - rest[i - 1].Position;
                if(i < rest.Length - 1)
                    gaps.Add(next.Length());
                var direction = next.LengthSquared() > 1e-12 ? Vector3.Normalize(next) : -Vector3.UnitY;
                links.Add(new Link(names[bones[i]], rest[i].Rotation, direction, rest[i].Scale));
            }
        }
        if(links.Count < 2)
        {
            Error = "No link bones set.";
            return false;
        }
        _links = [.. links];
        _hidden = [.. BonePattern.Expand(hidden).Where(names.ContainsKey).Select(n => names[n])];
        Spacing = gaps.Average();
        Ready = true;
        return true;
    }

    // The game culls a draw object by its own position, so the object sits at the middle of its part
    // and the links are written relative to it.
    public void Pose(IReadOnlyList<Vector3> points, int from)
    {
        var pose = Pose();
        if(pose == null || !Ready)
            return;
        var used = Math.Clamp(points.Count - from, 0, _links.Length);
        var hideAt = points[Math.Min(from, points.Count - 1)];
        var origin = used > 0 ? (points[from] + points[from + used - 1]) / 2 : hideAt;
        _chara->DrawObject.Object.Position = origin;

        for(var j = 0; j < _links.Length; j++)
        {
            var link = _links[j];
            if(j >= used)
            {
                Write(pose, link.Bone, hideAt - origin, Quaternion.Identity, new Vector3(0.0001f));
                continue;
            }
            var i = from + j;
            var step = i < points.Count - 1 ? points[i + 1] - points[i] : points[i] - points[i - 1];
            var direction = step.LengthSquared() > 1e-12 ? Vector3.Normalize(step) : -Vector3.UnitY;
            var rotation = Quaternion.Normalize(FromTo(link.RestDirection, direction) * link.RestRotation);
            Write(pose, link.Bone, points[i] - origin, rotation, link.Scale);
        }
        foreach(var bone in _hidden)
            Write(pose, bone, hideAt - origin, Quaternion.Identity, new Vector3(0.0001f));
    }

    private hkaPose* Pose()
    {
        if(_chara == null || _chara->Skeleton == null || _chara->Skeleton->PartialSkeletonCount == 0)
            return null;
        var pose = _chara->Skeleton->PartialSkeletons[0].GetHavokPose(0);
        return pose == null || pose->Skeleton == null ? null : pose;
    }

    private static (Vector3 Position, Quaternion Rotation, Vector3 Scale) Read(hkaPose* pose, int bone)
    {
        var t = pose->AccessBoneModelSpace(bone, hkaPose.PropagateOrNot.DontPropagate);
        return (new Vector3(t->Translation.X, t->Translation.Y, t->Translation.Z),
            new Quaternion(t->Rotation.X, t->Rotation.Y, t->Rotation.Z, t->Rotation.W),
            new Vector3(t->Scale.X, t->Scale.Y, t->Scale.Z));
    }

    private static void Write(hkaPose* pose, int bone, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var t = pose->AccessBoneModelSpace(bone, hkaPose.PropagateOrNot.DontPropagate);
        t->Translation = new hkVector4f { X = position.X, Y = position.Y, Z = position.Z, W = 1 };
        t->Rotation = new hkQuaternionf { X = rotation.X, Y = rotation.Y, Z = rotation.Z, W = rotation.W };
        t->Scale = new hkVector4f { X = scale.X, Y = scale.Y, Z = scale.Z, W = 1 };
    }

    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        var dot = Vector3.Dot(a, b);
        if(dot > 0.999999f)
            return Quaternion.Identity;
        if(dot < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, a);
            if(axis.LengthSquared() < 1e-6f)
                axis = Vector3.Cross(Vector3.UnitY, a);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1 + dot));
    }

    // Unlink from the render and world lists before freeing, as Briosis does for its props;
    // freeing alone left the object in a per-frame list and crashed the next frame.
    public void Dispose()
    {
        if(_chara == null)
            return;
        var chara = _chara;
        _chara = null;
        chara->CleanupRender();
        chara->Destroy();
    }
}
