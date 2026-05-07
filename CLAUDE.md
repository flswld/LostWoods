# LostWoods 项目说明（Claude 项目记忆）

## 维护约定

- 这个文件是"项目结构 + 长期约束 + 踩过的坑",不是会话流水账
- **判断标准**:三个月后开新会话,下一个 Claude(或下一次的我)需要知道这个吗?
- 大的改动(架构、依赖、关键配置、第三方资源本地化)结束后**及时更新这个文件**,中间过程/调试细节不写
- 优先记"为什么"和"踩过的坑",而非"做了什么"
- **更新时机由 Claude 主动判断**:用户已授权 Claude 在大改动结束后自行决定要不要更新 CLAUDE.md,不必每次都问

## 项目本质

迷失森林 Unity3D 客户端 —— 对接 hk4e-go 私服的 Genshin-like 客户端。

- **Unity 版本**：2022.3.62f3
- **Scripting Backend**：Standalone Mono / Android IL2CPP
- **Android 架构**：仅 ARM64（详见下面"平台兼容性"）
- **屏幕方向**：强制横屏（`AutoRotation` + 只允许 LandscapeLeft/Right,禁用所有 Portrait）
- **服务端默认地址**（开发用,Inspector 默认值）：`http://192.168.111.233:8080`
- **客户端版本号**：`LostWoodsDev3.2.0`(对应 hk4e-go 协议版本 320)

## 目录结构与 namespace

```
Assets/Scripts/
├── Game/                              namespace LostWoods.Game
│   ├── GlobalValue.cs                 玩家 Uid + Token 静态全局
│   ├── BigWorldMap.cs                 大地图开关 (M 键)
│   ├── Camera/
│   │   ├── CameraFollow.cs            主相机跟随玩家 + 鼠标视角
│   │   └── MapCameraPan.cs            地图相机拖拽缩放
│   ├── Entity/
│   │   ├── EntityManager.cs           BigWorld 场景实体生命周期 (核心)
│   │   ├── EntityView.cs              单个实体的轻量包装
│   │   ├── AvatarPrefabTable.cs       avatar_id → prefab 路径(StreamingAssets/Config csv)
│   │   ├── LocalAvatarMotionUploader.cs 本地角色运动 10Hz 上行 (班车机制)
│   │   └── MotionConverter.cs         Unity ↔ proto Vector/Euler 转换
│   └── Player/
│       ├── PlayerMover.cs             角色移动/跳跃/旋转
│       ├── HiddenToggle.cs            H 键切换替身隐身
│       ├── CursorLocker.cs              BigWorld 鼠标 + 视角锁定(按住左 Alt 释放)
│       ├── Mmd4mFace.cs               MMD 角色眨眼/表情
│       └── MmdLocalSpacePhysics.cs    MMD 物理本地空间替身(详见下面 MMD 物理章节)
├── UI/                                namespace LostWoods.UI
│   ├── LoginUi.cs                     登录界面控制器(账号密码输入)
│   ├── MainUi.cs                      BigWorld 主 UI + Ping HUD + 退出
│   ├── MpDialog.cs                    多人加入弹窗(代码构建)
│   ├── NicknameDialog.cs              首登昵称对话框(代码构建)
│   └── ReconnectOverlay.cs            重连横幅 IMGUI
├── Net/
│   ├── Client/                        namespace LostWoods.Net.Client
│   │   ├── Hk4eClient.cs              核心:登录状态机 + 重连
│   │   ├── Hk4eClientRunner.cs        MonoBehaviour 适配,主线程派发回调
│   │   ├── Hk4eCodec.cs               XOR + magic 帧 编码/解码
│   │   ├── CmdIdRegistry.cs           protobuf 类 ↔ cmdId 反射注册表
│   │   ├── DispatchHttp.cs            两步 HTTP dispatch (region list + cur region)
│   │   └── AccountLoginHttp.cs        两步账号登录 (apiLogin + v2Login)
│   ├── Crypto/                        namespace LostWoods.Net.Crypto
│   │   ├── Ec2b.cs                    ec2b key blob 解析 + 4096B XorKey 推导
│   │   ├── Ec2bTables.cs              AES 逆变换大常量数组(自动生成,勿动)
│   │   ├── KeyBlock.cs                会话 XorKey 推导(GetPlayerTokenRsp seed)
│   │   ├── Mt19937_64.cs              MT19937_64 PRNG (跟 Go 逐位一致)
│   │   └── RsaPkcs1.cs                PKCS#1 PEM 手解析(Mono 不支持 ImportRSAPrivateKey)
│   ├── Transport/                     namespace LostWoods.Net.Transport
│   │   ├── KcpClient.cs               mihoyonetkcp.dll 托管层封装(单例)
│   │   └── KcpNative.cs               P/Invoke 绑定
│   └── Proto/                         namespace Proto (protoc 自动生成,勿动)
│       └── Cmd*.cs / Define.cs / PacketHead.cs / Retcode.cs
├── Editor/                            namespace LostWoods.Game.Editor
│   ├── MmdScriptOrderSetup.cs         [InitializeOnLoad] 把 MMD4MecanimBulletPhysicsImpl
│   │                                  ExecutionOrder 钉在 100(详见 MMD 物理章节)
│   └── TerrainDetailRandomizer.cs     Tools/Terrain/Detail Randomizer 菜单项,
│                                      用 Perlin 噪声一键铺草/花(详见 BigWorld 场景章节)
└── StreamingAssetsLoader.cs           namespace LostWoods,跨平台异步文本加载器
```

