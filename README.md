# LostWoods · 迷失森林

> 一个 Unity 3D 开放世界多人联机客户端,对接配套的 [lost-woods-go](https://github.com/flswld/lost-woods-go) 服务端,用于练手 Unity 多人同步、网络协议、加密体系与角色物理。

[![Unity](https://img.shields.io/badge/Unity-2022.3.62f3-black?logo=unity)](https://unity.com/releases/editor/whats-new/2022.3.62)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Android-lightgrey)]()
[![Server](https://img.shields.io/badge/Server-lost--woods--go-orange)](https://github.com/flswld/lost-woods-go)

---

## 项目简介

**LostWoods** 是一个练手性质的 Unity 3D 多人联机客户端,跑在一套自实现的二进制协议 + KCP 传输层之上,对端是同作者的 [lost-woods-go](https://github.com/flswld/lost-woods-go) 服务端。

**协议契约**:客户端版本号锁定 `LostWoodsDev3.2.0` → 服务端 `cmd_id` 版本 **320**,直连服务端原生协议,不依赖服务端的客户端协议动态代理层。

项目主要用来探索这些方向:

- 客户端 ↔ 服务端之间的完整登录握手 + 加密通道建立
- 多人世界里远端角色的 transform 同步与动画驱动
- MMD 角色 + 物理引擎在快速移动下的稳定性
- 移动端 / 桌面端的画质与输入分流

→ 这不是一个面向玩家的游戏,而是一个把网络栈、同步层、角色系统串起来的 Unity 项目模板。

## 三大特色架构

### 1. MMD 物理本地空间替身

通过 `ScriptExecutionOrder` 编排 50/100/150 三段,在 LateUpdate 物理那一瞬间把 MMD 角色 transform 临时替身为 identity,让 Bullet 物理引擎以为角色永远在世界原点 → 物理本地空间模拟无伪惯性,**衣服头发不会因快速移动而剧烈抖动**。普通脚本和渲染都看到真实 transform,视觉上无感知。这套方案精度等同 Harmony patch native 调用,但**跨 Mono / IL2CPP backend 兼容**。

### 2. 远端角色双通道同步

基于 10Hz 班车上行 + `EntityView` 双通道驱动:
- **transform 通道**用 `Vector3.Lerp` + `Quaternion.Slerp` 插值,消除"每 100ms 跳一次"的瞬移卡顿(`InterpDuration = 0.12s`,比上行间隔略宽 12% 给网络抖动留 slack)
- **Animator 状态通道**收到 snapshot 立即同步 → "先抬腿、transform 慢慢追"的玩家直觉

第一次 spawn 走 hard-set 避免从 `(0,0,0)` lerp 过来。

### 3. 完整加密栈手写

所有加密细节在 Mono / IL2CPP 下自行实现:
- **RSA PKCS#1 v1.5 PEM 手解析** — Mono 不支持 `ImportRSAPrivateKey`,自己走 ASN.1 DER 解码
- **ec2b 4096B XorKey 推导** — 客户端 / 服务端双端逐位一致
- **会话 KeyBlock 切换** — `GetPlayerTokenRsp` seed 派生新会话密钥
- **MT19937_64 PRNG** — 跟服务端 Go 源码逐位一致

## 主要特性

### 网络层
- 完整的**登录流程**: dispatch HTTP → 账号密码登录 → KCP 握手 → 玩家 Token 协商 → 场景进入
- 自实现的 **KCP 客户端**封装,带后台双线程 + 主线程派发
- **断线重连**: 进入场景之后掉线,指数退避 1/2/4/8s 重试,带 UI 横幅提示
- **重进场**: 多人加入/传送/副本触发的二次进场通知自动驱动后续流程

### 多人同步
- 本地角色 **10Hz 班车**机制上行 transform + 推断的运动状态
- 实体状态广播范式: 用通用事件通知 + 实体权威信息字段实现"运行时变更 + 进场初始化"双入口同步,已实现**隐身替身**功能 (按 H 键切换)

### 客户端体验
- **登录界面**: 账号密码输入,Tab 跳焦点 / Enter 登录
- **大世界 (BigWorld)**: WASD 移动 + 鼠标视角(光标锁定,按住左 Alt 释放)+ 滚轮缩放
- **GM 命令对话框**: PC 反引号键 / Android 左上角 5 连击触发
- **多人加入对话框**: F2 切换,直接输入对方 UID 进入其世界
- **大地图**: M 键切换,鼠标拖拽 / 滚轮缩放
- **隐身**: H 键切换替身(物理引擎不中断,衣服头发不会被甩飞)
- **跨平台输入**: PC 用键鼠 / Android 用摇杆 + 触屏 + UI 按钮
- 点按左 Shift 或跳跃右侧的“冲刺”按钮会完成一次短突进。移动中长按可进入持续冲刺，松开冲刺键仍会向前跑，松开方向才收步。
- 按一次空格或点一次跳跃按钮起跳。普通跳跃保持起跳方向，冲刺起跳滞空稍长。从高处离地后再次按跳跃可展开滑翔，平地连点跳跃不会在最高点误开翼。
- 滑翔中用 WASD、方向键或摇杆转向，松开方向会减速至原地缓降。再按跳跃收翼，水平余速迅速衰减后垂直下落；空中可以重新开翼，落地自动收起。

### 美术 & 场景
- **紫夜森林**风格 (BOXOPHOBIC Skybox Cubemap Extended + StylizedNature)
- **Terrain Detail** 一键铺草 (`Tools/Terrain/Detail Randomizer` 菜单,Perlin 噪声分布)
- **平台分离的画质配置**: PC 高画质 + Android 激进降画质 (`PerformanceTuner` 运行时覆盖)

## 技术栈

| 类别 | 技术 |
|---|---|
| 引擎 | Unity 2022.3.62f3 (Built-in RP) |
| Scripting Backend | Standalone Mono / Android IL2CPP |
| 网络 | KCP + Protocol Buffers |
| 加密 | ec2b / RSA PKCS#1 v1.5 / MT19937_64 |
| 角色 | unity-chan! + MMD4Mecanim |
| 物理 | Bullet Physics (MMD 内置) |
| 场景 | StylizedNature + BOXOPHOBIC Skybox |
| 协议版本 | `LostWoodsDev3.2.0` → 服务端 `cmd_id` 320(原生协议直连) |
| 服务端 | [lost-woods-go](https://github.com/flswld/lost-woods-go) |

## 快速开始

### 环境要求

- **Unity 2022.3.62f3** (其他 2022.3 版本理论可用,未测试)
- **Visual Studio 2022** / **JetBrains Rider** / **VS Code**
- **Android Build Support** (如需打 Android 包)
- 一个运行中的 [lost-woods-go](https://github.com/flswld/lost-woods-go) 服务端(启动方式见服务端 README 的 `standalone` 模式 — 单进程内含 dispatch + gate + gs 等所有子服务)

### 克隆并打开

```bash
git clone https://github.com/flswld/LostWoods.git
cd LostWoods
```

用 Unity Hub 添加项目,选择 2022.3.62f3 版本打开。首次打开会拉 PackageCache,稍等几分钟。

### 配置服务端地址

打开 `Scenes/Login.unity`,在 Hierarchy 选中 Login 场景里的 LoginUi GameObject,在 Inspector 里:

- **Dispatch Url**: dispatch 服务地址 (默认 `http://192.168.111.222:8080`)
- **Default Account / Password**: 启动时自动填入输入框的默认账号密码

### 运行

PC 直接 Play,输入账号密码点登录即可进入 BigWorld 场景。

### 打包

- **PC**: File → Build Settings → Windows → Build
- **Android**: 切到 Android 平台,**只勾选 ARM64** (见下方"平台支持"说明),Build APK

## 架构

```
[Login 场景]
LoginUi.LoginButtonClick()
  │
  ├─ DispatchHttp.Fetch                                → ec2b XorKey + gate ip:port
  ├─ AccountLoginHttp.Login                            → comboToken
  └─ Connect(gate.ip, port, uid, token)                → KCP 握手 + 加密通道建立
      │
      ▼ KCP 握手 → GetPlayerTokenReq → 切换会话密钥
      ▼ PlayerLoginReq
      │
      ├─ 老账号 → PlayerEnterSceneNotify
      └─ 新账号 → DoSetPlayerBornDataNotify → 昵称对话框 → SetPlayerBornDataReq
      │
      ▼ EnteredScene 状态 + 场景切换

[BigWorld 场景]
                                       OnLocalAvatarSpawned
                                       ├─ CameraFollow              ← 接管镜头
                                       ├─ HiddenToggle              ← 接管 H 键
                                       ├─ BigWorldMap               ← 接管 M 键
                                       ├─ PlayerMover               ← 接管 WASD
                                       └─ LocalAvatarMotionUploader ← 启动 10Hz 上行

服务端持续下发 ───┐
                  ├─ SceneEntityAppearNotify           → 实体生成
                  ├─ SceneEntityDisappearNotify        → 实体销毁
                  ├─ CombatInvocationsNotify           → 远端 transform 插值 + Animator 同步
                  ├─ EvtEntityRenderersChangedNotify   → 远端隐身切换
                  └─ ClientReconnectNotify             → 强制重连 / 登出
```

## 项目结构

```
Assets/Scripts/
├── Game/                    游戏逻辑层
│   ├── Camera/              主相机跟随 + 地图相机
│   ├── Entity/              实体生命周期 + 远端角色同步
│   └── Player/              玩家移动 / 大地图 / 隐身 / MMD 物理替身
├── UI/                      所有 UI (Login / BigWorld HUD / 对话框)
├── Net/
│   ├── Client/              核心客户端 + 状态机 + dispatch HTTP
│   ├── Crypto/              ec2b / RSA / MT19937 / KeyBlock
│   ├── Transport/           KCP 托管层封装
│   └── Proto/               protoc 自动生成 (勿改)
├── Editor/                  编辑器工具 (MMD ScriptOrder / Terrain 一键铺草)
└── StreamingAssetsLoader.cs 跨平台异步文本加载器

Assets/Resources/Prefabs/    角色 prefab (Mmd4m × 5 + Normal × 5 + Hidden × 1)
Assets/StreamingAssets/
├── Config/                  AvatarPrefabMap.csv (avatar_id → prefab 映射)
└── Keys/                    RSA PEM 密钥 (dispatch 加密 / 签名 / 账号密码加密)

Assets/ExternalLibraries/    第三方依赖 (MMD4Mecanim / unity-chan / StylizedNature 等)
```

## 平台支持

| 平台 | 状态 | 说明 |
|---|---|---|
| Windows (Standalone) | ✅ 完整支持 | Mono backend,MMD 物理 + KCP 都正常工作 |
| Android ARM64 | ✅ 完整支持 | IL2CPP,**只能 ARM64**,KCP 工作,MMD 物理跳过 (衣服不飘) |
| Android ARMv7 | ❌ 不支持 | KCP native 库只有 ARM64 版本 |
| iOS | ❌ 未适配 | KCP / MMD native 都没有 iOS 版本 |
| Linux / macOS | ❌ 未测试 | 理论上 Standalone Mono 可工作,KCP native 缺失 |

**为什么 Android 只能 ARM64?**

- KCP native 库只有 **arm64-v8a** 版本
- MMD 物理 native 库只有 **armeabi-v7a 32 位** 版本
- 两个互斥,选 ARM64 → 满足 Google Play 64 位上架要求,放弃 32 位老设备 + MMD 物理 (Android 用平台分流的 Normal prefab,根本没挂 MMD 组件)

## 功能实现状态

| 模块 | 状态 | 说明 |
|---|:--:|---|
| 登录 + 加密通道 + 进场流程 | 🟢 | dispatch → 账号登录 → KCP 握手 → 玩家 Token → 场景进入 |
| 多人同步(transform + Animator) | 🟢 | 10Hz 班车上行 + 远端双通道驱动 |
| 大世界基础玩法 | 🟢 | WASD 移动 / 跳跃 / 视角 / 大地图 / 隐身 |
| MMD 角色 + 物理引擎(桌面) | 🟢 | ScriptExecutionOrder 编排 + 本地空间替身 |
| GM 命令对话框 + 多人加入对话框 | 🟢 | GmDialog / MpDialog |
| 断线重连 + 重进场 | 🟢 | 指数退避 1/2/4/8s |
| MMD 物理(Android) | 🟡 | KCP / MMD native 架构互斥,Android 端走 Normal prefab(衣服不飘) |
| URP 渲染管线 | 🟡 | StylizedNature / MMD 描边都依赖 Built-in shader,迁 URP 成本大 |
| Editor 切 Android Build Target | 🟡 | 仍走桌面 MMD 角色(调试方便),PerformanceTuner 会跑移动端配置(预览效果) |
| 战斗系统 | 🔴 | 服务端发的攻击 / 技能事件都没接 |
| 怪物 / NPC / Gadget 渲染 | 🔴 | EntityManager 只处理玩家实体,其他类型跳过 |
| 背包系统 | 🔴 | 物品 / 武器全 stub |

图例:🟢 完成 / 🟡 部分完成或受限 / 🔴 未实现

**未来计划**:
- [ ] 接入更多运动状态(游泳 / 攀爬 / 跌落等)
- [ ] 简单的战斗框架(普攻 + 技能)

## 扩展开发指南

项目设计上鼓励通过以下方式扩展,**不破坏原有协议处理流程**:

| 想做的事 | 怎么做 |
|---|---|
| 加新的客户端 UI 按钮 | 在 `Assets/Scripts/UI/MainUi.cs` 增加按钮入口,场景里把按钮对象挂到 `Ui_BigWorld_Canvas` |
| 处理新的服务端通知 | 在 `Net/Client/` 下登录状态机的 `OnMessage` 入口加 cmdId 分支,业务侧通过事件订阅消费 |
| 接入新的实体类型(怪物 / Gadget) | 在 `EntityManager.SpawnOne` 加 `ProtEntity*` 分支,准备对应 prefab + 在 `AvatarPrefabTable.csv` 注册 |
| 接入角色动作 | 在 `AvatarAnimationState` 登记控制器里的状态和过渡，在 `AvatarAnimationDriver` 将运动意图接到目标状态。本地输入和远端快照共用这条路径 |
| 自定义角色模型 | 在 `Resources/Prefabs/` 增加 `Player_*` prefab,在 `AvatarPrefabMap.csv` 把 avatar_id 映射到 prefab 后缀 |
| 移动端新增触摸交互 | 复用 `TouchInputHelper`(支持双指捏合 + 单指拖动 + 摇杆区域过滤) |

### 角色动画

所有可玩角色的 Mmd4m 和 Normal 预制体共用神里绫华的 Animator Controller（`Assets/GameAssets/Animations/Controllers/Avatar_Girl_Sword_Ayaka.controller`），各自保留模型的 Humanoid Avatar。

角色动作以绫华控制器的状态路径、混合树和绑定片段为准。接入新动作时，先检查控制器是否有对应的进入、循环和退出状态。Animator 执行控制器已有的退出边。收步、变速、起跳等需要运行时衔接的动作按实际播放进度接到目标循环。新的移动意图可以中断过渡，重复的网络快照沿用当前播放进度。角色位移和接地仍由 CharacterController 决定。

步态混合树沿用控制器的 `@状态名` 参数。项目将这些参数的默认值校准为左脚在前时对应的分支，每次进入状态时按模型当时的脚位选一次。替换步态片段后，在 Project 窗口选中对应控制器，执行 `Assets/Lost Woods/校准步态镜像` 更新默认值。

## 相关项目

- **[lost-woods-go](https://github.com/flswld/lost-woods-go)** — 配套的 Go 服务端

## 致谢

本项目使用了以下开源 / 免费资源:

- **[unity-chan!](https://unity-chan.com/)** — 角色模型 + 基础动画 (Walk / Run / Jump clip)
- **[MMD4Mecanim](https://stereoarts.jp/)** — MMD 模型 + Bullet 物理引擎
- **[Joystick Pack](https://assetstore.unity.com/packages/tools/input-management/joystick-pack-107631)** — 移动端摇杆
- **StylizedNature** — 场景植被 + Terrain detail
- **BOXOPHOBIC Skybox Cubemap Extended** — 紫夜天空盒
- **AnimeGirlIdleAnimations_free** — 待机动画

## License

本项目以 [Apache License 2.0](LICENSE) 开源。

第三方资源 (`Assets/ExternalLibraries/` 下的内容) 受各自的 License 约束,使用前请阅读各自的 license 文件。

---

> 本项目仅用于学习 Unity 多人同步、网络协议与角色物理实现,不用于任何商业用途。
