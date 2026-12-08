// SPDX-License-Identifier: GPL-3.0-only
// Shared per-process HUD/particle/battle-line resources so live Presents never churn or recompile materials/shaders.

using Godot;

namespace OnslaughtRebuild.Host;

/// <summary>
/// Tracks process-shared Godot shaders and materials owned by view caches rather than by per-Present
/// <see cref="TransientHostView"/> subtrees. Every shared resource is released on Host shutdown before finalizers drain.
/// </summary>
internal static class HostSharedResources
{
    private static readonly HashSet<ulong> SharedIds = [];
    private static readonly Dictionary<CanvasItemMaterial.BlendModeEnum, CanvasItemMaterial> CanvasMaterials = [];

    /// <summary>Marks a cached resource as shared so <see cref="TransientHostView"/> leaves its lifetime to its cache.</summary>
    internal static T MarkShared<T>(T resource) where T : Resource
    {
        SharedIds.Add(resource.GetInstanceId());
        return resource;
    }

    internal static void UnmarkShared(Resource? resource)
    {
        if (resource is not null && GodotObject.IsInstanceValid(resource))
        {
            SharedIds.Remove(resource.GetInstanceId());
        }
    }

    internal static bool IsShared(Resource? resource) =>
        resource is not null && GodotObject.IsInstanceValid(resource) && SharedIds.Contains(resource.GetInstanceId());

    /// <summary>Returns a shared <see cref="CanvasItemMaterial"/> for the given blend mode (at most one per mode).</summary>
    internal static CanvasItemMaterial CanvasMaterial(CanvasItemMaterial.BlendModeEnum blendMode)
    {
        if (CanvasMaterials.TryGetValue(blendMode, out CanvasItemMaterial? existing) && GodotObject.IsInstanceValid(existing))
        {
            return existing;
        }

        var mat = new CanvasItemMaterial { BlendMode = blendMode };
        MarkShared(mat);
        CanvasMaterials[blendMode] = mat;
        return mat;
    }

    /// <summary>Drops all shared canvas materials and clears the shared registry at Host shutdown.</summary>
    internal static void ReleaseShared()
    {
        foreach (CanvasItemMaterial mat in CanvasMaterials.Values)
        {
            if (GodotObject.IsInstanceValid(mat))
            {
                mat.Dispose();
            }
        }

        CanvasMaterials.Clear();
        SharedIds.Clear();
    }
}
