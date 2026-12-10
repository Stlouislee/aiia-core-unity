# A2A hosting transport decision

## Decision

Use a replaceable `IA2AHostingTransport`, not a mandatory .NET hosting framework on Quest/Android. The default is a small managed `TcpA2AHostingTransport` with no `System.Net.HttpListener`, ASP.NET Core, Kestrel or hosting-DI dependency. `A2AHostServer` still owns JSON-RPC parsing, authentication, principal-scoped tasks and responses.

`TcpA2AHostingTransport` supplies listener bind, per-client dispatch, a 64-connection ceiling, close/503-on-saturation and lifecycle cleanup. The host supplies HTTP/auth/resource deadlines. This is not a second protocol implementation or a claim of special purpose compliance on a headset.

`EmbeddedAgentRuntime.SetA2AHostingTransport(...)` permits an explicitly validated alternate transport (for example a future desktop MAF adapter) without changing capability, permission or principal mapping. Install it before hosting starts. A null/default selection keeps the managed-TCP behavior.

## Why not import MAF hosting into Quest now

On 2026-12-08, the official NuSpec files were read rather than inferred from release notes:

- `Microsoft.Agents.AI.Hosting.A2A` is a **preview** package, `1.28.0-preview.261106.1`, with **net8.0/net9.0/net10.0** dependency groups and substantial `Microsoft.Extensions.Hosting`/DI/OTel dependencies, not a `netstandard2.0` target.
- `Microsoft.Agents.AI.Hosting.A2A.AspNetCore` has the same net8/net9/net10 hosting restriction and adds `A2A.AspNetCore`.
- The `A2A` client/package at `1.0.0-preview4` targets **net8.0/net10.0**.

Official evidence:

- https://api.nuget.org/v3-flatcontainer/microsoft.agents.ai.hosting.a2a/1.28.0-preview.261106.1/microsoft.agents.ai.hosting.a2a.nuspec
- https://api.nuget.org/v3-flatcontainer/microsoft.agents.ai.hosting.a2a.aspnetcore/1.28.0-preview.261106.1/microsoft.agents.ai.hosting.a2a.aspnetcore.nuspec
- https://api.nuget.org/v3-flatcontainer/a2a/1.0.0-preview4/a2a.nuspec

A netstandard-compatible core model/runtime does not mean that an ASP.NET-hosted protocol server and its generic/lifetime/DI reflection patterns are supported on an Android/Quest IL2CPP device. Raw managed TCP may be the appropriate device transport, but it is **not** verified on an actual Quest either. There is currently no connected authorized device.

## Probe path

- **Now implemented:** replaceable interface, injectable server constructor, runtime setter and managed raw-TCP implementation, while preserving normal behavior and old constructor defaults.
- **Future on .NET 8/10 desktop:** probe an official MAF/official A2A client and ASP.NET-host backend behind the same transport ownership contract. Do not mix the preview hosting package into the Unity 1.3 dependency closure or imply full MAF completion.
- **On Quest:** separately verify bind/listen/stop, authentication, a complete turn, input/context continuation, ad-hoc frame pacing and pause/resume behavior before claiming support. If .NET hosting proves unsuitable for this target, use the device-to-Gateway link instead of inventing a third server stack.

The light transport is about low-dependency Unity/device hosting, not creating a parallel protocol. Official client/model types and state handling should be reused where their target and actual tests warrant it.

## Executed evidence

- **167 A2A tests passed**, including the previous 166 with the new `RecordingTransport` lifecycle test: start, stop, cleanup-on-dispose and port delegation.
- **32/32 official Unity EditMode tests and 16/16 official PlayMode tests passed**, in a new temporary validation project `%LOCALAPPDATA%\Temp\opencode\aiia-hosting-validation-fresh`.
- On 2026-12-09, the current tree passed **173 A2A tests, 196 Core tests, 21 Security tests and 5 ToolGeneration tests**, plus **32/32 EditMode and 19/19 PlayMode** in `%LOCALAPPDATA%\Temp\opencode\aiia-hosting-validation-dec09-retention`. Concurrent follow-up admission, cancellation-while-waiting, numeric IDs and bounded server/task/history retention now have targeted regressions. This still does not validate a device transport or full protocol coverage.

The first reused Unity project had only `.dll.meta` for Newtonsoft and no actual DLLs in its package cache. A fresh validation project restored the dependencies and passed instead of deleting or substituting the user cache. On 2026-12-09, another incomplete temporary cache was isolated from the package by restoring the **official Unity registry `com.unity.nuget.newtonsoft-json@3.2.1` package** to `%LOCALAPPDATA%\Temp\opencode\aiia-dec09-newtonsoft` and using `Validate-Unity.ps1 -NewtonsoftPackagePath` only for that project. No Newtonsoft shim or changed production dependency was used. This is an environment/cache observation, not a transport bug.

No commit, PR, GitHub issue closure, Quest device result or `v2.0.0` tag was created by this decision.
