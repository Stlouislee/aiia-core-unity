using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using GLTFast;
using LiveLink.Network;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace LiveLink.Gltf
{
    /// <summary>Registers the optional spawn_gltf capability when glTFast is installed.</summary>
    [UnityEngine.Scripting.Preserve]
    public static class LiveLinkGltfCapabilityProvider
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            LiveLinkGltfCapabilityAdapter.Register(SpawnLegacyAsync);
            LiveLinkGltfCapabilityAdapter.RegisterCapability(SpawnAsync);
        }

        private static async Task<CapabilityResult> SpawnAsync(
            LiveLinkManager manager,
            JObject args,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            args = args ?? new JObject();
            string url = args["url"]?.ToString();
            string dataBase64 = args["data_base64"]?.ToString();
            string sourceUriString = args["source_uri"]?.ToString();
            string name = args["name"]?.ToString();
            string parentUuid = args["parent_uuid"]?.ToString();
            string desiredUuid = args["id"]?.ToString();

            if (string.IsNullOrEmpty(url) && string.IsNullOrEmpty(dataBase64))
                return Error("Provide either 'url' or 'data_base64'.");

            Vector3 position = Vector3.zero;
            if (args["position"] is JArray positionArray && positionArray.Count >= 3)
                position = new Vector3((float)positionArray[0], (float)positionArray[1], (float)positionArray[2]);
            Quaternion rotation = Quaternion.identity;
            if (args["rotation"] is JArray rotationArray && rotationArray.Count >= 4)
                rotation = new Quaternion((float)rotationArray[0], (float)rotationArray[1], (float)rotationArray[2], (float)rotationArray[3]);
            Vector3 scale = Vector3.one;
            if (args["scale"] is JArray scaleArray && scaleArray.Count >= 3)
                scale = new Vector3((float)scaleArray[0], (float)scaleArray[1], (float)scaleArray[2]);

            GameObject parent = null;
            if (!string.IsNullOrEmpty(parentUuid))
            {
                parent = manager.Scanner.GetGameObjectByUUID(parentUuid);
                if (parent == null) return Error("Parent not found: " + parentUuid);
            }

            var root = new GameObject(string.IsNullOrEmpty(name) ? "glTF" : name);
            try
            {
                if (parent != null) root.transform.SetParent(parent.transform, true);
                root.transform.position = position;
                root.transform.rotation = rotation;
                root.transform.localScale = scale;

                var gltf = new GltfImport();
                bool loadSuccess;
                string sourceLabel;
                if (!string.IsNullOrEmpty(url))
                {
                    sourceLabel = url;
                    loadSuccess = await gltf.Load(url).ConfigureAwait(true);
                }
                else
                {
                    sourceLabel = "(memory glb)";
                    byte[] data;
                    try { data = Convert.FromBase64String(dataBase64); }
                    catch (FormatException)
                    {
                        UnityEngine.Object.Destroy(root);
                        return Error("data_base64 is not valid base64.");
                    }

                    Uri sourceUri = !string.IsNullOrEmpty(sourceUriString) &&
                        Uri.TryCreate(sourceUriString, UriKind.Absolute, out Uri parsed)
                        ? parsed
                        : new Uri("file:///memory.glb");
#pragma warning disable CS0618
                    loadSuccess = await gltf.LoadGltfBinary(data, sourceUri).ConfigureAwait(true);
#pragma warning restore CS0618
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (!loadSuccess)
                {
                    UnityEngine.Object.Destroy(root);
                    return Error("Failed to load glTF from " + sourceLabel);
                }

                bool instantiateSuccess = await gltf.InstantiateMainSceneAsync(root.transform).ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                if (!instantiateSuccess)
                {
                    UnityEngine.Object.Destroy(root);
                    return Error("Failed to instantiate glTF scene.");
                }

                string uuid = !string.IsNullOrEmpty(desiredUuid)
                    ? desiredUuid
                    : Guid.NewGuid().ToString("N").Substring(0, 12);
                manager.Scanner.RegisterWithUUID(root, uuid);
                manager.BroadcastPacket(PacketSerializer.Serialize(new ObjectSpawnedPacket
                {
                    UUID = uuid,
                    Prefab = "gltf",
                    Object = manager.CreateSceneObjectDTO(root, uuid)
                }));

                var responseData = new JObject
                {
                    ["uuid"] = uuid,
                    ["name"] = root.name,
                    ["source"] = !string.IsNullOrEmpty(url) ? url : "data_base64"
                };
                return Success("Object spawned", responseData);
            }
            catch (OperationCanceledException)
            {
                UnityEngine.Object.Destroy(root);
                throw;
            }
            catch (Exception ex)
            {
                UnityEngine.Object.Destroy(root);
                return Error(ex.Message);
            }
        }

        private static async Task<MCPResponse> SpawnLegacyAsync(LiveLinkManager manager, object id, JObject args)
        {
            CapabilityResult result = await SpawnAsync(manager, args, CancellationToken.None).ConfigureAwait(true);
            if (!result.Success) return Error(id, result.ErrorMessage);
            JObject output = JObject.Parse(result.OutputJson);
            return Success(
                id,
                output["message"]?.ToString() ?? "Object spawned",
                output["data"] as JObject ?? new JObject());
        }

        private static CapabilityResult Success(string message, JObject data)
        {
            return CapabilityResult.Ok(new JObject
            {
                ["message"] = message,
                ["data"] = data
            }.ToString(Formatting.None));
        }

        private static CapabilityResult Error(string message)
        {
            return CapabilityResult.Error(CapabilityErrorCodes.ExecutionFailed, message);
        }

        private static MCPResponse Success(object id, string message, JObject data)
        {
            return new MCPResponse
            {
                Id = id,
                Result = new
                {
                    content = new[]
                    {
                        new { type = "text", text = "Successfully executed spawn_gltf: " + message },
                        new { type = "text", text = "Data: " + data.ToString(Formatting.Indented) }
                    },
                    isError = false
                }
            };
        }

        private static MCPResponse Error(object id, string message)
        {
            return new MCPResponse
            {
                Id = id,
                Result = new
                {
                    content = new[] { new { type = "text", text = "Error executing spawn_gltf: " + message } },
                    isError = true
                }
            };
        }
    }
}