**约定**：
- Game 下所有文件统一用 `LostWoods.Game`(不再细分 .Camera/.Player/.Entity)
- 自动生成的 `Proto/` 用顶层 `Proto` namespace 不动
- `KcpProject` namespace 已经被删了(纯 C# KCP 库未使用)
- 没有任何脚本依赖 `Hk4e/` 子目录或 `SceneEntity` 旧 namespace

## 资产路径

| 类别 | 路径 | 说明 |
|---|---|---|
| 角色 prefab | `Resources/Prefabs/Local_Player_*.prefab` | 11 个: Mmd4m × 5 + Normal × 5 + Hidden × 1 |
| AvatarPrefabMap.csv | `StreamingAssets/Config/AvatarPrefabMap.csv` | avatar_id, prefab_suffix, description |
| RSA 密钥 | `StreamingAssets/Keys/region_enc_key_{1..5}.txt`,`region_sign_key.txt`,`account_password_key.txt` | 全部 PEM 格式 |
| 场景 | `Scenes/Login.unity`(buildIndex 0),`Scenes/BigWorld.unity`(buildIndex 1) | |

## 登录流程

```
LoginUi.LoginButtonClick()
 ├─ DispatchHttp.Fetch          (HTTP)  → ec2b XorKey + gate ip:port
 │   ├─ GET /query_region_list  → base64 proto QueryRegionListHttpRsp
 │   └─ GET <DispatchUrl>?ver,key_id → JSON {content,sign}
 │       └─ 用 region_enc_key_<keyId>.txt 解密 → ec2b blob → Ec2b.Load() → XorKey
 ├─ AccountLoginHttp.Login      (HTTP)  → comboToken
 │   ├─ POST /hk4e_global/mdk/shield/api/login   (RSA 加密 password) → accountToken
 │   └─ POST /hk4e_global/combo/granter/login/v2/login (用 accountToken) → comboToken
 └─ Hk4eClient.Connect          (KCP)   gate.ip,port,accountUid,comboToken
     └─ 发到 gate 的是 comboToken(不是 accountToken!)
```

## Hk4eClient 状态机

```
Disconnected ──Connect──▶ Connecting ──KCP上──▶ HandshakeSent
                                                    │  GetPlayerTokenReq
                                                    ▼
                                              TokenReceived
                                              (xorKey 切换 KeyBlock(seed))
                                                    │  PlayerLoginReq
                                                    ▼
                                                 LoginSent
                            ┌───────────────────────┴────────────────────┐
                            ▼ 老账号                                       ▼ 首登账号
                  PlayerEnterSceneNotify                       DoSetPlayerBornDataNotify
                            │                                              │
                            ▼                                  AwaitingBornData → SubmitBornData
                       EnteredScene  ◀─────PlayerEnterSceneNotify────── BornDataSent
                            │
                       (掉线)│
                            ▼
                       Reconnecting ──> 指数退避 1/2/4/8s 重试 ──> 回到 Connecting
```

- `OnReEnterScene` 事件：已在 EnteredScene 又收到 PlayerEnterSceneNotify(MP 加入/传送/副本) — `EntityManager` 监听这个事件清掉过期实体
- 进场握手 4 包：`EnterSceneReady → SceneInitFinish → EnterSceneDone → PostEnterScene`
  - 首登：UI 驱动 Ready,sceneLoaded 驱动 InitFinish,首帧后驱动 Done
  - 重连/重新进场：Hk4eClient 内部链式自动驱动(因为没有真实 Unity 场景重载)

## EntityManager 关键约束

- `Awake` 时启动 `AvatarPrefabTable.LoadAsync` (KCP 握手期间 csv 一定加载完)
- `SpawnOne` 内置平台分流 helper `SpawnMmdAvatar`:
  - **桌面**: 直接 Instantiate + 注入 `MmdLocalSpacePhysics`
  - **Android (UNITY_ANDROID && !UNITY_EDITOR)**:
    - inactive Instantiate (`prefab.SetActive(false)` trick)
    - 反射改 `MMD4MecanimModelImpl.physicsEngine = None`(enum 0)
    - `go.SetActive(true)` 后 Awake 才跑,跳过物理初始化
    - 这样 Android 上调 native MMD 物理函数永远不会 DllNotFoundException
- `OnLocalAvatarSpawned` / `OnLocalAvatarDespawning` 事件:相机、HiddenToggle、BigWorldMap、PlayerMover、LocalAvatarMotionUploader 都监听这两个事件做绑定

## 协议范式: 实体状态同步

`Evt*Notify` + `EntityAuthorityInfo` 是 hk4e 里"实体状态广播"的通用范式。新增类似功能(buff / 技能状态 / 隐身 / AI 等)套这套即可。

**三件正交机制:**
1. `forward_type` 决定广播范围:`ForwardToAll` / `ForwardToAllExceptCur` / `ForwardLocal` / `ForwardOnlyServer`
2. `is_server_cache = true` 让服务端把状态写入该实体的 `EntityAuthorityInfo` 持久化
3. `SceneEntityAppearNotify` 携带 `SceneEntityInfo.EntityAuthorityInfo`,新进场玩家用来初始化已有实体

**客户端必须接 2 个入口(漏其一就会"状态不同步"):**
- 运行时变更:`Hk4eClient.OnMessage` 监听 `Evt*Notify`
- 进场初始化:`EntityManager.SpawnOne` 读 `info.EntityAuthorityInfo.*` 应用到 `EntityView`

**设计要点:**
- **用显式状态,不要 toggle**:丢包/补发/重发都不会让两端翻转。隐身用 `RendererChangedInfo.ChangedRenderers` map 是否非空表示
- **本地变更立刻本地应用**,通过 `ForwardToAllExceptCur` 让服务端只转给其他人(不 echo 回自己)
- 自己消费 proto 字段的原生语义,不要拍脑袋造私有约定

**已实现实例:** 隐身(`EvtEntityRenderersChangedNotify` ↔ `EntityAuthorityInfo.renderer_changed_info`),发送侧 `HiddenToggle.NotifyRenderersChanged`,接收侧 `EntityManager.HandleRenderersChanged` + `SpawnOne` 双入口

## MMD4Mecanim 物理引擎(关键!)

**问题**:Bullet 物理在 LateUpdate 推进 cloth simulation 时读 GameObject world transform 算骨骼帧间速度差作为惯性力。角色快速移动时这个伪惯性极大,衣服头发剧烈抖动。

**解决方案**:transform 替身 + 精准 ScriptExecutionOrder 编排

```
LateUpdate ExecutionOrder 时序:
   0    普通脚本(CameraFollow / MainUi 等)             读真实 transform ✓
  50    MmdLocalSpacePhysics.LateUpdate              缓存真实 transform → 设 identity
 100    MMD4MecanimBulletPhysicsImpl.LateUpdate      跑物理 simulation,看到 identity ✓
 150    MmdLocalSpacePhysicsRestore.LateUpdate       恢复真实 transform
渲染                                                  用真实 transform 渲染 ✓
```

- 100 这个值由 `Editor/MmdScriptOrderSetup.cs` 的 `[InitializeOnLoad]` 调用
  `MonoImporter.SetExecutionOrder` 强制写入 `ProjectSettings/MonoManager.asset`
- dll 里有两个同名 `MMD4MecanimBulletPhysicsImpl` MonoScript,Editor 脚本会都钉到 100
- 这个方案精度等同 Harmony patch native 调用,但跨 backend 兼容(Harmony 在 IL2CPP 不工作)
- **不要给 MmdLocalSpacePhysics 加 [MovedFrom] 或类似 attribute** —— 用户明确要求保持代码干净

## 平台兼容性(关键!)

**Android Native 库架构互斥**:
- `mihoyonetkcp.dll` (KCP):**只有 arm64-v8a**(`Plugins/Android/libs/arm64-v8a/libmihoyonetkcp.so`)
- `MMD4MecanimBulletPhysics`:**只有 armeabi-v7a 32 位 .so**(没有 arm64)

**最终决策(方案 A)**:
- `PlayerSettings.Android.targetArchitectures = ARM64 only`
- Android 上 KCP 网络正常,MMD 物理通过反射 `physicsEngine=None` 跳过(衣服不飘但能跑)
- 这导致 Google Play 上架要求(强制 64 位)能满足,但 32 位老设备装不上

**Editor / Standalone**:两边 native 都齐全,MMD 物理 + KCP 都正常工作。

## 代码约定

### 注释
- 所有新写的 `//` 行注释 / `///` XML doc / `/* */` 块注释一律用**简体中文**
- 例外(保留英文):
  - `Debug.Log/Warning/Error("...")` 字符串字面量(便于错误检索)
  - `throw new XxxException("...")` 异常消息
  - 协议形式化定义(ASN.1 schema、JSON/proto wire format 示例)
  - 自动生成代码(`Net/Proto/*` 整个目录)
- API 名 / 类名 / 字段名 / cmdId 常量 / proto 消息名 在中文注释里嵌入保持原样
- `[Tooltip("...")]` 用中文(给 Inspector 看的)

### 命名
- UI 类不带 Controller 后缀:`LoginUi` / `MainUi` / `MpDialog`
- Player 类不带 Controller 后缀:`PlayerMover` / `HiddenToggle` / `BigWorldMap`
- Camera 类:`CameraFollow` / `MapCameraPan`(动作语义)

### Debug.Log 格式
统一前缀 `[ClassName]`,例如:
- `Debug.Log($"[EntityManager] spawned entity={info.EntityId} avatar_id={avatarId} local={shouldBeLocal}")`
- `Debug.LogError($"[Hk4eClient] login failed: {reason}")`

## 工具使用约定(给 Claude)

| 文件类型 | 工具 | 原因 |
|---|---|---|
| `.cs` 普通脚本代码 | **Edit / Write 直接改** | 普通文本文件,直接编辑无副作用 |
| `.unity` / `.prefab` / `.asset` / `.meta` / `.controller` / `.anim` 等 Unity YAML 资产 | **必须走 MCP** (`manage_components` / `manage_gameobject` / `manage_scene` / `manage_prefabs` / `manage_asset` / `execute_code`) | YAML 含 fileID / GUID 引用,直接 Edit 容易破坏 m_Script 关联;走 MCP 由 Unity SerializedObject API 保证一致性 |
| `ProjectSettings/*.asset` | MCP `execute_code` 调 Unity Editor API(`PlayerSettings`、`MonoImporter` 等) | 同上 |
| dll / .so / .bundle 等 native 二进制 | OS 命令 + git mv | .meta 跟着 .dll 一起 git mv 保留 PluginImporter 配置 + GUID |

### 已知坑

- **PowerShell 5.1 默认 GBK 编码读 UTF-8 .cs 文件会破坏中文字符**
  → 含中文的批量替换用 `sed`(git-bash)或 `awk`,**绝不用 PowerShell**
  → 历史教训:第一轮 namespace 替换时这样翻车过一次

- **StreamingAssets 在 Android 上是 jar:// URI**,`File.ReadAllText` 不工作
  → 用 `LostWoods.StreamingAssetsLoader.LoadText` 跨平台异步读
  → 内部 `#if UNITY_ANDROID && !UNITY_EDITOR` 走 `UnityWebRequest`,其他平台走 `File.ReadAllText`

- **改类名/重命名 .cs 文件**:
  → 用 `git mv` 同时移动 .cs **和** .cs.meta(GUID 跟着走,场景挂载不丢)
  → Unity 通过 GUID 找文件 + 反射文件里唯一的 MonoBehaviour 类,改类名通常能自动认到
  → **不要使用** `[MovedFrom]` 长期保留(用户明确要求干净代码)

- **改 namespace 不影响场景挂载**(Unity 通过 GUID + class 反射,namespace 不参与匹配)

- **Editor 类放 `Assets/Scripts/Editor/`** 目录下 + `[InitializeOnLoad]` 持久化项目级配置

- **批量 sed 替换重叠子串**:`MapCameraController` 跟 `CameraController` 互为子串,
  必须先替换长的(`MapCameraController` → `MapCameraPan`)再替换短的,否则 `MapCameraController` 会被吃掉成 `MapCameraFollow`

- **`SetVisible` 这种"反复切换"方法的 Renderer 列表要构造时缓存**:
  → `EntityView.SetVisible` 不能每次 `Root.GetComponentsInChildren<MeshRenderer>(true)` —— 会递归到后挂上去的子物体(比如隐身 stand-in 的 mesh),把它的 Renderer 也一起关掉
  → 表现:第一次切隐身正常显示小树,第二次切显身回 MMD,第三次切隐身就只剩黑,因为 stand-in 的 Renderer 在第三次被一起关了
  → 解决:构造 `EntityView` 时把 `_skinnedRenderers` / `_meshRenderers` 数组缓存好,后续只对缓存数组操作

- **OnDestroy 阶段不能用 lazy singleton 的 getter**:
  → `Hk4eClientRunner.Instance` 是懒创建 getter,`s_instance==null` 时会 `new GameObject(...)`
  → 退出登录时 `Destroy(runner.gameObject)` 已让 `s_instance=null`,后续 BigWorld 卸载途中
    某些 `OnDestroy`(比如 `HiddenToggle` 想解绑 `_client.OnReEnterScene`)再调 `Instance` →
    在场景卸载途中 spawn 新 `[Hk4eClientRunner]` GameObject → Unity 报"Some objects were
    not cleaned up when closing the scene"
  → 解决: 在 `OnDestroy` 用 `Hk4eClientRunner.Existing`(只读不创建,值为 null 就 null)

- **退出登录:Send PlayerForceExitReq 之前必须先 `MarkLogoutInitiated()`**:
  → 服务端响应 PlayerForceExitReq 时会主动断 KCP,这个 disconnect 回到主线程时如果
    `_logoutInitiated==false`,会被误判为"意外掉线 → ScheduleReconnect"
  → race 之后即便 `Shutdown()` 设了 `_logoutInitiated=true`,state 已变成 Reconnecting,
    LocalAvatarMotionUploader 还会 Send dropped 等遗留 warning
  → 解决: `MainUi.LogoutSequence` 第一步调 `MarkLogoutInitiated()`(只设标志,不断 KCP),
    Send 还能正常发,后续断连才会被正确分类

- **Terrain Detail Mesh 不接受 LOD Group**:
  → 想把带 LOD Group 的 prefab 放进 Detail 列表,Add 按钮会灰掉(显示 "LOD Group component is not supported")
  → 解决:删 prefab 上的 LOD Group 组件(Terrain 自己有 Detail Distance 管远近 culling,LOD 没用)

- **Terrain Detail Mesh 只渲染根 GameObject 的 MeshFilter**:
  → 子物体的 MeshRenderer 即使保留也不会被 Terrain 实例化
  → SNature 的 Grass.prefab 原本是十字交叉双 quad(根 quad + 子物体 quad),迁到 Detail 后只剩根那一片
  → 但 Unity Terrain **自动给每株草随机 Y 轴旋转**,单 quad + 高密度 = 视觉上"丛密"效果,跟双 quad 差距很小

- **`Cursor.lockState/visible` 在 Android/iOS 上不是无害的 no-op**:
  → 实测会干扰 EventSystem 的 IDragHandler 路由,屏幕摇杆按下后 OnDrag 不再触发,白点定格在按下点
  → `CursorLocker` 在移动平台整个组件 no-op,移动端反正没鼠标光标概念
  → 故意用 `#if UNITY_ANDROID || UNITY_IOS` 编译期宏(不是 `Application.isMobilePlatform` runtime 判断): Editor 切到 Android Build Target 时也会跳过,**这是特性** — 让 Editor 里能直接模拟 Android 行为(光标不锁、摇杆可用)方便排查移动端问题

- **InputField 会自己消费 Esc/Tab/Enter 让自己失焦**:
  → InputField 收到这三个键会立刻 `DeactivateInputField()`,导致同一帧内 `isFocused` 变 false
  → 表现:`InputGuard.IsTextInputActive`(基于 isFocused) 守不住 Esc/Tab/Enter — 玩家在输入框里按 Esc,游戏世界的 Esc 监听仍会被触发
  → 其他键(WASD/Space/M/H 等)InputField 不主动失焦,InputGuard 能正确屏蔽
  → 解决:1) 别给 Esc/Tab/Enter 在主世界绑功能(项目目前 Esc 不退出,只能点按钮);
         2) Dialog 内回车确认逻辑里要 `_input.ActivateInputField()` 拽回焦点(防止 InputField 失焦后 selection 残留按钮上,WASD 切按钮 + Space 触发 onClick 串台)

