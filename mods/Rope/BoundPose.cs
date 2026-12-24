using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Game.Building;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Locks;

namespace Rope;

/// <summary>
/// Build the restrained poses in model space from the wearer’s rig. Furniture keeps its own world orientation.
/// </summary>
internal sealed class BoundPose(RopeMod mod) : IPoseModifier
{
    /// <summary>
    /// The render workers share read-only poses, one per skeleton.
    /// </summary>
    readonly ConditionalWeakTable<SkeletonRig, BonePose> _ground = new();

    /// <summary>
    /// Straight pose offset from the sleep node onto the mattress.
    /// </summary>
    readonly ConditionalWeakTable<SkeletonRig, BonePose> _bed = new();

    /// <summary>
    /// Knees bent, shins resting on the cage floor.
    /// </summary>
    readonly ConditionalWeakTable<SkeletonRig, BonePose> _cage = new();

    /// <summary>
    /// CharacterFeed.DrawKey reserves the upper byte for the world epoch.
    /// </summary>
    RopeView? Wearer(long characterKey)
    {
        long key = (characterKey & 0x00ff_ffff_ffff_ffffL) - 1;
        var id = new CharacterId((int)(key >> 32), (int)key);
        return mod.Views.TryGetValue(id, out var view) && view.Bound ? view : null;
    }

    /// <summary>
    /// Refresh the bone attachments with the same pose as the body.
    /// </summary>
    public bool NeedsRepose(long characterKey) => Wearer(characterKey) is not null;

    /// <summary>
    /// Beds with a floor sleeping clip already have a centred marker.
    /// </summary>
    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        if (context.IsPortrait || Wearer(context.CharacterKey) is not { } wearer || context.Rig.Handle("Bip01") is null) return current;

        return wearer.Held switch
        {
            HeldState.Imprisoned => _cage.GetValue(context.Rig, static rig => Build(rig, HeldState.Imprisoned)),
            HeldState.Bed when !wearer.FloorBed => _bed.GetValue(context.Rig, static rig => Build(rig, HeldState.Bed)),
            _ => _ground.GetValue(context.Rig, static rig => Build(rig, HeldState.None))
        };
    }

    /// <summary>
    /// Align the full length of the body with the local floor. Use the height near the wearer on multistorey floors.
    /// </summary>
    internal static ModClipPose OnGround(World world, Vector3 at, float yaw)
    {
        float Height(float x, float z) => world.Walkability.GroundHeight(x, z, at.Y);

        var normal = PlacementCheck.GroundNormal(Height, new(at.X, at.Z), yaw, (new(-1.5f, -8), new(1.5f, 8)));
        var tilt = Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, normal), 1 + normal.Y));
        return new ModClipPose(at, tilt * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
    }

    /// <summary>
    /// The neutral rig has arms along the sides. Bring the lower legs together, point the feet and turn the head.
    /// </summary>
    static BonePose Build(SkeletonRig rig, HeldState held)
    {
        var pose = new BonePose(rig.BoneCount);
        bool kneel = held == HeldState.Imprisoned;
        var basis = kneel ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);

        // The bed marker sits beside the mattress (docs/game/locks.md, Lie spot). Allow space for the rope under the body.
        var root = held switch
        {
            HeldState.Bed => new Vector3(-11.8f, 8.25f, 0),
            HeldState.Imprisoned => new Vector3(0, 5.26f, 0),
            _ => new Vector3(0, 1.42f, 0)
        };

        foreach (int h in rig.Order)
        {
            var name = rig.ByHandle[h]!.Name;
            var turn = kneel ? Kneel(name) : Prone(name);

            pose.Set[h] = true;
            pose.Rotation[h] = basis * turn * Quaternion.Conjugate(rig.BindRotationInverse[h]);
            if (rig.Parent[h] < 0) pose.Position[h] = root;
        }

        return pose;
    }

    /// <summary>
    /// Keep the cheek clear of the ground and draw the ankles together.
    /// </summary>
    static Quaternion Prone(string name) => name switch
    {
        "Bip01 Neck" => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.49f) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, .42f),
        "Bip01 Head" => Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.48f),
        "Bip01 L Thigh" => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -.12f),
        "Bip01 R Thigh" => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .12f),
        "Bip01 L Foot" or "Bip01 R Foot" => Quaternion.CreateFromAxisAngle(Vector3.UnitX, .94f),
        _ => Quaternion.Identity
    };

    /// <summary>
    /// Fold the shins behind the knees. Keep the upper arms at the sides.
    /// </summary>
    static Quaternion Kneel(string name) => name switch
    {
        "Bip01 L Thigh" or "Bip01 R Thigh" => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.43f) * Prone(name),
        "Bip01 L Calf" or "Bip01 R Calf" => Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.57f),
        "Bip01 L Foot" or "Bip01 R Foot" => Quaternion.CreateFromAxisAngle(Vector3.UnitX, .95f),
        "Bip01 Head" => Quaternion.CreateFromAxisAngle(Vector3.UnitX, .24f),
        _ => Quaternion.Identity
    };
}
