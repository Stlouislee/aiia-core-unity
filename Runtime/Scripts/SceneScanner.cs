using System;
using System.Collections.Generic;
using AIIA.Core.Scenes;
using LiveLink.Network;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiveLink
{
    public enum ScanScope
    {
        WholeScene,
        TargetObjectOnly
    }

    /// <summary>
    /// Unity scene query and observation service. Instance IDs remain a local lookup detail.
    /// Scanner-generated UUIDs are incarnation-local, environment-specific ids, not stable asset
    /// or cross-session identities. Persisted objects need a separately registered durable id.
    /// </summary>
    public class SceneScanner
    {
        public const string RuntimeEntityIdScope = "incarnation_local";
        private const int RevisionCapacity = 1000;

        private sealed class Observation
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
            public string Name;
            public string ParentUuid;
            public bool Active;

            public bool HasChanged(Transform transform, string parentUuid, float threshold)
            {
                return Vector3.Distance(Position, transform.position) > threshold ||
                    Quaternion.Angle(Rotation, transform.rotation) > threshold ||
                    Vector3.Distance(Scale, transform.localScale) > threshold ||
                    !string.Equals(Name, transform.gameObject.name, StringComparison.Ordinal) ||
                    !string.Equals(ParentUuid, parentUuid, StringComparison.Ordinal) ||
                    Active != transform.gameObject.activeSelf;
            }

            public static Observation From(Transform transform, string parentUuid)
            {
                return new Observation
                {
                    Position = transform.position,
                    Rotation = transform.rotation,
                    Scale = transform.localScale,
                    Name = transform.gameObject.name,
                    ParentUuid = parentUuid,
                    Active = transform.gameObject.activeSelf
                };
            }
        }

        private readonly Dictionary<int, string> _instanceIdToUuid = new Dictionary<int, string>();
        private readonly Dictionary<string, GameObject> _uuidToGameObject = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, int> _uuidToInstanceId = new Dictionary<string, int>();
        private readonly Dictionary<string, Observation> _observations = new Dictionary<string, Observation>();
        private readonly Func<Scene> _resolveScene;
        private SceneRevisionLog _revisionLog = new SceneRevisionLog(RevisionCapacity);

        private ScanScope _scope = ScanScope.WholeScene;
        private Transform _targetRoot;
        private bool _includeInactive;
        private float _deltaThreshold = 0.001f;
        private string _deviceId = "local";
        private string _sceneIdOverride;
        private string _detectedLogicalSceneId = string.Empty;
        private int _sceneHandle;
        private bool _namespaceInitialized;

        public SceneScanner() : this(SceneManager.GetActiveScene) { }

        internal SceneScanner(Func<Scene> resolveScene)
        {
            _resolveScene = resolveScene ?? throw new ArgumentNullException(nameof(resolveScene));
        }

        public ScanScope Scope { get => _scope; set => _scope = value; }
        public Transform TargetRoot { get => _targetRoot; set => _targetRoot = value; }
        public bool IncludeInactive { get => _includeInactive; set => _includeInactive = value; }
        public float DeltaThreshold { get => _deltaThreshold; set => _deltaThreshold = value; }

        public string DeviceId
        {
            get => _deviceId;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? "local" : value;
                if (string.Equals(_deviceId, normalized, StringComparison.Ordinal)) return;
                _deviceId = normalized;
                if (_namespaceInitialized) StartNewIncarnation();
            }
        }

        /// <summary>Optional logical scene override. Null/empty selects Unity's saved/transient id.</summary>
        public string SceneId
        {
            get => _sceneIdOverride;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? null : value;
                if (string.Equals(_sceneIdOverride, normalized, StringComparison.Ordinal)) return;
                _sceneIdOverride = normalized;
                if (_namespaceInitialized) StartNewIncarnation();
            }
        }

        /// <summary>Saved scenes use their path; unsaved scenes are explicitly marked transient.</summary>
        public string LogicalSceneId
        {
            get
            {
                EnsureSceneNamespace();
                return _sceneIdOverride ?? _detectedLogicalSceneId;
            }
        }

        public string SceneIncarnationId { get; private set; } = NewIncarnationId();
        public string EntityIdScope => RuntimeEntityIdScope;
        public bool EntityIdsArePersistent => false;

        public long CurrentRevision
        {
            get
            {
                EnsureSceneNamespace();
                return _revisionLog.Revision;
            }
        }

        public IReadOnlyDictionary<string, GameObject> UUIDToGameObject => _uuidToGameObject;

        public string GetOrCreateUUID(GameObject obj)
        {
            if (obj == null) return null;
            int instanceId = obj.GetInstanceID();
            if (_instanceIdToUuid.TryGetValue(instanceId, out string existing)) return existing;

            string uuid;
            do { uuid = Guid.NewGuid().ToString("N").Substring(0, 12); }
            while (_uuidToGameObject.ContainsKey(uuid));
            RegisterWithUUID(obj, uuid);
            return uuid;
        }

        public GameObject GetGameObjectByUUID(string uuid)
        {
            if (string.IsNullOrEmpty(uuid)) return null;
            _uuidToGameObject.TryGetValue(uuid, out GameObject obj);
            return obj;
        }

        internal bool IsUuidRegistered(string uuid)
        {
            EnsureSceneNamespace();
            return _uuidToInstanceId.ContainsKey(uuid);
        }

        /// <summary>
        /// Registers an adapter-supplied id in this incarnation. Persisting that id and its object
        /// association outside the scanner is the caller's responsibility.
        /// </summary>
        public void RegisterWithUUID(GameObject obj, string uuid)
        {
            if (obj == null || string.IsNullOrWhiteSpace(uuid))
                throw new ArgumentException("A GameObject and non-empty UUID are required.");

            int instanceId = obj.GetInstanceID();
            if (_uuidToInstanceId.TryGetValue(uuid, out int previousId) && previousId != instanceId)
                throw new InvalidOperationException("UUID '" + uuid + "' is already registered to another object.");

            if (_instanceIdToUuid.TryGetValue(instanceId, out string previousUuid) && previousUuid != uuid)
            {
                _uuidToGameObject.Remove(previousUuid);
                _uuidToInstanceId.Remove(previousUuid);
            }

            _instanceIdToUuid[instanceId] = uuid;
            _uuidToGameObject[uuid] = obj;
            _uuidToInstanceId[uuid] = instanceId;
        }

        public void Unregister(GameObject obj)
        {
            if (obj == null) return;
            int instanceId = obj.GetInstanceID();
            if (_instanceIdToUuid.TryGetValue(instanceId, out string uuid))
            {
                _instanceIdToUuid.Remove(instanceId);
                _uuidToGameObject.Remove(uuid);
                _uuidToInstanceId.Remove(uuid);
                // Preserve Observation so the next ScanDelta emits the same single tombstone
                // for both websocket synchronization and revision-based recovery.
            }
        }

        /// <summary>Clears in-memory object observations without changing the scene history.</summary>
        public void Clear()
        {
            _instanceIdToUuid.Clear();
            _uuidToGameObject.Clear();
            _uuidToInstanceId.Clear();
            _observations.Clear();
        }

        /// <summary>
        /// Starts a fresh bounded history for a new scanner/session, reload, or explicit reset.
        /// Runtime object ids are discarded rather than pretending to remain stable.
        /// </summary>
        public void StartNewIncarnation()
        {
            Clear();
            _revisionLog = new SceneRevisionLog(RevisionCapacity);
            SceneIncarnationId = NewIncarnationId();
        }

        public SceneRevisionCursor GetRecoveryCursor()
        {
            EnsureSceneNamespace();
            return new SceneRevisionCursor
            {
                DeviceId = DeviceId,
                SceneId = LogicalSceneId,
                SceneIncarnationId = SceneIncarnationId,
                Revision = _revisionLog.Revision
            };
        }

        /// <summary>Observes a committed mutation and returns its read-your-writes cursor.</summary>
        public SceneRevisionCursor CaptureCommittedRevision()
        {
            ScanDelta();
            return GetRecoveryCursor();
        }

        public SceneDumpPacket ScanFullScene()
        {
            EnsureSceneNamespace();
            // A later full read must not consume changes without journaling them. An initial
            // snapshot can establish revision zero directly without flooding the bounded log.
            if (_observations.Count > 0) ScanDelta();
            Scene scene = _resolveScene();
            var packet = new SceneDumpPacket();
            packet.Payload.SceneName = scene.name;
            PopulateIdentity(packet.Payload);

            var allObjects = new List<SceneObjectDTO>();
            foreach (Transform root in GetRootObjects(false))
                ScanTransformRecursive(root, null, allObjects);

            packet.Payload.Objects = allObjects;
            packet.Payload.ObjectCount = allObjects.Count;
            packet.Payload.Revision = _revisionLog.Revision;
            return packet;
        }

        public SyncPacket ScanDelta()
        {
            EnsureSceneNamespace();
            long startRevision = _revisionLog.Revision;
            var changedObjects = new List<SceneObjectDTO>();
            var observed = new HashSet<string>(StringComparer.Ordinal);
            foreach (Transform root in GetRootObjects(true))
                ScanDeltaRecursive(root, changedObjects, observed);

            var removed = new List<string>();
            foreach (string uuid in _observations.Keys)
            {
                if (!observed.Contains(uuid)) removed.Add(uuid);
            }

            var orderedChanges = new List<SceneChange>(removed.Count + changedObjects.Count);
            foreach (string uuid in removed)
            {
                _observations.Remove(uuid);
                orderedChanges.Add(_revisionLog.Append(uuid, "entity_removed"));
            }

            foreach (SceneObjectDTO dto in changedObjects)
            {
                orderedChanges.Add(_revisionLog.Append(
                    dto.UUID, "entity_changed", JsonConvert.SerializeObject(dto)));
            }

            return CreateSyncPacket(changedObjects, removed, orderedChanges, startRevision);
        }

        /// <summary>
        /// Reads the bounded revision journal. SnapshotRequired tells clients to fetch a new
        /// authoritative scene dump when their requested history is no longer available.
        /// Changes is the lossless ordered view; objects/removes are only compatibility projections.
        /// </summary>
        public SyncPacket GetChangesSince(long afterRevision)
        {
            return GetChangesSince(afterRevision, null, null, null);
        }

        public SyncPacket GetChangesSince(long afterRevision, string expectedSceneIncarnationId)
        {
            return GetChangesSince(afterRevision, null, null, expectedSceneIncarnationId);
        }

        public SyncPacket GetChangesSince(
            long afterRevision,
            string expectedDeviceId,
            string expectedLogicalSceneId,
            string expectedSceneIncarnationId)
        {
            if (afterRevision < 0) throw new ArgumentOutOfRangeException(nameof(afterRevision));
            EnsureSceneNamespace();
            if ((!string.IsNullOrEmpty(expectedDeviceId) &&
                    !string.Equals(expectedDeviceId, DeviceId, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(expectedLogicalSceneId) &&
                    !string.Equals(expectedLogicalSceneId, LogicalSceneId, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(expectedSceneIncarnationId) &&
                    !string.Equals(expectedSceneIncarnationId, SceneIncarnationId, StringComparison.Ordinal)))
            {
                return CreateSnapshotRequiredPacket(afterRevision);
            }

            SceneDelta delta = _revisionLog.GetDelta(
                afterRevision, LogicalSceneId, DeviceId, SceneIncarnationId);
            if (delta.SnapshotRequired) return CreateSnapshotRequiredPacket(afterRevision);

            var changed = new List<SceneObjectDTO>();
            var removed = new List<string>();
            for (int i = 0; i < delta.Changes.Count; i++)
            {
                SceneChange change = delta.Changes[i];
                if (change.Operation == "entity_removed") removed.Add(change.EntityId);
                else if (change.Operation == "entity_changed")
                    changed.Add(JsonConvert.DeserializeObject<SceneObjectDTO>(change.DataJson));
            }
            return CreateSyncPacket(changed, removed, delta.Changes, delta.StartRevision);
        }

        private SyncPacket CreateSnapshotRequiredPacket(long afterRevision)
        {
            var packet = new SyncPacket
            {
                IsDelta = false,
                SnapshotRequired = true,
                StartRevision = afterRevision,
                EndRevision = _revisionLog.Revision,
                Revision = _revisionLog.Revision
            };
            PopulateIdentity(packet);
            return packet;
        }

        private SyncPacket CreateSyncPacket(
            List<SceneObjectDTO> changed,
            List<string> removed,
            IReadOnlyList<SceneChange> orderedChanges,
            long startRevision)
        {
            var changes = new List<SceneChangeDTO>(orderedChanges.Count);
            for (int i = 0; i < orderedChanges.Count; i++)
            {
                SceneChange change = orderedChanges[i];
                changes.Add(new SceneChangeDTO
                {
                    Revision = change.Revision,
                    EntityId = change.EntityId,
                    Operation = change.Operation,
                    Data = string.IsNullOrWhiteSpace(change.DataJson) ? new JObject() : JToken.Parse(change.DataJson)
                });
            }

            var packet = new SyncPacket
            {
                IsDelta = true,
                Objects = changed,
                RemovedObjectIds = removed,
                Changes = changes,
                StartRevision = startRevision,
                EndRevision = _revisionLog.Revision,
                Revision = _revisionLog.Revision
            };
            PopulateIdentity(packet);
            return packet;
        }

        private void PopulateIdentity(SceneDumpPayload payload)
        {
            payload.DeviceId = DeviceId;
            payload.SceneId = LogicalSceneId;
            payload.LogicalSceneId = LogicalSceneId;
            payload.SceneIncarnationId = SceneIncarnationId;
            payload.EntityIdScope = EntityIdScope;
        }

        private void PopulateIdentity(SyncPacket packet)
        {
            packet.DeviceId = DeviceId;
            packet.SceneId = LogicalSceneId;
            packet.LogicalSceneId = LogicalSceneId;
            packet.SceneIncarnationId = SceneIncarnationId;
            packet.EntityIdScope = EntityIdScope;
        }

        private void EnsureSceneNamespace()
        {
            Scene scene = _resolveScene();
            string logicalSceneId = DetectLogicalSceneId(scene);
            if (_namespaceInitialized &&
                (_sceneHandle != scene.handle ||
                 !string.Equals(_detectedLogicalSceneId, logicalSceneId, StringComparison.Ordinal)))
            {
                StartNewIncarnation();
            }

            _sceneHandle = scene.handle;
            _detectedLogicalSceneId = logicalSceneId;
            _namespaceInitialized = true;
        }

        private static string DetectLogicalSceneId(Scene scene)
        {
            if (!string.IsNullOrWhiteSpace(scene.path))
                return "unity_saved_scene:" + scene.path.Replace('\\', '/');
            return "unity_transient_scene:" + (string.IsNullOrEmpty(scene.name) ? "unnamed" : scene.name);
        }

        private static string NewIncarnationId()
        {
            return Guid.NewGuid().ToString("N");
        }

        private List<Transform> GetRootObjects(bool observeInactive)
        {
            var result = new List<Transform>();
            if (_scope == ScanScope.TargetObjectOnly)
            {
                if (_targetRoot != null) result.Add(_targetRoot);
                return result;
            }

            Scene scene = SceneManager.GetActiveScene();
            GameObject[] roots = scene.GetRootGameObjects();
            foreach (GameObject go in roots)
            {
                if (observeInactive || _includeInactive || go.activeInHierarchy)
                    result.Add(go.transform);
            }
            return result;
        }

        private void ScanTransformRecursive(Transform transform, string parentUuid, List<SceneObjectDTO> results)
        {
            if (transform == null) return;
            if (!_includeInactive && !transform.gameObject.activeInHierarchy) return;

            SceneObjectDTO dto = CreateDTO(transform, parentUuid);
            results.Add(dto);
            Observe(transform, dto.UUID, parentUuid);
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (_includeInactive || child.gameObject.activeInHierarchy)
                    ScanTransformRecursive(child, dto.UUID, results);
            }
        }

        private void ScanDeltaRecursive(
            Transform transform,
            List<SceneObjectDTO> changedObjects,
            ISet<string> observed)
        {
            if (transform == null) return;

            string uuid = GetOrCreateUUID(transform.gameObject);
            string parentUuid = transform.parent != null ? GetOrCreateUUID(transform.parent.gameObject) : null;
            observed.Add(uuid);

            bool hasChanged = !_observations.TryGetValue(uuid, out Observation previous) ||
                previous.HasChanged(transform, parentUuid, _deltaThreshold);
            if (hasChanged)
            {
                changedObjects.Add(CreateDTO(transform, parentUuid));
                Observe(transform, uuid, parentUuid);
            }

            // Traverse inactive branches in observation mode to detect activeSelf deactivation.
            for (int i = 0; i < transform.childCount; i++)
                ScanDeltaRecursive(transform.GetChild(i), changedObjects, observed);
        }

        private void Observe(Transform transform, string uuid, string parentUuid)
        {
            _observations[uuid] = Observation.From(transform, parentUuid);
        }

        private SceneObjectDTO CreateDTO(Transform transform, string parentUuid)
        {
            GameObject go = transform.gameObject;
            string uuid = GetOrCreateUUID(go);
            var children = new List<string>(transform.childCount);
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (IncludeInactive || child.gameObject.activeInHierarchy)
                    children.Add(GetOrCreateUUID(child.gameObject));
            }

            return new SceneObjectDTO
            {
                UUID = uuid,
                ParentUUID = parentUuid,
                Name = go.name,
                Active = go.activeSelf,
                Layer = go.layer,
                Tag = go.tag,
                Children = children,
                Transform = new TransformDTO
                {
                    Position = new[] { transform.position.x, transform.position.y, transform.position.z },
                    Rotation = new[] { transform.rotation.x, transform.rotation.y, transform.rotation.z, transform.rotation.w },
                    Scale = new[] { transform.localScale.x, transform.localScale.y, transform.localScale.z }
                }
            };
        }

        public List<SceneObjectDTO> GetSceneObjects(bool includeInactive)
        {
            var result = new List<SceneObjectDTO>();
            var snapshot = new List<GameObject>(_uuidToGameObject.Values);
            foreach (GameObject obj in snapshot)
            {
                if (obj != null && (includeInactive || obj.activeInHierarchy))
                {
                    string parentUuid = obj.transform.parent != null
                        ? GetOrCreateUUID(obj.transform.parent.gameObject)
                        : null;
                    result.Add(CreateDTO(obj.transform, parentUuid));
                }
            }
            return result;
        }

        public void CleanupDestroyedObjects()
        {
            var toRemove = new List<string>();
            foreach (KeyValuePair<string, GameObject> pair in _uuidToGameObject)
            {
                if (pair.Value == null) toRemove.Add(pair.Key);
            }

            foreach (string uuid in toRemove)
            {
                _uuidToGameObject.Remove(uuid);
                if (_uuidToInstanceId.TryGetValue(uuid, out int instanceId))
                {
                    _uuidToInstanceId.Remove(uuid);
                    _instanceIdToUuid.Remove(instanceId);
                }
                // Keep Observation until ScanDelta emits entity_removed, then remove it there.
            }
        }
    }
}