- **UI 按钮 onClick 触发后必须清 EventSystem.selection**:
  → 不清的话,Unity `StandaloneInputModule` 默认 Submit 轴绑 Space/Enter,按 Space 跳跃时 Submit 会二次发给上次点的按钮,触发 `onClick` 重复执行(表现为按 Space 后地图/隐身被反复切换)
  → 解决:每个按钮回调末尾调 `EventSystem.current.SetSelectedGameObject(null)`,见 `MainUi.ClearUiSelection`
  → **不要**把 `submitButton` 设成空字符串 → `Input.GetButtonDown("")` 会每帧抛 `ArgumentException`
  → **不要**在 Update 里每帧清 selection → 会破坏 `MpDialog` 的 InputField 输入焦点

- **草/花不要放进 Terrain Tree 列表**:
  → Tree System 要求 prefab 用 `Nature/Soft Occlusion Leaves/Bark` shader,SNature 的 shader 不匹配会报 "must use the Nature/Soft Occlusion shader" 错误
  → 性能上,Tree 是每株独立 GameObject(几千个),Detail 是 GPU Instanced,差几十倍
  → SNature Demo 场景默认就把 Grass#2/Grass#4/Flower/Flower2 放在 Tree 列表,迁场景时记得清掉

## 第三方依赖

