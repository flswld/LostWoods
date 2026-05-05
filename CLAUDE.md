# LostWoods 项目说明（Claude 项目记忆）

## 项目本质

迷失森林 Unity3D 客户端 —— 对接 hk4e-go 私服的 Genshin-like 客户端。

- **Unity 版本**：2022.3.62f3
- **Scripting Backend**：Standalone Mono / Android IL2CPP
- **Android 架构**：仅 ARM64（详见下面"平台兼容性"）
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
│   └── MmdScriptOrderSetup.cs         [InitializeOnLoad] 把 MMD4MecanimBulletPhysicsImpl
│                                      ExecutionOrder 钉在 100(详见 MMD 物理章节)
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

## 第三方依赖

放在 `Assets/ExternalLibraries/`,不要动:
- `MMD4Mecanim/` —— MMD 角色 + 物理引擎(只有 .dll,源码不可见,通过反射访问 `MMD4MecanimModelImpl` / `MMD4MecanimBulletPhysicsImpl`)
- `unity-chan!/` —— 提供动画 clips(WALK00_F/L/R, RUN00_F/L/R, JUMP01, WAIT00/01)和示例骨架
- `Joystick Pack/` —— 移动端摇杆
- `StylizedNature/` —— 场景资源
- `BOXOPHOBIC/Skybox Cubemap Extended/` —— 天空盒
- `AnimeGirlIdleAnimations_free/` —— 待机动画

## 其他注意事项

- **Animator Controller** 在 `Assets/GameAssets/Animations/CharAnimController.controller`
  - 状态:Idle / Rest(孤儿,可删) / Locomotion(BlendTree by Speed) / JUMP01
  - Locomotion 嵌套 Walks(threshold 0)+ Runs(threshold 0.8) 子 BlendTree(都按 Direction 混合 _L/_F/_R)
  - 参数:Speed (Float), Direction (Float), Jump (Bool)
  - PlayerMover 当前只设 Speed 和 Jump,Direction 永远 0(永远播 _F)

- **`HiddenToggle` 用替身机制**:按 H 时把真实角色 `SetActive(false)` + 隐身替身 `SetActive(true)`,两者每帧互相同步 transform。替身 prefab `Resources/Prefabs/Local_Player_Hidden`

- **EntityManager 对所有非 Avatar 类型实体跳过**(只支持 ProtEntityAvatar),其他类型(怪物、Gadget 等)目前未实现

- **`MmdLocalSpacePhysics` 自带 `MmdLocalSpacePhysicsRestore` 兄弟组件**(Awake 自动 AddComponent),不要单独挂

- **登录失败 vs 重连失败**:`OnLoginFailed` 只在首次登录失败触发,EnteredScene 之后掉线触发 `OnReconnecting`(参数为尝试次数),静默重试到上限
