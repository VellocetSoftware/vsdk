using UnityEngine;
using Vellocet.Sdk.Entities.Base;

namespace Vellocet.Sdk.Entities.Doors
{
    public static class DoorGeometry
    {
        public static bool TryGetLocalBounds(Transform root, Transform space, EntityMarker owner, out Bounds bounds)
        {
            bounds = default;
            var found = false;
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh && Owned(filter, owner))
                    Add(filter.sharedMesh.bounds, space.worldToLocalMatrix * filter.transform.localToWorldMatrix, ref bounds, ref found);
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (renderer.sharedMesh && Owned(renderer, owner))
                    Add(renderer.localBounds, space.worldToLocalMatrix * renderer.transform.localToWorldMatrix, ref bounds, ref found);
            // Collision-only brush doors are valid, too.
            if (!found)
                foreach (var collider in root.GetComponentsInChildren<Collider>(true))
                {
                    if (collider.isTrigger || !Owned(collider, owner))
                        continue;
                    if (collider is BoxCollider box)
                        Add(new Bounds(box.center, box.size), space.worldToLocalMatrix * box.transform.localToWorldMatrix, ref bounds, ref found);
                    else if (collider is MeshCollider mesh && mesh.sharedMesh)
                        Add(mesh.sharedMesh.bounds, space.worldToLocalMatrix * mesh.transform.localToWorldMatrix, ref bounds, ref found);
                    else
                        Add(collider.bounds, space.worldToLocalMatrix, ref bounds, ref found);
                }
            return found;
        }

        private static bool Owned(Component component, EntityMarker owner) => !owner || component.GetComponentInParent<EntityMarker>(true) == owner;

        public static void Add(Bounds source, Matrix4x4 matrix, ref Bounds target, ref bool found)
        {
            for (var i = 0; i < 8; i++)
            {
                var point = matrix.MultiplyPoint3x4(source.center + Vector3.Scale(source.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                if (!found)
                {
                    target = new Bounds(point, Vector3.zero);
                    found = true;
                }
                else
                    target.Encapsulate(point);
            }
        }
    }
}