放在 `Assets/ExternalLibraries/`,不要动:
- `MMD4Mecanim/` —— MMD 角色 + 物理引擎(只有 .dll,源码不可见,通过反射访问 `MMD4MecanimModelImpl` / `MMD4MecanimBulletPhysicsImpl`)
- `unity-chan!/` —— 提供动画 clips(WALK00_F/L/R, RUN00_F/L/R, JUMP01, WAIT00/01)和示例骨架
- `Joystick Pack/` —— 移动端摇杆
- `StylizedNature/` —— 场景资源(Terrain + 植被)。⚠️ **Standard/Prefabs/ 里 5 个植被 prefab 和 Standard/Materials/Grass.mat 等已被项目本地修改**(见"BigWorld 场景与渲染"章节),**不要重新从 Asset Store 导入这个包**会覆盖修改
- `BOXOPHOBIC/Skybox Cubemap Extended/` —— 天空盒
- `AnimeGirlIdleAnimations_free/` —— 待机动画

## 输入绑定

### PC 键盘/鼠标

| 输入 | 行为 | 代码 |
|---|---|---|
| WASD / 方向键 | 角色移动(Horizontal/Vertical 轴,Unity 默认绑定) | `PlayerMover.cs` |
| Space | 跳跃(Jump 轴) | `PlayerMover.cs` |
| 左 Ctrl | 切换走/跑 | `PlayerMover.cs` |
| M | 切换地图 | `BigWorldMap.cs` |
| H | 切换隐身替身 | `HiddenToggle.cs` |
| F2 | 切换多人对话框 | `MainUi.cs` |
| Esc | 退出登录 | `MainUi.cs` |
| **左 Alt(按住)** | **释放光标** + 暂停视角旋转(可点 UI) | `CursorLocker.cs` |
| 鼠标移动 | 视角旋转(无需按键,鼠标动就转) | `CameraFollow.cs` |
| 鼠标滚轮 | 缩放相机距离 | `CameraFollow.cs` / `MapCameraPan.cs` |

