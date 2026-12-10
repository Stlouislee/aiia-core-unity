using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Capabilities;
using LiveLink.Network;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiveLink.Unity.Tests
{
    public sealed class SceneScannerTests
    {
        private GameObject _root;
        private GameObject _child;
        private SceneScanner _scanner;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Root");
            _child = new GameObject("Child");
            _child.transform.SetParent(_root.transform);
            _scanner = new SceneScanner();
        }

        [TearDown]
        public void TearDown()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
        }

        [Test]
        public void Delta_DetectsScaleNameParentAndActiveChanges()
        {
            string initialId = _scanner.GetOrCreateUUID(_child);
            _scanner.ScanFullScene();

            _child.transform.localScale = new Vector3(2f, 2f, 2f);
            SyncPacket scaleDelta = _scanner.ScanDelta();
            Assert.IsTrue(scaleDelta.IsDelta);
            AssertDeltaContains(initialId, scaleDelta);
            _child.name = "Renamed";
            AssertDeltaContains(initialId, _scanner.ScanDelta());
            var newParent = new GameObject("NewParent");
            try
            {
                _child.transform.SetParent(newParent.transform);
                AssertDeltaContains(initialId, _scanner.ScanDelta());
                _child.SetActive(false);
                SyncPacket inactiveDelta = _scanner.ScanDelta();
                AssertDeltaContains(initialId, inactiveDelta);
                Assert.IsFalse(inactiveDelta.Objects.Single(x => x.UUID == initialId).Active);
            }
            finally { UnityEngine.Object.DestroyImmediate(newParent); }
        }

        [Test]
        public void Delta_EmitsRemovalAndIncrementsRevision()
        {
            string id = _scanner.GetOrCreateUUID(_child);
            _scanner.ScanFullScene();
            UnityEngine.Object.DestroyImmediate(_child);
            _child = null;
            _scanner.CleanupDestroyedObjects();
            SyncPacket delta = _scanner.ScanDelta();
            Assert.Contains(id, delta.RemovedObjectIds.ToArray());
            Assert.Greater(delta.Revision, 0);
        }

        [Test]
        public void FullSnapshotAfterObservation_DoesNotSwallowPendingRecoveryChanges()
        {
            string id = _scanner.GetOrCreateUUID(_child);
            _scanner.ScanFullScene();
            long initialRevision = _scanner.CurrentRevision;
            _child.name = "CommittedBeforeSnapshot";

            SceneDumpPacket snapshot = _scanner.ScanFullScene();
            SyncPacket recovery = _scanner.GetChangesSince(initialRevision);

            Assert.Greater(snapshot.Payload.Revision, initialRevision);
            Assert.IsTrue(recovery.Changes.Any(change =>
                change.Revision <= snapshot.Payload.Revision && change.EntityId == id));
            StringAssert.Contains("CommittedBeforeSnapshot", recovery.Changes.Single(change => change.EntityId == id).Data.ToString());
        }

        [Test]
        public void RecoveryChanges_PreserveUpdateDeleteRecreateAndLegacyViews()
        {
            string id = _scanner.GetOrCreateUUID(_child);
            _scanner.ScanFullScene();
            long initialRevision = _scanner.CurrentRevision;

            _child.name = "UpdatedBeforeDelete";
            SyncPacket update = _scanner.ScanDelta();
            UnityEngine.Object.DestroyImmediate(_child);
            _child = null;
            _scanner.CleanupDestroyedObjects();
            SyncPacket delete = _scanner.ScanDelta();

            var recreated = new GameObject("Recreated");
            recreated.transform.SetParent(_root.transform);
            _scanner.RegisterWithUUID(recreated, id);
            _child = recreated;
            SyncPacket recreate = _scanner.ScanDelta();

            SyncPacket recovery = _scanner.GetChangesSince(initialRevision);
            Assert.AreEqual(initialRevision, recovery.StartRevision);
            Assert.AreEqual(recreate.EndRevision, recovery.EndRevision);
            Assert.AreEqual(recovery.EndRevision, recovery.Revision);
            Assert.AreEqual(
                new[] { update.EndRevision, delete.EndRevision, recreate.EndRevision },
                recovery.Changes.Select(change => change.Revision).ToArray());
            CollectionAssert.AreEqual(
                new[] { "entity_changed", "entity_removed", "entity_changed" },
                recovery.Changes.Select(change => change.Operation).ToArray());
            Assert.IsTrue(recovery.Changes.All(change => change.EntityId == id));
            Assert.Contains(id, recovery.RemovedObjectIds.ToArray());
            Assert.AreEqual(2, recovery.Objects.Count(dto => dto.UUID == id));
        }

        [Test]
        public void SceneIdentity_IsScopedAndNewScannerOrResetChangesIncarnation()
        {
            SceneDumpPacket first = _scanner.ScanFullScene();
            string firstIncarnation = first.Payload.SceneIncarnationId;
            Assert.IsFalse(string.IsNullOrWhiteSpace(firstIncarnation));
            Assert.IsFalse(string.IsNullOrWhiteSpace(first.Payload.LogicalSceneId));
            StringAssert.Contains("transient", first.Payload.LogicalSceneId);
            Assert.AreEqual(first.Payload.LogicalSceneId, first.Payload.SceneId);
            Assert.AreEqual(SceneScanner.RuntimeEntityIdScope, first.Payload.EntityIdScope);
            Assert.IsFalse(_scanner.EntityIdsArePersistent);

            var otherScanner = new SceneScanner();
            Assert.AreNotEqual(firstIncarnation, otherScanner.ScanFullScene().Payload.SceneIncarnationId);

            _scanner.StartNewIncarnation();
            SceneDumpPacket reset = _scanner.ScanFullScene();
            Assert.AreNotEqual(firstIncarnation, reset.Payload.SceneIncarnationId);
            Assert.AreEqual(first.Payload.LogicalSceneId, reset.Payload.LogicalSceneId);
            Assert.AreEqual(0, reset.Payload.Revision);
            SyncPacket stale = _scanner.GetChangesSince(0, firstIncarnation);
            Assert.IsTrue(stale.SnapshotRequired);
            Assert.IsFalse(stale.IsDelta);
        }

        [Test]
        public void SceneReplacement_WithSameLogicalIdStartsNewIncarnation()
        {
            Scene original = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            Scene replacement = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                Scene active = original;
                var scanner = new SceneScanner(() => active) { SceneId = "shared-logical-scene" };
                SceneDumpPacket before = scanner.ScanFullScene();
                active = replacement;
                SceneDumpPacket after = scanner.ScanFullScene();

                Assert.AreNotEqual(original.handle, replacement.handle);
                Assert.AreNotEqual(before.Payload.SceneIncarnationId, after.Payload.SceneIncarnationId);
                Assert.AreEqual(before.Payload.LogicalSceneId, after.Payload.LogicalSceneId);
                Assert.AreEqual(0, after.Payload.Revision);
                Assert.IsTrue(scanner.GetChangesSince(0, before.Payload.SceneIncarnationId).SnapshotRequired);
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(replacement);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(original);
            }
        }

        [Test]
        public void SpawnDuplicateUuid_DoesNotInstantiateAnotherObject()
        {
            var manager = _root.AddComponent<LiveLinkManager>();
            manager.EnsureInitialized();
            var prefabs = (System.Collections.Generic.Dictionary<string, GameObject>)typeof(LiveLinkManager)
                .GetField("_prefabLookup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(manager);
            prefabs.Add("example", _child);
            manager.Scanner.RegisterWithUUID(_child, "existing");
            Scene scene = _root.scene;
            int rootCount = scene.rootCount;
            ResponsePacket result = manager.ExecuteCommandInternal(new CommandPacket
            {
                Type = "spawn",
                Payload = new JObject { ["prefab_key"] = "example", ["id"] = "existing" }
            });

            Assert.IsFalse(result.Success);
            Assert.IsFalse(result.OutcomeUnknown);
            Assert.AreEqual(rootCount, scene.rootCount);
            Assert.AreSame(_child, manager.Scanner.GetGameObjectByUUID("existing"));
        }

        [Test]
        public void SceneService_AttachesCommittedRevisionWithoutChangingMutationPayload()
        {
            _scanner.ScanFullScene();
            long previousRevision = _scanner.CurrentRevision;
            _child.name = "CommittedMutation";
            var service = new LiveLinkSceneCapabilityService(_scanner);

            CapabilityResult decorated = service.AttachCommittedRevision(
                CapabilityResult.Ok("{\"accepted\":true}"));
            JObject output = JObject.Parse(decorated.OutputJson);

            Assert.IsTrue(decorated.Success, decorated.ErrorMessage);
            Assert.IsTrue(output["accepted"].Value<bool>());
            Assert.Greater(output["committed_revision"].Value<long>(), previousRevision);
            Assert.AreEqual(_scanner.DeviceId, output["device_id"].Value<string>());
            Assert.AreEqual(_scanner.LogicalSceneId, output["logical_scene_id"].Value<string>());
            Assert.AreEqual(_scanner.SceneIncarnationId, output["scene_incarnation_id"].Value<string>());

            CapabilityResult failed = CapabilityResult.Error("unchanged", "failed");
            Assert.AreSame(failed, service.AttachCommittedRevision(failed));
        }

        [Test]
        public void SceneDelta_StaleIncarnationReturnsNamespaceScopedSnapshotRequest()
        {
            var service = new LiveLinkSceneCapabilityService(_scanner);
            CapabilityResult snapshot = service.InvokeAsync(
                LiveLinkSceneCapabilityService.ReadId, new JObject(), default).GetAwaiter().GetResult();
            JObject snapshotOutput = JObject.Parse(snapshot.OutputJson);
            string oldIncarnation = snapshotOutput["scene_incarnation_id"].Value<string>();
            long revision = snapshotOutput["revision"].Value<long>();
            _scanner.StartNewIncarnation();

            CapabilityResult stale = service.InvokeAsync(
                LiveLinkSceneCapabilityService.DeltaId,
                new JObject
                {
                    ["after_revision"] = revision,
                    ["logical_scene_id"] = snapshotOutput["logical_scene_id"].Value<string>(),
                    ["scene_incarnation_id"] = oldIncarnation
                },
                default).GetAwaiter().GetResult();
            JObject output = JObject.Parse(stale.OutputJson);

            Assert.IsTrue(stale.Success, stale.ErrorMessage);
            Assert.IsTrue(output["snapshot_required"].Value<bool>());
            Assert.IsFalse(output["is_delta"].Value<bool>());
            Assert.AreEqual(revision, output["start_revision"].Value<long>());
            Assert.AreNotEqual(oldIncarnation, output["scene_incarnation_id"].Value<string>());
            Assert.AreEqual(snapshotOutput["logical_scene_id"].Value<string>(), output["logical_scene_id"].Value<string>());
            Assert.IsFalse(output["objects"].Any());
            Assert.IsFalse(output["removed_object_ids"].Any());
            Assert.IsFalse(output["changes"].Any());
        }

        [Test]
        public void RegisterWithUUID_RejectsAliasingAnotherObject()
        {
            var other = new GameObject("Other");
            try
            {
                _scanner.RegisterWithUUID(_child, "stable-id");
                Assert.Throws<InvalidOperationException>(() => _scanner.RegisterWithUUID(other, "stable-id"));
            }
            finally { UnityEngine.Object.DestroyImmediate(other); }
        }

        [Test]
        public void InProcessProvider_DoesNotRequireMcpServer_AndEnforcesEffects()
        {
            var managerObject = new GameObject("Manager");
            try
            {
                var manager = managerObject.AddComponent<LiveLinkManager>();
                manager.EnsureInitialized();
                Assert.IsFalse(manager.IsMCPServerRunning);
                var readOnly = CapabilityCallContext.CreateInProcess(allowStateMutation: false, allowExternalSideEffects: false);
                Assert.IsTrue(manager.Capabilities.ListCapabilities(readOnly).Any(x => x.Id == "list_spawnable_objects"));
                CapabilityResult denied = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "spawn_object",
                    ArgumentsJson = "{\"prefab_key\":\"missing\"}",
                    Context = readOnly
                }, default).GetAwaiter().GetResult();
                Assert.IsFalse(denied.Success);
                Assert.AreEqual(CapabilityErrorCodes.PermissionDenied, denied.ErrorCode);

                CapabilityResult echo = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "livelink_echo",
                    ArgumentsJson = "{\"text\":\"local\",\"uppercase\":true}",
                    Context = readOnly
                }, default).GetAwaiter().GetResult();
                Assert.IsTrue(echo.Success, echo.ErrorMessage);
                Assert.IsTrue(echo.OutputJson.Contains("LOCAL"));
                Assert.IsNull(JObject.Parse(echo.OutputJson)["content"], "In-process dynamic invocation must not use an MCP envelope.");

                CapabilityResult sceneInfo = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "read_scene_info",
                    Context = readOnly
                }, default).GetAwaiter().GetResult();
                Assert.IsTrue(sceneInfo.Success, sceneInfo.ErrorMessage);
                Assert.IsNotNull(JObject.Parse(sceneInfo.OutputJson)["uri"]);
                Assert.IsNull(JObject.Parse(sceneInfo.OutputJson)["content"]);

                CapabilityResult missingGltf = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "spawn_gltf",
                    ArgumentsJson = "{}",
                    Context = CapabilityCallContext.CreateInProcess()
                }, default).GetAwaiter().GetResult();
                Assert.IsFalse(missingGltf.Success);
                Assert.AreEqual(CapabilityErrorCodes.Unavailable, missingGltf.ErrorCode);
                Assert.IsFalse(manager.IsMCPServerRunning);
            }
            finally { UnityEngine.Object.DestroyImmediate(managerObject); }
        }

        [Test]
        public void DeleteObjectCapability_EmitsTombstoneAndRevision()
        {
            var managerObject = new GameObject("DeleteCapabilityManager");
            try
            {
                var manager = managerObject.AddComponent<LiveLinkManager>();
                manager.EnsureInitialized();
                const string entityId = "delete-me";
                manager.Capabilities.SetApprovalProvider(new ApproveDelete());
                manager.Scanner.RegisterWithUUID(_child, entityId);
                var context = CapabilityCallContext.CreateInProcess();
                CapabilityResult snapshot = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "scene.read",
                    Context = context
                }, default).GetAwaiter().GetResult();
                long revision = JObject.Parse(snapshot.OutputJson)["revision"].Value<long>();
                CapabilityResult deleted = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "delete_object",
                    ArgumentsJson = "{\"uuid\":\"" + entityId + "\"}",
                    Context = context
                }, default).GetAwaiter().GetResult();
                Assert.IsTrue(deleted.Success, deleted.ErrorMessage);
                JObject committed = JObject.Parse(deleted.OutputJson);
                Assert.Greater(committed["committed_revision"].Value<long>(), revision);
                Assert.AreEqual(committed["scene_incarnation_id"].ToString(),
                    JObject.Parse(snapshot.OutputJson)["scene_incarnation_id"].ToString());
                CapabilityResult delta = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "scene.delta",
                    ArgumentsJson = "{\"after_revision\":" + revision + "}",
                    Context = context
                }, default).GetAwaiter().GetResult();
                JObject changes = JObject.Parse(delta.OutputJson);
                Assert.IsTrue(changes["removed_object_ids"].Values<string>().Contains(entityId));
                Assert.Greater(changes["revision"].Value<long>(), revision);
                Assert.IsTrue(changes["is_delta"].Value<bool>());
                Assert.AreEqual(revision, changes["start_revision"].Value<long>());
                Assert.AreEqual(changes["revision"].Value<long>(), changes["end_revision"].Value<long>());
                Assert.IsTrue(changes["changes"].Any(change =>
                    change["entity_id"].Value<string>() == entityId &&
                    change["operation"].Value<string>() == "entity_removed"));
            }
            finally { UnityEngine.Object.DestroyImmediate(managerObject); }
        }

        private sealed class ApproveDelete : IApprovalProvider
        {
            public Task<bool> ApproveAsync(CapabilityApprovalRequest request, CancellationToken cancellationToken)
            {
                return Task.FromResult(request.Descriptor.Id == "delete_object");
            }
        }

        [Test]
        public void SceneCapabilities_ReturnProtocolNeutralSnapshotAndDelta()
        {
            var managerObject = new GameObject("SceneCapabilityManager");
            try
            {
                var manager = managerObject.AddComponent<LiveLinkManager>();
                manager.EnsureInitialized();
                string id = manager.Scanner.GetOrCreateUUID(_child);
                CapabilityResult snapshot = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "scene.read",
                    Context = CapabilityCallContext.CreateInProcess(allowStateMutation: false, allowExternalSideEffects: false)
                }, default).GetAwaiter().GetResult();
                Assert.IsTrue(snapshot.Success, snapshot.ErrorMessage);
                JObject snapshotOutput = JObject.Parse(snapshot.OutputJson);
                long revision = snapshotOutput["revision"].Value<long>();
                Assert.IsFalse(string.IsNullOrWhiteSpace(snapshotOutput["scene_incarnation_id"].Value<string>()));
                Assert.AreEqual(SceneScanner.RuntimeEntityIdScope, snapshotOutput["entity_id_scope"].Value<string>());

                _child.name = "ObservedByCapability";
                CapabilityResult delta = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "scene.delta",
                    ArgumentsJson = "{\"after_revision\":" + revision + "}",
                    Context = CapabilityCallContext.CreateInProcess(allowStateMutation: false, allowExternalSideEffects: false)
                }, default).GetAwaiter().GetResult();
                Assert.IsTrue(delta.Success, delta.ErrorMessage);
                string output = delta.OutputJson;
                StringAssert.Contains("ObservedByCapability", output);
                StringAssert.Contains(id, output);
                JObject deltaOutput = JObject.Parse(output);
                Assert.IsNull(deltaOutput["content"], "Scene capabilities must not use an MCP response envelope.");
                Assert.AreEqual(revision, deltaOutput["start_revision"].Value<long>());
                Assert.AreEqual(deltaOutput["revision"].Value<long>(), deltaOutput["end_revision"].Value<long>());
                Assert.IsTrue(deltaOutput["changes"].Any(change => change["entity_id"].Value<string>() == id));
                StringAssert.Contains(snapshotOutput["scene_incarnation_id"].Value<string>(), output);
            }
            finally { UnityEngine.Object.DestroyImmediate(managerObject); }
        }

        private static void AssertDeltaContains(string id, SyncPacket delta)
        {
            Assert.IsTrue(delta.Objects.Any(x => x.UUID == id), "Expected object delta was not emitted.");
        }
    }
}
