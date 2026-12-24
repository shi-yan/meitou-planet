using System;
using System.Numerics;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Combat;

namespace Zeppelin;

/// <summary>
/// One optional native building. Its post and the displayed building use the same local transform.
/// </summary>
internal sealed class BowMount(CombatSystem? combat, TurretGun? gun, Vector3 socket)
{
    /// <summary>
    /// Stable within this single-scout world, including while the crew changes.
    /// </summary>
    internal const string Key = "Zeppelin/scout/bow";

    /// <summary>
    /// The scout's forward direction is local negative X. A native turret faces positive Z.
    /// </summary>
    internal const float Forward = -MathF.PI / 2;

    /// <summary>
    /// The post this mod owns, shared only with the current operator.
    /// </summary>
    readonly CarriedTurret? _post = gun is null ? null : new CarriedTurret(Key, gun.BuildingId);

    /// <summary>
    /// Mounted building available to the renderer.
    /// </summary>
    internal string? Building => Mounted ? _post?.Building : null;

    /// <summary>
    /// A parked scout may exchange equipment independently of its occupants.
    /// </summary>
    internal bool Mounted { get; private set; }

    /// <summary>
    /// The operator currently assigned by this mount.
    /// </summary>
    CharacterId _operator = CharacterId.None;

    /// <summary>
    /// Rotate the building forward before applying the ship's world transform.
    /// </summary>
    internal static Matrix4x4 Local(Vector3 socket) => Matrix4x4.CreateRotationY(Forward) * Matrix4x4.CreateTranslation(socket);

    /// <summary>
    /// Change the loadout in the input phase, before combat selects a target.
    /// </summary>
    internal string Equip(World world, bool mount)
    {
        if (mount && (_post is null || combat?.TurretGuns is null)) return "No compatible crossbow";

        if (!mount) Release(world.Characters);
        Mounted = mount;
        return mount ? "Crossbow mounted" : "Socket empty";
    }

    /// <summary>
    /// Only relinquish an assignment made by this scout.
    /// </summary>
    internal void Release(CharacterTable table)
    {
        if (table.TryResolveNext(_operator, out int slot) && table.Cold(slot) is { } cold && cold.CarriedTurret == _post)
            cold.CarriedTurret = null;

        _operator = CharacterId.None;
    }

    /// <summary>
    /// Keep the combat cache aligned with the new tick pose. The engine checks medical and arm eligibility.
    /// </summary>
    internal void Sync(World world, CharacterId gunner, Vector3 position, float yaw)
    {
        var table = world.Characters;
        if (_operator != gunner) Release(table);
        if (!Mounted || _post is null || combat is null) return;

        var pose = Matrix4x4.CreateRotationY(yaw);
        pose.Translation = position;
        _post.Position = (Local(socket) * pose).Translation;
        _post.Yaw = yaw + Forward;
        combat.MoveTurret(Key, _post.Position, _post.Yaw);

        if (!table.TryResolveNext(gunner, out int slot) || table.Cold(slot) is not { } cold) return;
        if (cold.CarriedTurret is not null && cold.CarriedTurret != _post) return;

        cold.CarriedTurret = _post;
        _operator = gunner;
        if (cold.Gunning != Key || combat.TurretOf(Key)?.Angles is not { } angles) return;

        var (_, direction) = TurretRig.Barrel(gun!, angles, _post.Position, _post.Yaw);
        table.Next[slot].Yaw = MathF.Atan2(direction.X, direction.Z);
    }
}