### CursorLocker(关键!)
- BigWorld 进场后默认: `Cursor.lockState=Locked` + `visible=false`,光标隐形且锁中心
- 按住左 Alt: 切到 `lockState=None` + `visible=true`,光标自由(可移出窗口),`IsViewLocked=true`
- `CameraFollow.RotateView` 开头检查 `CursorLocker.IsViewLocked`,true 时直接 return → 视角不转
- 跟随 `MainUi` 生命周期:`MainUi.Start` 自动 AddComponent,切回 Login 时随 MainUi 销毁,OnDisable 恢复光标可见(避免编辑器光标卡死)

### Android
- 摇杆 (Variable Joystick) → Horizontal/Vertical
- 屏幕拖动(摇杆区域外) → 视角旋转
- UI 按钮: Jump / Hide / Map / Mp / Logout

### UI 按钮 onClick 必须清 EventSystem selection
所有 BigWorld UI 按钮回调(`MainUi` 里的 `LogoutButton/JumpButton/HideButton/MapButton/MpButton`)在末尾都调 `ClearUiSelection()`,否则:
- 用户点完地图按钮 → `EventSystem.currentSelectedGameObject = MapButton`
- 按 Space 跳跃 → `StandaloneInputModule` 把 Submit 事件二次发给 MapButton → `onClick` 重复执行 → 地图被反复切换
- 详见"已知坑"章节

