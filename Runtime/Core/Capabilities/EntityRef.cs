using System;

namespace AIIA.Core.Capabilities
{
    /// <summary>
    /// Application entity address. It is not a Unity object id and does not imply the entity
    /// still exists. Callers compare it; they do not resolve it inside AIIA.Core.
    /// </summary>
    public sealed class EntityRef
    {
        public string EntityId { get; set; } = string.Empty;
        public string SceneId { get; set; } = string.Empty;
        public string IncarnationId { get; set; } = string.Empty;
        public string RootId { get; set; } = string.Empty;
        public string DeviceId { get; set; } = "local";

        public EntityRef Clone()
        {
            return new EntityRef
            {
                EntityId = EntityId,
                SceneId = SceneId,
                IncarnationId = IncarnationId,
                RootId = RootId,
                DeviceId = DeviceId
            };
        }

        public bool SameEntity(EntityRef other)
        {
            if (other == null) return false;
            return string.Equals(EntityId ?? string.Empty, other.EntityId ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(SceneId ?? string.Empty, other.SceneId ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(IncarnationId ?? string.Empty, other.IncarnationId ?? string.Empty, StringComparison.Ordinal);
        }

        public bool IsWithinRoot(string rootId)
        {
            if (string.IsNullOrWhiteSpace(rootId)) return true;
            return string.Equals(RootId, rootId, StringComparison.Ordinal)
                || string.Equals(EntityId, rootId, StringComparison.Ordinal);
        }
    }
}
