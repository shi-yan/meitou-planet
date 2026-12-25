using System;
using System.Collections.Generic;
using System.Numerics;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Zeppelin;

/// <summary>
/// Pick the four panniers in scout coordinates. All of them open the same native storage window.
/// </summary>
internal sealed class Cargo(ModContext context, Dictionary<string, float[]> pivots)
{
    /// <summary>
    /// Shared fixture key, independent of the scout's world position.
    /// </summary>
    internal const string Key = "Zeppelin/scout/cargo";

    /// <summary>
    /// Fallback display name for the inventory and target.
    /// </summary>
    internal const string Name = "Zeppelin cargo";

    /// <summary>
    /// Pannier centres exported alongside the flight pivots.
    /// </summary>
    readonly Vector3[] _centres = Array.ConvertAll(["PortForward", "PortAft", "StarboardForward", "StarboardAft"],
        (string key) => new Vector3(pivots[key]));

    /// <summary>
    /// Return only the nearest unobscured pack. Let ordinary selections and clicks elsewhere pass through.
    /// </summary>
    internal UiWorldObject? Pick(UiPickContext pick)
    {
        if (pick.Purpose != UiPickPurpose.Target || ScoutState.Visible(pick.Snapshot) is not { } state) return null;

        var inverse = Matrix4x4.CreateRotationY(-state.Yaw);
        var origin = Vector3.TransformNormal(pick.Origin - state.Position, inverse);
        var direction = Vector3.TransformNormal(pick.Direction, inverse);
        float best = float.PositiveInfinity;
        foreach (var centre in _centres)
        {
            float distance = Hull.BagDistance(origin, direction, centre);
            if (distance < best) best = distance;
        }

        if (!float.IsFinite(best) || pick.Obscured(best)) return null;

        return new UiWorldObject(Key, Name, pick.Origin + pick.Direction * best, best) { Quick = Open };
    }

    /// <summary>
    /// Open using the current selection as the game's container click does.
    /// </summary>
    internal void Open() => context.Interface.OpenContainer(Key);
}