## BigWorld 场景与渲染

### Terrain Detail(草/花)
- 5 个 Detail prototype: `Grass` / `Grass#2` / `Grass#4` / `Flower` / `Flower2`(都来自 SNature)
- **本地修改 1**(prefab 层): 5 个原 prefab 已删 LOD Group + 子物体(为了能放进 Detail 列表)
- **本地修改 2**(material 层): `Grass.mat` 等的 `Smoothness 0.49→0.05`、`Translucent 0.49→0.2`(紫夜风下原值过于油亮反光)
- Add Detail Mesh 配置:Render Mode = **VertexLit**(必须,让 Terrain 用 prefab 的 SNature material 而不是 Unity 内置 grass 材质)、勾选 GPU Instancing、Min/Max Width=Min/Max Height ≈ 0.3-0.6
- 一键铺草用菜单 **Tools/Terrain/Detail Randomizer**(`Assets/Scripts/Editor/TerrainDetailRandomizer.cs`)

### 性能相关数字 — PC vs 移动端按平台拆分

PC 保持高画质,移动端激进降画质。两组数字独立契约,改一边不需要联动改另一边。

| 字段 | PC | 移动端 | 在哪改 |
|---|---|---|---|
| **Terrain Detail Distance** | 60 | 30 | Terrain(场景=PC 默认) + `PerformanceTuner` 在移动端覆盖 |
| **Camera Far Clip** | 300 | 100 | MainCamera(场景=PC 默认) + `PerformanceTuner` 覆盖 |
| **Fog End** | 60 | 30 | RenderSettings(场景=PC 默认) + `PerformanceTuner` 覆盖 |
| **Tree Distance** | (场景默认) | 80 | 同上 |
| Anti-Aliasing | 8x | 0 | `QualitySettings` Ultra/Very Low |
| Pixel Light Count | 4 | 1 | `QualitySettings` |
| **Shadows** | All(含软阴影) | **Disable** | `QualitySettings`(移动端关阴影解决 self-shadow acne 把背光面糊黑) |
| Shadow Distance | 150 | (n/a) | `QualitySettings` |
| LOD Bias | 2 | 0.5 | `QualitySettings` |
| Soft Particles/Vegetation | ✅ | ❌ | `QualitySettings` |
| Texture mipmap limit | 0(满) | 1(half) | `QualitySettings` |
| Skin Weights | FourBones | OneBone⚠️ | `QualitySettings` (MMD 角色实际需要更多骨骼,真机若变形怪异升 TwoBones) |

