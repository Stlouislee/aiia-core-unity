using System;
using System.Collections.Generic;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Perception
{
    /// <summary>
    /// A controller ray in application space. This is not a Quest device pose.
    /// </summary>
    public sealed class ControllerRay
    {
        public float OriginX { get; set; }
        public float OriginY { get; set; }
        public float OriginZ { get; set; }
        public float DirectionX { get; set; }
        public float DirectionY { get; set; }
        public float DirectionZ { get; set; }
        public float MaxDistance { get; set; } = 10f;
    }

    public sealed class PointableEntity
    {
        public EntityRef Entity { get; set; }
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public float CenterZ { get; set; }
        public float Radius { get; set; }
    }

    /// <summary>
    /// Resolves a controller point to the closest entity sphere. A miss does not invent an EntityRef.
    /// </summary>
    public static class ControllerPointResolver
    {
        public static bool TryResolve(ControllerRay ray, IList<PointableEntity> entities, out EntityRef entity)
        {
            entity = null;
            if (ray == null || entities == null) return false;
            float length = (float)Math.Sqrt(ray.DirectionX * ray.DirectionX + ray.DirectionY * ray.DirectionY + ray.DirectionZ * ray.DirectionZ);
            if (length <= 0.0001f || ray.MaxDistance <= 0f) return false;
            float dx = ray.DirectionX / length;
            float dy = ray.DirectionY / length;
            float dz = ray.DirectionZ / length;
            float best = ray.MaxDistance;
            EntityRef bestEntity = null;
            for (int i = 0; i < entities.Count; i++)
            {
                PointableEntity candidate = entities[i];
                if (candidate == null || candidate.Entity == null || candidate.Radius <= 0f) continue;
                if (string.IsNullOrWhiteSpace(candidate.Entity.EntityId)) continue;
                float ox = ray.OriginX - candidate.CenterX;
                float oy = ray.OriginY - candidate.CenterY;
                float oz = ray.OriginZ - candidate.CenterZ;
                float b = dx * ox + dy * oy + dz * oz;
                float c = ox * ox + oy * oy + oz * oz - candidate.Radius * candidate.Radius;
                float discriminant = b * b - c;
                if (discriminant < 0f) continue;
                float root = (float)Math.Sqrt(discriminant);
                float distance = -b - root;
                if (distance < 0f) distance = -b + root;
                if (distance < 0f || distance > best) continue;
                best = distance;
                bestEntity = candidate.Entity;
            }
            if (bestEntity == null) return false;
            entity = bestEntity.Clone();
            return true;
        }
    }
}
