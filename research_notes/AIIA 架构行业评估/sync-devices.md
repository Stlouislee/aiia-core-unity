# AIIA scene revision、断线恢复与设备/Gateway 边界

## 单调 revision 是否足够；需要哪些 incarnation、持久化 ID 与恢复语义？

### Takeaway

不够。`SceneRevisionLog` 的进程内单调 revision、有界保留和 `snapshot_required` 是合理的 MVP 基础，但恢复游标必须把 revision 放在 `(device_id, logical_scene_id, scene_incarnation_id)` 命名空间内；仅靠数字无法区分重启、换场景或同名 scene 的不同历史。

### Cited Findings

- `SceneRevisionLog` 在单个对象内从 0 开始递增，容量默认 1000；超出保留窗口或请求未来 revision 时会要求 snapshot。这是短断线恢复而非永久事件日志，源码也明确说它不是 distributed event sourcing。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L31-L48)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L50-L103)
- 日志的 `Append` 不记录 device/scene；`GetDelta` 只在读取时附加调用者传入的 ID。`SceneScanner` 传入的是**当时** active scene 名称，因此同一个 scanner 跨 active-scene 变化时，旧 change 可以被标成新 scene。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L50-L62)[Source](../../Runtime/Scripts/SceneScanner.cs#L183-L196)
- `SyncPacket` 和 `SceneDumpPayload` 只有 device、scene、revision，没有 incarnation/epoch；UUID 由首次观察时生成并只保存在 scanner 的内存字典中。full scan 会再次调用 `GetOrCreateUUID`，所以它本身不提供跨 scene session 的持久 ID。[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L104-L123)[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L130-L151)[Source](../../Runtime/Scripts/SceneScanner.cs#L56-L85)
- 删除处理已有正确的 MVP 方向：`Unregister` 保留 observation，下一次 `ScanDelta` 发出 `entity_removed`；bounded journal 淘汰 tombstone 后由 snapshot 补齐，而不是要求 tombstone 永久保留。[Source](../../Runtime/Scripts/SceneScanner.cs#L115-L126)[Source](../../Runtime/Scripts/SceneScanner.cs#L153-L174)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L64-L67)
- `Clear()` 直接清 ID 映射和 observations，因此不能把它当作正常在线重同步操作：它不会先为旧观察对象补 tombstone。[Source](../../Runtime/Scripts/SceneScanner.cs#L129-L135)
- Orleans 的 location transparency 依赖独立于物理位置的**稳定逻辑身份**，grain reference 甚至可跨完整系统重启保持有效；这说明 location transparent context 的核心是身份与路由，而不是单调数字本身。[Source](https://learn.microsoft.com/en-us/dotnet/orleans/grains/grain-references)

### Inferences

- **最小必要协议字段：**snapshot、delta、恢复请求和 change 都应带 `device_id + logical_scene_id + scene_incarnation_id + revision`。incarnation 可用随机 UUID；每次 revision 从不可恢复状态重新开始时必须更换，不能靠 scene 名称自增猜测。[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L104-L151)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L14-L29)
- 重启时只有两种安全策略：**完整持久化**（ID 映射、当前 revision、恢复基线及需要的 journal），或**新 incarnation 从 0 开始并强制 snapshot**。只持久化裸 revision 会制造“数字连续但历史不同”的假连续性；只保存在线连接 session ID 也不够，因为 scene reload 本身也可能换历史。[Source](../../Runtime/Scripts/SceneScanner.cs#L56-L85)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L35-L48)
- 对象 ID 分两级即可：编辑器资产和需要跨会话引用的对象需要序列化到 scene/prefab 或独立注册表；纯运行时对象可以只在 incarnation 内稳定，但 ID 消失、重建或 incarnation 改变后，外部命令不得悄悄作用于同名的另一对象。[Source](../../Runtime/Scripts/SceneScanner.cs#L75-L113)
- scene incarnation 与 authority epoch 应分开：前者识别“这条 scene 历史是哪一代”，后者仅在 writer 可迁移/替换时 fencing 旧 writer。固定单设备权威、没有 failover 的 MVP 不必建设全局 lease 系统。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L31-L34)

### Gaps

- 本范围没有 scene reload、进程重启、同名 scene 重开或持久 ID 的集成证据，无法声称跨 session 恢复已实现。[Source](../../Runtime/Scripts/SceneScanner.cs#L56-L85)
- 没有定义目标掉线时长、场景变化率和最大对象数，因而不能给出“1000 条一定够/不够”的量化结论。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L39-L46)

## ordering、去重、read-your-writes、snapshot recovery 与 backpressure 如何闭环？

### Takeaway

当前日志内部有序，但 `SyncPacket` 转换丢失了逐条 revision 和 change 交错顺序。应保留有序 change 列表；snapshot 与订阅用一个 revision 水位合并，命令用独立 idempotency key，传输用有界、分类型 backpressure。

### Cited Findings

- `SceneDelta.Changes` 每项含 revision/entity/operation，但 `GetChangesSince` 将其拆成 `Objects` 和 `RemovedObjectIds` 两组，`SyncPacket` 又只保留末端 revision。同一恢复包内若有 update→delete 或 delete→recreate，调用方无法从 wire packet 还原原顺序和每项水位。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L14-L29)[Source](../../Runtime/Scripts/SceneScanner.cs#L199-L210)[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L130-L151)
- full snapshot 在遍历结束后附当前 revision；但没有 incarnation 或 snapshot/delta 汇合标记，单看 packet schema 无法证明接收方能安全合并晚到 snapshot、早到 delta 或重放包。[Source](../../Runtime/Scripts/SceneScanner.cs#L137-L150)[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L104-L151)
- `CommandPacket.RequestId` 只存在请求/响应关联字段，不能由此推导出去重；`RemoteCapabilityProvider` 也只是转发调用并缓存 discovery，不提供命令幂等记录或 read-your-writes revision。[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L176-L211)[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L257-L284)[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L30-L46)
- `RemoteCapabilityProvider` 的 discovery 是显式刷新、整表替换；没有 discovery version/staleness 元数据。它是 transport-neutral provider，不等于已有 scene 的恢复、去重和顺序语义。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L9-L23)[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L30-L46)
- Azure IoT device twin 的官方重连流程是先订阅通知、再取全量，并忽略 version 小于等于全量 version 的通知；同一资料还用 ETag/$version 处理并发与 retrieve/notification race。这可直接映射为 AIIA 的 snapshot/delta join 水位。[Source](https://learn.microsoft.com/en-us/azure/iot-hub/iot-hub-devguide-device-twins)
- ROS 2 QoS 将默认可靠通信、volatile durability、keep-last 队列与传感器数据的 best-effort、小队列区分开，说明“最新状态可合并”和“控制事件不可静默丢失”不必共享同一种队列策略。[Source](https://design.ros2.org/articles/qos.html)

### Inferences

- **先修 wire loss：**恢复接口直接返回有序 `changes[{revision, entity_id, operation, data}]`，包增加 `start_revision/end_revision`。不要继续只发两个分离数组；重复应用同一个 full-state change/tombstone 可设计为幂等，但跨 incarnation 的同 revision 必须拒绝。[Source](../../Runtime/Scripts/SceneScanner.cs#L199-L210)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L14-L29)
- **恢复握手：**先建立订阅并短暂缓存该 incarnation 的 delta，再取 revision=S 的 snapshot；以 snapshot 整体替换其 scope，丢弃 `revision<=S` 的包，依序应用 `>S` 的 change。发现空档、incarnation 不符或日志已淘汰时重新 snapshot，而不是把 tombstone 永久堆积。[Source](https://learn.microsoft.com/en-us/azure/iot-hub/iot-hub-devguide-device-twins)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L71-L103)
- **read-your-writes：**成功 mutation 应在权威端提交并扫描/记录后返回 `(incarnation, committed_revision)`。命令重试用 `(principal, target, idempotency_key)` 返回首次结果；`request_id` 可用于关联，但必须另有 dedupe 状态和生命周期。revision 只描述 scene 状态，不可替代副作用幂等键。[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L176-L211)[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L41-L46)
- **backpressure：**每连接一个串行发送器和有界队列；高频 transform 可按 entity 合并为 latest，删除、authority、恢复控制消息不得按同类 latest 方式静默丢弃。控制队列溢出时断开并明确要求 snapshot/resume，通常优于无限内存或阻塞 Unity frame。[Source](https://design.ros2.org/articles/qos.html)
- recovery/pull 的有界 journal 与实时/push 的客户端队列是两层：前者允许慢客户端重新 snapshot，后者限制即时发送压力；不要用扩大实时队列替代日志保留。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L64-L103)[Source](https://design.ros2.org/articles/qos.html)

### Gaps

- 没有客户端 apply 算法、重放测试和慢消费者指标，snapshot race、重复包与乱序包只能判定为“协议未证明”，不能声称已出现特定频率的生产故障。[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L130-L151)
- 本范围未给出命令超时后的真实副作用结果存储，因此不能承诺跨重连 exactly-once；现实目标应是重试全覆盖 + 权威端幂等。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L41-L46)

## outbound WSS Gateway 与场景权威的边界；哪些保留为 MVP？

### Takeaway

Unity/device 继续作为 scene 的唯一权威，outbound Gateway 负责认证连接、逻辑设备路由、会话/liveness 和恢复转发，不应默认变成第二份可写 scene。MVP 应保留单写者、bounded recovery 和主动 snapshot，推迟 durable multi-master、CRDT 和跨设备自动合并。

### Cited Findings

- `IRemoteCapabilityConnection` 仅定义 discover/invoke，`RemoteCapabilityProvider` 只缓存 discovery 并透传请求；本范围未包含真实 outbound WSS client、Gateway registry、resume token、认证绑定或权威转移机制。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L9-L46)
- `DeviceId` 在 scene packet 中只是可写字符串，`SceneRevisionLog` 注释声明 device authoritative，但 packet 没有 authority epoch、writer lease 或 expected revision。声明本身不是冲突防护。[Source](../../Runtime/Scripts/SceneScanner.cs#L67-L72)[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L130-L151)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L31-L34)
- discovery cache 没有在线状态、代际或失效信息；空缓存也只是合法初始值，所以“离线”“尚未发现”“没有 capability”需要由外层连接状态另行表达。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L22-L39)
- Azure IoT twin 的 version/ETag 说明版本适合做 optimistic concurrency 和重连去重，但其做法是“读取/通知按 version 调和”，不是凭版本号自动解决多写者冲突。[Source](https://learn.microsoft.com/en-us/azure/iot-hub/iot-hub-devguide-device-twins)

### Inferences

- **Gateway 必须负责：**验证 WSS 对端与每连接设备/用户凭证；把认证后的 logical device identity 绑定到连接而非信任 packet 自报；将 `aiia://device/...` 路由到当前连接；区分 connecting/live/reconnecting/stale；校验 scene incarnation、连接 session 和恢复游标；实施请求/发送配额与取消。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L9-L23)[Source](../../Runtime/Scripts/SceneScanner.cs#L67-L72)
- **Gateway 暂不应负责：**解释 transform 冲突、替离线设备接受任意 scene mutation、把两个 device 的同名 scene/entity 合并。若产品以后确需这些能力，再选择“cloud-authoritative scene”或明确的 per-scene writer lease，并给 mutation 加 `authority_epoch`（ fencing）与 optional `expected_revision`，不能隐式双权威。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L31-L34)[Source](https://learn.microsoft.com/en-us/azure/iot-hub/iot-hub-devguide-device-twins)
- 同一 device 的重连替换需要新连接 session/incarnation 代际，旧连接随后到达的包被拒绝。若没有迁移权威需求，不必持久化复杂 lease；只需保证当前活跃 writer 唯一和旧 session fenced。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L9-L23)[Source](../../Runtime/Scripts/Network/PacketSchemas.cs#L130-L151)
- 建议按风险分阶段：**P0** incarnation + 持久 ID 策略 + 有序恢复 change；**P1** snapshot/delta join + resume ack/配额 + mutation idempotency；**P2（仅确有需求）** durable journal、Gateway 离线缓存、writer failover/expected-revision CAS。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs)[Source](../../Runtime/Scripts/SceneScanner.cs#L153-L210)[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L9-L46)
- 合理 MVP 边界是：固定 Unity 进程和固定 device 单写者、short reconnect 命中 1000 条 journal、miss 后权威 snapshot、runtime ID 只在 incarnation 内使用。不能把该边界外的跨 scene session、旧设备重名恢复、多客户端可靠副作用和多主冲突标成已经完成。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L31-L103)[Source](../../Runtime/Scripts/SceneScanner.cs#L56-L85)

### Gaps

- 本范围没有真实 Gateway/WSS 实现或部署威胁模型，无法评价证书、token 轮换、重连风暴上限或 Gateway 高可用；上述是必需协议边界，不是对现有实现的完成度声明。[Source](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs#L9-L46)
- 没有多设备共同编辑同一 scene 的明确产品需求，因此当前不建议预设跨设备合并算法；先明确每条 scene/entity 的 authority owner 即可。[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L6-L12)[Source](../../Runtime/Core/Scenes/SceneStateContracts.cs#L31-L34)