**契约划分:**
- `Camera Far / Terrain Detail/Tree Distance / Fog End` 不在 QualitySettings 里 → **`PerformanceTuner.cs`** 在移动端运行时覆盖(场景文件保留 PC 默认值)
- 其他画质项 → Project Settings → Quality 档位机制(Android 默认绑定 level 0 "Very Low",PC 用 Ultra)

**视觉边界规则:** `Detail Distance ≈ Fog End`,`Camera Far` 略大 — 玩家看不到雾后面的东西,Unity 也不画

**`PerformanceTuner` / `CursorLocker` 平台判据用 `#if UNITY_ANDROID || UNITY_IOS` 编译期宏**(不是 `Application.isMobilePlatform` runtime): Editor 切到 Android Build Target 时也会进移动端分支,方便直接预览移动端体验

### 紫夜美术风格
- 天空盒: BOXOPHOBIC Skybox Cubemap Extended 紫色夜景配置
- Directional Light: 偏暖(peachy) Color, Intensity ≈ 0.5-1
- 植被 material 的 Smoothness 必须低(0.05),否则紫色环境光下叶面会变金黄色油亮反光

### URP 升级评估(暂不升级)
评估结论:**保持 Built-in**。理由:
- StylizedNature 包**只有 Standard 一个版本**(没有 URP 子目录),4 个 surface shader 在 URP 下变品红
- MMD4Mecanim / unity-chan 的描边走多 Pass(`ForwardBase` + `Cull Front` 第二 Pass),URP 单 Pass forward **不渲染描边 Pass**
- 卡通描边丢失对 Genshin-like 项目是大损失,URP 的 Terrain Lit 收益不抵成本
- 重新评估时机:主要 shader 都换成支持 URP 的版本(RealToon V5 URP + 自写 URP 草)之后

## 其他注意事项

- **Animator Controller** 在 `Assets/GameAssets/Animations/CharAnimController.controller`
  - 状态:Idle / Rest(孤儿,可删) / Locomotion(BlendTree by Speed) / JUMP01
  - Locomotion 嵌套 Walks(threshold 0)+ Runs(threshold 0.8) 子 BlendTree(都按 Direction 混合 _L/_F/_R)
  - 参数:Speed (Float), Direction (Float), Jump (Bool) — `PlayerMover` 三个都设
  - Direction 按"`worldDir` 与 `transform.forward` 的左右有符号偏角"算(±90° 饱和到 ±1),让 BlendTree 混合 _L/_R 跑动画表现转弯侧倾

- **`HiddenToggle` 用替身机制**:按 H 时把真实角色 `SetActive(false)` + 隐身替身 `SetActive(true)`,两者每帧互相同步 transform。替身 prefab `Resources/Prefabs/Local_Player_Hidden`

- **EntityManager 对所有非 Avatar 类型实体跳过**(只支持 ProtEntityAvatar),其他类型(怪物、Gadget 等)目前未实现

- **`MmdLocalSpacePhysics` 自带 `MmdLocalSpacePhysicsRestore` 兄弟组件**(Awake 自动 AddComponent),不要单独挂

- **登录失败 vs 重连失败**:`OnLoginFailed` 只在首次登录失败触发,EnteredScene 之后掉线触发 `OnReconnecting`(参数为尝试次数),静默重试到上限
